using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using andywiecko.BurstTriangulator;

/// <summary>BurstTriangulatorへのCDT入力変換と出力検証を行う。内部領域判定は行わない。</summary>
internal sealed class ConstrainedDelaunayTriangulator
{
    private static readonly Stack<Workspace> Pool = new();
    private static readonly ProfilerMarker RunMarker = new("Enemy Mesh Cut.CDT Run");
    private static readonly ProfilerMarker WaitMarker = new("Enemy Mesh Cut.CDT Wait");

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod]
#endif
    private static void RegisterCleanup()
    {
        ClearPool();
        Application.quitting -= ClearPool;
        Application.quitting += ClearPool;
#if UNITY_EDITOR
        UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ClearPool;
        UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ClearPool;
#endif
    }

    private static void ClearPool()
    {
        while (Pool.Count > 0)
            Pool.Pop().ReleaseNativeMemory();
    }

    internal sealed class Workspace : IDisposable
    {
        private NativeList<double2> points;
        private NativeList<int> edges;
        private Triangulator<double2> triangulator;
        private JobHandle job;
        private bool scheduled;

        internal Workspace(int capacity)
        {
            points = new NativeList<double2>(capacity, Allocator.Persistent);
            try
            {
                edges = new NativeList<int>(capacity * 2, Allocator.Persistent);
                triangulator = new Triangulator<double2>(capacity, Allocator.Persistent)
                {
                    Settings = { ValidateInput = true, RefineMesh = false, RestoreBoundary = false, AutoHolesAndBoundary = false, Verbose = false }
                };
            }
            catch
            {
                ReleaseNativeMemory();
                throw;
            }
        }

        internal void Start(CutBoundaryPlanarGraph graph, bool schedule)
        {
            points.ResizeUninitialized(graph.Nodes.Count);
            edges.ResizeUninitialized(graph.Edges.Count * 2);
            for (int i = 0; i < points.Length; i++) points[i] = graph.Nodes[i].Point;
            for (int i = 0; i < graph.Edges.Count; i++)
            {
                edges[i * 2] = graph.Edges[i].A;
                edges[i * 2 + 1] = graph.Edges[i].B;
            }
            triangulator.Input.Positions = points.AsArray();
            triangulator.Input.ConstraintEdges = edges.AsArray();
            if (schedule)
            {
                job = triangulator.Schedule();
                scheduled = true;
            }
            else
            {
                using var profile = RunMarker.Auto();
                triangulator.Run();
            }
        }

        internal bool TryRead(List<int> triangles, out string reason)
        {
            Complete();
            return TryReadOutput(triangulator, points.AsArray(), triangles, out reason);
        }

        private void Complete()
        {
            if (!scheduled) return;
            using var profile = WaitMarker.Auto();
            try { job.Complete(); }
            finally { scheduled = false; }
        }

        internal void ReleaseNativeMemory()
        {
            triangulator?.Dispose();
            if (edges.IsCreated) edges.Dispose();
            if (points.IsCreated) points.Dispose();
        }

        public void Dispose()
        {
            try
            {
                Complete();
                if (Pool.Count < 8)
                {
                    Pool.Push(this);
                    return;
                }
            }
            catch
            {
                ReleaseNativeMemory();
                throw;
            }
            ReleaseNativeMemory();
        }
    }

    internal static Workspace Rent(CutBoundaryPlanarGraph graph) =>
        Pool.Count > 0 ? Pool.Pop() : new Workspace(Math.Max(16, graph.Nodes.Count));

    internal static bool TryTriangulate(CutBoundaryPlanarGraph graph, List<int> triangles, out string reason)
    {
        using var workspace = Rent(graph);
        workspace.Start(graph, false);
        return workspace.TryRead(triangles, out reason);
    }

    private static bool TryReadOutput(Triangulator<double2> triangulator, NativeArray<double2> points,
        List<int> triangles, out string reason)
    {
        reason = null;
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
