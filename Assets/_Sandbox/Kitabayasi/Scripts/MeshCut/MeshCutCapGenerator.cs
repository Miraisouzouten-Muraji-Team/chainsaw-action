using System;
using System.Collections.Generic;
using UnityEngine;
using CutSegment = MeshPlaneSplitter.CutSegment;
using PieceMeshBuilder = MeshPlaneSplitter.PieceMeshBuilder;
using BoundaryEdge = CutPieceBoundaryUpdater.BoundaryEdge;
using CapRegionSource = CutSurfaceEmissionData.CapRegionSource;

/// <summary>切断境界の制約グラフ、CDT、境界整合性検証とCap追加を統括する。</summary>
internal sealed class MeshCutCapGenerator
{

    internal static bool TryGenerate(IReadOnlyList<CutSegment> segments, int[][] sourceComponents, int sourceVertexCount,
        PieceMeshBuilder positive, PieceMeshBuilder negative, Plane plane, Vector3 axisU, Vector3 axisV,
        float uvScale, float epsilon, int capSubMesh, int firstCutId, int nextId,
        Func<IReadOnlyList<Vector3>, string> boundaryValidator, bool diagnostics,
        bool useFastPath, bool hasDeferredSourceTriangles, out bool fastPathSucceeded, out string reason,
        out List<CutBoundaryPlanarGraph> validatedGraphs, List<CapRegionSource> emissionSources)
    {
        fastPathSucceeded = false;
        validatedGraphs = null;
        if (!CutPieceBoundaryUpdater.TryCollect(segments, sourceComponents, sourceVertexCount, positive, negative, capSubMesh, plane, epsilon, firstCutId,
                out var edges, out reason)) return Fail(diagnostics, reason ?? "切断境界が空です。", out reason);
        var groups = GroupEdges(edges);
        int cdtRuns = 0, graphBuilds = 0, pairTests = 0, surfaceRepairs = 0, overlapRepairs = 0;
        string fallbackReason = null;
        List<CutBoundaryPlanarGraph> simpleGraphs = null;
        List<int>[] simpleTriangles = null;
        if (useFastPath)
        {
            int firstEmissionSource = emissionSources?.Count ?? 0;
            if (TryGenerateSimple(groups, positive, negative, plane, axisU, axisV, uvScale, epsilon,
                    capSubMesh, firstCutId, hasDeferredSourceTriangles, ref nextId,
                    ref cdtRuns, ref graphBuilds, ref pairTests, out simpleGraphs, out simpleTriangles,
                    out fallbackReason, emissionSources))
            {
                fastPathSucceeded = true;
                if (diagnostics)
                    Debug.Log($"[MeshCutBoundaryDiagnostic][CapSummary] Path=Fast, FastAttempts=1, FastSuccesses=1, Fallbacks=0, Edges={edges.Count}, SourceComponents={groups.Count}, PairTests={pairTests}, GraphBuilds={graphBuilds}, CDTRuns={cdtRuns}, BoundaryRepairs=0, SurfaceRepairs=0, FinalValidations=0, SkippedFinalValidation={(hasDeferredSourceTriangles ? 1 : 0)}");
                reason = null;
                return true;
            }
            emissionSources?.RemoveRange(firstEmissionSource, emissionSources.Count - firstEmissionSource);
            if (diagnostics) Debug.Log($"[MeshCutBoundaryDiagnostic][CapFallback] Reason={fallbackReason}");
        }

        int idBeforeFans = nextId;
        {
            if (!CutPieceBoundaryUpdater.TrySeparateTouchingFans(positive, negative, edges, ref nextId, out reason))
                return Fail(diagnostics, reason, out reason);
        }
        if (nextId != idBeforeFans) surfaceRepairs++;
        if (hasDeferredSourceTriangles)
            validatedGraphs = new List<CutBoundaryPlanarGraph>(groups.Count);
        int triangleCount = 0, intersectionCount = 0, constraintCount = 0;
        int groupIndex = 0;
        bool reuseSimpleGraphs = simpleGraphs != null && nextId == idBeforeFans;
        if (!reuseSimpleGraphs) simpleTriangles = null;
        bool refreshSurfaceOffsets = false;
        // 共有辺でつながるSurface単位で領域を判定する。頂点接触だけの別Surfaceの
        // Windingは合算せず、同一Surface内のHole・重複領域の検証は維持する。
        foreach (var group in groups.Values)
        {
            CutBoundaryPlanarGraph graph;
            List<int> all = null;
            if (reuseSimpleGraphs && groupIndex < simpleGraphs.Count)
            {
                graph = simpleGraphs[groupIndex];
                // 同じグラフを引き継ぐ場合だけ、同じ頂点・制約順のCDT結果を使える。
                // 接触修復はIndexを置き換えるため、ここで結果の所有権を移す。
                if (simpleTriangles != null)
                {
                    all = simpleTriangles[groupIndex];
                    simpleTriangles[groupIndex] = null;
                }
            }
            else
            {
                graphBuilds++;
                if (!CutBoundaryPlanarGraph.TryBuild(group, axisU, axisV, epsilon, ref nextId, out graph, out reason))
                    return Fail(diagnostics, reason, out reason);
                pairTests += graph.IntersectionPairTests;
            }
            groupIndex++;
            if (all == null)
            {
                all = new List<int>(graph.Nodes.Count * 6);
                cdtRuns++;
                if (!ConstrainedDelaunayTriangulator.TryTriangulate(graph, all, out reason)) return Fail(diagnostics, reason, out reason);
            }
            var selected = new List<int>(all.Count);
            int repairedId = -1, overlappingFaces = 0;
            HashSet<int> interiorNodes = null;
            if (!graph.TryClassify(all, selected, out var winding, out reason))
            {
                overlapRepairs++;
                string repairFailure = null;
                if (winding == null ||
                    (!TryResolveOverlappingFold(graph, all, winding, selected, positive, negative, epsilon,
                        firstCutId, boundaryValidator, out repairedId, out interiorNodes, out overlappingFaces, out repairFailure) &&
                     !TryResolveOverlappingContact(ref graph, all, winding, selected, positive, negative, plane,
                         axisU, axisV, epsilon, firstCutId, boundaryValidator, ref nextId,
                         out repairedId, ref overlappingFaces, ref repairFailure, ref graphBuilds,
                         ref pairTests, ref cdtRuns)))
                {
                    if (winding != null && !string.IsNullOrEmpty(repairFailure)) reason += " " + repairFailure;
                    return Fail(diagnostics, $"SourceSurface={group[0].Component}, Segments={group.Count}, {reason}", out reason);
                }
                refreshSurfaceOffsets |= interiorNodes != null;
            }
            if (!TryValidateCap(graph, selected, plane.normal, interiorNodes, ref nextId,
                    out int[] cornerIds, out int[] emissionRegions, out reason, emissionSources))
                return Fail(diagnostics, reason, out reason);
            if (repairedId < 0 && graph.IntersectionCount > 0)
            {
                if (boundaryValidator != null)
                {
                    var points = new List<Vector3>(graph.Nodes.Count);
                    foreach (var node in graph.Nodes) points.Add(node.Position);
                    reason = boundaryValidator(points);
                    if (!string.IsNullOrEmpty(reason)) return Fail(diagnostics, reason, out reason);
                }
                if (refreshSurfaceOffsets &&
                    !CutPieceBoundaryUpdater.TryRefreshSplitEdges(positive, negative, group, capSubMesh))
                    return Fail(diagnostics, "修復後にSurfaceの更新対象を再取得できません。", out reason);
                if (!CutPieceBoundaryUpdater.TryApply(positive, negative, graph, out reason))
                    return Fail(diagnostics, reason, out reason);
                surfaceRepairs++;
            }
            // 元のSurface辺は収集時に両側を照合済み。変更したグラフのみ再走査する。
            if ((graph.IntersectionCount > 0 || repairedId >= 0) &&
                (!CutPieceBoundaryUpdater.ValidateSurface(positive, graph, capSubMesh, false) ||
                 !CutPieceBoundaryUpdater.ValidateSurface(negative, graph, capSubMesh, true)))
                return Fail(diagnostics, "更新後のSurfaceとCapの境界が一致しません。", out reason);
            if (graph.IntersectionCount > 0 || repairedId >= 0)
            {
                reuseSimpleGraphs = false;
                simpleTriangles = null;
            }
            AppendCap(graph, selected, cornerIds, emissionRegions, positive, negative, capSubMesh, plane.normal, axisU, axisV, uvScale);
            if (repairedId >= 0) surfaceRepairs++;
            if (repairedId >= 0 && !CutPieceBoundaryUpdater.ValidateRepairedVertex(positive, negative, graph, capSubMesh, repairedId))
                return Fail(diagnostics, "修復後のSurfaceまたはCapに開放辺か非多様体辺があります。", out reason);
            if (repairedId >= 0 && diagnostics)
                Debug.Log($"[MeshCutBoundaryDiagnostic][OverlapRepair] SourceSurface={group[0].Component}, Segments={group.Count}, WindingMin=0, WindingMax=2, NegativeFaces=0, OverlappingFaces={overlappingFaces}, BoundaryMatch=True");
            // 最終Pieceを追加した後の境界照合に、検証済みの同じグラフを参照する。
            validatedGraphs?.Add(graph);
            triangleCount += selected.Count / 3; intersectionCount += graph.IntersectionCount; constraintCount += graph.Edges.Count;
        }
        if (triangleCount == 0) return Fail(diagnostics, "CDT断面が空です。", out reason);
        if (diagnostics) Debug.Log($"[MeshCutBoundaryDiagnostic][CapSummary] Path={(useFastPath ? "Fallback" : "Full")}, FastAttempts={(useFastPath ? 1 : 0)}, FastSuccesses=0, Fallbacks={(useFastPath ? 1 : 0)}, FallbackReason={fallbackReason ?? "Disabled"}, Edges={edges.Count}, SourceComponents={groups.Count}, PairTests={pairTests}, GraphBuilds={graphBuilds}, BoundaryRepairs={intersectionCount + overlapRepairs}, SurfaceRepairs={surfaceRepairs}, CDTRuns={cdtRuns}, Constraints={constraintCount}, CapTrianglesPerSide={triangleCount}, BoundaryMatch=True");
        reason = null; return true;
    }

    private static Dictionary<int, List<BoundaryEdge>> GroupEdges(List<BoundaryEdge> edges)
    {
        var groups = new Dictionary<int, List<BoundaryEdge>>();
        foreach (var edge in edges)
        {
            if (!groups.TryGetValue(edge.Component, out var group)) groups.Add(edge.Component, group = new List<BoundaryEdge>());
            group.Add(edge);
        }
        return groups;
    }

    private static bool TryGenerateSimple(Dictionary<int, List<BoundaryEdge>> groups,
        PieceMeshBuilder positive, PieceMeshBuilder negative, Plane plane, Vector3 axisU, Vector3 axisV,
        float uvScale, float epsilon, int capSubMesh, int firstCutId, bool hasDeferredSourceTriangles,
        ref int nextId, ref int cdtRuns, ref int graphBuilds, ref int pairTests,
        out List<CutBoundaryPlanarGraph> graphs, out List<int>[] triangulations,
        out string reason, List<CapRegionSource> emissionSources)
    {
        graphs = null;
        triangulations = null;
        // 保留面は元頂点IDだけを使う。各制約辺に切断交点IDがあれば、面を追加後も
        // 収集時に照合済みのSurface辺の位置・向き・入射数は変わらない。
        var outgoing = groups.Count > 1 ? new HashSet<int>() : null;
        foreach (var group in groups.Values)
        foreach (var edge in group)
        {
            if (hasDeferredSourceTriangles && edge.FirstId < firstCutId && edge.SecondId < firstCutId)
            { reason = "DeferredTriangleCanShareBoundary"; return false; }
            if (outgoing != null && !outgoing.Add(edge.FirstId))
            { reason = "TouchingSurfaces"; return false; }
        }

        graphs = new List<CutBoundaryPlanarGraph>(groups.Count);
        foreach (var group in groups.Values)
        {
            graphBuilds++;
            bool simple = CutBoundaryPlanarGraph.TryBuildSimple(group, axisU, axisV, epsilon, out var graph, out reason);
            pairTests += graph?.IntersectionPairTests ?? 0;
            if (!simple) return false;
            graphs.Add(graph);
        }
        // 保留面を使う通常切断の1回の断面生成内に限って、成功したCDT出力を保持する。
        if (hasDeferredSourceTriangles)
            triangulations = new List<int>[graphs.Count];
        var plans = new List<(CutBoundaryPlanarGraph Graph, List<int> Selected, int[] Ids, int[] EmissionRegions)>(groups.Count);
        for (int i = 0; i < graphs.Count; i++)
        {
            var graph = graphs[i];
            var all = new List<int>(graph.Nodes.Count * 6);
            cdtRuns++;
            if (!ConstrainedDelaunayTriangulator.TryTriangulate(graph, all, out reason)) return false;
            if (triangulations != null)
                triangulations[i] = all;
            var selected = new List<int>(all.Count);
            if (!graph.TryClassify(all, selected, out _, out reason) ||
                !TryValidateCap(graph, selected, plane.normal, null, ref nextId,
                    out int[] ids, out int[] emissionRegions, out reason, emissionSources))
                return false;
            plans.Add((graph, selected, ids, emissionRegions));
        }
        // 全SurfaceのWinding、面積、境界と頂点fanを検証するまではBuilderへ書き込まない。
        foreach (var plan in plans)
            AppendCap(plan.Graph, plan.Selected, plan.Ids, plan.EmissionRegions,
                positive, negative, capSubMesh, plane.normal, axisU, axisV, uvScale);
        reason = null;
        return true;
    }

    private static void AppendCap(CutBoundaryPlanarGraph graph, List<int> selected, int[] cornerIds, int[] emissionRegions,
        PieceMeshBuilder positive, PieceMeshBuilder negative, int capSubMesh,
        Vector3 normal, Vector3 axisU, Vector3 axisV, float uvScale)
    {
        for (int i = 0; i < selected.Count; i += 3)
        {
            var a = graph.Nodes[selected[i]]; var b = graph.Nodes[selected[i + 1]]; var c = graph.Nodes[selected[i + 2]];
            int region = emissionRegions == null ? 0 : emissionRegions[i / 3];
            Vector3 emissionA = new Vector3((float)a.Point.x, (float)a.Point.y, region);
            Vector3 emissionB = new Vector3((float)b.Point.x, (float)b.Point.y, region);
            Vector3 emissionC = new Vector3((float)c.Point.x, (float)c.Point.y, region);
            MeshPlaneSplitter.AddCapTriangle(positive, capSubMesh, a.Position, b.Position, c.Position,
                cornerIds[i], cornerIds[i + 1], cornerIds[i + 2], -normal, axisU, axisV, uvScale, emissionA, emissionB, emissionC);
            MeshPlaneSplitter.AddCapTriangle(negative, capSubMesh, a.Position, b.Position, c.Position,
                cornerIds[i], cornerIds[i + 1], cornerIds[i + 2], normal, axisU, axisV, uvScale, emissionA, emissionB, emissionC);
        }
    }

    private static bool TryResolveOverlappingFold(CutBoundaryPlanarGraph graph, List<int> triangles, int[] winding,
        List<int> selected, PieceMeshBuilder positive, PieceMeshBuilder negative, float epsilon, int firstCutId,
        Func<IReadOnlyList<Vector3>, string> boundaryValidator, out int repairedId, out HashSet<int> interiorNodes,
        out int overlappingFaces, out string reason)
    {
        repairedId = -1;
        interiorNodes = null;
        overlappingFaces = 0;
        reason = null;
        if (!graph.TryFindOverlappingFold(triangles, winding, out var fold)) return false;
        var target = graph.Nodes[fold.Intersection].Position;
        if (boundaryValidator != null)
        {
            reason = boundaryValidator(new[] { fold.Arc[0].First, target, target, fold.Arc[fold.Arc.Count - 1].Second });
            if (!string.IsNullOrEmpty(reason)) return false;
        }
        if (!CutPieceBoundaryUpdater.TryCollapseFold(positive, negative, fold.Arc, target,
                firstCutId, epsilon, out reason)) return false;

        repairedId = fold.Arc[0].SecondId;
        interiorNodes = fold.InteriorNodes;
        overlappingFaces = fold.FaceCount;
        graph.RemoveOverlappingFold(repairedId, fold.Intersection, interiorNodes);

        // 折り返しを両側のSurfaceから除去した後、残った境界をすでに満たすCDTを再利用する。
        // Winding=2だったFaceの元制約はCap内部辺になり、境界1対1照合と面積検証の対象になる。
        for (int f = 0; f < winding.Length; f++)
        {
            if (winding[f] == 0) continue;
            selected.Add(triangles[f * 3]);
            selected.Add(triangles[f * 3 + 1]);
            selected.Add(triangles[f * 3 + 2]);
        }
        return true;
    }

    private static bool TryResolveOverlappingContact(ref CutBoundaryPlanarGraph graph, List<int> triangles,
        int[] winding, List<int> selected, PieceMeshBuilder positive, PieceMeshBuilder negative, Plane plane,
        Vector3 axisU, Vector3 axisV, float epsilon, int firstCutId, Func<IReadOnlyList<Vector3>, string> boundaryValidator,
        ref int nextId, out int repairedId, ref int overlappingFaces, ref string reason,
        ref int graphBuilds, ref int pairTests, ref int cdtRuns)
    {
        repairedId = -1;
        if (!graph.TryFindOverlappingContact(triangles, winding, out var first, out var second)) return false;
        bool canMoveFirst = graph.TrySeparateContact(first, second, plane, out Vector3 firstTarget);
        bool canMoveSecond = graph.TrySeparateContact(second, first, plane, out Vector3 secondTarget);
        if (canMoveSecond && (!canMoveFirst || (secondTarget - second.Before.Second).sqrMagnitude <
                (firstTarget - first.Before.Second).sqrMagnitude))
        {
            (first, second) = (second, first);
            (firstTarget, secondTarget) = (secondTarget, firstTarget);
            (canMoveFirst, canMoveSecond) = (canMoveSecond, canMoveFirst);
        }
        if (!canMoveFirst || !CutPieceBoundaryUpdater.CanMoveContact(positive, negative, first, firstTarget, firstCutId))
        {
            if (!canMoveSecond || !CutPieceBoundaryUpdater.CanMoveContact(positive, negative, second, secondTarget, firstCutId))
            {
                reason = "重複部の頂点を移動するとSurfaceの面方向または頂点fanを維持できません。";
                return false;
            }
            first = second;
            firstTarget = secondTarget;
        }
        if (boundaryValidator != null)
        {
            reason = boundaryValidator(new[] { first.Before.First, firstTarget, firstTarget, first.After.Second });
            if (!string.IsNullOrEmpty(reason)) return false;
        }

        // 両側のSurfaceを変更する前に、動かした境界から当該Surfaceだけを再三角形分割する。
        first.Before.Second = first.After.First = firstTarget;
        graphBuilds++;
        if (!CutBoundaryPlanarGraph.TryBuild(graph.SourceEdges, axisU, axisV, epsilon, ref nextId, out var updated, out reason))
            return false;
        pairTests += updated.IntersectionPairTests;
        if (updated.IntersectionCount != 0)
        {
            reason = "局所移動後もSurface境界に交差があります。";
            return false;
        }
        triangles.Clear();
        cdtRuns++;
        if (!ConstrainedDelaunayTriangulator.TryTriangulate(updated, triangles, out reason) ||
            !updated.TryClassify(triangles, selected, out _, out reason))
            return false;

        repairedId = first.Before.SecondId;
        positive.MoveCapBoundaryVertex(repairedId, firstTarget);
        negative.MoveCapBoundaryVertex(repairedId, firstTarget);
        graph = updated;
        overlappingFaces = 2;
        return true;
    }

    private static bool Fail(bool diagnostics, string message, out string reason)
    {
        reason = "CDT断面生成: " + message;
        if (diagnostics) Debug.Log("[MeshCutBoundaryDiagnostic][CDTFailure] " + reason);
        return false;
    }

    private static bool TryValidateCap(CutBoundaryPlanarGraph graph, List<int> triangles, Vector3 normal,
        HashSet<int> interiorNodes, ref int nextId, out int[] cornerIds, out int[] emissionRegions,
        out string reason, List<CapRegionSource> emissionSources)
    {
        cornerIds = null; emissionRegions = null; reason = null;
        var required = graph.GetConstraints();
        double expectedArea = 0;
        foreach (var edge in graph.Edges)
            expectedArea += CutBoundaryPlanarGraph.Cross(graph.Nodes[edge.A].Point, graph.Nodes[edge.B].Point);
        var seen = new Dictionary<long, (int Count, int Balance, int FirstCorner, int SecondCorner)>();
        var parents = new int[triangles.Count];
        for (int i = 0; i < parents.Length; i++) parents[i] = i;
        double area = 0;
        for (int i = 0; i < triangles.Count; i += 3)
        {
            var a = graph.Nodes[triangles[i]]; var b = graph.Nodes[triangles[i + 1]]; var c = graph.Nodes[triangles[i + 2]];
            double value = CutBoundaryPlanarGraph.Orient(a.Point, b.Point, c.Point);
            if (!(value > 0) || !(Vector3.Dot(Vector3.Cross(b.Position - a.Position, c.Position - a.Position), normal) > 0f))
            { reason = "断面三角形の面積または3D面方向が不正です。"; return false; }
            area += value;
            for (int j = 0; j < 3; j++)
            {
                int u = triangles[i + j], v = triangles[i + (j + 1) % 3];
                long key = CutPieceBoundaryUpdater.EdgeKey(u, v);
                int corner = i + j;
                seen.TryGetValue(key, out var incidence);
                seen[key] = (incidence.Count + 1, incidence.Balance + (u < v ? 1 : -1),
                    incidence.Count == 0 ? corner : incidence.FirstCorner, incidence.Count == 1 ? corner : incidence.SecondCorner);
            }
        }
        foreach (var edge in required)
            if (!seen.TryGetValue(edge.Key, out var incidence) || incidence.Count != 1 || incidence.Balance != (edge.Value.A < edge.Value.B ? 1 : -1))
            { reason = "断面の境界辺がSurface境界と1対1で一致しません。"; return false; }
        foreach (var edge in seen)
        {
            if (required.ContainsKey(edge.Key)) continue;
            if (edge.Value.Count != 2 || edge.Value.Balance != 0)
            { reason = "断面内部に開放辺または重複辺があります。"; return false; }
            // 同じ幾何頂点でも、内部辺を共有するCap三角形だけを同一fanとして結ぶ。
            int a = edge.Value.FirstCorner, b = edge.Value.SecondCorner;
            Union(parents, a, NextCorner(b));
            Union(parents, NextCorner(a), b);
        }
        var idsByFan = new Dictionary<int, (int Id, int Count)>();
        foreach (var edge in required)
        {
            int a = seen[edge.Key].FirstCorner, b = NextCorner(a);
            if (!TryAssignFan(idsByFan, Find(parents, a), edge.Value.IdA) ||
                !TryAssignFan(idsByFan, Find(parents, b), edge.Value.IdB))
            { reason = "Capの頂点fanが異なるSurface IDを接続します。3D表面修復が必要です。"; return false; }
        }
        var usedIds = new HashSet<int>();
        foreach (var fan in idsByFan.Values)
            if (fan.Count != 2 || !usedIds.Add(fan.Id))
            { reason = "Capの頂点fanが単一のSurface境界に対応しません。"; return false; }
        cornerIds = new int[triangles.Count];
        HashSet<int> assignedInteriorNodes = interiorNodes == null ? null : new HashSet<int>();
        for (int i = 0; i < cornerIds.Length; i++)
        {
            int root = Find(parents, i);
            if (idsByFan.TryGetValue(root, out var fan))
            {
                cornerIds[i] = fan.Id;
                continue;
            }
            int node = triangles[i];
            if (interiorNodes == null || !interiorNodes.Contains(node))
            { reason = "Surfaceに対応しないCap頂点fanです。"; return false; }

            if (!assignedInteriorNodes.Add(node) || nextId == int.MaxValue)
            { reason = "修復後のCap内部頂点に複数のfanがあります。"; return false; }
            cornerIds[i] = nextId++;
            idsByFan.Add(root, (cornerIds[i], 0));
        }
        if (!(expectedArea > 0) || Math.Abs(area - expectedArea) > Math.Max(Math.Abs(expectedArea) * 1e-8, 1e-14))
        { reason = "断面と境界の総面積が一致しません。"; return false; }

        if (emissionSources != null)
        {
            // fan検証が終わった配列を再利用し、辺を共有する断面だけを同じ発光領域にする。
            // 同じ平面上に投影された別の島や、頂点だけで接する島の輪郭は混ぜない。
            int triangleCount = triangles.Count / 3;
            for (int i = 0; i < triangleCount; i++) parents[i] = i;
            foreach (var incidence in seen.Values)
            {
                if (incidence.Count == 2)
                    Union(parents, incidence.FirstCorner / 3, incidence.SecondCorner / 3);
            }
            // 頂点fan用配列の空いた範囲を根から領域番号への対応表に使う。
            // UV1の番号は候補内で 1 から連番にし、BVHの配置は最終Piece確定後に決める。
            int firstRegion = emissionSources.Count == 0 ? 1 : emissionSources[emissionSources.Count - 1].NextRegion;
            int nextRegion = firstRegion;
            for (int i = 0; i < triangleCount; i++)
            {
                parents[i] = Find(parents, i);
                if (parents[i] == i)
                    parents[triangleCount + i] = nextRegion++;
            }
            for (int i = 0; i < triangleCount; i++)
                parents[i] = parents[triangleCount + parents[i]];
            emissionSources.Add(new CapRegionSource(graph, triangles, parents, seen, firstRegion, nextRegion));
            emissionRegions = parents;
        }
        return true;
    }

    private static int NextCorner(int corner) => corner - corner % 3 + (corner + 1) % 3;
    private static int Find(int[] parents, int index)
    {
        while (parents[index] != index) { parents[index] = parents[parents[index]]; index = parents[index]; }
        return index;
    }
    private static void Union(int[] parents, int a, int b)
    {
        a = Find(parents, a); b = Find(parents, b); if (a != b) parents[b] = a;
    }
    private static bool TryAssignFan(Dictionary<int, (int Id, int Count)> fans, int root, int id)
    {
        if (!fans.TryGetValue(root, out var current)) { fans.Add(root, (id, 1)); return true; }
        if (current.Id != id) return false;
        fans[root] = (id, current.Count + 1); return true;
    }
}
