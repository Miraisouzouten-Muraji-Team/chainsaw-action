using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;

public sealed partial class ChainsawMeshCutProcessor
{
    private const int BVH_LEAF_TRIANGLE_COUNT = 8;

    private static readonly ProfilerMarker buildBvhProfilerMarker =
        new ProfilerMarker("EnemyMeshCut.Normal.Bvh.Build");
    private static readonly ProfilerMarker refitBvhProfilerMarker =
        new ProfilerMarker("EnemyMeshCut.Normal.Bvh.Refit");
    private static readonly ProfilerMarker traverseBvhProfilerMarker =
        new ProfilerMarker("EnemyMeshCut.Normal.Bvh.Traverse");

    private struct BvhNode
    {
        public int FirstTriangle;
        public int TriangleCount;
        public int RightChild;
        public int NextSibling;
    }

    private struct BvhBounds
    {
        public Vector3 Min;
        public Vector3 Max;
    }

    private struct BvhTriangle
    {
        public int SubMesh;
        public int Face;
    }

    private struct TriangleBvh
    {
        public BvhNode[] Nodes;
        public BvhTriangle[] Triangles;
        public BvhBounds[] Bounds;
        public int[] SubMeshTriangleCounts;
    }

    private struct BvhPlaneCounts
    {
        public int VisitedNodes;
        public int PrunedSubtrees;
        public int SkippedDescendantNodes;
        public int BulkPositiveTriangles;
        public int BulkNegativeTriangles;
    }

    private static readonly IComparer<(BvhTriangle Triangle, Vector3 Center)>[] centroidComparers =
    {
        Comparer<(BvhTriangle, Vector3)>.Create((a, b) => a.Item2.x.CompareTo(b.Item2.x)),
        Comparer<(BvhTriangle, Vector3)>.Create((a, b) => a.Item2.y.CompareTo(b.Item2.y)),
        Comparer<(BvhTriangle, Vector3)>.Create((a, b) => a.Item2.z.CompareTo(b.Item2.z))
    };

    private static TriangleBvh BuildTriangleBvh(
        List<Vector3> vertices, List<List<int>> indices, out string unavailableReason)
    {
        using var buildScope = buildBvhProfilerMarker.Auto();
        for (int vertex = 0; vertex < vertices.Count; vertex++)
        {
            if (!IsFinite(vertices[vertex]))
            {
                unavailableReason = "InvalidReferenceVertices";
                return default;
            }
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
        {
            unavailableReason = "SingleLeaf";
            return default;
        }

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
            Bounds = new BvhBounds[nodes.Count],
            SubMeshTriangleCounts = subMeshCounts
        };
        for (int triangle = 0; triangle < triangleCount; triangle++)
            bvh.Triangles[triangle] = sortedTriangles[triangle].Triangle;
        UpdateBvhBounds(bvh, vertices, indices, bvh.Bounds, null);
        unavailableReason = null;
        return bvh;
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
        TriangleBvh bvh, List<Vector3> vertices, List<List<int>> indices,
        BvhBounds[] bounds, bool[] referencedVertices)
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
                var subIndices = indices[triangle.SubMesh];
                int offset = triangle.Face * 3;
                int a = subIndices[offset], b = subIndices[offset + 1], c = subIndices[offset + 2];
                Vector3 positionA = vertices[a], positionB = vertices[b], positionC = vertices[c];
                min = Vector3.Min(min, Vector3.Min(positionA, Vector3.Min(positionB, positionC)));
                max = Vector3.Max(max, Vector3.Max(positionA, Vector3.Max(positionB, positionC)));
                if (referencedVertices != null)
                    referencedVertices[a] = referencedVertices[b] = referencedVertices[c] = true;
            }
            bounds[index] = new BvhBounds { Min = min, Max = max };
        }
    }

    private static BvhPlaneCounts ClassifyBvh(
        TriangleBvh bvh, BvhBounds[] bounds, Plane plane, float epsilon,
        IReadOnlyList<byte[]> classifications)
    {
        using var traverseScope = traverseBvhProfilerMarker.Auto();
        var counts = new BvhPlaneCounts();
        for (int index = 0; index < bvh.Nodes.Length;)
        {
            BvhNode node = bvh.Nodes[index];
            counts.VisitedNodes++;
            byte side = ClassifyBvhBounds(bounds[index], plane, epsilon);
            if (side == 0)
            {
                index++;
                continue;
            }

            if (counts.PrunedSubtrees == 0)
            {
                for (int sub = 0; sub < classifications.Count; sub++)
                    Array.Clear(classifications[sub], 0, bvh.SubMeshTriangleCounts[sub]);
            }
            counts.PrunedSubtrees++;
            counts.SkippedDescendantNodes += node.NextSibling - index - 1;
            if (side == MeshPlaneSplitter.TRIANGLE_CLASSIFICATION_BULK_POSITIVE)
                counts.BulkPositiveTriangles += node.TriangleCount;
            else
                counts.BulkNegativeTriangles += node.TriangleCount;

            // AABBで証明できた側だけを、後段が読む元SubMesh・面番号へ反映する。
            for (int i = node.FirstTriangle; i < node.FirstTriangle + node.TriangleCount; i++)
            {
                BvhTriangle triangle = bvh.Triangles[i];
                classifications[triangle.SubMesh][triangle.Face] = side;
            }
            index = node.NextSibling;
        }
        return counts;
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
