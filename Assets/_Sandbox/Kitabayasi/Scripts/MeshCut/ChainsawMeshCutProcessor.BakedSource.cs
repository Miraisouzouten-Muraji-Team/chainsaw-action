using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public sealed partial class ChainsawMeshCutProcessor
{
    // Version 1 is the existing skinned seam asset. Version 2 adds face components and BVH.
    private const int PreparedSourceFormat = 2;

    private static bool TryReadBakedSource(
        Mesh mesh, bool skinned, ReadOnlySpan<byte> data, List<Vector3> vertices, List<List<int>> triangles,
        out int[] connectivity, out int[][] components, out TriangleBvh bvh)
    {
        connectivity = null;
        components = null;
        bvh = default;
        if (data.IsEmpty || triangles == null)
            return false;

        // TextAssetのネイティブデータを読込中だけ参照し、資産全体のManagedコピーを作らない。
        var reader = new SourceReader(data);
        try
        {
            if (reader.ReadInt32() != PreparedSourceFormat || reader.ReadBoolean() != skinned ||
                reader.ReadInt32() != mesh.vertexCount || reader.ReadInt32() != mesh.blendShapeCount ||
                reader.ReadUInt64() != GetStringFingerprint(mesh.name) || !reader.ReadVector().Equals(mesh.bounds.min) ||
                !reader.ReadVector().Equals(mesh.bounds.max) || reader.ReadUInt64() != GetTopologyFingerprint(triangles))
                return false;

            ulong positions = reader.ReadUInt64();
            if (mesh.isReadable && (vertices == null || positions != GetPositionFingerprint(vertices)))
                return false;

            ulong dependency = reader.ReadUInt64();
#if UNITY_EDITOR
            if (GetStringFingerprint(GetSourceDependency(mesh)) != dependency)
                return false;
#endif
            int weldCount = reader.ReadInt32();
            if (weldCount < 0 || weldCount >= mesh.vertexCount)
                return false;
            int[] ids = ReadWelds(ref reader, mesh.vertexCount, weldCount);
            if (ids == null)
                return false;

            var counts = new int[triangles.Count];
            int faceCount = 0;
            for (int sub = 0; sub < counts.Length; sub++)
            {
                counts[sub] = triangles[sub].Count / 3;
                faceCount = checked(faceCount + counts[sub]);
            }
            if (reader.Remaining < (long)faceCount * sizeof(int) + sizeof(int))
                return false;
            var surfaceComponents = new int[counts.Length][];
            for (int sub = 0; sub < counts.Length; sub++)
            {
                var faces = surfaceComponents[sub] = new int[counts[sub]];
                for (int face = 0; face < faces.Length; face++)
                {
                    int id = reader.ReadInt32();
                    if ((uint)id >= (uint)faceCount)
                        return false;
                    faces[face] = id;
                }
            }

            int nodeCount = reader.ReadInt32();
            if (nodeCount != 0)
            {
                long nodeBytes = skinned ? 4 * sizeof(int) : 4 * sizeof(int) + 6 * sizeof(float);
                if (nodeCount < 1 || nodeCount > 2L * faceCount - 1 ||
                    reader.Remaining != nodeCount * nodeBytes + (long)faceCount * 2 * sizeof(int))
                    return false;

                var nodes = new BvhNode[nodeCount];
                var bounds = skinned ? null : new BvhBounds[nodeCount];
                for (int i = 0; i < nodeCount; i++)
                {
                    nodes[i] = new BvhNode
                    {
                        FirstTriangle = reader.ReadInt32(),
                        TriangleCount = reader.ReadInt32(),
                        RightChild = reader.ReadInt32(),
                        NextSibling = reader.ReadInt32()
                    };
                    if (!skinned)
                    {
                        Vector3 min = reader.ReadVector();
                        Vector3 max = reader.ReadVector();
                        if (!IsFinite(min) || !IsFinite(max) || min.x > max.x || min.y > max.y || min.z > max.z)
                            return false;
                        bounds[i] = new BvhBounds { Min = min, Max = max };
                    }
                }
                if (!ValidateBakedBvhNodes(nodes, faceCount))
                    return false;
                var faces = ReadBvhFaces(ref reader, counts, faceCount);
                if (faces == null)
                    return false;

                bvh = new TriangleBvh
                {
                    Nodes = nodes,
                    Bounds = bounds,
                    Triangles = faces,
                    SubMeshTriangleCounts = counts
                };
                BindBvhVertexIndices(bvh, triangles);
            }

            if (reader.Remaining != 0)
                return false;
            connectivity = ids;
            components = surfaceComponents;
            return true;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or OverflowException)
        {
            return false;
        }
    }

    private static bool ValidateBakedBvhNodes(BvhNode[] nodes, int faceCount)
    {
        if (nodes[0].FirstTriangle != 0 || nodes[0].TriangleCount != faceCount ||
            nodes[0].NextSibling != nodes.Length)
            return false;
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            if (node.FirstTriangle < 0 || node.TriangleCount <= 0 ||
                node.FirstTriangle > faceCount - node.TriangleCount ||
                node.NextSibling <= i || node.NextSibling > nodes.Length)
                return false;
            if (node.RightChild == -1)
            {
                if (node.NextSibling != i + 1 || node.TriangleCount > BVH_LEAF_TRIANGLE_COUNT)
                    return false;
                continue;
            }
            if (node.RightChild <= i + 1 || node.RightChild >= node.NextSibling)
                return false;
            var left = nodes[i + 1];
            var right = nodes[node.RightChild];
            if (left.NextSibling != node.RightChild || right.NextSibling != node.NextSibling ||
                left.FirstTriangle != node.FirstTriangle || left.TriangleCount <= 0 ||
                left.TriangleCount >= node.TriangleCount ||
                right.FirstTriangle != node.FirstTriangle + left.TriangleCount ||
                right.TriangleCount != node.TriangleCount - left.TriangleCount)
                return false;
        }
        return true;
    }

    private static BvhTriangle[] ReadBvhFaces(ref SourceReader reader, int[] counts, int faceCount)
    {
        var offsets = new int[counts.Length];
        for (int sub = 1; sub < counts.Length; sub++)
            offsets[sub] = offsets[sub - 1] + counts[sub - 1];
        byte[] seen = ArrayPool<byte>.Shared.Rent(faceCount);
        try
        {
            Array.Clear(seen, 0, faceCount);
            var faces = new BvhTriangle[faceCount];
            for (int i = 0; i < faces.Length; i++)
            {
                int sub = reader.ReadInt32(), face = reader.ReadInt32();
                if ((uint)sub >= (uint)counts.Length || (uint)face >= (uint)counts[sub] ||
                    seen[offsets[sub] + face] != 0)
                    return null;
                seen[offsets[sub] + face] = 1;
                faces[i] = new BvhTriangle { SubMesh = sub, Face = face };
            }
            return faces;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(seen);
        }
    }

    private static int[] ReadWelds(ref SourceReader reader, int vertexCount, int weldCount)
    {
        if (reader.Remaining < (long)weldCount * 2 * sizeof(int))
            return null;
        var ids = new int[vertexCount];
        for (int vertex = 0; vertex < ids.Length; vertex++)
            ids[vertex] = vertex;
        int previous = -1;
        for (int i = 0; i < weldCount; i++)
        {
            int vertex = reader.ReadInt32(), root = reader.ReadInt32();
            if (vertex <= previous || vertex >= ids.Length || root < 0 || root >= vertex || ids[root] != root)
                return null;
            ids[vertex] = root;
            previous = vertex;
        }
        return ids;
    }

    private ref struct SourceReader
    {
        private ReadOnlySpan<byte> bytes;

        public SourceReader(ReadOnlySpan<byte> bytes) => this.bytes = bytes;
        public int Remaining => bytes.Length;
        public bool ReadBoolean() => Take(1)[0] != 0;
        public int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));
        public ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));
        private float ReadSingle() => BitConverter.Int32BitsToSingle(ReadInt32());
        public Vector3 ReadVector() => new(ReadSingle(), ReadSingle(), ReadSingle());

        private ReadOnlySpan<byte> Take(int count)
        {
            var value = bytes.Slice(0, count);
            bytes = bytes.Slice(count);
            return value;
        }
    }

    private static ulong GetStringFingerprint(string value)
    {
        ulong hash = 14695981039346656037UL;
        foreach (char character in value)
            hash = unchecked((hash ^ character) * 1099511628211UL);
        return hash;
    }

    private static ulong GetPositionFingerprint(List<Vector3> vertices)
    {
        ulong hash = 14695981039346656037UL;
        foreach (Vector3 vertex in vertices)
        {
            hash = unchecked((hash ^ (uint)BitConverter.SingleToInt32Bits(vertex.x)) * 1099511628211UL);
            hash = unchecked((hash ^ (uint)BitConverter.SingleToInt32Bits(vertex.y)) * 1099511628211UL);
            hash = unchecked((hash ^ (uint)BitConverter.SingleToInt32Bits(vertex.z)) * 1099511628211UL);
        }
        return hash;
    }

#if UNITY_EDITOR
    private static string GetSourceDependency(Mesh mesh)
    {
        string path = UnityEditor.AssetDatabase.GetAssetPath(mesh);
        return string.IsNullOrEmpty(path) ? "" : UnityEditor.AssetDatabase.GetAssetDependencyHash(path).ToString();
    }

    internal static byte[] ExportPreparedSource(Mesh mesh, bool skinned)
    {
        var vertices = new List<Vector3>(mesh.vertexCount);
        mesh.GetVertices(vertices);
        if (vertices.Count != mesh.vertexCount ||
            !TryGetSourceTriangleIndices(mesh, vertices.Count, out var triangles, out _, usePool: false))
            return null;

        int[] ids = skinned
            ? BuildSkinnedConnectivity(mesh, vertices, triangles)
            : MeshConnectedComponentSplitter.BuildConnectedVertexIds(vertices, mesh.bounds);
        if (ids == null)
            return null;

        int[][] components = MeshPlaneSplitter.BuildSourceSurfaceComponents(mesh, triangles.Count, triangles, ids);
        var bvh = BuildTriangleBvh(vertices, triangles, !skinned);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(PreparedSourceFormat);
        writer.Write(skinned);
        writer.Write(mesh.vertexCount);
        writer.Write(mesh.blendShapeCount);
        writer.Write(GetStringFingerprint(mesh.name));
        WriteVector(writer, mesh.bounds.min);
        WriteVector(writer, mesh.bounds.max);
        writer.Write(GetTopologyFingerprint(triangles));
        writer.Write(GetPositionFingerprint(vertices));
        writer.Write(GetStringFingerprint(GetSourceDependency(mesh)));
        int weldCount = 0;
        for (int i = 0; i < ids.Length; i++)
            if (ids[i] != i)
                weldCount++;
        writer.Write(weldCount);
        for (int i = 0; i < ids.Length; i++)
        {
            if (ids[i] == i)
                continue;
            writer.Write(i);
            writer.Write(ids[i]);
        }
        foreach (int[] subMesh in components)
            foreach (int component in subMesh)
                writer.Write(component);

        writer.Write(bvh.Nodes?.Length ?? 0);
        if (bvh.Nodes != null)
        {
            for (int i = 0; i < bvh.Nodes.Length; i++)
            {
                BvhNode node = bvh.Nodes[i];
                writer.Write(node.FirstTriangle);
                writer.Write(node.TriangleCount);
                writer.Write(node.RightChild);
                writer.Write(node.NextSibling);
                if (!skinned)
                {
                    WriteVector(writer, bvh.Bounds[i].Min);
                    WriteVector(writer, bvh.Bounds[i].Max);
                }
            }
            foreach (var face in bvh.Triangles)
            {
                writer.Write(face.SubMesh);
                writer.Write(face.Face);
            }
        }
        byte[] data = stream.ToArray();
        // 保存前に実行時と同じ検証を通す。非Readableのスキンもここでは元のIndexを照合できる。
        if (!TryReadBakedSource(mesh, skinned, data, vertices, triangles, out _, out _, out _))
            return null;
        return data;
    }

    private static void WriteVector(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.x);
        writer.Write(value.y);
        writer.Write(value.z);
    }
#endif
}
