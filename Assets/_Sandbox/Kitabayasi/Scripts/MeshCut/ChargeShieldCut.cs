using System;
using System.Collections.Generic;
using UnityEngine;

// The two existing death transforms share one mesh coordinate system.
internal sealed class ChargeShieldCut
{
    private readonly Mesh source;
    private readonly MeshFilter first, second;
    private readonly Mesh bakedA, bakedB;
    private readonly BoxCollider boxA, boxB;
    private readonly MeshRenderer rendererA;
    private readonly Material[] splitMaterials, intactMaterials;
    private Mesh runtimeA, runtimeB;

    internal ChargeShieldCut(Mesh source, MeshFilter a, MeshFilter b)
    {
        this.source = source;
        first = a;
        second = b;
        bakedA = a.sharedMesh;
        bakedB = b.sharedMesh;
        boxA = a.GetComponent<BoxCollider>();
        boxB = b.GetComponent<BoxCollider>();
        rendererA = a.GetComponent<MeshRenderer>();
        splitMaterials = rendererA.sharedMaterials;
        intactMaterials = new[] { rendererA.sharedMaterial };
    }

    private static void SetPiece(MeshFilter filter, BoxCollider box, Mesh mesh)
    {
        if (!filter) return;
        filter.sharedMesh = mesh;
        if (!box) return;
        if (!mesh) { box.enabled = false; return; }
        box.center = mesh.bounds.center;
        box.size = mesh.bounds.size;
    }

    internal void Reset()
    {
        SetPiece(first, boxA, source);
        SetPiece(second, boxB, null);
        if (rendererA) rendererA.sharedMaterials = intactMaterials;
        if (boxA) boxA.enabled = false;
        if (runtimeA) UnityEngine.Object.Destroy(runtimeA);
        if (runtimeB) UnityEngine.Object.Destroy(runtimeB);
        runtimeA = runtimeB = null;
    }

    internal void UseBakedPieces()
    {
        SetPiece(first, boxA, bakedA);
        SetPiece(second, boxB, bakedB);
        rendererA.sharedMaterials = splitMaterials;
    }

    internal bool HasSecondPiece => second && second.sharedMesh;

    // Decorative shield shells may share seams. Fill spans of the projected
    // cross section without requiring a closed manifold per source triangle.
    internal static void FillSection(List<MeshPlaneSplitter.CutSegment> segments,
        MeshPlaneSplitter.PieceMeshBuilder positive, MeshPlaneSplitter.PieceMeshBuilder negative,
        Vector3 normal, Vector3 u, Vector3 v, int subMesh, int nextId)
    {
        using var heightsLease = EnemyCutListPool<float>.Get(out var heights);
        using var edgesLease = EnemyCutListPool<(float low, float high, Vector3 a, Vector3 b)>.Get(out var edges);
        using var spansLease = EnemyCutListPool<(float x, Vector3 a, Vector3 b)>.Get(out var spans);
        foreach (var segment in segments)
        {
            var a = segment.First;
            var b = segment.Second;
            float low = Vector3.Dot(a, v), high = Vector3.Dot(b, v);
            if (low == high) continue;
            if (low > high)
            {
                (low, high) = (high, low);
                (a, b) = (b, a);
            }
            heights.Add(low);
            heights.Add(high);
            edges.Add((low, high, a, b));
        }
        heights.Sort();
        edges.Sort((a, b) => a.low.CompareTo(b.low));
        int start = 0;
        for (int i = 1; i < heights.Count; i++)
        {
            float bottom = heights[i - 1], top = heights[i];
            if (top - bottom < 1e-9f) continue;
            spans.Clear();
            while (start < edges.Count && edges[start].high <= bottom) start++;
            for (int j = start; j < edges.Count && edges[j].low <= bottom; j++)
            {
                var edge = edges[j];
                if (edge.high <= bottom) continue;
                float dy = edge.high - edge.low;
                var a = Vector3.Lerp(edge.a, edge.b, (bottom - edge.low) / dy);
                var b = Vector3.Lerp(edge.a, edge.b, (top - edge.low) / dy);
                spans.Add((Vector3.Dot(a + b, u), a, b));
            }
            spans.Sort((a, b) => a.x.CompareTo(b.x));
            for (int j = 1; j < spans.Count; j += 2)
            {
                var left = spans[j - 1];
                var right = spans[j];
                Add(left.a, right.a, right.b);
                Add(left.a, right.b, left.b);
            }
        }

        void Add(Vector3 a, Vector3 b, Vector3 c)
        {
            if (Vector3.Cross(b - a, c - a).sqrMagnitude < 1e-30f) return;
            MeshPlaneSplitter.AddCapTriangle(positive, subMesh, a, b, c, nextId, nextId+1, nextId+2, -normal, u, v, 1f);
            MeshPlaneSplitter.AddCapTriangle(negative, subMesh, a, b, c, nextId, nextId+1, nextId+2, normal, u, v, 1f);
            nextId += 3;
        }
    }

    internal void Split(Plane bodyPlane, Matrix4x4 worldToBody)
    {
        if (!first || !second || !source) return;
        try
        {
            // Pull the plane equation back through the full nonuniform transform.
            var matrix = worldToBody * first.transform.localToWorldMatrix;
            var n = bodyPlane.normal;
            Vector4 equation = matrix.transpose * new Vector4(n.x, n.y, n.z, bodyPlane.distance);
            Vector3 normal = new Vector3(equation.x, equation.y, equation.z);
            float length = normal.magnitude;
            if (length < 1e-8f) return;
            var plane = new Plane(normal / length, equation.w / length);
            var bounds = source.bounds;
            var e = bounds.extents;
            var axis = plane.normal;
            float radius = Mathf.Abs(axis.x)*e.x + Mathf.Abs(axis.y)*e.y + Mathf.Abs(axis.z)*e.z;
            if (Mathf.Abs(plane.GetDistanceToPoint(bounds.center)) >= radius) return;

            if (!new MeshPlaneSplitter { UseShieldSection = true }.TrySplit(source, plane, 1f, out runtimeA, out runtimeB, out string reason))
            {
                if (Debug.isDebugBuild) Debug.LogWarning("Charge shield kept intact: " + reason, first);
                Reset();
                return;
            }
            SetPiece(first, boxA, runtimeA);
            SetPiece(second, boxB, runtimeB);
            rendererA.sharedMaterials = splitMaterials;
        }
        catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
        {
            Reset();
            Debug.LogException(exception, first);
        }
    }
}
