using System.Buffers;
using System.Collections.Generic;
using UnityEngine;

/// <summary>検証済みCDT境界を、切断面シェーダーが探索できるテクスチャへ格納する。</summary>
internal static class CutSurfaceEmissionData
{
    internal static readonly int BoundaryTextureId = Shader.PropertyToID("_CutBoundaryData");
    internal static readonly int HasBoundaryDataId = Shader.PropertyToID("_HasCutBoundaryData");

    // シェーダーと共通のテクスチャ幅。索引0は境界データなしを表す。
    private const int TextureWidth = 256;
    private const int EdgesPerLeaf = 4;

    private struct Region
    {
        public int Count, Start, Written;
        public Vector2 Center;
        public float TriangleRadius;
    }

    internal static void AppendRegions(CutBoundaryPlanarGraph graph, List<int> triangles, int[] roots,
        Dictionary<long, (int Count, int Balance, int FirstCorner, int SecondCorner)> incidences,
        List<Vector4> data)
    {
        int triangleCount = triangles.Count / 3;
        Region[] regions = ArrayPool<Region>.Shared.Rent(triangleCount);
        Vector4[] segments = ArrayPool<Vector4>.Shared.Rent(graph.Edges.Count);
        try
        {
            System.Array.Clear(regions, 0, triangleCount);
            foreach (var edge in graph.Edges)
                regions[Owner(edge)].Count++;

            int offset = 0;
            for (int i = 0; i < triangleCount; i++)
            {
                regions[i].Start = offset;
                offset += regions[i].Count;
            }

            foreach (var edge in graph.Edges)
            {
                ref Region region = ref regions[Owner(edge)];
                Vector2 a = ProjectedPoint(graph, edge.A);
                Vector2 b = ProjectedPoint(graph, edge.B);
                segments[region.Start + region.Written++] = new Vector4(a.x, a.y, b.x, b.y);
            }

            // 最大の内接円を持つ三角形から探索を始めれば、穴の中や凹部の外に中心を置かない。
            for (int i = 0; i < triangleCount; i++)
            {
                ref Region region = ref regions[roots[i]];
                Vector2 a = ProjectedPoint(graph, triangles[i * 3]);
                Vector2 b = ProjectedPoint(graph, triangles[i * 3 + 1]);
                Vector2 c = ProjectedPoint(graph, triangles[i * 3 + 2]);
                float sideA = Vector2.Distance(b, c);
                float sideB = Vector2.Distance(c, a);
                float sideC = Vector2.Distance(a, b);
                float perimeter = sideA + sideB + sideC;
                float radius = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)) / perimeter;
                if (radius > region.TriangleRadius)
                {
                    region.Center = (sideA * a + sideB * b + sideC * c) / perimeter;
                    region.TriangleRadius = radius;
                }
            }

            if (data.Count == 0)
                data.Add(default);

            // 根ごとに独立した木を持つ。同じ3D表面に属する複数の島も別の温度分布を持てる。
            for (int i = 0; i < triangleCount; i++)
            {
                ref Region region = ref regions[i];
                if (region.Count == 0)
                    continue;

                int header = data.Count;
                data.Add(default);
                data.Add(default);
                BuildTree(segments, region.Start, region.Start + region.Count, data,
                    out Vector2 min, out Vector2 max);
                data[header + 1] = new Vector4(data.Count, 0f, 0f, 0f);

                Vector2 center = region.Center;
                float depthSquared = DistanceSquared(data, header, center);
                for (int step = 0; step < 2; step++)
                {
                    Vector2 start = center;
                    float radius = Mathf.Sqrt(depthSquared) * 0.5f;
                    RefineCenter(data, header, start + Vector2.right * radius, ref center, ref depthSquared);
                    RefineCenter(data, header, start - Vector2.right * radius, ref center, ref depthSquared);
                    RefineCenter(data, header, start + Vector2.up * radius, ref center, ref depthSquared);
                    RefineCenter(data, header, start - Vector2.up * radius, ref center, ref depthSquared);
                }

                float extent = Mathf.Max(max.x - min.x, max.y - min.y);
                data[header] = new Vector4(center.x, center.y,
                    1f / Mathf.Max(Mathf.Sqrt(depthSquared), 1e-12f),
                    1f / Mathf.Max(extent, 1e-12f));
                region.Start = header;
            }

            for (int i = 0; i < triangleCount; i++)
                roots[i] = regions[roots[i]].Start;
        }
        finally
        {
            ArrayPool<Vector4>.Shared.Return(segments);
            ArrayPool<Region>.Shared.Return(regions);
        }

        int Owner(CutBoundaryPlanarGraph.Edge edge) =>
            roots[incidences[CutPieceBoundaryUpdater.EdgeKey(edge.A, edge.B)].FirstCorner / 3];
    }

    // 領域ヘッダーに探索の終了索引を持つ。分岐は境界箱とスキップ先、葉は線分を格納する。
    // 深さ優先順に並べることで、フラグメント側に探索スタックを持たせずに済む。
    private static void BuildTree(Vector4[] segments, int start, int end, List<Vector4> data,
        out Vector2 minimum, out Vector2 maximum)
    {
        minimum = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        maximum = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        for (int i = start; i < end; i++)
        {
            Vector4 segment = segments[i];
            minimum.x = Mathf.Min(minimum.x, Mathf.Min(segment.x, segment.z));
            minimum.y = Mathf.Min(minimum.y, Mathf.Min(segment.y, segment.w));
            maximum.x = Mathf.Max(maximum.x, Mathf.Max(segment.x, segment.z));
            maximum.y = Mathf.Max(maximum.y, Mathf.Max(segment.y, segment.w));
        }

        int node = data.Count;
        int count = end - start;
        if (count <= EdgesPerLeaf)
        {
            data.Add(new Vector4(-count, 0f, 0f, 0f));
            for (int i = start; i < end; i++)
                data.Add(segments[i]);
            return;
        }

        int axis = maximum.x - minimum.x >= maximum.y - minimum.y ? 0 : 1;
        float split = minimum[axis] + maximum[axis];
        int middle = start;
        for (int i = start; i < end; i++)
        {
            Vector4 segment = segments[i];
            if (segment[axis] + segment[axis + 2] < split)
            {
                segments[i] = segments[middle];
                segments[middle++] = segment;
            }
        }

        // 片側への偏りが強いときも木の深さと構築時の走査回数を抑える。
        int minimumChildSize = count / 4;
        if (middle - start < minimumChildSize || end - middle < minimumChildSize)
            middle = start + count / 2;

        data.Add(default);
        data.Add(new Vector4(minimum.x, minimum.y, maximum.x, maximum.y));
        BuildTree(segments, start, middle, data, out _, out _);
        BuildTree(segments, middle, end, data, out _, out _);
        data[node] = new Vector4(data.Count, 0f, 0f, 0f);
    }

    private static Vector2 ProjectedPoint(CutBoundaryPlanarGraph graph, int node)
    {
        var point = graph.Nodes[node].Point;
        return new Vector2((float)point.x, (float)point.y);
    }

    private static void RefineCenter(List<Vector4> data, int header, Vector2 sample,
        ref Vector2 center, ref float depthSquared)
    {
        float distance = DistanceSquared(data, header, sample);
        if (distance > depthSquared)
        {
            center = sample;
            depthSquared = distance;
        }
    }

    private static float DistanceSquared(List<Vector4> data, int header, Vector2 point)
    {
        int node = header + 2;
        int end = (int)data[header + 1].x;
        float best = float.PositiveInfinity;
        while (node < end)
        {
            int control = (int)data[node++].x;
            if (control > 0)
            {
                Vector4 bounds = data[node++];
                Vector2 delta = new Vector2(Mathf.Max(0f, Mathf.Max(bounds.x - point.x, point.x - bounds.z)),
                    Mathf.Max(0f, Mathf.Max(bounds.y - point.y, point.y - bounds.w)));
                if (delta.sqrMagnitude >= best)
                    node = control;
                continue;
            }

            for (int i = 0; i < -control; i++)
            {
                Vector4 endpoints = data[node++];
                Vector2 relative = point - new Vector2(endpoints.x, endpoints.y);
                Vector2 edge = new Vector2(endpoints.z - endpoints.x, endpoints.w - endpoints.y);
                float t = Mathf.Clamp01(Vector2.Dot(relative, edge) / Mathf.Max(edge.sqrMagnitude, 1e-30f));
                best = Mathf.Min(best, (relative - t * edge).sqrMagnitude);
            }
        }
        return best;
    }

    internal static Texture2D CreateTexture(List<Vector4> data)
    {
        int height = (data.Count + TextureWidth - 1) / TextureWidth;
        if (height == 0 || height > SystemInfo.maxTextureSize)
            return null;

        var texture = new Texture2D(TextureWidth, height, TextureFormat.RGBAFloat, false, true)
        {
            name = "Cut Boundary Data",
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        try
        {
            var pixels = texture.GetRawTextureData<Vector4>();
            for (int i = 0; i < data.Count; i++)
                pixels[i] = data[i];
            texture.Apply(false, true);
            return texture;
        }
        catch
        {
            if (Application.isPlaying)
                Object.Destroy(texture);
            else
                Object.DestroyImmediate(texture);
            throw;
        }
    }
}
