using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Project.InGame.Boss
{
    /// <summary>開いた盾の外殻を切断平面で分け、元のサブメッシュと描画属性を引き継ぐ。</summary>
    internal static class BossShieldMeshSplit
    {
        internal static bool TrySplit(Mesh source, Plane plane, out Mesh positiveMesh, out Mesh negativeMesh)
        {
            positiveMesh = null;
            negativeMesh = null;
            if (!source.isReadable || plane.normal.sqrMagnitude < 0.001f)
                return false;

            Vector3[] positions = source.vertices;
            Vector3[] normals = source.normals;
            Vector4[] tangents = source.tangents;
            Vector2[] uvs = source.uv;
            Color[] colors = source.colors;
            var vertices = new Vertex[positions.Length];
            var distances = new float[positions.Length];
            float epsilon = Mathf.Max(source.bounds.size.magnitude * 0.000001f, 0.000001f);
            bool hasPositive = false;
            bool hasNegative = false;
            for (int index = 0; index < positions.Length; index++)
            {
                vertices[index] = new Vertex(positions[index],
                    normals.Length > 0 ? normals[index] : Vector3.zero,
                    tangents.Length > 0 ? tangents[index] : Vector4.zero,
                    uvs.Length > 0 ? uvs[index] : Vector2.zero,
                    colors.Length > 0 ? colors[index] : Color.white);
                float distance = plane.GetDistanceToPoint(positions[index]);
                distances[index] = Mathf.Abs(distance) <= epsilon ? 0f : distance;
                hasPositive |= distance > epsilon;
                hasNegative |= distance < -epsilon;
            }
            if (!hasPositive || !hasNegative)
                return false;

            var positive = new PieceBuilder(positions.Length, source.subMeshCount);
            var negative = new PieceBuilder(positions.Length, source.subMeshCount);
            var triangles = new List<int>();
            for (int subMesh = 0; subMesh < source.subMeshCount; subMesh++)
            {
                if (source.GetTopology(subMesh) != MeshTopology.Triangles)
                    return false;

                source.GetTriangles(triangles, subMesh);
                for (int index = 0; index < triangles.Count; index += 3)
                {
                    int a = triangles[index];
                    int b = triangles[index + 1];
                    int c = triangles[index + 2];
                    positive.AddTriangle(vertices, distances, a, b, c, subMesh, 1f);
                    if (distances[a] != 0f || distances[b] != 0f || distances[c] != 0f)
                        negative.AddTriangle(vertices, distances, a, b, c, subMesh, -1f);
                }
            }

            if (!positive.HasTriangles || !negative.HasTriangles)
                return false;

            positiveMesh = positive.Build(source.name + "_Positive", normals.Length > 0,
                tangents.Length > 0, uvs.Length > 0, colors.Length > 0);
            negativeMesh = negative.Build(source.name + "_Negative", normals.Length > 0,
                tangents.Length > 0, uvs.Length > 0, colors.Length > 0);
            return true;
        }

        private readonly struct Vertex
        {
            internal readonly Vector3 Position;
            internal readonly Vector3 Normal;
            internal readonly Vector4 Tangent;
            internal readonly Vector2 Uv;
            internal readonly Color Color;

            internal Vertex(Vector3 position, Vector3 normal, Vector4 tangent, Vector2 uv, Color color)
            {
                Position = position;
                Normal = normal;
                Tangent = tangent;
                Uv = uv;
                Color = color;
            }

            internal static Vertex Interpolate(Vertex start, Vertex end, float t)
            {
                Vector3 tangent = Vector3.LerpUnclamped(start.Tangent, end.Tangent, t).normalized;
                return new Vertex(Vector3.LerpUnclamped(start.Position, end.Position, t),
                    Vector3.LerpUnclamped(start.Normal, end.Normal, t).normalized,
                    new Vector4(tangent.x, tangent.y, tangent.z, t < 0.5f ? start.Tangent.w : end.Tangent.w),
                    Vector2.LerpUnclamped(start.Uv, end.Uv, t), UnityEngine.Color.LerpUnclamped(start.Color, end.Color, t));
            }
        }

        private sealed class PieceBuilder
        {
            private readonly List<Vector3> positions = new();
            private readonly List<Vector3> normals = new();
            private readonly List<Vector4> tangents = new();
            private readonly List<Vector2> uvs = new();
            private readonly List<Color> colors = new();
            private readonly List<int>[] triangles;
            private readonly int[] sourceIndices;
            private readonly int[] polygon = new int[4];

            internal bool HasTriangles { get; private set; }

            internal PieceBuilder(int vertexCount, int subMeshCount)
            {
                sourceIndices = new int[vertexCount];
                Array.Fill(sourceIndices, -1);
                triangles = new List<int>[subMeshCount];
                for (int index = 0; index < subMeshCount; index++)
                    triangles[index] = new List<int>();
            }

            internal void AddTriangle(Vertex[] vertices, float[] distances, int a, int b, int c, int subMesh, float side)
            {
                int count = 0;
                AppendEdge(vertices, distances, c, a, side, ref count);
                AppendEdge(vertices, distances, a, b, side, ref count);
                AppendEdge(vertices, distances, b, c, side, ref count);
                for (int index = 1; index + 1 < count; index++)
                {
                    triangles[subMesh].Add(polygon[0]);
                    triangles[subMesh].Add(polygon[index]);
                    triangles[subMesh].Add(polygon[index + 1]);
                    HasTriangles = true;
                }
            }

            private void AppendEdge(Vertex[] vertices, float[] distances, int start, int end, float side, ref int count)
            {
                float startDistance = distances[start] * side;
                float endDistance = distances[end] * side;
                if ((startDistance < 0f && endDistance > 0f) || (startDistance > 0f && endDistance < 0f))
                {
                    float t = startDistance / (startDistance - endDistance);
                    polygon[count++] = AddVertex(Vertex.Interpolate(vertices[start], vertices[end], t));
                }

                if (endDistance >= 0f)
                {
                    if (sourceIndices[end] < 0)
                        sourceIndices[end] = AddVertex(vertices[end]);
                    polygon[count++] = sourceIndices[end];
                }
            }

            private int AddVertex(Vertex vertex)
            {
                int index = positions.Count;
                positions.Add(vertex.Position);
                normals.Add(vertex.Normal);
                tangents.Add(vertex.Tangent);
                uvs.Add(vertex.Uv);
                colors.Add(vertex.Color);
                return index;
            }

            internal Mesh Build(string name, bool hasNormals, bool hasTangents, bool hasUv, bool hasColors)
            {
                var mesh = new Mesh { name = name };
                if (positions.Count > ushort.MaxValue)
                    mesh.indexFormat = IndexFormat.UInt32;

                mesh.SetVertices(positions);
                mesh.subMeshCount = triangles.Length;
                for (int index = 0; index < triangles.Length; index++)
                    mesh.SetTriangles(triangles[index], index, false);
                if (hasNormals) mesh.SetNormals(normals);
                else mesh.RecalculateNormals();
                if (hasTangents) mesh.SetTangents(tangents);
                if (hasUv) mesh.SetUVs(0, uvs);
                if (hasColors) mesh.SetColors(colors);
                mesh.RecalculateBounds();
                return mesh;
            }
        }
    }
}
