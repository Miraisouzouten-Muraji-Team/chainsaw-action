using System;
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
    private const int MaxExactTexelIndex = 1 << 24;

    internal readonly struct CapRegionSource
    {
        internal readonly CutBoundaryPlanarGraph Graph;
        internal readonly List<int> Triangles;
        internal readonly int[] TriangleRegions;
        internal readonly Dictionary<long, (int Count, int Balance, int FirstCorner, int SecondCorner)> Incidences;
        internal readonly int FirstRegion, NextRegion;

        internal CapRegionSource(CutBoundaryPlanarGraph graph, List<int> triangles, int[] triangleRegions,
            Dictionary<long, (int Count, int Balance, int FirstCorner, int SecondCorner)> incidences,
            int firstRegion, int nextRegion)
        {
            Graph = graph;
            Triangles = triangles;
            TriangleRegions = triangleRegions;
            Incidences = incidences;
            FirstRegion = firstRegion;
            NextRegion = nextRegion;
        }
    }

    private struct Region
    {
        public int Count, Start, Written;
        public Vector2 Center;
        public float TriangleRadius;
    }

    internal static void Build(List<CapRegionSource> sources, List<Vector4> data)
    {
        if (sources.Count == 0)
            return;

        // 各領域の2テクセルを先に確保する。UV1の領域番号は木のサイズに依存しない。
        try
        {
            int headerCount = checked(1 + 2 * (sources[sources.Count - 1].NextRegion - 1));
            int edgeCount = 0;
            foreach (var source in sources)
                edgeCount = checked(edgeCount + source.Graph.Edges.Count);
            // 分岐は必ず2子を持つので、葉・分岐・ヘッダーの合計は 1 + E + 3L テクセル。
            int minimumLeafCount = checked((edgeCount + EdgesPerLeaf - 1) / EdgesPerLeaf);
            int minimumCount = Mathf.Max(checked(headerCount + edgeCount), checked(1 + edgeCount + 3 * minimumLeafCount));
            int texelLimit = Mathf.Min(SystemInfo.maxTextureSize, MaxExactTexelIndex / TextureWidth) * TextureWidth;
            if (minimumCount > texelLimit)
                return;

            if (data.Capacity < minimumCount)
                data.Capacity = Mathf.Min(Mathf.NextPowerOfTwo(minimumCount), texelLimit);
            for (int i = 0; i < headerCount; i++)
                data.Add(default);

            foreach (var source in sources)
            {
                AppendRegions(source, data);
                if (data.Count > texelLimit)
                {
                    data.Clear();
                    return;
                }
            }
        }
        catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
        {
            // 表示用データの失敗は、確定済みのジオメトリ分割へ伝播させない。
            data.Clear();
            Debug.LogException(exception);
        }
    }

    private static void AppendRegions(CapRegionSource source, List<Vector4> data)
    {
        CutBoundaryPlanarGraph graph = source.Graph;
        List<int> triangles = source.Triangles;
        int triangleCount = triangles.Count / 3;
        int regionCount = source.NextRegion - source.FirstRegion;
        Region[] regions = ArrayPool<Region>.Shared.Rent(regionCount);
        Vector4[] segments = null;
        try
        {
            segments = ArrayPool<Vector4>.Shared.Rent(graph.Edges.Count);
            Array.Clear(regions, 0, regionCount);
            foreach (var edge in graph.Edges)
                regions[Owner(edge)].Count++;

            int offset = 0;
            for (int i = 0; i < regionCount; i++)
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
                ref Region region = ref regions[source.TriangleRegions[i] - source.FirstRegion];
                Vector2 a = ProjectedPoint(graph, triangles[i * 3]);
                Vector2 b = ProjectedPoint(graph, triangles[i * 3 + 1]);
                Vector2 c = ProjectedPoint(graph, triangles[i * 3 + 2]);
                ConsiderCenterTriangle(a, b, c, ref region.Center, ref region.TriangleRadius);
            }

            // 根ごとに独立した木を持つ。同じ3D表面に属する複数の島も別の温度分布を持てる。
            for (int i = 0; i < regionCount; i++)
            {
                ref Region region = ref regions[i];
                if (region.Count == 0)
                    throw new InvalidOperationException("切断面の発光領域に境界がありません。");

                AppendRegion(segments, region.Start, region.Count, region.Center, source.FirstRegion + i, data);
            }
        }
        finally
        {
            if (segments != null)
                ArrayPool<Vector4>.Shared.Return(segments);
            ArrayPool<Region>.Shared.Return(regions);
        }

        int Owner(CutBoundaryPlanarGraph.Edge edge) =>
            source.TriangleRegions[source.Incidences[CutPieceBoundaryUpdater.EdgeKey(edge.A, edge.B)].FirstCorner / 3]
            - source.FirstRegion;
    }

    internal static void ConsiderCenterTriangle(Vector2 a, Vector2 b, Vector2 c,
        ref Vector2 center, ref float triangleRadius)
    {
        float sideA = Vector2.Distance(b, c);
        float sideB = Vector2.Distance(c, a);
        float sideC = Vector2.Distance(a, b);
        float perimeter = sideA + sideB + sideC;
        float radius = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x)) / perimeter;
        if (radius > triangleRadius)
        {
            center = (sideA * a + sideB * b + sideC * c) / perimeter;
            triangleRadius = radius;
        }
    }

    internal static void AppendRegion(Vector4[] segments, int start, int count, Vector2 center,
        int region, List<Vector4> data)
    {
        int header = 2 * region - 1;
        int treeStart = data.Count;
        BuildTree(segments, start, start + count, data, out Vector2 min, out Vector2 max);
        int treeEnd = data.Count;
        data[header + 1] = new Vector4(treeStart, treeEnd, 0f, 0f);

        float depthSquared = DistanceSquared(data, treeStart, treeEnd, center);
        for (int step = 0; step < 2; step++)
        {
            Vector2 sampleOrigin = center;
            float radius = Mathf.Sqrt(depthSquared) * 0.5f;
            RefineCenter(data, treeStart, treeEnd, sampleOrigin + Vector2.right * radius, ref center, ref depthSquared);
            RefineCenter(data, treeStart, treeEnd, sampleOrigin - Vector2.right * radius, ref center, ref depthSquared);
            RefineCenter(data, treeStart, treeEnd, sampleOrigin + Vector2.up * radius, ref center, ref depthSquared);
            RefineCenter(data, treeStart, treeEnd, sampleOrigin - Vector2.up * radius, ref center, ref depthSquared);
        }

        float extent = Mathf.Max(max.x - min.x, max.y - min.y);
        data[header] = new Vector4(center.x, center.y,
            1f / Mathf.Max(Mathf.Sqrt(depthSquared), 1e-12f),
            1f / Mathf.Max(extent, 1e-12f));
    }

    // 領域ヘッダーに探索の開始・終了索引を持つ。分岐は境界箱とスキップ先、葉は線分を格納する。
    // 深さ優先順に並べることで、フラグメント側に探索スタックを持たせずに済む。
    private static void BuildTree(Vector4[] segments, int start, int end, List<Vector4> data,
        out Vector2 minimum, out Vector2 maximum, bool needLeafBounds = true)
    {
        int count = end - start;
        minimum = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        maximum = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        // 境界箱を出力しない葉は、格納する際の線分読み取りだけで済む。
        if (needLeafBounds || count > EdgesPerLeaf)
        {
            for (int i = start; i < end; i++)
            {
                Vector4 segment = segments[i];
                minimum.x = Mathf.Min(minimum.x, Mathf.Min(segment.x, segment.z));
                minimum.y = Mathf.Min(minimum.y, Mathf.Min(segment.y, segment.w));
                maximum.x = Mathf.Max(maximum.x, Mathf.Max(segment.x, segment.z));
                maximum.y = Mathf.Max(maximum.y, Mathf.Max(segment.y, segment.w));
            }
        }

        int node = data.Count;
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
        BuildTree(segments, start, middle, data, out _, out _, false);
        BuildTree(segments, middle, end, data, out _, out _, false);
        data[node] = new Vector4(data.Count, 0f, 0f, 0f);
    }

    private static Vector2 ProjectedPoint(CutBoundaryPlanarGraph graph, int node)
    {
        var point = graph.Nodes[node].Point;
        return new Vector2((float)point.x, (float)point.y);
    }

    private static void RefineCenter(List<Vector4> data, int treeStart, int treeEnd, Vector2 sample,
        ref Vector2 center, ref float depthSquared)
    {
        float distance = DistanceSquared(data, treeStart, treeEnd, sample);
        if (distance > depthSquared)
        {
            center = sample;
            depthSquared = distance;
        }
    }

    private static float DistanceSquared(List<Vector4> data, int node, int end, Vector2 point)
    {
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

    private static int GetTextureSizeLimit(bool forAsset) =>
        forAsset && SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null
            ? 16384
            : SystemInfo.maxTextureSize;

    internal static Texture2D CreateTexture(List<Vector4> data, bool forAsset = false)
    {
        int height = (data.Count + TextureWidth - 1) / TextureWidth;
        if (height == 0 || height > GetTextureSizeLimit(forAsset) ||
            (forAsset && data.Count > MaxExactTexelIndex))
            return null;

        // 1行に収まる場合は、固定の256列アドレスでも同じ座標になる。
        int width = height == 1 ? Mathf.NextPowerOfTwo(data.Count) : TextureWidth;
        Texture2D texture = null;
        try
        {
            texture = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true);
            texture.name = "Cut Boundary Data";
            texture.filterMode = FilterMode.Point;
            texture.wrapMode = TextureWrapMode.Clamp;
            var pixels = texture.GetRawTextureData<Vector4>();
            for (int i = 0; i < data.Count; i++)
                pixels[i] = data[i];
            texture.Apply(false, !forAsset);
            return texture;
        }
        catch (Exception exception)
        {
            if (texture != null)
            {
                if (Application.isPlaying)
                    UnityEngine.Object.Destroy(texture);
                else
                    UnityEngine.Object.DestroyImmediate(texture);
            }
            if (!EnemyDeathException.IsRecoverable(exception))
                throw;
            Debug.LogException(exception);
            return null;
        }
    }

    internal static void SetBoundaryProperties(MaterialPropertyBlock properties, Texture texture)
    {
        properties.SetTexture(BoundaryTextureId, texture);
        properties.SetFloat(HasBoundaryDataId, 1f);
    }
}
