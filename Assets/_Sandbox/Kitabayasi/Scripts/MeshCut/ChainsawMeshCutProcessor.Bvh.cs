using System;
using System.Buffers;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

public sealed partial class ChainsawMeshCutProcessor
{
    private const int BVH_LEAF_TRIANGLE_COUNT = 8;


    internal struct BvhNode
    {
        public int FirstTriangle;
        public int TriangleCount;
        public int RightChild;
        public int NextSibling;
    }

    internal struct BvhBounds
    {
        public Vector3 Min;
        public Vector3 Max;
    }

    internal struct BvhTriangle
    {
        public int SubMesh;
        public int Face;
        public int A, B, C;
    }

    internal struct TriangleBvh
    {
        public BvhNode[] Nodes;
        public BvhTriangle[] Triangles;
        public BvhBounds[] Bounds;
        public int[] SubMeshTriangleCounts;
    }

    private static readonly IComparer<(BvhTriangle Triangle, Vector3 Center)>[] centroidComparers =
    {
        Comparer<(BvhTriangle, Vector3)>.Create((a, b) => a.Item2.x.CompareTo(b.Item2.x)),
        Comparer<(BvhTriangle, Vector3)>.Create((a, b) => a.Item2.y.CompareTo(b.Item2.y)),
        Comparer<(BvhTriangle, Vector3)>.Create((a, b) => a.Item2.z.CompareTo(b.Item2.z))
    };

    private static TriangleBvh BuildTriangleBvh(
        List<Vector3> vertices, List<List<int>> indices, bool buildBounds)
    {
        for (int vertex = 0; vertex < vertices.Count; vertex++)
        {
            if (!IsFinite(vertices[vertex]))
                return default;
        }

        int triangleCount = 0;
        var subMeshCounts = new int[indices.Count];
        for (int sub = 0; sub < indices.Count; sub++)
        {
            subMeshCounts[sub] = indices[sub].Count / 3;
            triangleCount = checked(triangleCount + subMeshCounts[sub]);
        }

        // 1リーフの場合は空間分割できないので従来の走査を使う。
        if (triangleCount <= BVH_LEAF_TRIANGLE_COUNT)
            return default;

        var sortedTriangles = new (BvhTriangle Triangle, Vector3 Center)[triangleCount];
        int cursor = 0;
        for (int sub = 0; sub < indices.Count; sub++)
        {
            List<int> subIndices = indices[sub];
            for (int face = 0; face < subMeshCounts[sub]; face++)
            {
                int offset = face * 3;
                Vector3 center = vertices[subIndices[offset]] / 3f +
                    vertices[subIndices[offset + 1]] / 3f + vertices[subIndices[offset + 2]] / 3f;
                sortedTriangles[cursor++] = (new BvhTriangle { SubMesh = sub, Face = face }, center);
            }
        }

        var nodes = new List<BvhNode>();
        BuildBvhNode(nodes, sortedTriangles, 0, triangleCount);

        var bvh = new TriangleBvh
        {
            Nodes = nodes.ToArray(),
            Triangles = new BvhTriangle[triangleCount],
            Bounds = buildBounds ? new BvhBounds[nodes.Count] : null,
            SubMeshTriangleCounts = subMeshCounts
        };
        for (int triangle = 0; triangle < triangleCount; triangle++)
            bvh.Triangles[triangle] = sortedTriangles[triangle].Triangle;
        BindBvhVertexIndices(bvh, indices);
        if (buildBounds)
            UpdateBvhBounds(bvh, vertices, bvh.Bounds);
        return bvh;
    }

    private static void BindBvhVertexIndices(TriangleBvh bvh, List<List<int>> indices)
    {
        foreach (ref BvhTriangle triangle in bvh.Triangles.AsSpan())
        {
            var sub = indices[triangle.SubMesh];
            int offset = triangle.Face * 3;
            triangle.A = sub[offset];
            triangle.B = sub[offset + 1];
            triangle.C = sub[offset + 2];
        }
    }

    private static void BuildBvhNode(
        List<BvhNode> nodes, (BvhTriangle Triangle, Vector3 Center)[] triangles, int first, int count)
    {
        int index = nodes.Count;
        nodes.Add(default);
        int rightChild = -1;
        if (count > BVH_LEAF_TRIANGLE_COUNT)
        {
            Vector3 min = triangles[first].Center;
            Vector3 max = min;
            for (int i = first + 1; i < first + count; i++)
            {
                min = Vector3.Min(min, triangles[i].Center);
                max = Vector3.Max(max, triangles[i].Center);
            }
            Vector3 span = max - min;
            int axis = span.x >= span.y && span.x >= span.z ? 0 : span.y >= span.z ? 1 : 2;
            Array.Sort(triangles, first, count, centroidComparers[axis]);
            int leftCount = count / 2;
            BuildBvhNode(nodes, triangles, first, leftCount);
            rightChild = nodes.Count;
            BuildBvhNode(nodes, triangles, first + leftCount, count - leftCount);
        }
        nodes[index] = new BvhNode
        {
            FirstTriangle = first,
            TriangleCount = count,
            RightChild = rightChild,
            NextSibling = nodes.Count
        };
    }

    private static bool MatchesBvhTriangles(TriangleBvh bvh, IReadOnlyList<List<int>> indices)
    {
        if (bvh.Nodes == null || bvh.SubMeshTriangleCounts.Length != indices.Count)
            return false;
        for (int sub = 0; sub < indices.Count; sub++)
            if (bvh.SubMeshTriangleCounts[sub] != indices[sub].Count / 3)
                return false;
        return true;
    }

    private static void UpdateBvhBounds(
        TriangleBvh bvh, List<Vector3> vertices,
        BvhBounds[] bounds)
    {
        // 子が後ろに並ぶので、末尾からリーフを更新すると親に必要なBoundsが揃っている。
        for (int index = bvh.Nodes.Length - 1; index >= 0; index--)
        {
            BvhNode node = bvh.Nodes[index];
            if (node.RightChild >= 0)
            {
                bounds[index] = new BvhBounds
                {
                    Min = Vector3.Min(bounds[index + 1].Min, bounds[node.RightChild].Min),
                    Max = Vector3.Max(bounds[index + 1].Max, bounds[node.RightChild].Max)
                };
                continue;
            }

            Vector3 min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
            for (int i = node.FirstTriangle; i < node.FirstTriangle + node.TriangleCount; i++)
            {
                BvhTriangle triangle = bvh.Triangles[i];
                Vector3 positionA = vertices[triangle.A], positionB = vertices[triangle.B], positionC = vertices[triangle.C];
                min = Vector3.Min(min, Vector3.Min(positionA, Vector3.Min(positionB, positionC)));
                max = Vector3.Max(max, Vector3.Max(positionA, Vector3.Max(positionB, positionC)));
            }
            bounds[index] = new BvhBounds { Min = min, Max = max };
        }
    }

    internal sealed class BvhPlaneFaces : IDisposable
    {
        private TriangleBvh bvh;
        private BvhBounds[] bounds;
        private int[] wordStarts;
        private ulong[] nearFaces;
        private readonly List<(int Index, byte Side)> farNodes = new();

        private static readonly Stack<BvhPlaneFaces> Pool = new();

        internal static BvhPlaneFaces Rent(TriangleBvh bvh, BvhBounds[] bounds)
        {
            var faces = Pool.Count > 0 ? Pool.Pop() : new BvhPlaneFaces();
            faces.bvh = bvh;
            faces.bounds = bounds;
            int subMeshCount = bvh.SubMeshTriangleCounts.Length;
            faces.wordStarts = ArrayPool<int>.Shared.Rent(subMeshCount + 1);
            faces.wordStarts[0] = 0;
            for (int sub = 0; sub < subMeshCount; sub++)
                faces.wordStarts[sub + 1] = faces.wordStarts[sub] + (bvh.SubMeshTriangleCounts[sub] + 63) / 64;
            faces.nearFaces = ArrayPool<ulong>.Shared.Rent(faces.wordStarts[subMeshCount]);
            return faces;
        }

        internal void Classify(Plane plane, float epsilon)
        {
            Array.Clear(nearFaces, 0, wordStarts[bvh.SubMeshTriangleCounts.Length]);
            farNodes.Clear();
            for (int index = 0; index < bvh.Nodes.Length;)
            {
                BvhNode node = bvh.Nodes[index];
                byte side = ClassifyBvhBounds(bounds[index], plane, epsilon);
                if (side != 0)
                {
                    farNodes.Add((index, side));
                    index = node.NextSibling;
                    continue;
                }

                if (node.RightChild < 0)
                {
                    for (int i = node.FirstTriangle; i < node.FirstTriangle + node.TriangleCount; i++)
                    {
                        var triangle = bvh.Triangles[i];
                        nearFaces[wordStarts[triangle.SubMesh] + (triangle.Face >> 6)] |= 1UL << (triangle.Face & 63);
                    }
                }
                index++;
            }
        }

        internal int NextNearFace(int subMesh, int firstFace)
        {
            int start = wordStarts[subMesh];
            int end = wordStarts[subMesh + 1];
            int word = start + (firstFace >> 6);
            if (word >= end)
                return bvh.SubMeshTriangleCounts[subMesh];

            ulong bits = nearFaces[word] & (ulong.MaxValue << (firstFace & 63));
            while (bits == 0 && ++word < end)
                bits = nearFaces[word];
            return bits == 0 ? bvh.SubMeshTriangleCounts[subMesh] : ((word - start) << 6) + math.tzcnt(bits);
        }

        internal void WriteFarFaces(IReadOnlyList<byte[]> classifications, int[] deferredCounts = null)
        {
            foreach (var (index, bulkSide) in farNodes)
            {
                BvhNode node = bvh.Nodes[index];
                bool positive = bulkSide == MeshPlaneSplitter.TRIANGLE_CLASSIFICATION_BULK_POSITIVE;
                byte side = deferredCounts == null ? bulkSide : positive
                    ? MeshPlaneSplitter.TRIANGLE_CLASSIFICATION_POSITIVE : MeshPlaneSplitter.TRIANGLE_CLASSIFICATION_NEGATIVE;
                for (int i = node.FirstTriangle; i < node.FirstTriangle + node.TriangleCount; i++)
                {
                    BvhTriangle triangle = bvh.Triangles[i];
                    classifications[triangle.SubMesh][triangle.Face] = side;
                    if (deferredCounts != null)
                        deferredCounts[triangle.SubMesh * 2 + (positive ? 0 : 1)]++;
                }
            }
        }

        public void Dispose()
        {
            ArrayPool<ulong>.Shared.Return(nearFaces);
            ArrayPool<int>.Shared.Return(wordStarts);
            nearFaces = null;
            wordStarts = null;
            bvh = default;
            bounds = null;
            Pool.Push(this);
        }
    }

    private static byte ClassifyBvhBounds(BvhBounds bounds, Plane plane, float epsilon)
    {
        Vector3 n = plane.normal;
        double x0 = (double)n.x * bounds.Min.x, x1 = (double)n.x * bounds.Max.x;
        double y0 = (double)n.y * bounds.Min.y, y1 = (double)n.y * bounds.Max.y;
        double z0 = (double)n.z * bounds.Min.z, z1 = (double)n.z * bounds.Max.z;
        double magnitude = Math.Max(Math.Abs(x0), Math.Abs(x1)) +
            Math.Max(Math.Abs(y0), Math.Abs(y1)) + Math.Max(Math.Abs(z0), Math.Abs(z1)) +
            Math.Abs(plane.distance);

        // Plane.GetDistanceToPointはfloat。符号付き区間に丸め・アンダーフローの余裕を設け、
        // floatの中間計算でオーバーフローし得る場合も必ず従来の詳細判定に回す。
        if (!(magnitude < float.MaxValue * 0.999999))
            return 0;
        double margin = epsilon + magnitude * 0.000001 + 1e-37;
        double minimum = Math.Min(x0, x1) + Math.Min(y0, y1) + Math.Min(z0, z1) + plane.distance;
        if (minimum > margin)
            return MeshPlaneSplitter.TRIANGLE_CLASSIFICATION_BULK_POSITIVE;
        double maximum = Math.Max(x0, x1) + Math.Max(y0, y1) + Math.Max(z0, z1) + plane.distance;
        return maximum < -margin ? MeshPlaneSplitter.TRIANGLE_CLASSIFICATION_BULK_NEGATIVE : (byte)0;
    }
}
