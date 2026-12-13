using System;
using System.Buffers;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;
using VertexData = MeshPlaneSplitter.VertexData;
using PieceMeshBuilder = MeshPlaneSplitter.PieceMeshBuilder;
using CutSegment = MeshPlaneSplitter.CutSegment;

/// <summary>切断面の制約辺を両側のSurface辺に対応付け、必要な局所分割を反映する。</summary>
internal sealed class CutPieceBoundaryUpdater
{
    private const int MAX_TOUCHING_FANS_TO_SEPARATE = 8;
    private static readonly Stack<BoundaryEdge> BoundaryEdgePool = new();

    internal readonly struct SurfaceEdge
    {
        public readonly int SubMesh, Offset, Slot, A, B;
        public SurfaceEdge(int subMesh, int offset, int slot, int a, int b)
        { SubMesh = subMesh; Offset = offset; Slot = slot; A = a; B = b; }
    }

    internal sealed class BoundaryEdge
    {
        public int Component, FirstId, SecondId;
        public Vector3 First, Second;
        public SurfaceEdge Positive, Negative;
        public List<(double T, int Node, int Id)> Splits;
    }

    private struct Occurrence
    {
        public SurfaceEdge Edge;
        public int Count;
    }

    internal static long EdgeKey(int a, int b)
    {
        return ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
    }

    private static void Collect(PieceMeshBuilder builder,
        ICollection<long> keys, int surfaceSubMeshCount, Dictionary<long, Occurrence> result,
        bool[] planeVertices = null, int firstSubMesh = 0)
    {
        result.EnsureCapacity(keys.Count);
        var ids = builder.ConnectivityVertexIds;
        for (int sub = firstSubMesh; sub < surfaceSubMeshCount; sub++)
        {
            var indices = builder.TrianglesBySubMesh[sub];
            for (int offset = 0; offset < indices.Count; offset += 3)
            for (int slot = 0; slot < 3; slot++)
            {
                int a = indices[offset + slot], b = indices[offset + (slot + 1) % 3];
                long key = EdgeKey(ids[a], ids[b]);
                if ((planeVertices == null || !planeVertices[a] || !planeVertices[b]) && !keys.Contains(key)) continue;
                result.TryGetValue(key, out Occurrence occurrence);
                occurrence.Edge = new SurfaceEdge(sub, offset, slot, a, b);
                occurrence.Count++;
                result[key] = occurrence;
            }
        }
    }

    internal static void ReturnBoundaryEdges(List<BoundaryEdge> edges)
    {
        foreach (var edge in edges)
        {
            edge.Splits?.Clear();
            if (BoundaryEdgePool.Count < 12000) BoundaryEdgePool.Push(edge);
        }
        edges.Clear();
    }

    internal static bool TryCollect(IReadOnlyList<CutSegment> segments, int[][] sourceComponents, int sourceVertexCount,
        PieceMeshBuilder positive, PieceMeshBuilder negative, int surfaceSubMeshCount,
        Plane plane, float epsilon, int firstCutId, List<BoundaryEdge> edges, out string reason)
    {
        if (edges.Capacity < segments.Count) edges.Capacity = segments.Count;
        reason = null;
        using var sourceLease = DictionaryPool<long, int>.Get(out var sourceByKey);
        sourceByKey.EnsureCapacity(segments.Count);
        foreach (var s in segments)
        {
            if (s.FirstConnectivityVertexId < 0 || s.SecondConnectivityVertexId < 0 ||
                s.FirstConnectivityVertexId == s.SecondConnectivityVertexId ||
                s.SourceVertexIndexA < 0 || s.SourceVertexIndexA >= sourceVertexCount ||
                s.SourceVertexIndexB < 0 || s.SourceVertexIndexB >= sourceVertexCount ||
                s.SourceVertexIndexC < 0 || s.SourceVertexIndexC >= sourceVertexCount ||
                s.SourceSubMeshIndex < 0 || s.SourceSubMeshIndex >= sourceComponents.Length ||
                s.SourceTriangleIndex < 0 || s.SourceTriangleIndex >= sourceComponents[s.SourceSubMeshIndex].Length)
            { reason = "切断線分の生成元Topologyが不正です。"; return false; }
            int component = sourceComponents[s.SourceSubMeshIndex][s.SourceTriangleIndex];
            long key = EdgeKey(s.FirstConnectivityVertexId, s.SecondConnectivityVertexId);
            if (sourceByKey.TryGetValue(key, out int previous) && previous != component)
            { reason = "異なる元Surfaceが同一Connectivity辺を共有しています。"; return false; }
            sourceByKey[key] = component;
        }
        var keys = sourceByKey.Keys;
        using var positiveLease = DictionaryPool<long, Occurrence>.Get(out var p);
        using var negativeLease = DictionaryPool<long, Occurrence>.Get(out var n);
        var planeVertices = ArrayPool<bool>.Shared.Rent(Math.Max(positive.Vertices.Count, negative.Vertices.Count));
        try
        {
            FindPlaneVertices(positive, plane, epsilon, firstCutId, planeVertices);
            Collect(positive, keys, surfaceSubMeshCount, p, planeVertices);
            FindPlaneVertices(negative, plane, epsilon, firstCutId, planeVertices);
            Collect(negative, keys, surfaceSubMeshCount, n, planeVertices);
        }
        finally
        {
            ArrayPool<bool>.Shared.Return(planeVertices);
        }
        // CutSegmentに記録されなかった新規の切断面開放辺も検出する。
        // 元MeshのPlane上の開放辺は両側に存在せず、元頂点IDのみなら区別して扱う。
        if (HasUnrecordedBoundary(p, n, keys, positive, firstCutId) ||
            HasUnrecordedBoundary(n, p, keys, negative, firstCutId))
        { reason = "CutSegmentに未登録の切断面開放辺が存在します。"; return false; }
        foreach (var entry in sourceByKey)
        {
            if (!p.TryGetValue(entry.Key, out var pe) || pe.Count != 1 ||
                !n.TryGetValue(entry.Key, out var ne) || ne.Count != 1)
            { reason = "切断線分に対応する正負Surface辺が各1本ではありません（開放境界または非多様体）。"; return false; }
            int a = positive.ConnectivityVertexIds[pe.Edge.A], b = positive.ConnectivityVertexIds[pe.Edge.B];
            Vector3 pa = positive.Vertices[pe.Edge.A], pb = positive.Vertices[pe.Edge.B];
            if (negative.ConnectivityVertexIds[ne.Edge.A] != b || negative.ConnectivityVertexIds[ne.Edge.B] != a ||
                !negative.Vertices[ne.Edge.A].Equals(pb) || !negative.Vertices[ne.Edge.B].Equals(pa))
            { reason = "正負Surface辺の位置または面方向が一致しません。"; return false; }
            var edge = BoundaryEdgePool.Count > 0 ? BoundaryEdgePool.Pop() : new BoundaryEdge();
            edge.Component = entry.Value;
            edge.FirstId = a;
            edge.SecondId = b;
            edge.First = pa;
            edge.Second = pb;
            edge.Positive = pe.Edge;
            edge.Negative = ne.Edge;
            edges.Add(edge);
        }
        return edges.Count > 0;
    }

    private static void FindPlaneVertices(PieceMeshBuilder builder, Plane plane, float epsilon, int firstCutId,
        bool[] result)
    {
        for (int i = 0; i < builder.Vertices.Count; i++)
            result[i] = builder.ConnectivityVertexIds[i] >= firstCutId ||
                Mathf.Abs(plane.GetDistanceToPoint(builder.Vertices[i])) <= epsilon;
    }

    internal static bool TrySeparateTouchingFans(PieceMeshBuilder positive, PieceMeshBuilder negative,
        List<BoundaryEdge> edges, ref int nextId, out string reason)
    {
        reason = null;
        var outgoing = new HashSet<int>(edges.Count);
        HashSet<int> touching = null;
        foreach (var edge in edges)
        {
            if (!outgoing.Add(edge.FirstId))
            {
                touching ??= new HashSet<int>();
                touching.Add(edge.FirstId);
            }
        }
        if (touching == null) return true;
        if (touching.Count > MAX_TOUCHING_FANS_TO_SEPARATE)
        {
            reason = "Plane接触頂点の分離数が安全上限を超えました。";
            return false;
        }

        foreach (int id in touching)
        {
            var neighbors = new HashSet<int>();
            foreach (var edge in edges)
            {
                if (edge.FirstId == id) neighbors.Add(edge.SecondId);
                if (edge.SecondId == id) neighbors.Add(edge.FirstId);
            }
            var idsByNeighbor = new Dictionary<int, int>(neighbors.Count);
            if (!TryPlanTouchingFans(positive, id, neighbors, idsByNeighbor, true, ref nextId, out var positiveIds) ||
                !TryPlanTouchingFans(negative, id, neighbors, idsByNeighbor, false, ref nextId, out var negativeIds))
            {
                reason = "Plane接触頂点のSurface fanが正負で対応しません。";
                return false;
            }

            // 正負で同じ境界辺の組を持つfanだけを分離する。同一点の座標・頂点属性は維持する。
            foreach (var entry in positiveIds) positive.ConnectivityVertexIds[entry.Key] = entry.Value;
            foreach (var entry in negativeIds) negative.ConnectivityVertexIds[entry.Key] = entry.Value;
            foreach (var edge in edges)
            {
                if (edge.FirstId == id) edge.FirstId = idsByNeighbor[edge.SecondId];
                if (edge.SecondId == id) edge.SecondId = idsByNeighbor[edge.FirstId];
            }
        }
        return true;
    }

    private static bool TryPlanTouchingFans(PieceMeshBuilder builder, int center, HashSet<int> neighbors,
        Dictionary<int, int> idsByNeighbor, bool assign, ref int nextId, out Dictionary<int, int> idsByVertex)
    {
        idsByVertex = new Dictionary<int, int>();
        var links = new Dictionary<int, (int End, int Vertex)>();
        var destinations = new HashSet<int>();
        var ids = builder.ConnectivityVertexIds;
        foreach (var indices in builder.TrianglesBySubMesh)
        {
            for (int i = 0; i < indices.Count; i += 3)
            for (int j = 0; j < 3; j++)
            {
                int renderVertex = indices[i + j];
                if (ids[renderVertex] != center) continue;
                int start = ids[indices[i + (j + 1) % 3]], end = ids[indices[i + (j + 2) % 3]];
                if (start == center || end == center || start == end ||
                    !links.TryAdd(start, (end, renderVertex)) || !destinations.Add(end))
                    return false;
            }
        }
        int visited = 0, fans = 0;
        foreach (int start in neighbors)
        {
            if (destinations.Contains(start)) continue;
            int end = start, length = 0;
            while (links.TryGetValue(end, out var link) && length < links.Count) { end = link.End; length++; }
            if (length == 0 || end == start || !neighbors.Contains(end)) return false;

            int id = center;
            if (assign)
            {
                if (fans > 0)
                {
                    if (nextId == int.MaxValue) return false;
                    id = nextId++;
                }
                if (!idsByNeighbor.TryAdd(start, id) || !idsByNeighbor.TryAdd(end, id)) return false;
            }
            else if (!idsByNeighbor.TryGetValue(start, out id) || !idsByNeighbor.TryGetValue(end, out int match) || id != match)
            {
                return false;
            }
            int at = start;
            for (int i = 0; i < length; i++)
            {
                var link = links[at];
                if (idsByVertex.TryGetValue(link.Vertex, out int known) && known != id)
                    return false;
                idsByVertex[link.Vertex] = id;
                at = link.End;
            }
            visited += length;
            fans++;
        }
        return visited == links.Count && fans > 1 && fans * 2 == neighbors.Count;
    }

    private static bool HasUnrecordedBoundary(Dictionary<long, Occurrence> side,
        Dictionary<long, Occurrence> other, ICollection<long> keys, PieceMeshBuilder builder, int firstCutId)
    {
        foreach (var item in side)
        {
            if (keys.Contains(item.Key) || item.Value.Count != 1) continue;
            var edge = item.Value.Edge;
            if (builder.ConnectivityVertexIds[edge.A] >= firstCutId ||
                builder.ConnectivityVertexIds[edge.B] >= firstCutId ||
                (other.TryGetValue(item.Key, out var opposite) && opposite.Count == 1)) return true;
        }
        return false;
    }

    private static VertexData ReadVertex(PieceMeshBuilder builder, int index)
    {
        var vertex = new VertexData(builder.Vertices[index], builder.Normals[index], builder.Uv[index],
            builder.HasTangents ? builder.Tangents[index] : default, builder.ConnectivityVertexIds[index]);
#if UNITY_EDITOR
        vertex = vertex.WithEmissionUv(builder.ReadEmissionUv(index));
#endif
        return vertex;
    }

    private static bool ApplyOne(PieceMeshBuilder builder, SurfaceEdge surface,
        BoundaryEdge edge, CutBoundaryPlanarGraph graph, bool reverse)
    {
        var first = ReadVertex(builder, surface.A);
        var second = ReadVertex(builder, surface.B);
        var inserted = new List<VertexData>(edge.Splits.Count - 2);
        for (int i = 1; i < edge.Splits.Count - 1; i++)
        {
            var split = edge.Splits[reverse ? edge.Splits.Count - 1 - i : i];
            var node = graph.Nodes[split.Node];
            var v = VertexData.Lerp(first, second, (float)(reverse ? 1.0 - split.T : split.T), split.Id);
            var vertex = new VertexData(node.Position, v.Normal, v.Uv, v.Tangent, split.Id);
#if UNITY_EDITOR
            vertex = vertex.WithEmissionUv(v.EmissionUv);
#endif
            inserted.Add(vertex);
        }
        return builder.TrySplitCapBoundaryEdge(surface.SubMesh, surface.Offset, surface.Slot, inserted);
    }

    internal static bool TryApply(PieceMeshBuilder positive, PieceMeshBuilder negative,
        CutBoundaryPlanarGraph graph, out string reason)
    {
        reason = null;
        if (graph.IntersectionCount == 0) return true;
        var usedPositive = new HashSet<(int, int)>();
        var usedNegative = new HashSet<(int, int)>();
        foreach (var edge in graph.SourceEdges)
        {
            if (edge.Splits.Count <= 2) continue;
            if (!usedPositive.Add((edge.Positive.SubMesh, edge.Positive.Offset)) ||
                !usedNegative.Add((edge.Negative.SubMesh, edge.Negative.Offset)))
            { reason = "1枚のSurface三角形の複数辺を同時に更新する必要があります。"; return false; }
        }
        foreach (var edge in graph.SourceEdges)
        {
            if (edge.Splits.Count <= 2) continue;
            if (!ApplyOne(positive, edge.Positive, edge, graph, false) ||
                !ApplyOne(negative, edge.Negative, edge, graph, true))
            { reason = "Surface辺の局所分割で面積または面方向を維持できません。"; return false; }
        }
        return true;
    }

    internal static bool TryCollapseFold(PieceMeshBuilder positive, PieceMeshBuilder negative,
        List<BoundaryEdge> arc, Vector3 intersection, int firstCutId, float epsilon, out string reason)
    {
        var entry = arc[0];
        reason = null;
        for (int i = 0; i < arc.Count - 1; i++)
        {
            if (arc[i].SecondId < firstCutId)
            {
                reason = "折り返しを一意な切断交点だけで縮約できません。";
                return false;
            }
        }
        for (int i = 1; i < arc.Count - 1; i++)
        {
            var ids = (Previous: entry.FirstId, First: entry.SecondId, Second: arc[i].SecondId, Next: arc[i + 1].SecondId);
            if (ids.Previous == ids.Next)
            {
                reason = "縮約する境界の外側の頂点が同一です。";
                return false;
            }
            var target = i == arc.Count - 2 ? intersection : entry.Second;
            var positions = (First: entry.Second, Second: arc[i].Second, Intersection: target);
            if (!positive.TryPlanBoundaryFoldCollapse(ids, positions, epsilon, out var positiveFace, out reason) ||
                !negative.TryPlanBoundaryFoldCollapse(ids, positions, epsilon, out var negativeFace, out reason))
                return false;

            // 片側でも後続の検証に失敗した場合は、この候補の両Builderが破棄される。
            positive.ApplyBoundaryFoldCollapse(ids.First, ids.Second, target, positiveFace);
            negative.ApplyBoundaryFoldCollapse(ids.First, ids.Second, target, negativeFace);
        }
        return true;
    }

    internal static bool CanMoveContact(PieceMeshBuilder positive, PieceMeshBuilder negative,
        (BoundaryEdge Before, BoundaryEdge After) contact, Vector3 target, int firstCutId)
    {
        int before = contact.Before.FirstId, id = contact.Before.SecondId, after = contact.After.SecondId;
        return id >= firstCutId && before != after &&
            positive.CanMoveCapBoundaryVertex(before, id, after, contact.Before.Second, target) &&
            negative.CanMoveCapBoundaryVertex(after, id, before, contact.After.First, target);
    }

    internal static bool TryRefreshSplitEdges(PieceMeshBuilder positive, PieceMeshBuilder negative,
        List<BoundaryEdge> edges, int surfaceSubMeshCount)
    {
        var keys = new HashSet<long>();
        foreach (var edge in edges)
            if (edge.Splits.Count > 2) keys.Add(EdgeKey(edge.FirstId, edge.SecondId));
        using var firstLease = DictionaryPool<long, Occurrence>.Get(out var first);
        using var secondLease = DictionaryPool<long, Occurrence>.Get(out var second);
        Collect(positive, keys, surfaceSubMeshCount, first);
        Collect(negative, keys, surfaceSubMeshCount, second);
        foreach (var edge in edges)
        {
            if (edge.Splits.Count <= 2) continue;
            long key = EdgeKey(edge.FirstId, edge.SecondId);
            if (!first.TryGetValue(key, out var p) || p.Count != 1 ||
                !second.TryGetValue(key, out var n) || n.Count != 1 ||
                positive.ConnectivityVertexIds[p.Edge.A] != edge.FirstId ||
                negative.ConnectivityVertexIds[n.Edge.A] != edge.SecondId)
                return false;
            edge.Positive = p.Edge;
            edge.Negative = n.Edge;
        }
        return true;
    }

    internal static bool ValidateRepairedVertex(PieceMeshBuilder positive, PieceMeshBuilder negative,
        CutBoundaryPlanarGraph graph, int capSubMesh, int repairedId)
    {
        var expected = new Dictionary<long, (Vector3 Low, Vector3 High)>(2);
        foreach (var edge in graph.Edges)
        {
            if (edge.IdA != repairedId && edge.IdB != repairedId) continue;
            bool ascending = edge.IdA < edge.IdB;
            expected.Add(EdgeKey(edge.IdA, edge.IdB),
                (graph.Nodes[ascending ? edge.A : edge.B].Position, graph.Nodes[ascending ? edge.B : edge.A].Position));
        }
        var repaired = new HashSet<int> { repairedId };
        return expected.Count == 2 &&
            positive.DoRepairedCapEdgesMatch(expected, repaired, capSubMesh) &&
            negative.DoRepairedCapEdgesMatch(expected, repaired, capSubMesh);
    }

    /// <summary>局所修復後に残りのSurfaceを追加した最終Pieceで、全Cap境界の位置・向き・入射数を再照合する。</summary>
    internal static bool ValidateFinalPieces(PieceMeshBuilder positive, PieceMeshBuilder negative,
        IReadOnlyList<CutBoundaryPlanarGraph> graphs, int capSubMesh)
    {
        var keys = new HashSet<long>();
        foreach (var graph in graphs)
            foreach (var edge in graph.Edges)
                if (!keys.Add(EdgeKey(edge.IdA, edge.IdB))) return false;
        if (keys.Count == 0) return false;

        // 全Surfaceを1回ずつ走査する。Surfaceグループ数に比例した全Mesh走査を避ける。
        using var pSurfaceLease = DictionaryPool<long, Occurrence>.Get(out var pSurface);
        using var nSurfaceLease = DictionaryPool<long, Occurrence>.Get(out var nSurface);
        using var pCapLease = DictionaryPool<long, Occurrence>.Get(out var pCap);
        using var nCapLease = DictionaryPool<long, Occurrence>.Get(out var nCap);
        Collect(positive, keys, capSubMesh, pSurface);
        Collect(negative, keys, capSubMesh, nSurface);
        Collect(positive, keys, capSubMesh + 1, pCap, null, capSubMesh);
        Collect(negative, keys, capSubMesh + 1, nCap, null, capSubMesh);
        foreach (var graph in graphs)
        foreach (var edge in graph.Edges)
        {
            var a = graph.Nodes[edge.A].Position;
            var b = graph.Nodes[edge.B].Position;
            long key = EdgeKey(edge.IdA, edge.IdB);
            if (!MatchesFinalEdge(positive, pSurface, key, edge.IdA, edge.IdB, a, b) ||
                !MatchesFinalEdge(negative, nSurface, key, edge.IdB, edge.IdA, b, a) ||
                !MatchesFinalEdge(positive, pCap, key, edge.IdB, edge.IdA, b, a) ||
                !MatchesFinalEdge(negative, nCap, key, edge.IdA, edge.IdB, a, b)) return false;
        }
        return true;
    }

    private static bool MatchesFinalEdge(PieceMeshBuilder builder, Dictionary<long, Occurrence> observed,
        long key, int firstId, int secondId, Vector3 first, Vector3 second)
    {
        return observed.TryGetValue(key, out var occurrence) && occurrence.Count == 1 &&
            builder.ConnectivityVertexIds[occurrence.Edge.A] == firstId &&
            builder.ConnectivityVertexIds[occurrence.Edge.B] == secondId &&
            builder.Vertices[occurrence.Edge.A].Equals(first) && builder.Vertices[occurrence.Edge.B].Equals(second);
    }

    internal static bool ValidateSurface(PieceMeshBuilder builder, CutBoundaryPlanarGraph graph,
        int surfaceSubMeshCount, bool reverse)
    {
        var keys = new HashSet<long>();
        foreach (var edge in graph.Edges)
            keys.Add(EdgeKey(edge.IdA, edge.IdB));
        using var observedLease = DictionaryPool<long, Occurrence>.Get(out var observed);
        Collect(builder, keys, surfaceSubMeshCount, observed);
        foreach (var edge in graph.Edges)
        {
            var a = graph.Nodes[reverse ? edge.B : edge.A];
            var b = graph.Nodes[reverse ? edge.A : edge.B];
            int idA = reverse ? edge.IdB : edge.IdA, idB = reverse ? edge.IdA : edge.IdB;
            if (!observed.TryGetValue(EdgeKey(idA, idB), out var value) || value.Count != 1 ||
                builder.ConnectivityVertexIds[value.Edge.A] != idA || builder.ConnectivityVertexIds[value.Edge.B] != idB ||
                !builder.Vertices[value.Edge.A].Equals(a.Position) || !builder.Vertices[value.Edge.B].Equals(b.Position))
                return false;
        }
        return true;
    }
}
