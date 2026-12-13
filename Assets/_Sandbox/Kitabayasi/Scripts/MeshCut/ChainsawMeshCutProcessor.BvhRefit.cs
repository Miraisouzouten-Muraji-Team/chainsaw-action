using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

public sealed partial class ChainsawMeshCutProcessor
{
    private static readonly ProfilerMarker RefitWaitMarker = new("Enemy Mesh Cut.BVH Refit Wait");

    internal static SkinnedBvhRefit ScheduleSkinnedBvhRefit(Mesh bakedMesh, Mesh sharedMesh)
    {
        return sharedMesh != null && TryGetPreparedSource(sharedMesh, out var prepared)
            ? ScheduleSkinnedBvhRefit(bakedMesh, prepared) : null;
    }

    private static SkinnedBvhRefit ScheduleSkinnedBvhRefit(Mesh bakedMesh, PreparedSourceData prepared)
    {
        const int minimumJobFaces = 4096;
        if (prepared.Bvh.Triangles == null || prepared.Bvh.Triangles.Length < minimumJobFaces ||
            bakedMesh.vertexCount != prepared.VertexCount ||
            bakedMesh.GetVertexAttributeFormat(VertexAttribute.Position) != VertexAttributeFormat.Float32 ||
            bakedMesh.GetVertexAttributeDimension(VertexAttribute.Position) != 3)
            return null;

        int stream = bakedMesh.GetVertexAttributeStream(VertexAttribute.Position);
        int offset = bakedMesh.GetVertexAttributeOffset(VertexAttribute.Position);
        int stride = bakedMesh.GetVertexBufferStride(stream);
        if (offset < 0 || stride - offset < 12 || (offset & 3) != 0 || (stride & 3) != 0)
            return null;

        var work = SkinnedBvhRefit.Rent();
        try
        {
            work.Schedule(prepared.Bvh, bakedMesh, stream, offset / 4, stride / 4);
            return work;
        }
        catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
        {
            work.Dispose();
            Debug.LogException(exception);
            return null;
        }
    }

    [BurstCompile(FloatMode = FloatMode.Strict)]
    private struct RefitJob : IJob
    {
        [ReadOnly] internal NativeArray<BvhNode> Nodes;
        [ReadOnly] internal NativeArray<BvhTriangle> Triangles;
        [ReadOnly] internal NativeArray<float> Vertices;
        internal int Offset;
        internal int Stride;
        internal NativeArray<BvhBounds> Bounds;

        private float3 Position(int index)
        {
            int first = index * Stride + Offset;
            return new float3(Vertices[first], Vertices[first + 1], Vertices[first + 2]);
        }

        public void Execute()
        {
            for (int i = Nodes.Length - 1; i >= 0; i--)
            {
                var node = Nodes[i];
                float3 min, max;
                if (node.RightChild >= 0)
                {
                    min = math.min((float3)Bounds[i + 1].Min, (float3)Bounds[node.RightChild].Min);
                    max = math.max((float3)Bounds[i + 1].Max, (float3)Bounds[node.RightChild].Max);
                }
                else
                {
                    min = new float3(float.PositiveInfinity);
                    max = new float3(float.NegativeInfinity);
                    int end = node.FirstTriangle + node.TriangleCount;
                    for (int j = node.FirstTriangle; j < end; j++)
                    {
                        var triangle = Triangles[j];
                        float3 a = Position(triangle.A), b = Position(triangle.B), c = Position(triangle.C);
                        min = math.min(min, math.min(a, math.min(b, c)));
                        max = math.max(max, math.max(a, math.max(b, c)));
                    }
                }
                Bounds[i] = new BvhBounds { Min = min, Max = max };
            }
        }
    }

    internal sealed class SkinnedBvhRefit : IDisposable
    {
        private static readonly Stack<SkinnedBvhRefit> Pool = new();
        private NativeList<BvhNode> nodes;
        private NativeList<BvhTriangle> triangles;
        private NativeList<BvhBounds> bounds;
        private BvhNode[] sourceNodes;
        private Mesh.MeshDataArray snapshot;
        private JobHandle job;
        private bool hasSnapshot;
        private bool scheduled;

        internal bool IsCompleted => !scheduled || job.IsCompleted;

        internal static SkinnedBvhRefit Rent() => Pool.Count > 0 ? Pool.Pop() : new SkinnedBvhRefit();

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
            while (Pool.Count > 0) Pool.Pop().ReleaseNativeMemory();
        }

        internal void Schedule(TriangleBvh bvh, Mesh mesh, int stream, int offset, int stride)
        {
            if (!nodes.IsCreated) nodes = new NativeList<BvhNode>(bvh.Nodes.Length, Allocator.Persistent);
            if (!triangles.IsCreated) triangles = new NativeList<BvhTriangle>(bvh.Triangles.Length, Allocator.Persistent);
            if (!bounds.IsCreated) bounds = new NativeList<BvhBounds>(bvh.Nodes.Length, Allocator.Persistent);
            nodes.ResizeUninitialized(bvh.Nodes.Length);
            triangles.ResizeUninitialized(bvh.Triangles.Length);
            bounds.ResizeUninitialized(bvh.Nodes.Length);
            NativeArray<BvhNode>.Copy(bvh.Nodes, nodes.AsArray(), bvh.Nodes.Length);
            NativeArray<BvhTriangle>.Copy(bvh.Triangles, triangles.AsArray(), bvh.Triangles.Length);
            sourceNodes = bvh.Nodes;
            snapshot = Mesh.AcquireReadOnlyMeshData(mesh);
            hasSnapshot = true;
            job = new RefitJob
            {
                Nodes = nodes.AsArray(), Triangles = triangles.AsArray(), Bounds = bounds.AsArray(),
                Vertices = snapshot[0].GetVertexData<float>(stream), Offset = offset, Stride = stride
            }.Schedule();
            scheduled = true;
            JobHandle.ScheduleBatchedJobs();
        }

        internal bool TryCopyResult(TriangleBvh bvh, BvhBounds[] destination)
        {
            if (sourceNodes != bvh.Nodes) return false;
            try
            {
                Complete();
                NativeArray<BvhBounds>.Copy(bounds.AsArray(), destination, bvh.Nodes.Length);
                return true;
            }
            catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
            {
                Debug.LogException(exception);
                return false;
            }
        }

        private void Complete()
        {
            if (!scheduled) return;
            using var profile = RefitWaitMarker.Auto();
            try { job.Complete(); }
            finally { scheduled = false; }
        }

        private void ReleaseNativeMemory()
        {
            if (nodes.IsCreated) nodes.Dispose();
            if (triangles.IsCreated) triangles.Dispose();
            if (bounds.IsCreated) bounds.Dispose();
        }

        public void Dispose()
        {
            try { Complete(); }
            finally
            {
                if (hasSnapshot) snapshot.Dispose();
                hasSnapshot = false;
                sourceNodes = null;
                if (Pool.Count < 4) Pool.Push(this);
                else ReleaseNativeMemory();
            }
        }
    }
}
