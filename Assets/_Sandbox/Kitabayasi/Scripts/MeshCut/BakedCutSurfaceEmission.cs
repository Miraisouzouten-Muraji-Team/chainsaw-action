#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>最終Piece上で残った断面の連結領域から、発光用の境界をベイクする。</summary>
internal sealed class BakedCutSurfaceEmission
{
    private sealed class Region
    {
        public readonly List<Vector4> Boundary = new List<Vector4>();
        public readonly int Id;
        public Vector2 Center;
        public float TriangleRadius;

        public Region(int id) => Id = id;
    }

    private readonly List<Region> regions = new List<Region>();

    internal void AddPiece(Mesh mesh, int cutSubMesh, IReadOnlyList<int> connectivity)
    {
        if (mesh.subMeshCount == cutSubMesh)
            return;
        if (mesh.subMeshCount != cutSubMesh + 1)
            throw new InvalidOperationException($"{mesh.name}: 断面用SubMeshの構成が不正です。");

        var uv = new List<Vector3>();
        mesh.GetUVs(1, uv);
        int[] triangles = mesh.GetTriangles(cutSubMesh);
        if (uv.Count != mesh.vertexCount || triangles.Length == 0)
            throw new InvalidOperationException($"{mesh.name}: 断面用の頂点データがありません。");

        // 以前の領域番号は切断面の座標系を区別するために使う。
        // 再切断で分かれた島は、実際に辺を共有する三角形だけを同じ新領域にする。
        var edges = new Dictionary<(int PlaneRegion, long Edge), (int Corner, bool Internal)>();
        int[] parents = new int[triangles.Length / 3];
        for (int face = 0; face < parents.Length; face++)
            parents[face] = face;

        for (int corner = 0; corner < triangles.Length; corner++)
        {
            int a = triangles[corner], b = triangles[NextCorner(corner)];
            float previousRegion = uv[a].z;
            int first = connectivity[a], second = connectivity[b];
            if (previousRegion < 1f || previousRegion != (int)previousRegion ||
                uv[b].z != previousRegion || first == second ||
                !float.IsFinite(uv[a].x) || !float.IsFinite(uv[a].y))
                throw new InvalidOperationException($"{mesh.name}: 断面の投影座標または領域番号が不正です。");

            var key = ((int)previousRegion, CutPieceBoundaryUpdater.EdgeKey(first, second));
            if (!edges.TryGetValue(key, out var edge))
            {
                edges.Add(key, (corner, false));
                continue;
            }
            if (edge.Internal || connectivity[triangles[edge.Corner]] != second)
                throw new InvalidOperationException($"{mesh.name}: 断面の辺に方向不一致または重複があります。");
            parents[Find(parents, corner / 3)] = Find(parents, edge.Corner / 3);
            edges[key] = (edge.Corner, true);
        }

        var byRoot = new Dictionary<int, Region>();
        var regionByVertex = new int[mesh.vertexCount];
        for (int face = 0; face < parents.Length; face++)
        {
            int root = Find(parents, face);
            if (!byRoot.TryGetValue(root, out Region region))
            {
                region = new Region(regions.Count + 1);
                byRoot.Add(root, region);
                regions.Add(region);
            }
            int a = triangles[face * 3], b = triangles[face * 3 + 1], c = triangles[face * 3 + 2];
            CutSurfaceEmissionData.ConsiderCenterTriangle(uv[a], uv[b], uv[c],
                ref region.Center, ref region.TriangleRadius);
            AssignRegion(a, region.Id);
            AssignRegion(b, region.Id);
            AssignRegion(c, region.Id);
        }

        foreach (var edge in edges.Values)
        {
            if (edge.Internal)
                continue;
            Region region = byRoot[Find(parents, edge.Corner / 3)];
            Vector3 a = uv[triangles[edge.Corner]], b = uv[triangles[NextCorner(edge.Corner)]];
            region.Boundary.Add(new Vector4(a.x, a.y, b.x, b.y));
        }

        for (int index = 0; index < uv.Count; index++)
        {
            Vector3 coordinate = uv[index];
            coordinate.z = regionByVertex[index];
            uv[index] = coordinate;
        }
        mesh.SetUVs(1, uv);

        void AssignRegion(int vertex, int region)
        {
            if (regionByVertex[vertex] != 0 && regionByVertex[vertex] != region)
                throw new InvalidOperationException($"{mesh.name}: 連結していない断面が頂点を共有しています。");
            regionByVertex[vertex] = region;
        }
    }

    internal Texture2D BuildTexture()
    {
        if (regions.Count == 0)
            return null;

        int headerCount = checked(1 + regions.Count * 2);
        var texels = new List<Vector4>(new Vector4[headerCount]);
        foreach (Region region in regions)
        {
            if (region.Boundary.Count < 3 || region.TriangleRadius <= 0f)
                throw new InvalidOperationException($"発光領域 {region.Id} に有効な輪郭がありません。");
            var boundary = region.Boundary.ToArray();
            CutSurfaceEmissionData.AppendRegion(boundary, 0, boundary.Length, region.Center, region.Id, texels);
        }

        return CutSurfaceEmissionData.CreateTexture(texels, forAsset: true)
            ?? throw new InvalidOperationException("切断面の境界テクスチャを生成できませんでした。");
    }

    private static int NextCorner(int corner) => corner - corner % 3 + (corner + 1) % 3;

    private static int Find(int[] parents, int face)
    {
        while (parents[face] != face)
        {
            parents[face] = parents[parents[face]];
            face = parents[face];
        }
        return face;
    }
}
#endif
