using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>完成済みの破片を、属性とIndexの作業Listから書き込み用MeshDataへ転送する。</summary>
internal sealed class CutPieceMeshData : IDisposable
{
    // 大きい破片は既存のListからのネイティブ転送を利用し、CPUでの再パックを省く。
    // 小さい破片が複数ある場合にMeshDataの一括反映で呼び出し回数を抑える。
    internal const int MaximumTrianglesPerPiece = 4096;

    [StructLayout(LayoutKind.Sequential)]
    private struct SurfaceVertex
    {
        public Vector3 Position;
        public Vector3 Normal;
        public Vector2 Uv;
    }

    private static readonly VertexAttributeDescriptor[][] Layouts =
    {
        CreateLayout(false, false), CreateLayout(true, false),
        CreateLayout(false, true), CreateLayout(true, true)
    };

    private static readonly ProfilerMarker WriteMarker = new("Enemy Mesh Cut.MeshData Write");
    private static readonly ProfilerMarker ApplyMarker = new("Enemy Mesh Cut.MeshData Apply");
    private const MeshUpdateFlags ApplyFlags = MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds;

    private Mesh.MeshDataArray data;
    private readonly List<Mesh> meshes;
    private readonly List<Bounds> meshBounds;
    private bool ownsData;

    internal CutPieceMeshData(int count)
    {
        data = Mesh.AllocateWritableMeshData(count);
        ownsData = true;
        meshes = UnityEngine.Pool.ListPool<Mesh>.Get();
        meshBounds = UnityEngine.Pool.ListPool<Bounds>.Get();
    }

    private static VertexAttributeDescriptor[] CreateLayout(bool tangents, bool emission)
    {
        var layout = new List<VertexAttributeDescriptor>(5)
        {
            new(VertexAttribute.Position, dimension: 3),
            new(VertexAttribute.Normal, dimension: 3)
        };
        if (tangents) layout.Add(new VertexAttributeDescriptor(VertexAttribute.Tangent, dimension: 4, stream: 1));
        layout.Add(new VertexAttributeDescriptor(VertexAttribute.TexCoord0, dimension: 2));
        if (emission) layout.Add(new VertexAttributeDescriptor(VertexAttribute.TexCoord1, dimension: 3, stream: tangents ? 2 : 1));
        return layout.ToArray();
    }

    internal void Write(Mesh destination, List<Vector3> positions, List<Vector3> normals, List<Vector2> uv,
        List<Vector4> tangents, bool hasTangents, List<List<int>> triangles, int subMeshCount,
        List<Vector3> emissionUv, Bounds bounds)
    {
        using var profile = WriteMarker.Auto();
        Mesh.MeshData piece = data[meshes.Count];
        int vertexCount = positions.Count;
        int layout = (hasTangents ? 1 : 0) + (emissionUv != null ? 2 : 0);
        piece.SetVertexBufferParams(vertexCount, Layouts[layout]);
        var surface = piece.GetVertexData<SurfaceVertex>().AsSpan();
        for (int i = 0; i < vertexCount; i++)
            surface[i] = new SurfaceVertex { Position = positions[i], Normal = normals[i], Uv = uv[i] };
        if (hasTangents)
        {
            var tangentData = piece.GetVertexData<Vector4>(1).AsSpan();
            for (int i = 0; i < vertexCount; i++) tangentData[i] = tangents[i];
        }
        if (emissionUv != null)
        {
            var emissionData = piece.GetVertexData<Vector3>(hasTangents ? 2 : 1).AsSpan();
            for (int i = 0; i < vertexCount; i++) emissionData[i] = emissionUv[i];
        }

        int indexCount = 0;
        for (int sub = 0; sub < subMeshCount; sub++) indexCount += triangles[sub].Count;
        bool wideIndices = vertexCount > ushort.MaxValue;
        piece.SetIndexBufferParams(indexCount, wideIndices ? IndexFormat.UInt32 : IndexFormat.UInt16);
        int offset = 0;
        if (wideIndices)
        {
            var indices = piece.GetIndexData<int>().AsSpan();
            for (int sub = 0; sub < subMeshCount; sub++)
            {
                var source = triangles[sub];
                for (int i = 0; i < source.Count; i++) indices[offset++] = source[i];
            }
        }
        else
        {
            var indices = piece.GetIndexData<ushort>().AsSpan();
            for (int sub = 0; sub < subMeshCount; sub++)
            {
                var source = triangles[sub];
                for (int i = 0; i < source.Count; i++) indices[offset++] = (ushort)source[i];
            }
        }

        piece.subMeshCount = subMeshCount;
        offset = 0;
        for (int sub = 0; sub < subMeshCount; sub++)
        {
            int count = triangles[sub].Count;
            piece.SetSubMesh(sub, new SubMeshDescriptor(offset, count), MeshUpdateFlags.DontValidateIndices);
            offset += count;
        }
        meshes.Add(destination);
        meshBounds.Add(bounds);
    }

    internal void Apply()
    {
        using var profile = ApplyMarker.Auto();
        Mesh.ApplyAndDisposeWritableMeshData(data, meshes, ApplyFlags);
        ownsData = false;
        for (int i = 0; i < meshes.Count; i++) meshes[i].bounds = meshBounds[i];
    }

    public void Dispose()
    {
        if (ownsData) data.Dispose();
        UnityEngine.Pool.ListPool<Bounds>.Release(meshBounds);
        UnityEngine.Pool.ListPool<Mesh>.Release(meshes);
    }
}
