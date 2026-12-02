using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using andywiecko.BurstTriangulator;

/// <summary>BurstTriangulatorへのCDT入力変換と出力検証を行う。内部領域判定は行わない。</summary>
internal sealed class ConstrainedDelaunayTriangulator
{
    private static readonly ProfilerMarker triangulateMarker = new ProfilerMarker("EnemyMeshCut.SplitPlane.Cap.ConstrainedTriangulation");

    internal static bool TryTriangulate(CutBoundaryPlanarGraph graph, List<int> triangles, out string reason)
    {
        using var scope = triangulateMarker.Auto();
        reason = null;
        // Nativeコンテナを同期処理のスコープ内で確実に解放する。入力頂点のみを使用し、Steiner点は追加しない。
        using var points = new NativeArray<double2>(graph.Nodes.Count, Allocator.TempJob);
        using var constraints = new NativeArray<int>(graph.Edges.Count * 2, Allocator.TempJob);
        // using変数自体を変更せず、同じNativeバッファの書き込み用コピーを使用する。
        var writablePoints = points;
        var writableConstraints = constraints;
        for (int i = 0; i < points.Length; i++) writablePoints[i] = graph.Nodes[i].Point;
        for (int i = 0; i < graph.Edges.Count; i++)
        { writableConstraints[i * 2] = graph.Edges[i].A; writableConstraints[i * 2 + 1] = graph.Edges[i].B; }
        using var triangulator = new Triangulator<double2>(Math.Max(16, graph.Nodes.Count * 6), Allocator.TempJob)
        {
            Input = { Positions = points, ConstraintEdges = constraints },
            Settings = { ValidateInput = true, RefineMesh = false, RestoreBoundary = false, AutoHolesAndBoundary = false, Verbose = false }
        };
        triangulator.Run();
        if (triangulator.Output.Status.Value != Status.OK)
        { reason = "CDT失敗: " + triangulator.Output.Status.Value; return false; }
        var outputPoints = triangulator.Output.Positions;
        var output = triangulator.Output.Triangles;
        if (outputPoints.Length != points.Length || output.Length == 0 || output.Length % 3 != 0)
        { reason = "CDTの頂点数またはIndex数が不正です。"; return false; }
        for (int i = 0; i < points.Length; i++)
            if (!outputPoints[i].Equals(points[i])) { reason = "CDTの頂点対応が変化しました。"; return false; }
        for (int i = 0; i < output.Length; i += 3)
        {
            int a = output[i], b = output[i + 1], c = output[i + 2];
            if (a < 0 || b < 0 || c < 0 || a >= points.Length || b >= points.Length || c >= points.Length || a == b || b == c || a == c)
            { reason = "CDTの三角形Indexが不正です。"; return false; }
            double area = CutBoundaryPlanarGraph.Orient(points[a], points[b], points[c]);
            if (area == 0 || double.IsNaN(area) || double.IsInfinity(area))
            { reason = "CDTが縮退三角形を生成しました。"; return false; }
            triangles.Add(a); triangles.Add(area > 0 ? b : c); triangles.Add(area > 0 ? c : b);
        }
        return true;
    }
}
