using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public sealed partial class ChainsawMeshCutProcessor
{

    private static readonly Dictionary<Mesh, PreparedSourceData> preparedSources =
        new Dictionary<Mesh, PreparedSourceData>();
    private static readonly List<Mesh> expiredPreparedSources = new List<Mesh>();
    private static readonly Stack<Mesh> bakeMeshes = new();
    private static readonly ProfilerMarker BakeMarker = new("Enemy Mesh Cut.BakeMesh");

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod]
#endif
    private static void RegisterBakePoolCleanup()
    {
        ClearBakePool();
        Application.quitting -= ClearBakePool;
        Application.quitting += ClearBakePool;
#if UNITY_EDITOR
        UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= ClearBakePool;
        UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += ClearBakePool;
#endif
    }

    private static void ClearBakePool()
    {
        while (bakeMeshes.Count > 0) DestroyBakeMesh(bakeMeshes.Pop());
    }

    internal static Mesh RentBakeMesh() => bakeMeshes.Count > 0 ? bakeMeshes.Pop() : new Mesh
    {
        name = "Enemy Death Bake",
        hideFlags = HideFlags.HideAndDontSave
    };

    internal static void BakeSourceMesh(SkinnedMeshRenderer renderer, Mesh destination, bool recalculateBounds)
    {
        using var profile = BakeMarker.Auto();
        renderer.BakeMesh(destination, false);
        if (recalculateBounds) destination.RecalculateBounds();
    }

    internal static void ReturnBakeMesh(Mesh mesh)
    {
        if (mesh == null) return;
        if (bakeMeshes.Count < 4) bakeMeshes.Push(mesh);
        else DestroyBakeMesh(mesh);
    }

    private static void DestroyBakeMesh(Mesh mesh)
    {
        if (Application.isPlaying) UnityEngine.Object.Destroy(mesh);
        else UnityEngine.Object.DestroyImmediate(mesh);
    }

    private struct PreparedSourceData
    {
        public int VertexCount;
        public Bounds Bounds;
        public IndexFormat IndexFormat;
        public SubMeshDescriptor[] SubMeshes;
        public HashSet<int> SceneHandles;
#if UNITY_EDITOR
        public int DirtyCount;
#endif
        public List<Vector3> Vertices;
        public List<List<int>> Triangles;
        public int[] Connectivity;
        public int[][] SurfaceComponents;
        public int[] SkinnedConnectivity;
        public int[][] SkinnedSurfaceComponents;
        public (int Vertex, int Root)[] SkinnedSeams;
        public bool SkinnedConnectivityUnavailable;
        public TextAsset SkinnedConnectivityAsset;
        public bool[] ReferencedVertices;
        public TriangleBvh Bvh;
        public bool BvhUnavailable;
        public bool HasCutRangeBounds;
        public Matrix4x4 CutRangeMatrix;
        public Bounds CutRangeBounds;
    }

    // UnityのMeshには内容の変更番号がない。同じMeshを書き換える呼び出し元は
    // 頂点やIndexを書き換える前に無効化する。通常のPrefab入力は読み取り専用。
    public static void InvalidateSourceMesh(Mesh sourceMesh)
    {
        if (!ReferenceEquals(sourceMesh, null))
            preparedSources.Remove(sourceMesh);
    }

    internal static void PrepareSourceMesh(
        Mesh sourceMesh, SkinnedMeshRenderer skinnedRenderer, Scene scene,
        bool prebuildConnectivity, bool useTriangleBvh,
        TextAsset preparedSourceAsset = null, Mesh bakedMesh = null)
    {
        if (sourceMesh == null || sourceMesh.vertexCount == 0 || sourceMesh.subMeshCount == 0)
            return;

        bool fixedGeometry = skinnedRenderer == null;
        if (fixedGeometry && !sourceMesh.isReadable)
            return;

        if (!prebuildConnectivity && !useTriangleBvh)
        {
            ReserveNormalSourceScratch(sourceMesh, !fixedGeometry);
            return;
        }

        bool found = TryGetPreparedSource(sourceMesh, out PreparedSourceData prepared);
        if (found)
            prepared.SceneHandles.Add(scene.handle);
        bool buildFixedConnectivity = prebuildConnectivity && fixedGeometry && prepared.Connectivity == null;
        bool buildSkinnedConnectivity = prebuildConnectivity && !fixedGeometry && prepared.SkinnedConnectivity == null &&
            (!prepared.SkinnedConnectivityUnavailable ||
             !sourceMesh.isReadable && preparedSourceAsset != null &&
             prepared.SkinnedConnectivityAsset != preparedSourceAsset);
        bool buildBvh = useTriangleBvh && prepared.Bvh.Nodes == null && !prepared.BvhUnavailable;
        bool retainGeometry = fixedGeometry && prepared.Vertices == null;
        if (!buildFixedConnectivity && !buildSkinnedConnectivity && !buildBvh && !retainGeometry)
            return;

        Mesh sampleMesh = sourceMesh;
        Mesh temporaryBake = null;
        try
        {
            if (!sourceMesh.isReadable && (buildBvh || buildSkinnedConnectivity && preparedSourceAsset != null))
            {
                // 元Meshが非ReadableならBakeでIndexを照合する。姿勢で変わる位置は接続データの照合には使わない。
                if (bakedMesh == null)
                {
                    temporaryBake = RentBakeMesh();
                    BakeSourceMesh(skinnedRenderer, temporaryBake, recalculateBounds: false);
                }
                sampleMesh = bakedMesh != null ? bakedMesh : temporaryBake;
            }

            if (!found)
            {
                prepared.VertexCount = sourceMesh.vertexCount;
                prepared.Bounds = sourceMesh.bounds;
                prepared.IndexFormat = sourceMesh.indexFormat;
                prepared.SubMeshes = new SubMeshDescriptor[sourceMesh.subMeshCount];
                for (int sub = 0; sub < prepared.SubMeshes.Length; sub++)
                    prepared.SubMeshes[sub] = sourceMesh.GetSubMesh(sub);
                prepared.SceneHandles = new HashSet<int> { scene.handle };
#if UNITY_EDITOR
                prepared.DirtyCount = UnityEditor.EditorUtility.GetDirtyCount(sourceMesh);
#endif
            }

            List<Vector3> vertices = prepared.Vertices;
            List<List<int>> triangles = prepared.Triangles;
            if (vertices == null && sampleMesh.isReadable)
            {
                vertices = new List<Vector3>(sampleMesh.vertexCount);
                sampleMesh.GetVertices(vertices);
                if (vertices.Count != sampleMesh.vertexCount ||
                    !TryGetSourceTriangleIndices(sampleMesh, vertices.Count, out triangles, out _, usePool: false))
                    return;
            }

            if (fixedGeometry)
            {
                prepared.Vertices = vertices;
                prepared.Triangles = triangles;
            }

            int[] bakedConnectivity = null;
            int[][] bakedComponents = null;
            TriangleBvh bakedBvh = default;
            bool hasBakedSource = preparedSourceAsset != null &&
                (buildFixedConnectivity || buildSkinnedConnectivity || buildBvh) &&
                TryReadBakedSource(sourceMesh, !fixedGeometry,
                    preparedSourceAsset.GetData<byte>().AsReadOnlySpan(), vertices, triangles,
                    out bakedConnectivity, out bakedComponents, out bakedBvh);

            if (buildFixedConnectivity)
            {
                prepared.Connectivity = bakedConnectivity ??
                    MeshConnectedComponentSplitter.BuildConnectedVertexIds(vertices, prepared.Bounds);
                prepared.SurfaceComponents = bakedComponents ?? MeshPlaneSplitter.BuildSourceSurfaceComponents(
                    sourceMesh, triangles.Count, triangles, prepared.Connectivity);
            }
            if (buildSkinnedConnectivity)
            {
                prepared.SkinnedConnectivityAsset = preparedSourceAsset;
                prepared.SkinnedConnectivity = null;
                prepared.SkinnedSurfaceComponents = null;
                prepared.SkinnedSeams = null;
                int[] ids = bakedConnectivity ?? (sourceMesh.isReadable
                    ? BuildSkinnedConnectivity(sourceMesh, vertices, triangles)
                    : ReadSkinnedConnectivity(sourceMesh, preparedSourceAsset, triangles));
                prepared.SkinnedConnectivityUnavailable = ids == null;
                if (ids != null)
                {
                    prepared.Triangles = triangles;
                    prepared.SkinnedConnectivity = ids;
                    prepared.SkinnedSurfaceComponents = bakedComponents ?? MeshPlaneSplitter.BuildSourceSurfaceComponents(
                        sourceMesh, triangles.Count, triangles, ids);
                    int seamCount = 0;
                    for (int vertex = 0; vertex < ids.Length; vertex++)
                        if (ids[vertex] != vertex) seamCount++;
                    var seams = new (int, int)[seamCount];
                    for (int vertex = 0, seam = 0; vertex < ids.Length; vertex++)
                        if (ids[vertex] != vertex) seams[seam++] = (vertex, ids[vertex]);
                    prepared.SkinnedSeams = seams;
                }
            }

            if (buildBvh)
            {
                prepared.Bvh = hasBakedSource ? bakedBvh : BuildTriangleBvh(vertices, triangles, fixedGeometry);
                prepared.BvhUnavailable = prepared.Bvh.Nodes == null;
            }

            // 同じMeshを両Renderer方式で使う場合、スキン用に作った木へ固定用の境界を追加する。
            if (fixedGeometry && prepared.Bvh.Nodes != null && prepared.Bvh.Bounds == null &&
                MatchesBvhTriangles(prepared.Bvh, triangles))
            {
                prepared.Bvh.Bounds = new BvhBounds[prepared.Bvh.Nodes.Length];
                UpdateBvhBounds(prepared.Bvh, vertices, prepared.Bvh.Bounds);
            }

            if (prepared.Bvh.Nodes != null && (prepared.ReferencedVertices == null || retainGeometry))
            {
                prepared.Triangles = triangles;
                prepared.ReferencedVertices = new bool[vertices.Count];
                foreach (List<int> sub in triangles)
                    foreach (int vertex in sub)
                        prepared.ReferencedVertices[vertex] = true;
            }

            if (buildBvh && !fixedGeometry && prepared.Bvh.Nodes != null)
            {
                ArrayPool<BvhBounds>.Shared.Return(ArrayPool<BvhBounds>.Shared.Rent(prepared.Bvh.Nodes.Length));
            }

            if (!found)
            {
                ReserveNormalSourceScratch(sourceMesh, !fixedGeometry);
                if (vertices != null)
                    WarmSourceValidationBuffers(vertices.Count, triangles);
            }
            preparedSources[sourceMesh] = prepared;
        }
        finally
        {
            ReturnBakeMesh(temporaryBake);
        }
    }

    private static bool CheckSkinnedSeams(PreparedSourceData prepared, List<Vector3> vertices,
        float tolerance)
    {
        float squaredTolerance = tolerance * tolerance;
        foreach (var seam in prepared.SkinnedSeams)
        {
            if (!((vertices[seam.Vertex] - vertices[seam.Root]).sqrMagnitude <= squaredTolerance))
                return false;
        }
        return true;
    }

    private static int[] BuildSkinnedConnectivity(Mesh mesh, List<Vector3> vertices, List<List<int>> triangles)
    {
        int count = vertices.Count;
        var ids = new int[count];
        var positionIds = new int[count];
        var byPosition = new Dictionary<Vector3, int>(count);
        for (int i = 0; i < count; i++)
        {
            ids[i] = i;
            if (!byPosition.TryGetValue(vertices[i], out int id))
                byPosition.Add(vertices[i], id = i);
            positionIds[i] = id;
        }

        // 真のindex共有はそのまま残す。重複頂点は幾何辺の入射がちょうど2面で、逆向きの
        // 対応辺がある場合だけ候補にする。点接触、重複面、重なった閉じた殻は接続しない。
        var edges = new Dictionary<(int, int), (int A, int B, int C, int D, int E, int F, int Count)>();
        foreach (var sub in triangles)
        {
            for (int offset = 0; offset < sub.Count; offset += 3)
            {
                int a = sub[offset], b = sub[offset + 1], c = sub[offset + 2];
                if (positionIds[a] == positionIds[b] || positionIds[b] == positionIds[c] ||
                    positionIds[c] == positionIds[a]) continue;
                Register(a, b, c);
                Register(b, c, a);
                Register(c, a, b);
            }
        }

        var pairs = new List<(int A, int B, int C, int D)>();
        foreach (var edge in edges.Values)
            if (edge.Count == 2 && positionIds[edge.A] == positionIds[edge.E] &&
                positionIds[edge.C] != positionIds[edge.F] && (edge.A != edge.E || edge.B != edge.D))
                pairs.Add((edge.A, edge.B, edge.D, edge.E));
        if (pairs.Count == 0) return ids;

        var weights = mesh.GetAllBoneWeights();
        var counts = mesh.GetBonesPerVertex();
        var offsets = new int[count + 1];
        if (counts.Length != 0 && counts.Length != count) return null;
        for (int i = 0; i < counts.Length; i++) offsets[i + 1] = offsets[i] + counts[i];
        if (offsets[count] != weights.Length) return null;
        pairs.RemoveAll(pair => !SameWeights(pair.A, pair.D) || !SameWeights(pair.B, pair.C));
        if (pairs.Count > 0 && mesh.blendShapeCount > 0)
        {
            var deltas = new Vector3[count];
            for (int shape = 0; shape < mesh.blendShapeCount && pairs.Count > 0; shape++)
            for (int frame = 0; frame < mesh.GetBlendShapeFrameCount(shape) && pairs.Count > 0; frame++)
            {
                mesh.GetBlendShapeFrameVertices(shape, frame, deltas, null, null);
                pairs.RemoveAll(pair => !deltas[pair.A].Equals(deltas[pair.D]) ||
                    !deltas[pair.B].Equals(deltas[pair.C]));
            }
        }
        foreach (var pair in pairs)
        {
            Join(pair.A, pair.D);
            Join(pair.B, pair.C);
        }
        for (int i = 0; i < count; i++) ids[i] = Root(i);
        return ids;

        void Register(int a, int b, int c)
        {
            int x = positionIds[a], y = positionIds[b];
            var key = x < y ? (x, y) : (y, x);
            if (!edges.TryGetValue(key, out var first))
                edges.Add(key, (a, b, c, 0, 0, 0, 1));
            else if (first.Count < 3)
                edges[key] = (first.A, first.B, first.C, a, b, c, first.Count + 1);
        }

        bool SameWeights(int a, int b)
        {
            // 同じMesh内の同じBone indexは同じBind Poseを参照する。順序も比較し、
            // Skin Qualityで影響数が制限された場合も同じ変形になる組だけを採用する。
            int first = offsets[a], second = offsets[b], length = offsets[a + 1] - first;
            if (length != offsets[b + 1] - second) return false;
            for (int i = 0; i < length; i++)
            {
                BoneWeight1 x = weights[first + i], y = weights[second + i];
                if (x.boneIndex != y.boneIndex || x.weight != y.weight) return false;
            }
            return true;
        }

        int Root(int vertex)
        {
            while (ids[vertex] != vertex)
            {
                ids[vertex] = ids[ids[vertex]];
                vertex = ids[vertex];
            }
            return vertex;
        }

        void Join(int a, int b)
        {
            a = Root(a);
            b = Root(b);
            ids[Math.Max(a, b)] = Math.Min(a, b);
        }
    }

    private const int SkinnedConnectivityFormat = 1;

    private static int[] ReadSkinnedConnectivity(Mesh mesh, TextAsset asset, List<List<int>> triangles)
    {
        if (asset == null || triangles == null) return null;
        var data = asset.GetData<byte>().AsReadOnlySpan();
        if (data.Length < sizeof(int) || System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data) != SkinnedConnectivityFormat)
            return null;
        byte[] bytes = asset.bytes;
        using var stream = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(stream);
        try
        {
            if (reader.ReadInt32() != SkinnedConnectivityFormat || reader.ReadInt32() != mesh.vertexCount ||
                reader.ReadUInt64() != GetTopologyFingerprint(triangles) || reader.ReadString() != mesh.name)
                return null;
            string dependency = reader.ReadString();
#if UNITY_EDITOR
            if (GetSourceDependency(mesh) != dependency)
                return null;
#endif
            if ((stream.Length - stream.Position) % (sizeof(int) * 2) != 0 ||
                stream.Length - stream.Position > (long)mesh.vertexCount * sizeof(int) * 2)
                return null;
            var welds = new SourceReader(bytes.AsSpan((int)stream.Position));
            return ReadWelds(ref welds, mesh.vertexCount, welds.Remaining / (2 * sizeof(int)));
        }
        catch (IOException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static ulong GetTopologyFingerprint(List<List<int>> triangles)
    {
        ulong hash = 14695981039346656037UL;
        foreach (var sub in triangles)
        {
            hash = unchecked((hash ^ (uint)sub.Count) * 1099511628211UL);
            foreach (int vertex in sub)
                hash = unchecked((hash ^ (uint)vertex) * 1099511628211UL);
        }
        return hash;
    }

    private static void WarmSourceValidationBuffers(int vertexCount, List<List<int>> triangles)
    {
        ArrayPool<float>.Shared.Return(ArrayPool<float>.Shared.Rent(vertexCount));
        List<byte[]> classifications = AcquireTriangleClassificationBuffers(triangles);
        ReleaseTriangleClassificationBuffers(classifications);
    }

    private static bool TryGetPreparedSource(Mesh sourceMesh, out PreparedSourceData prepared)
    {
        if (!preparedSources.TryGetValue(sourceMesh, out prepared))
            return false;

        if (MatchesPreparedSource(sourceMesh, prepared))
            return true;

        preparedSources.Remove(sourceMesh);
        prepared = default;
        return false;
    }

    private static bool MatchesPreparedSource(Mesh sourceMesh, PreparedSourceData prepared)
    {
        if (sourceMesh.vertexCount != prepared.VertexCount ||
            sourceMesh.subMeshCount != prepared.SubMeshes.Length ||
            sourceMesh.indexFormat != prepared.IndexFormat ||
            !sourceMesh.bounds.Equals(prepared.Bounds))
            return false;

#if UNITY_EDITOR
        if (UnityEditor.EditorUtility.GetDirtyCount(sourceMesh) != prepared.DirtyCount)
            return false;
#endif

        for (int sub = 0; sub < prepared.SubMeshes.Length; sub++)
        {
            SubMeshDescriptor current = sourceMesh.GetSubMesh(sub);
            SubMeshDescriptor saved = prepared.SubMeshes[sub];
            if (current.topology != saved.topology || current.indexStart != saved.indexStart ||
                current.indexCount != saved.indexCount || current.baseVertex != saved.baseVertex ||
                current.firstVertex != saved.firstVertex || current.vertexCount != saved.vertexCount ||
                !current.bounds.Equals(saved.bounds))
                return false;
        }
        return true;
    }

    private static void HandleSceneUnloaded(Scene scene)
    {
        foreach (var entry in preparedSources)
        {
            entry.Value.SceneHandles.Remove(scene.handle);
            if (entry.Key == null || entry.Value.SceneHandles.Count == 0)
                expiredPreparedSources.Add(entry.Key);
        }

        foreach (Mesh mesh in expiredPreparedSources)
            preparedSources.Remove(mesh);
        expiredPreparedSources.Clear();
        if (preparedSources.Count == 0)
            ResetSourceScratch();
    }
}
