using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.SceneManagement;
using UnityEngine.Pool;

/// <summary>
/// チェンソー軌跡から切断Planeを決定し、共通Mesh分割処理へ切断を依頼する。
/// </summary>
/// <remarks>
/// Triangle分割、切断面生成、Mesh構築はMeshPlaneSplitterへ委譲する。
/// GameObject生成、Renderer操作、HP、死亡判定、攻撃受信は担当しない。
/// 入力するTip / Root位置は、切断対象Meshと同じローカル空間へ変換済みであること。
/// </remarks>
public sealed partial class ChainsawMeshCutProcessor
{

    internal Plane AcceptedPlane { get; private set; }

    private static readonly ProfilerMarker CutMarker = new("Enemy Mesh Cut.Geometry");
    private static readonly ProfilerMarker CandidateMarker = new("Enemy Mesh Cut.Candidate Range");
    private static readonly ProfilerMarker RefitMarker = new("Enemy Mesh Cut.BVH Refit");
    private static readonly ProfilerMarker EmissionMarker = new("Enemy Mesh Cut.Emission Data");

    private const float MIN_DIRECTION_SQR_MAGNITUDE = 0.00000001f;

    private static int[] sourceVertexPlaneDistanceGenerationBuffer;
    private static int sourceVertexPlaneDistanceGenerationBufferLeaseState;
    private static int sourceVertexPlaneDistanceGeneration;

    private static readonly Stack<List<Vector3>> sourceVertexListPool =
        new Stack<List<Vector3>>();

    private static readonly Stack<List<int>> sourceTriangleIndexListPool =
        new Stack<List<int>>();

    private static readonly Stack<List<List<int>>> sourceTrianglesBySubMeshListPool =
        new Stack<List<List<int>>>();

    // 採用したPlaneでは全Triangleの分類結果を書き終えている。
    // 途中で棄却した候補の残存値を参照しないため、Rent配列の初期化は不要。
    private static readonly Stack<List<byte[]>> triangleClassificationListPool =
        new Stack<List<byte[]>>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetPreparedSources()
    {
        preparedSources.Clear();
        expiredPreparedSources.Clear();
        ResetSourceScratch();
        SceneManager.sceneUnloaded -= HandleSceneUnloaded;
        SceneManager.sceneUnloaded += HandleSceneUnloaded;
    }

    private static void ResetSourceScratch()
    {
        if (sourceVertexPlaneDistanceGenerationBufferLeaseState != 0)
            return;
        sourceVertexPlaneDistanceGenerationBuffer = null;
        sourceVertexPlaneDistanceGeneration = 0;
        sourceVertexListPool.Clear();
        sourceTriangleIndexListPool.Clear();
        sourceTrianglesBySubMeshListPool.Clear();
        triangleClassificationListPool.Clear();
        MeshPlaneSplitter.ResetScratch();
        MeshConnectedComponentSplitter.ResetScratch();
    }

    private static void ReserveNormalSourceScratch(Mesh mesh, bool skinned)
    {
        int vertexCount = mesh.vertexCount;
        if (sourceVertexPlaneDistanceGenerationBufferLeaseState == 0 &&
            vertexCount > (sourceVertexPlaneDistanceGenerationBuffer?.Length ?? 0))
        {
            sourceVertexPlaneDistanceGenerationBuffer = new int[vertexCount];
            sourceVertexPlaneDistanceGeneration = 0;
        }

        MeshPlaneSplitter.ReserveNormalCutScratch(mesh);
        if (!skinned)
            return;

        EnsurePooledListCount(sourceVertexListPool, 1, vertexCount);
        // 同時使用するのはBakeのSubMesh別Indexだけ。実際のIndex数で用意する。
        var triangles = AcquireReusableList(sourceTrianglesBySubMeshListPool, mesh.subMeshCount);
        try
        {
            for (int sub = 0; sub < mesh.subMeshCount; sub++)
                triangles.Add(AcquireReusableList(sourceTriangleIndexListPool, (int)mesh.GetIndexCount(sub)));
        }
        finally
        {
            ReleaseSourceTrianglesBySubMeshBuffer(triangles);
        }
    }

    private readonly MeshPlaneSplitter meshPlaneSplitter =
        new MeshPlaneSplitter();

    /// <summary>
    /// Bake済みMeshをチェンソー軌跡由来のPlaneで分割し、指定されたPiece構成の最終Meshを生成する。
    /// </summary>
    /// <param name="keepCutSidesAsSinglePieces">
    /// trueなら切断Planeの両側を各1Meshとして出力し、非連結成分の個別分離を行わない。
    /// </param>
    /// <param name="useSharedMeshConnectivityCache">
    /// 元Meshの接続を再利用する。Bake済み入力では元MeshのTopologyとシームの位置も照合する。
    /// </param>
    public bool TryCut(
        Mesh sourceMesh,
        bool useSharedMeshConnectivityCache,
        bool keepCutSidesAsSinglePieces,
        IReadOnlyList<Vector3> localTipPositions,
        IReadOnlyList<Vector3> localRootPositions,
        int cutDirectionSampleCount,
        Matrix4x4 sourceToCutRangeSpace,
        MeshCutRangeAxis cutRangeAxis,
        float cutRangeMinimumNormalized,
        float cutRangeMaximumNormalized,
        float cutSurfaceUvScale,
        out List<Mesh> pieceMeshes,
        out string failureReason,
        bool useTriangleBvh = false,
        Mesh skinnedSharedMesh = null,
        TextAsset skinnedConnectivityAsset = null,
        bool useCapFastPath = true,
        List<Vector4> cutEmissionData = null)
    {
        // 公開APIの結果は呼び出し側が保持できるよう、成功・失敗ともに専有Listを返す。
        pieceMeshes = new List<Mesh>();
        return TryCutInto(sourceMesh, useSharedMeshConnectivityCache, keepCutSidesAsSinglePieces,
            localTipPositions, localRootPositions, cutDirectionSampleCount, sourceToCutRangeSpace,
            cutRangeAxis, cutRangeMinimumNormalized, cutRangeMaximumNormalized, cutSurfaceUvScale,
            pieceMeshes, out failureReason, useTriangleBvh, skinnedSharedMesh, skinnedConnectivityAsset,
            useCapFastPath, cutEmissionData);
    }

    // 呼び出し側の空のListを使用する。失敗した候補のMeshはSplitterが破棄してから次へ進む。
    internal bool TryCutInto(
        Mesh sourceMesh,
        bool useSharedMeshConnectivityCache,
        bool keepCutSidesAsSinglePieces,
        IReadOnlyList<Vector3> localTipPositions,
        IReadOnlyList<Vector3> localRootPositions,
        int cutDirectionSampleCount,
        Matrix4x4 sourceToCutRangeSpace,
        MeshCutRangeAxis cutRangeAxis,
        float cutRangeMinimumNormalized,
        float cutRangeMaximumNormalized,
        float cutSurfaceUvScale,
        List<Mesh> pieceMeshes,
        out string failureReason,
        bool useTriangleBvh,
        Mesh skinnedSharedMesh,
        TextAsset skinnedConnectivityAsset,
        bool useCapFastPath,
        List<Vector4> cutEmissionData,
        SkinnedBvhRefit preparedRefit = null)
    {
        {
        failureReason = null;
        using var cutProfile = CutMarker.Auto();
        cutEmissionData?.Clear();

        if (!ValidateInputs(
                sourceMesh,
                localTipPositions,
                localRootPositions,
                cutDirectionSampleCount,
                cutRangeMinimumNormalized,
                cutRangeMaximumNormalized,
                cutSurfaceUvScale,
                out failureReason))
        {
            return false;
        }

        bool isSkinned = skinnedSharedMesh != null;
        PreparedSourceData preparedSource = default;
        bool foundPreparedSource = (useSharedMeshConnectivityCache || useTriangleBvh) &&
            TryGetPreparedSource(isSkinned ? skinnedSharedMesh : sourceMesh, out preparedSource);
        bool usePreparedGeometry = !isSkinned && preparedSource.Vertices != null;
        bool matchSkinnedTopology = false;
        bool hasPreparedSkinnedConnectivity = isSkinned && useSharedMeshConnectivityCache &&
            preparedSource.SkinnedConnectivity != null &&
            (skinnedSharedMesh.isReadable || preparedSource.SkinnedConnectivityAsset == skinnedConnectivityAsset);
        bool usePreparedConnectivity = useSharedMeshConnectivityCache && usePreparedGeometry &&
            preparedSource.Connectivity != null;
        List<Vector3> sourceVertices = usePreparedGeometry
            ? preparedSource.Vertices
            : AcquireReusableList(sourceVertexListPool, sourceMesh.vertexCount);
        List<List<int>> sourceTrianglesBySubMesh = usePreparedGeometry ? preparedSource.Triangles : null;
        List<byte[]> triangleClassificationsBySubMesh = null;
        float[] sourceVertexPlaneDistances = null;
        BvhBounds[] refitBounds = null;
        List<CutSurfaceEmissionData.CapRegionSource> cutEmissionSources = null;
        SkinnedBvhRefit localRefit = null;
        MeshPlaneSplitter.NormalSplitSourceData normalSplitSourceData = null;

        try
        {
            // BVH更新を頂点・Index読取とCut Range Boundsの計算に重ねる。
            if (preparedRefit == null && isSkinned && useTriangleBvh && foundPreparedSource)
                localRefit = ScheduleSkinnedBvhRefit(sourceMesh, preparedSource);
            // 配列Propertyではなく、Capacityを保持するListへ直接読み込む。
            // Mesh.GetVerticesはList内容を置換するため、前回要素をコピーせず再利用できる。
            if (!usePreparedGeometry)
            {
                sourceMesh.GetVertices(sourceVertices);
            }

            if (sourceVertices.Count != sourceMesh.vertexCount)
            {
                failureReason =
                    "切断対象MeshのvertexCountと取得したVertex数が一致していません。";
                return false;
            }

            if (!usePreparedGeometry && !TryGetSourceTriangleIndices(
                    sourceMesh,
                    sourceVertices.Count,
                    out sourceTrianglesBySubMesh,
                    out failureReason,
                    out matchSkinnedTopology,
                    isSkinned ? preparedSource.Triangles : null))
            {
                return false;
            }

            triangleClassificationsBySubMesh =
                AcquireTriangleClassificationBuffers(sourceTrianglesBySubMesh);

            // ArrayPoolは要求長以上の配列を返すため、有効範囲は頂点数までとする。
            sourceVertexPlaneDistances =
                ArrayPool<float>.Shared.Rent(sourceVertices.Count);

            float geometryEpsilon =
                MeshPlaneSplitter.CalculateGeometryEpsilon(sourceMesh.bounds);
            if (hasPreparedSkinnedConnectivity && matchSkinnedTopology && sourceVertices.Count == preparedSource.VertexCount)
            {
                usePreparedConnectivity = CheckSkinnedSeams(preparedSource, sourceVertices,
                    MeshConnectedComponentSplitter.CalculatePositionEpsilon(sourceMesh.bounds));
            }

            Bounds? cachedCutRangeBounds = usePreparedGeometry && preparedSource.HasCutRangeBounds &&
                preparedSource.CutRangeMatrix.Equals(sourceToCutRangeSpace) ? preparedSource.CutRangeBounds : null;
            if (!TryCalculateCutRangeParameters(
                    sourceVertices,
                    sourceToCutRangeSpace,
                    cutRangeAxis,
                    cutRangeMinimumNormalized,
                    cutRangeMaximumNormalized,
                    cachedCutRangeBounds,
                    out Bounds cutRangeSpaceBounds,
                    out float cutRangeMinimum,
                    out float cutRangeMaximum,
                    out float cutRangeGeometryEpsilon,
                    out failureReason))
            {
                return false;
            }

            if (usePreparedGeometry && !cachedCutRangeBounds.HasValue)
            {
                preparedSource.HasCutRangeBounds = true;
                preparedSource.CutRangeMatrix = sourceToCutRangeSpace;
                preparedSource.CutRangeBounds = cutRangeSpaceBounds;
                preparedSources[sourceMesh] = preparedSource;
            }

            TriangleBvh bvh = default;
            BvhBounds[] activeBvhBounds = null;
            bool[] referencedVertices = null;
            if (useTriangleBvh && foundPreparedSource && preparedSource.Bvh.Nodes != null &&
                MatchesBvhTriangles(preparedSource.Bvh, sourceTrianglesBySubMesh) &&
                (isSkinned ? matchSkinnedTopology && sourceVertices.Count == preparedSource.VertexCount : usePreparedGeometry))
            {
                bvh = preparedSource.Bvh;
                if (isSkinned)
                {
                    refitBounds = ArrayPool<BvhBounds>.Shared.Rent(bvh.Nodes.Length);
                    // Index順は一致する。現在の姿勢の座標でリーフから更新する。
                    var refit = preparedRefit ?? localRefit;
                    if (refit == null || !refit.TryCopyResult(bvh, refitBounds))
                    {
                        using (RefitMarker.Auto())
                            UpdateBvhBounds(bvh, sourceVertices, refitBounds);
                    }
                    activeBvhBounds = refitBounds;
                }
                else
                {
                    activeBvhBounds = bvh.Bounds;
                }
                referencedVertices = preparedSource.ReferencedVertices;
            }

            using var bvhFaces = activeBvhBounds != null ? BvhPlaneFaces.Rent(bvh, activeBvhBounds) : null;
            using var intersectionsLease = EnemyCutListPool<TriangleRangeIntersections>.Get(out var intersections);

            int[] sourceVertexPlaneDistanceGenerations =
                AcquireSourceVertexPlaneDistanceGenerationBuffer(
                    sourceVertices.Count,
                    out bool returnPlaneDistanceGenerationsToPool,
                    out int planeDistanceGeneration);

            IReadOnlyList<int> sourceConnectivityVertexIds = usePreparedConnectivity
                ? (isSkinned ? preparedSource.SkinnedConnectivity : preparedSource.Connectivity) : null;
            int[][] sourceSurfaceComponents = usePreparedConnectivity
                ? (isSkinned ? preparedSource.SkinnedSurfaceComponents : preparedSource.SurfaceComponents) : null;
            int[][] GetSourceSurfaceComponents()
            {
                return sourceSurfaceComponents ??= MeshPlaneSplitter.BuildSourceSurfaceComponents(
                    sourceMesh, sourceMesh.subMeshCount, sourceTrianglesBySubMesh, sourceConnectivityVertexIds);
            }
            Func<int[][]> getSourceSurfaceComponents = GetSourceSurfaceComponents;
            var cutBoundaryRange = new CutBoundaryRange(sourceToCutRangeSpace, cutRangeAxis,
                cutRangeMinimum, cutRangeMaximum, cutRangeGeometryEpsilon);
            if (cutEmissionData != null)
                cutEmissionSources = ListPool<CutSurfaceEmissionData.CapRegionSource>.Get();

            string TrySplitCandidate(Plane plane, bool hasPlaneTouchingEdges, int intersectionSegmentCount)
            {
                if (sourceConnectivityVertexIds == null)
                {
                    // 姿勢または元Meshの変更に依存する接続情報を同じ死亡要求の中だけで共有する。
                    sourceConnectivityVertexIds = MeshConnectedComponentSplitter.BuildConnectedVertexIds(
                        sourceVertices, sourceMesh.bounds);
                }

                normalSplitSourceData ??= new MeshPlaneSplitter.NormalSplitSourceData(!usePreparedGeometry);
                normalSplitSourceData.ExpectedCutSegments = intersectionSegmentCount;
                normalSplitSourceData.BvhFaces = bvhFaces;
                normalSplitSourceData.Intersections = hasPlaneTouchingEdges ? null : intersections;
                bool succeeded = meshPlaneSplitter.TrySplitConnectedPieces(
                    sourceMesh,
                    plane,
                    cutSurfaceUvScale,
                    sourceVertices,
                    sourceTrianglesBySubMesh,
                    sourceVertexPlaneDistances,
                    triangleClassificationsBySubMesh,
                    sourceConnectivityVertexIds,
                    "EnemyCut_FirstPiece",
                    "EnemyCut_SecondPiece",
                    cutBoundaryRange,
                    hasPlaneTouchingEdges,
                    keepCutSidesAsSinglePieces,
                    pieceMeshes,
                    out string splitFailureReason,
                    getSourceSurfaceComponents,
                    referencedVertices == null ? default :
                        (sourceVertexPlaneDistanceGenerations, planeDistanceGeneration, referencedVertices),
                    useCapFastPath,
                    cutEmissionSources,
                    normalSplitSourceData);

                if (succeeded) AcceptedPlane = plane;
                return succeeded
                    ? null
                    : $"候補PlaneのMesh分割に失敗しました。{splitFailureReason}";
            }

            try
            {
                if (!TryCutWithCandidatePlanes(
                        sourceVertices,
                        sourceTrianglesBySubMesh,
                        sourceVertexPlaneDistances,
                        sourceVertexPlaneDistanceGenerations,
                        ref planeDistanceGeneration,
                        triangleClassificationsBySubMesh,
                        bvhFaces,
                        intersections,
                        localTipPositions,
                        localRootPositions,
                        cutDirectionSampleCount,
                        sourceToCutRangeSpace,
                        cutRangeAxis,
                        cutRangeSpaceBounds,
                        cutRangeMinimum,
                        cutRangeMaximum,
                        geometryEpsilon,
                        cutRangeGeometryEpsilon,
                        TrySplitCandidate,
                        out failureReason))
                {
                    return false;
                }
            }
            finally
            {
                ReleaseSourceVertexPlaneDistanceGenerationBuffer(
                    sourceVertexPlaneDistanceGenerations,
                    returnPlaneDistanceGenerationsToPool,
                    planeDistanceGeneration);
            }

            if (cutEmissionSources != null)
            {
                using var emissionProfile = EmissionMarker.Auto();
                CutSurfaceEmissionData.Build(cutEmissionSources, cutEmissionData);
            }
            return true;
        }
        finally
        {
            if (cutEmissionSources != null)
                ListPool<CutSurfaceEmissionData.CapRegionSource>.Release(cutEmissionSources);

            normalSplitSourceData?.Dispose();

            if (sourceVertexPlaneDistances != null)
            {
                ArrayPool<float>.Shared.Return(sourceVertexPlaneDistances, false);
            }

            ReleaseTriangleClassificationBuffers(triangleClassificationsBySubMesh);
            if (refitBounds != null)
                ArrayPool<BvhBounds>.Shared.Return(refitBounds);
            if (!usePreparedGeometry)
            {
                ReleaseSourceTrianglesBySubMeshBuffer(sourceTrianglesBySubMesh);
                ReleaseReusableList(sourceVertexListPool, sourceVertices);
            }
            localRefit?.Dispose();
        }
        }
    }

    private static void EnsurePooledListCount<T>(
        Stack<List<T>> pool,
        int requiredCount,
        int warmupCapacity)
    {
        int sufficientlySizedCount = 0;

        foreach (List<T> list in pool)
        {
            if (list.Capacity >= warmupCapacity)
            {
                sufficientlySizedCount++;
            }
        }

        while (sufficientlySizedCount < requiredCount)
        {
            pool.Push(
                new List<T>(warmupCapacity));

            sufficientlySizedCount++;
        }
    }

    private static List<T> AcquireReusableList<T>(
        Stack<List<T>> pool,
        int minimumCapacity)
    {
        List<T> list =
            pool.Count > 0
                ? pool.Pop()
                : new List<T>(minimumCapacity);

        list.Clear();

        if (list.Capacity < minimumCapacity)
        {
            list.Capacity = minimumCapacity;
        }

        return list;
    }

    private static void ReleaseReusableList<T>(
        Stack<List<T>> pool,
        List<T> list)
    {
        if (list == null)
        {
            return;
        }

        list.Clear();
        pool.Push(list);
    }

    private static void ReleaseSourceTrianglesBySubMeshBuffer(
        List<List<int>> sourceTrianglesBySubMesh)
    {
        if (sourceTrianglesBySubMesh == null)
        {
            return;
        }

        // 取得順の逆で返し、次回も先頭SubMeshから同じLIFO順で再利用しやすくする。
        for (int subMeshIndex = sourceTrianglesBySubMesh.Count - 1;
             subMeshIndex >= 0;
             subMeshIndex--)
        {
            ReleaseReusableList(
                sourceTriangleIndexListPool,
                sourceTrianglesBySubMesh[subMeshIndex]);
        }

        ReleaseReusableList(
            sourceTrianglesBySubMeshListPool,
            sourceTrianglesBySubMesh);
    }

    private static bool ValidateInputs(
        Mesh sourceMesh,
        IReadOnlyList<Vector3> localTipPositions,
        IReadOnlyList<Vector3> localRootPositions,
        int cutDirectionSampleCount,
        float cutRangeMinimumNormalized,
        float cutRangeMaximumNormalized,
        float cutSurfaceUvScale,
        out string failureReason)
    {
        if (sourceMesh == null)
        {
            failureReason = "切断対象Meshがnullです。";
            return false;
        }

        if (sourceMesh.vertexCount == 0)
        {
            failureReason = "切断対象Meshに頂点がありません。";
            return false;
        }

        if (sourceMesh.subMeshCount == 0)
        {
            failureReason = "切断対象MeshにSubMeshがありません。";
            return false;
        }

        if (localTipPositions == null || localRootPositions == null)
        {
            failureReason = "ローカル変換済みのTip / Root軌跡がnullです。";
            return false;
        }

        if (localTipPositions.Count != localRootPositions.Count)
        {
            failureReason = "TipとRootの軌跡サンプル数が一致していません。";
            return false;
        }

        if (localTipPositions.Count < 2)
        {
            failureReason = "切断Plane算出には2サンプル以上の軌跡が必要です。";
            return false;
        }

        if (cutDirectionSampleCount < 2)
        {
            failureReason = "cutDirectionSampleCountは2以上である必要があります。";
            return false;
        }

        if (cutRangeMinimumNormalized < 0.0f ||
            cutRangeMinimumNormalized > 1.0f ||
            cutRangeMaximumNormalized < 0.0f ||
            cutRangeMaximumNormalized > 1.0f)
        {
            failureReason =
                "切断位置有効範囲は0～1の範囲である必要があります。";
            return false;
        }

        if (cutRangeMinimumNormalized >=
            cutRangeMaximumNormalized)
        {
            failureReason =
                "cutRangeMinimumNormalizedはcutRangeMaximumNormalizedより小さい必要があります。";
            return false;
        }

        if (cutSurfaceUvScale <= 0.0f)
        {
            failureReason = "cutSurfaceUvScaleは0より大きい値である必要があります。";
            return false;
        }

        failureReason = null;
        return true;
    }

    private static bool TryGetSourceTriangleIndices(
        Mesh sourceMesh,
        int sourceVertexCount,
        out List<List<int>> sourceTrianglesBySubMesh,
        out string failureReason,
        bool usePool = true)
    {
        return TryGetSourceTriangleIndices(sourceMesh, sourceVertexCount, out sourceTrianglesBySubMesh,
            out failureReason, out _, null, usePool);
    }

    private static bool TryGetSourceTriangleIndices(
        Mesh sourceMesh, int sourceVertexCount, out List<List<int>> sourceTrianglesBySubMesh,
        out string failureReason, out bool topologyMatches, List<List<int>> expected, bool usePool = true)
    {
        topologyMatches = expected != null && expected.Count == sourceMesh.subMeshCount;
        sourceTrianglesBySubMesh = usePool
            ? AcquireReusableList(sourceTrianglesBySubMeshListPool, sourceMesh.subMeshCount)
            : new List<List<int>>(sourceMesh.subMeshCount);

        for (int subMeshIndex = 0;
             subMeshIndex < sourceMesh.subMeshCount;
             subMeshIndex++)
        {
            if (sourceMesh.GetTopology(subMeshIndex) !=
                MeshTopology.Triangles)
            {
                failureReason =
                    $"SubMesh {subMeshIndex} がTriangles topologyではありません。";
                return false;
            }

            List<int> triangles = usePool
                ? AcquireReusableList(sourceTriangleIndexListPool, (int)sourceMesh.GetIndexCount(subMeshIndex))
                : new List<int>((int)sourceMesh.GetIndexCount(subMeshIndex));

            // 失敗途中でも呼び出し側finallyから確実に返却できるよう、取得直後に所有を登録する。
            sourceTrianglesBySubMesh.Add(triangles);

            sourceMesh.GetTriangles(
                triangles,
                subMeshIndex);

            if (triangles.Count % 3 != 0)
            {
                failureReason =
                    $"SubMesh {subMeshIndex} のTriangle index数が不正です。";
                return false;
            }
            List<int> expectedSubMesh = topologyMatches ? expected[subMeshIndex] : null;
            topologyMatches &= expectedSubMesh != null && expectedSubMesh.Count == triangles.Count;

            for (int triangleIndex = 0;
                 triangleIndex < triangles.Count;
                 triangleIndex++)
            {
                int vertex = triangles[triangleIndex];
                topologyMatches = topologyMatches && vertex == expectedSubMesh[triangleIndex];
                // 一致したIndexは準備時に検証済み。異なる場合も現在のBakeを従来どおり検証する。
                if (!topologyMatches && !IsValidVertexIndex(vertex, sourceVertexCount))
                {
                    failureReason = $"SubMesh {subMeshIndex} に範囲外の頂点indexがあります。";
                    return false;
                }
            }
        }

        failureReason = null;
        return true;
    }

    private static List<byte[]> AcquireTriangleClassificationBuffers(
        IReadOnlyList<List<int>> sourceTrianglesBySubMesh)
    {
        List<byte[]> buffers = AcquireReusableList(
            triangleClassificationListPool,
            sourceTrianglesBySubMesh.Count);

        try
        {
            for (int subMeshIndex = 0;
                 subMeshIndex < sourceTrianglesBySubMesh.Count;
                 subMeshIndex++)
            {
                int triangleCount =
                    sourceTrianglesBySubMesh[subMeshIndex].Count / 3;
                buffers.Add(ArrayPool<byte>.Shared.Rent(triangleCount));
            }

            return buffers;
        }
        catch
        {
            ReleaseTriangleClassificationBuffers(buffers);
            throw;
        }
    }

    private static void ReleaseTriangleClassificationBuffers(List<byte[]> buffers)
    {
        if (buffers == null)
        {
            return;
        }

        foreach (byte[] buffer in buffers)
        {
            ArrayPool<byte>.Shared.Return(buffer, false);
        }

        ReleaseReusableList(triangleClassificationListPool, buffers);
    }

    private bool TryCutWithCandidatePlanes(
        IReadOnlyList<Vector3> sourceVertices,
        IReadOnlyList<List<int>> sourceTrianglesBySubMesh,
        float[] sourceVertexPlaneDistances,
        int[] sourceVertexPlaneDistanceGenerations,
        ref int planeDistanceGeneration,
        IReadOnlyList<byte[]> triangleClassificationsBySubMesh,
        BvhPlaneFaces bvhFaces,
        List<TriangleRangeIntersections> intersections,
        IReadOnlyList<Vector3> localTipPositions,
        IReadOnlyList<Vector3> localRootPositions,
        int cutDirectionSampleCount,
        Matrix4x4 sourceToCutRangeSpace,
        MeshCutRangeAxis cutRangeAxis,
        Bounds cutRangeSpaceBounds,
        float cutRangeMinimum,
        float cutRangeMaximum,
        float geometryEpsilon,
        float cutRangeGeometryEpsilon,
        Func<Plane, bool, int, string> trySplitCandidate,
        out string failureReason)
    {
        string lastTrajectoryCandidateFailure = null;
        string lastTrajectorySplitFailure = null;
        int sampleCount = localTipPositions.Count;
        var cutRangeMatrices = new CutRangeMatrices(sourceToCutRangeSpace);

        // Plane候補ごとにListを生成せず、軌跡候補とFallback候補で同じ領域を再利用する。
        using var intersectionPointsLease = EnemyCutListPool<Vector3>.Get(out var intersectionPointBuffer);
        using var testedPlanesLease = EnemyCutListPool<Plane>.Get(out var testedPlanes);
        int testedPlaneCapacity = sampleCount * 3 + 11;
        if (testedPlanes.Capacity < testedPlaneCapacity)
            testedPlanes.Capacity = testedPlaneCapacity;

        // 軌跡末尾の候補よりも1サンプル前の候補で分割に成功した計測結果を踏まえ、
        // 最初の2候補の評価順だけを入れ替える。末尾の候補も予備として残し、全候補を探索可能にする。
        // 軌跡Planeの実切断境界を先に検証し、範囲外などで成立しない場合は位置・傾きを補正する。
        for (int candidateIndex = 0;
             candidateIndex < sampleCount - 1;
             candidateIndex++)
        {
            int sampleOffset = candidateIndex;
            if (sampleCount > 2 && candidateIndex < 2)
            {
                sampleOffset = 1 - candidateIndex;
            }

            int endIndex = sampleCount - 1 - sampleOffset;
            int startIndex = Mathf.Max(
                0,
                endIndex - cutDirectionSampleCount + 1);

            if (!TryCreateTrajectoryPlaneCandidate(
                    localTipPositions,
                    localRootPositions,
                    startIndex,
                    endIndex,
                    geometryEpsilon,
                    out Vector3 planeNormal,
                    out Vector3 originalPlanePoint,
                    out string candidateFailureReason))
            {
                lastTrajectoryCandidateFailure =
                    candidateFailureReason;
                continue;
            }

            if (!TryClampPlanePointToCutRange(
                    originalPlanePoint,
                    ref cutRangeMatrices,
                    cutRangeAxis,
                    cutRangeMinimum,
                    cutRangeMaximum,
                    out Vector3 correctedPlanePoint,
                    out Vector3 originalPointInCutRangeSpace,
                    out candidateFailureReason))
            {
                lastTrajectoryCandidateFailure =
                    candidateFailureReason;
                continue;
            }

            Plane candidatePlane = new Plane(
                planeNormal,
                correctedPlanePoint);

            bool hasPlaneTouchingEdges = false;

            // 範囲検証だけでなく断面生成が失敗した場合にも、元の軌跡に近い補正Planeを試す。
            // 全Piece生成は既存の断面先行経路に任せ、失敗PlaneのMesh構築を繰り返さない。
            for (int validationAttempt = 0; validationAttempt < 2; validationAttempt++)
            {
                if (validationAttempt == 1)
                {
                    if (!TryCorrectPlaneToCutRange(
                            planeNormal,
                            originalPointInCutRangeSpace,
                            ref cutRangeMatrices,
                            cutRangeAxis,
                            cutRangeSpaceBounds,
                            cutRangeMinimum,
                            cutRangeMaximum,
                            cutRangeGeometryEpsilon,
                            out Plane rangeCorrectedPlane))
                    {
                        break;
                    }

                    if (rangeCorrectedPlane.normal.Equals(candidatePlane.normal) &&
                        rangeCorrectedPlane.distance == candidatePlane.distance)
                    {
                        break;
                    }

                    candidatePlane = rangeCorrectedPlane;
                }

                if (!RegisterNewPlane(testedPlanes, candidatePlane))
                {
                    continue;
                }

                if (!TryValidateCutPlaneWithinRange(
                        sourceVertices,
                        sourceTrianglesBySubMesh,
                        sourceVertexPlaneDistances,
                        sourceVertexPlaneDistanceGenerations,
                        ref planeDistanceGeneration,
                        triangleClassificationsBySubMesh,
                        bvhFaces,
                        intersections,
                        candidatePlane,
                        sourceToCutRangeSpace,
                        cutRangeAxis,
                        cutRangeMinimum,
                        cutRangeMaximum,
                        geometryEpsilon,
                        cutRangeGeometryEpsilon,
                        intersectionPointBuffer,
                        out hasPlaneTouchingEdges,
                        out int intersectionSegmentCount,
                        out candidateFailureReason))
                {
                    lastTrajectoryCandidateFailure = candidateFailureReason;
                    continue;
                }

                // 次の候補を検証する前に、このPlaneに対応する距離・分類バッファで分割を試す。
                string splitFailure = trySplitCandidate(candidatePlane, hasPlaneTouchingEdges, intersectionSegmentCount);

                if (splitFailure != null)
                {
                    lastTrajectorySplitFailure = splitFailure;
                    continue;
                }

                failureReason = null;
                return true;
            }
        }

        // 予備検証に通っても、輪郭生成やCapの三角形分割が成立するとは限らない。
        // 補正済み候補を含め全軌跡候補が失敗した場合に限り、直交・微傾斜の代替Planeへフォールバックする。
        // Cut Rangeの予備検証・最終境界検証は従来どおり必須とする。
        if (TryCutWithFallbackPlanes(
                sourceVertices,
                sourceTrianglesBySubMesh,
                sourceVertexPlaneDistances,
                sourceVertexPlaneDistanceGenerations,
                ref planeDistanceGeneration,
                triangleClassificationsBySubMesh,
                bvhFaces,
                intersections,
                localTipPositions,
                localRootPositions,
                ref cutRangeMatrices,
                cutRangeAxis,
                cutRangeSpaceBounds,
                cutRangeMinimum,
                cutRangeMaximum,
                geometryEpsilon,
                cutRangeGeometryEpsilon,
                intersectionPointBuffer,
                testedPlanes,
                trySplitCandidate,
                out failureReason))
        {
            return true;
        }

        failureReason =
            "Bake済み軌跡の候補と有効範囲内の代替Planeで分割できませんでした。" +
            $" 軌跡: {lastTrajectorySplitFailure ?? lastTrajectoryCandidateFailure} / " +
            $"代替Plane: {failureReason}";

        return false;
    }

    private static bool TryCreateTrajectoryPlaneCandidate(
        IReadOnlyList<Vector3> localTipPositions,
        IReadOnlyList<Vector3> localRootPositions,
        int startIndex,
        int endIndex,
        float geometryEpsilon,
        out Vector3 planeNormal,
        out Vector3 planePoint,
        out string failureReason)
    {
        planeNormal = default;
        planePoint = default;

        if (startIndex < 0 ||
            endIndex >= localTipPositions.Count ||
            startIndex >= endIndex)
        {
            failureReason =
                "Cut Plane候補の軌跡サンプル範囲が不正です。";
            return false;
        }

        Vector3 bladeDirectionSum =
            Vector3.zero;

        int validBladeDirectionCount =
            0;

        for (int i = startIndex;
             i <= endIndex;
             i++)
        {
            Vector3 bladeVector =
                localTipPositions[i] -
                localRootPositions[i];

            if (bladeVector.sqrMagnitude <=
                MIN_DIRECTION_SQR_MAGNITUDE)
            {
                continue;
            }

            bladeDirectionSum +=
                bladeVector.normalized;

            validBladeDirectionCount++;
        }

        if (validBladeDirectionCount == 0 ||
            bladeDirectionSum.sqrMagnitude <=
                MIN_DIRECTION_SQR_MAGNITUDE)
        {
            failureReason =
                "有効な代表刃方向を算出できませんでした。";
            return false;
        }

        Vector3 representativeBladeDirection =
            bladeDirectionSum.normalized;

        Vector3 movementSum =
            Vector3.zero;

        Vector3 previousCenter =
            GetBladeCenter(
                localTipPositions[startIndex],
                localRootPositions[startIndex]);

        for (int i = startIndex + 1;
             i <= endIndex;
             i++)
        {
            Vector3 currentCenter =
                GetBladeCenter(
                    localTipPositions[i],
                    localRootPositions[i]);

            movementSum +=
                currentCenter - previousCenter;

            previousCenter =
                currentCenter;
        }

        if (movementSum.sqrMagnitude <=
            geometryEpsilon * geometryEpsilon)
        {
            failureReason =
                "軌跡候補から有効なチェンソー移動方向を算出できませんでした。";
            return false;
        }

        Vector3 representativeMovementDirection =
            movementSum.normalized;

        planeNormal =
            Vector3.Cross(
                representativeBladeDirection,
                representativeMovementDirection);

        if (planeNormal.sqrMagnitude <=
            MIN_DIRECTION_SQR_MAGNITUDE)
        {
            planeNormal = default;
            failureReason =
                "刃方向と移動方向がほぼ平行なため、有効な切断Plane候補を算出できませんでした。";
            return false;
        }

        planeNormal.Normalize();

        planePoint =
            GetBladeCenter(
                localTipPositions[endIndex],
                localRootPositions[endIndex]);

        failureReason = null;
        return true;
    }

    private static Vector3 GetBladeCenter(
        Vector3 tipPosition,
        Vector3 rootPosition)
    {
        return (tipPosition + rootPosition) * 0.5f;
    }

    private static bool TryCalculateCutRangeParameters(
        IReadOnlyList<Vector3> sourceVertices,
        Matrix4x4 sourceToCutRangeSpace,
        MeshCutRangeAxis cutRangeAxis,
        float cutRangeMinimumNormalized,
        float cutRangeMaximumNormalized,
        Bounds? cachedBounds,
        out Bounds cutRangeSpaceBounds,
        out float cutRangeMinimum,
        out float cutRangeMaximum,
        out float cutRangeGeometryEpsilon,
        out string failureReason)
    {
        cutRangeSpaceBounds = cachedBounds.GetValueOrDefault();
        cutRangeMinimum = 0.0f;
        cutRangeMaximum = 0.0f;
        cutRangeGeometryEpsilon = 0.0f;

        if (!cachedBounds.HasValue && !TryCalculateMeshBoundsInSpace(
                sourceVertices,
                sourceToCutRangeSpace,
                out cutRangeSpaceBounds))
        {
            failureReason =
                "Cut Range判定用のMesh Boundsを算出できませんでした。";
            return false;
        }

        float boundsMinimum =
            GetAxisValue(
                cutRangeSpaceBounds.min,
                cutRangeAxis);

        float boundsMaximum =
            GetAxisValue(
                cutRangeSpaceBounds.max,
                cutRangeAxis);

        float axisSize =
            boundsMaximum - boundsMinimum;

        cutRangeGeometryEpsilon =
            MeshPlaneSplitter.CalculateGeometryEpsilon(
                cutRangeSpaceBounds);

        if (axisSize <=
            cutRangeGeometryEpsilon)
        {
            failureReason =
                "Cut Range Axis方向のMesh Boundsサイズが小さすぎます。";
            return false;
        }

        cutRangeMinimum =
            Mathf.Lerp(
                boundsMinimum,
                boundsMaximum,
                cutRangeMinimumNormalized);

        cutRangeMaximum =
            Mathf.Lerp(
                boundsMinimum,
                boundsMaximum,
                cutRangeMaximumNormalized);

        if (cutRangeMaximum - cutRangeMinimum <=
            cutRangeGeometryEpsilon)
        {
            failureReason =
                "Cut Rangeの実寸幅が小さすぎます。";
            return false;
        }

        failureReason = null;
        return true;

    }
    private static bool TryClampPlanePointToCutRange(
        Vector3 originalPlanePoint,
        ref CutRangeMatrices cutRangeMatrices,
        MeshCutRangeAxis cutRangeAxis,
        float cutRangeMinimum,
        float cutRangeMaximum,
        out Vector3 correctedPlanePoint,
        out Vector3 originalPlanePointInCutRangeSpace,
        out string failureReason)
    {
        originalPlanePointInCutRangeSpace =
            cutRangeMatrices.SourceToRange.MultiplyPoint3x4(
                originalPlanePoint);

        Vector3 correctedPlanePointInCutRangeSpace =
            originalPlanePointInCutRangeSpace;

        if (!IsFinite(
                originalPlanePointInCutRangeSpace))
        {
            correctedPlanePoint = default;
            failureReason =
                "軌跡位置をCut Range空間へ変換できませんでした。";
            return false;
        }

        float originalAxisPosition =
            GetAxisValue(
                originalPlanePointInCutRangeSpace,
                cutRangeAxis);

        SetAxisValue(
            ref correctedPlanePointInCutRangeSpace,
            cutRangeAxis,
            Mathf.Clamp(
                originalAxisPosition,
                cutRangeMinimum,
                cutRangeMaximum));

        correctedPlanePoint =
            cutRangeMatrices.RangeToSource.MultiplyPoint3x4(
                correctedPlanePointInCutRangeSpace);

        if (!IsFinite(
                correctedPlanePoint))
        {
            correctedPlanePoint = default;
            failureReason =
                "切断対象TransformのScaleに0が含まれるため、Cut Range座標を変換できません。";
            return false;
        }

        failureReason = null;
        return true;
    }

    /// <summary>
    /// Mesh Bounds内でのPlaneの交差位置をCut Rangeに収める。
    /// 軸方向の平行移動で収まる場合は法線を維持し、収まらない場合だけ傾きを抑える。
    /// </summary>
    private static bool TryCorrectPlaneToCutRange(
        Vector3 sourcePlaneNormal,
        Vector3 planePointInCutRangeSpace,
        ref CutRangeMatrices cutRangeMatrices,
        MeshCutRangeAxis cutRangeAxis,
        Bounds cutRangeSpaceBounds,
        float cutRangeMinimum,
        float cutRangeMaximum,
        float cutRangeGeometryEpsilon,
        out Plane correctedPlane)
    {
        correctedPlane = default;

        Vector3 normalInCutRangeSpace =
            cutRangeMatrices.RangeToSourceTranspose.MultiplyVector(sourcePlaneNormal);

        if (!IsFinite(normalInCutRangeSpace) ||
            normalInCutRangeSpace.sqrMagnitude <= MIN_DIRECTION_SQR_MAGNITUDE)
        {
            return false;
        }

        normalInCutRangeSpace.Normalize();
        Vector3 axisDirection = GetAxisDirection(cutRangeAxis);
        float axisComponent = Vector3.Dot(normalInCutRangeSpace, axisDirection);
        float axisSign = axisComponent < 0.0f ? -1.0f : 1.0f;
        Vector3 tangentNormal = normalInCutRangeSpace - axisDirection * axisComponent;
        Vector3 extents = cutRangeSpaceBounds.extents;

        float rangeWidth = cutRangeMaximum - cutRangeMinimum;
        float inset = Mathf.Min(cutRangeGeometryEpsilon * 2.0f, rangeWidth * 0.25f);
        float safeMinimum = cutRangeMinimum + inset;
        float safeMaximum = cutRangeMaximum - inset;
        float safeHalfWidth = (safeMaximum - safeMinimum) * 0.5f;
        if (safeHalfWidth <= 0.0f)
        {
            return false;
        }

        // Plane式を指定軸について解くと、Bounds内の軸方向の最大変位は
        // 横方向の法線成分とBounds半径の積和 / 軸方向の法線成分になる。
        // 実際の輪郭より保守的だが、Triangleを再走査せずに補正量を求められる。
        float tangentProjectionRadius =
            Mathf.Abs(tangentNormal.x) * extents.x +
            Mathf.Abs(tangentNormal.y) * extents.y +
            Mathf.Abs(tangentNormal.z) * extents.z;

        float axisMagnitude = Mathf.Abs(axisComponent);
        float requiredAxisMagnitude = tangentProjectionRadius / safeHalfWidth;
        if (!IsFinite(requiredAxisMagnitude))
        {
            return false;
        }

        // 軸成分を強めると傾きが小さくなる。接線成分の方向と法線の符号は維持する。
        // ほぼ平行なPlaneも直交方向へ補正できるよう分母に下限を設ける。
        float correctedAxisMagnitude = Mathf.Max(axisMagnitude,
            Mathf.Max(requiredAxisMagnitude, 0.0001f));
        float correctedAxisComponent = axisSign * correctedAxisMagnitude;
        Vector3 correctedNormalInCutRangeSpace =
            tangentNormal + axisDirection * correctedAxisComponent;

        float axisRadius = Mathf.Min(
            tangentProjectionRadius / correctedAxisMagnitude, safeHalfWidth);
        float centerMinimum = safeMinimum + axisRadius;
        float centerMaximum = safeMaximum - axisRadius;

        // Bounds中心を通る指定軸の直線上で、元の基準点を通るPlaneの位置を求める。
        // その位置を切断境界全体が収まる区間に移動して、端だけの分割を防ぐ。
        Vector3 boundsCenter = cutRangeSpaceBounds.center;
        float preferredAxisPosition = GetAxisValue(planePointInCutRangeSpace, cutRangeAxis) +
            Vector3.Dot(tangentNormal, planePointInCutRangeSpace - boundsCenter) /
            correctedAxisComponent;
        if (!IsFinite(preferredAxisPosition))
        {
            return false;
        }

        float correctedAxisPosition = centerMinimum <= centerMaximum
            ? Mathf.Clamp(preferredAxisPosition, centerMinimum, centerMaximum)
            : safeMinimum + safeHalfWidth;

        Vector3 correctedPointInCutRangeSpace = boundsCenter;
        SetAxisValue(ref correctedPointInCutRangeSpace, cutRangeAxis, correctedAxisPosition);
        Vector3 correctedPointInSourceSpace = cutRangeMatrices.RangeToSource.MultiplyPoint3x4(correctedPointInCutRangeSpace);

        // 非一様Scale・反転を含む場合も、点は逆行列、法線は転置行列でSourceへ戻す。
        Vector3 correctedNormalInSourceSpace = cutRangeMatrices.SourceToRangeTranspose.MultiplyVector(
            correctedNormalInCutRangeSpace.normalized);
        if (!IsFinite(correctedPointInSourceSpace) ||
            !IsFinite(correctedNormalInSourceSpace) ||
            correctedNormalInSourceSpace.sqrMagnitude <= MIN_DIRECTION_SQR_MAGNITUDE)
        {
            return false;
        }

        correctedPlane = new Plane(correctedNormalInSourceSpace, correctedPointInSourceSpace);
        return IsFinite(correctedPlane.normal) && IsFinite(correctedPlane.distance);
    }

    private static bool TryValidateCutPlaneWithinRange(
        IReadOnlyList<Vector3> sourceVertices,
        IReadOnlyList<List<int>> sourceTrianglesBySubMesh,
        float[] sourceVertexPlaneDistances,
        int[] sourceVertexPlaneDistanceGenerations,
        ref int planeDistanceGeneration,
        IReadOnlyList<byte[]> triangleClassificationsBySubMesh,
        BvhPlaneFaces bvhFaces,
        List<TriangleRangeIntersections> intersections,
        Plane cutPlane,
        Matrix4x4 sourceToCutRangeSpace,
        MeshCutRangeAxis cutRangeAxis,
        float cutRangeMinimum,
        float cutRangeMaximum,
        float geometryEpsilon,
        float cutRangeGeometryEpsilon,
        List<Vector3> intersectionPointBuffer,
        out bool hasPlaneTouchingEdges,
        out int intersectionSegmentCount,
        out string failureReason)
    {
        using var candidateProfile = CandidateMarker.Auto();
        intersections.Clear();
        float intersectionMinimum = float.PositiveInfinity;
        float intersectionMaximum = float.NegativeInfinity;

        hasPlaneTouchingEdges = false;
        intersectionSegmentCount = 0;
        bool hasPositiveTouchingEdge = false;
        bool hasNegativeTouchingEdge = false;

        if (sourceVertexPlaneDistances == null ||
            sourceVertexPlaneDistances.Length < sourceVertices.Count ||
            sourceVertexPlaneDistanceGenerations == null ||
            sourceVertexPlaneDistanceGenerations.Length < sourceVertices.Count ||
            triangleClassificationsBySubMesh == null ||
            triangleClassificationsBySubMesh.Count !=
                sourceTrianglesBySubMesh.Count ||
            intersectionPointBuffer == null)
        {
            failureReason =
                "Cut Plane検証結果の作業バッファ構成がSource Meshと一致していません。";
            return false;
        }

        int currentPlaneDistanceGeneration =
            AdvancePlaneDistanceGeneration(
                sourceVertexPlaneDistanceGenerations,
                ref planeDistanceGeneration);

        float allowedMinimum =
            cutRangeMinimum -
            cutRangeGeometryEpsilon;

        float allowedMaximum =
            cutRangeMaximum +
            cutRangeGeometryEpsilon;

        for (int sub = 0; sub < sourceTrianglesBySubMesh.Count; sub++)
        {
            if (triangleClassificationsBySubMesh[sub] == null ||
                triangleClassificationsBySubMesh[sub].Length < sourceTrianglesBySubMesh[sub].Count / 3)
            {
                failureReason =
                    $"SubMesh {sub} のTriangle分類バッファ数が一致していません。";
                return false;
            }
        }

        bvhFaces?.Classify(cutPlane, geometryEpsilon);
        int intersectionTriangles = 0;
        // 元のSubMesh・面順を維持し、遠方の面をまとめて飛ばす。
        for (int subMeshIndex = 0; subMeshIndex < sourceTrianglesBySubMesh.Count; subMeshIndex++)
        {
            List<int> triangles = sourceTrianglesBySubMesh[subMeshIndex];
            byte[] classifications = triangleClassificationsBySubMesh[subMeshIndex];
            for (int face = bvhFaces?.NextNearFace(subMeshIndex, 0) ?? 0; face < triangles.Count / 3;
                 face = bvhFaces?.NextNearFace(subMeshIndex, face + 1) ?? face + 1)
            {
                int triangleIndex = face * 3;
                int indexA =
                    triangles[triangleIndex];

                int indexB =
                    triangles[triangleIndex + 1];

                int indexC =
                    triangles[triangleIndex + 2];

                Vector3 positionA =
                    sourceVertices[indexA];

                Vector3 positionB =
                    sourceVertices[indexB];

                Vector3 positionC =
                    sourceVertices[indexC];

                float distanceA =
                    GetOrCalculatePlaneDistance(
                        indexA,
                        positionA,
                        cutPlane,
                        sourceVertexPlaneDistances,
                        sourceVertexPlaneDistanceGenerations,
                        currentPlaneDistanceGeneration);

                float distanceB =
                    GetOrCalculatePlaneDistance(
                        indexB,
                        positionB,
                        cutPlane,
                        sourceVertexPlaneDistances,
                        sourceVertexPlaneDistanceGenerations,
                        currentPlaneDistanceGeneration);

                float distanceC =
                    GetOrCalculatePlaneDistance(
                        indexC,
                        positionC,
                        cutPlane,
                        sourceVertexPlaneDistances,
                        sourceVertexPlaneDistanceGenerations,
                        currentPlaneDistanceGeneration);

                if (!IsFinite(distanceA) ||
                    !IsFinite(distanceB) ||
                    !IsFinite(distanceC))
                {
                    failureReason =
                        "Cut Range検証中のPlane距離計算でNaN / Infinityを検出しました。";
                    return false;
                }

                // 詳細判定が必要な面だけ距離をキャッシュする。一括判定した面には距離を持たない。

                byte triangleClassification =
                    MeshPlaneSplitter.ClassifyTriangle(
                        distanceA,
                        distanceB,
                        distanceC,
                        geometryEpsilon);

                classifications[face] = triangleClassification;

                if (triangleClassification !=
                    MeshPlaneSplitter.TRIANGLE_CLASSIFICATION_INTERSECTING)
                {
                    // 平面上の辺を挟んで正負のTriangleが隣接する場合、境界はSplitterで復元する。
                    // 両側に候補辺がある場合だけ追加の隣接解析を実行する。
                    if (!hasPositiveTouchingEdge || !hasNegativeTouchingEdge)
                    {
                        bool onPlaneA = Mathf.Abs(distanceA) <= geometryEpsilon;
                        bool onPlaneB = Mathf.Abs(distanceB) <= geometryEpsilon;
                        bool onPlaneC = Mathf.Abs(distanceC) <= geometryEpsilon;
                        bool hasTwoOnPlaneVertices = onPlaneA
                            ? onPlaneB != onPlaneC
                            : onPlaneB && onPlaneC;
                        if (hasTwoOnPlaneVertices)
                        {
                            hasPositiveTouchingEdge |= triangleClassification ==
                                MeshPlaneSplitter.TRIANGLE_CLASSIFICATION_POSITIVE;
                            hasNegativeTouchingEdge |= triangleClassification ==
                                MeshPlaneSplitter.TRIANGLE_CLASSIFICATION_NEGATIVE;
                        }
                    }
                    continue;
                }

                intersectionTriangles++;
                if (!TryGetTrianglePlaneIntersectionPoints(
                        positionA,
                        positionB,
                        positionC,
                        distanceA,
                        distanceB,
                        distanceC,
                        geometryEpsilon,
                        intersectionPointBuffer,
                        out TriangleRangeIntersections triangleIntersections,
                        out failureReason))
                {
                    return false;
                }
                triangleIntersections.FaceKey = GetCutFaceKey(subMeshIndex, face);
                intersections.Add(triangleIntersections);

                if (intersectionPointBuffer.Count < 2)
                {
                    continue;
                }

                intersectionSegmentCount++;

                for (int pointIndex = 0;
                     pointIndex < intersectionPointBuffer.Count;
                     pointIndex++)
                {
                    Vector3 pointInCutRangeSpace =
                        sourceToCutRangeSpace.MultiplyPoint3x4(
                            intersectionPointBuffer[pointIndex]);

                    if (!IsFinite(
                            pointInCutRangeSpace))
                    {
                        failureReason =
                            "切断境界点をCut Range空間へ変換できませんでした。";
                        return false;
                    }

                    float axisPosition =
                        GetAxisValue(
                            pointInCutRangeSpace,
                            cutRangeAxis);

                    intersectionMinimum =
                        Mathf.Min(
                            intersectionMinimum,
                            axisPosition);

                    intersectionMaximum =
                        Mathf.Max(
                            intersectionMaximum,
                            axisPosition);

                    // 一度でも許容範囲外へ出た切断境界は、残りTriangleを調べても
                    // 有効候補へ戻らないため、この候補の走査をここで終了する。
                    if (intersectionMinimum < allowedMinimum ||
                        intersectionMaximum > allowedMaximum)
                    {
                        failureReason =
                            "Cut Planeの実切断境界がCut Range外まで到達します。" +
                            $" Boundary=[{intersectionMinimum:F6}, {intersectionMaximum:F6}]," +
                            $" Allowed=[{cutRangeMinimum:F6}, {cutRangeMaximum:F6}]," +
                            $" Axis={cutRangeAxis}";
                        return false;
                    }
                }
            }
        }

        hasPlaneTouchingEdges = hasPositiveTouchingEdge && hasNegativeTouchingEdge;
        if (intersectionSegmentCount == 0 && !hasPlaneTouchingEdges)
        {
            failureReason =
                "Cut PlaneとMeshから有効な切断境界を取得できませんでした。";
            return false;
        }

        // 各交差Triangleから作れる境界線分は最大1本。Plane上の共有辺を
        // 追加できない候補で3本未満なら、閉じたCDT領域は成立しない。
        // 短い線分も数えるため、位置Epsilonで統合済みのSegment数では判定しない。
        if (!hasPlaneTouchingEdges && intersectionTriangles < 3)
        {
            failureReason = $"切断境界の事前検証: 交差Triangleが3枚未満です。Count={intersectionTriangles}";
            return false;
        }

        failureReason = null;
        return true;
    }

    private static float GetOrCalculatePlaneDistance(
        int sourceVertexIndex,
        Vector3 sourceVertexPosition,
        Plane cutPlane,
        float[] sourceVertexPlaneDistances,
        int[] sourceVertexPlaneDistanceGenerations,
        int currentPlaneDistanceGeneration)
    {
        if (sourceVertexPlaneDistanceGenerations[sourceVertexIndex] ==
            currentPlaneDistanceGeneration)
        {
            return sourceVertexPlaneDistances[sourceVertexIndex];
        }

        float distance =
            cutPlane.GetDistanceToPoint(sourceVertexPosition);

        sourceVertexPlaneDistances[sourceVertexIndex] =
            distance;

        // 候補ごとのArray.Clearを避けながら、同じSource Vertexの値が
        // どのPlane候補で計算されたものかを識別する。
        sourceVertexPlaneDistanceGenerations[sourceVertexIndex] =
            currentPlaneDistanceGeneration;

        return distance;
    }

    private static int AdvancePlaneDistanceGeneration(
        int[] sourceVertexPlaneDistanceGenerations,
        ref int planeDistanceGeneration)
    {
        if (planeDistanceGeneration == int.MaxValue)
        {
            // 通常経路では全配列をClearしない。Generationが一周する時だけ
            // 既存タグを無効化し、過去候補の値を新候補のキャッシュと誤認しないようにする。
            Array.Clear(
                sourceVertexPlaneDistanceGenerations,
                0,
                sourceVertexPlaneDistanceGenerations.Length);

            planeDistanceGeneration = 1;
            return planeDistanceGeneration;
        }

        planeDistanceGeneration++;
        return planeDistanceGeneration;
    }

    internal struct RangeIntersection
    {
        internal float Weight;
        internal Vector3 Position;
        internal bool HasValue;
    }

    internal struct TriangleRangeIntersections
    {
        internal long FaceKey;
        internal RangeIntersection AB, BC, CA;
    }

    internal static long GetCutFaceKey(int subMesh, int face) => ((long)subMesh << 32) | (uint)face;

    private static bool TryGetTrianglePlaneIntersectionPoints(
        Vector3 positionA,
        Vector3 positionB,
        Vector3 positionC,
        float distanceA,
        float distanceB,
        float distanceC,
        float geometryEpsilon,
        List<Vector3> intersectionPoints,
        out TriangleRangeIntersections intersections,
        out string failureReason)
    {
        intersectionPoints.Clear();
        intersections = default;

        if (!TryAddTrianglePlaneIntersectionPoint(
                positionA,
                positionB,
                distanceA,
                distanceB,
                geometryEpsilon,
                intersectionPoints,
                out intersections.AB,
                out failureReason) ||
            !TryAddTrianglePlaneIntersectionPoint(
                positionB,
                positionC,
                distanceB,
                distanceC,
                geometryEpsilon,
                intersectionPoints,
                out intersections.BC,
                out failureReason) ||
            !TryAddTrianglePlaneIntersectionPoint(
                positionC,
                positionA,
                distanceC,
                distanceA,
                geometryEpsilon,
                intersectionPoints,
                out intersections.CA,
                out failureReason))
        {
            return false;
        }

        failureReason = null;
        return true;
    }

    private static bool TryAddTrianglePlaneIntersectionPoint(
        Vector3 currentPosition,
        Vector3 nextPosition,
        float currentDistance,
        float nextDistance,
        float geometryEpsilon,
        List<Vector3> intersectionPoints,
        out RangeIntersection cachedIntersection,
        out string failureReason)
    {
        cachedIntersection = default;
        if (Mathf.Abs(currentDistance) <=
            geometryEpsilon)
        {
            AddDistinctIntersectionPoint(
                intersectionPoints,
                currentPosition,
                geometryEpsilon);
        }

        bool crossesPlane =
            (currentDistance > geometryEpsilon &&
             nextDistance < -geometryEpsilon) ||
            (currentDistance < -geometryEpsilon &&
             nextDistance > geometryEpsilon);

        if (!crossesPlane)
        {
            failureReason = null;
            return true;
        }

        float denominator =
            currentDistance - nextDistance;

        if (Mathf.Abs(denominator) <=
            Mathf.Epsilon)
        {
            failureReason =
                "TriangleとPlaneの交点補間に必要な距離差が0になりました。";
            return false;
        }

        float interpolation =
            Mathf.Clamp01(
                currentDistance /
                denominator);

        Vector3 intersectionPoint =
            Vector3.Lerp(
                currentPosition,
                nextPosition,
                interpolation);

        if (!IsFinite(
                intersectionPoint))
        {
            failureReason =
                "TriangleとPlaneの交点計算でNaN / Infinityを検出しました。";
            return false;
        }

        AddDistinctIntersectionPoint(
            intersectionPoints,
            intersectionPoint,
            geometryEpsilon);

        // Clippingは共有辺を正→負に補間する。同じ向きの結果だけ引き継ぐ。
        if (currentDistance > 0f)
            cachedIntersection = new RangeIntersection { Weight = interpolation, Position = intersectionPoint, HasValue = true };

        failureReason = null;
        return true;
    }

    private static void AddDistinctIntersectionPoint(
        List<Vector3> points,
        Vector3 point,
        float geometryEpsilon)
    {
        for (int i = 0;
             i < points.Count;
             i++)
        {
            if (ArePositionsClose(
                    points[i],
                    point,
                    geometryEpsilon))
            {
                return;
            }
        }

        points.Add(
            point);
    }

    private static int[] AcquireSourceVertexPlaneDistanceGenerationBuffer(
        int requiredLength,
        out bool returnToPool,
        out int planeDistanceGeneration)
    {
        int[] retainedBuffer =
            sourceVertexPlaneDistanceGenerationBuffer;

        if (retainedBuffer != null &&
            requiredLength <= retainedBuffer.Length &&
            Interlocked.CompareExchange(
                ref sourceVertexPlaneDistanceGenerationBufferLeaseState,
                1,
                0) == 0)
        {
            returnToPool = false;
            planeDistanceGeneration =
                sourceVertexPlaneDistanceGeneration;
            return retainedBuffer;
        }

        // 未準備の入力や再入時には共有ArrayPoolを使う。
        // Pool配列は以前の利用者の値を保持し得るため、取得時に今回使う範囲だけ初期化する。
        int[] rentedBuffer =
            ArrayPool<int>.Shared.Rent(requiredLength);

        Array.Clear(
            rentedBuffer,
            0,
            requiredLength);

        returnToPool = true;
        planeDistanceGeneration = 0;
        return rentedBuffer;
    }

    private static void ReleaseSourceVertexPlaneDistanceGenerationBuffer(
        int[] buffer,
        bool returnToPool,
        int planeDistanceGeneration)
    {
        if (buffer == null)
        {
            return;
        }

        if (returnToPool)
        {
            ArrayPool<int>.Shared.Return(
                buffer,
                false);
            return;
        }

        sourceVertexPlaneDistanceGeneration =
            planeDistanceGeneration;

        Interlocked.Exchange(
            ref sourceVertexPlaneDistanceGenerationBufferLeaseState,
            0);
    }

    private static bool TryCutWithFallbackPlanes(
        IReadOnlyList<Vector3> sourceVertices,
        IReadOnlyList<List<int>> sourceTrianglesBySubMesh,
        float[] sourceVertexPlaneDistances,
        int[] sourceVertexPlaneDistanceGenerations,
        ref int planeDistanceGeneration,
        IReadOnlyList<byte[]> triangleClassificationsBySubMesh,
        BvhPlaneFaces bvhFaces,
        List<TriangleRangeIntersections> intersections,
        IReadOnlyList<Vector3> localTipPositions,
        IReadOnlyList<Vector3> localRootPositions,
        ref CutRangeMatrices cutRangeMatrices,
        MeshCutRangeAxis cutRangeAxis,
        Bounds cutRangeSpaceBounds,
        float cutRangeMinimum,
        float cutRangeMaximum,
        float geometryEpsilon,
        float cutRangeGeometryEpsilon,
        List<Vector3> intersectionPointBuffer,
        List<Plane> testedPlanes,
        Func<Plane, bool, int, string> trySplitCandidate,
        out string failureReason)
    {
        Matrix4x4 sourceToCutRangeSpace = cutRangeMatrices.SourceToRange;

        Vector3 cutRangeAxisNormal =
            GetAxisDirection(
                cutRangeAxis);

        using var axisPositionsLease = EnemyCutListPool<float>.Get(out var candidateAxisPositions);
        int axisPositionCapacity = localTipPositions.Count + 1;
        if (candidateAxisPositions.Capacity < axisPositionCapacity)
            candidateAxisPositions.Capacity = axisPositionCapacity;

        for (int sampleIndex = localTipPositions.Count - 1;
             sampleIndex >= 0;
             sampleIndex--)
        {
            Vector3 centerInCutRangeSpace =
                sourceToCutRangeSpace.MultiplyPoint3x4(
                    GetBladeCenter(
                        localTipPositions[sampleIndex],
                        localRootPositions[sampleIndex]));

            if (!IsFinite(
                    centerInCutRangeSpace))
            {
                continue;
            }

            AddDistinctAxisPosition(
                candidateAxisPositions,
                ClampAxisPositionInsideRange(
                    GetAxisValue(
                        centerInCutRangeSpace,
                        cutRangeAxis),
                    cutRangeMinimum,
                    cutRangeMaximum,
                    cutRangeGeometryEpsilon),
                cutRangeGeometryEpsilon);
        }

        AddDistinctAxisPosition(
            candidateAxisPositions,
            (cutRangeMinimum + cutRangeMaximum) * 0.5f,
            cutRangeGeometryEpsilon);

        // Y軸の上限付近では複雑な切断境界による分割失敗が計測されているため、
        // 既存候補を低い位置から試す。成功率を維持するため候補自体は除外しない。
        // X/Z軸の切断では高さを表さないため、従来の軌跡順を維持する。
        if (cutRangeAxis == MeshCutRangeAxis.Y)
        {
            candidateAxisPositions.Sort();
        }

        // 軌跡由来の位置と中央が同じ開放境界を横切る場合に備える。
        // 追加候補は幅の内側に限定し、既存候補が成功したら追加の交差・分割判定を行わない。
        // 中央に近い順に探索し、範囲端に偏ったPlaneの繰り返しを避ける。
        for (int offset = 1; offset <= 3; offset++)
        {
            float fractionOffset = offset * 0.125f;
            AddDistinctAxisPosition(candidateAxisPositions,
                ClampAxisPositionInsideRange(Mathf.Lerp(cutRangeMinimum, cutRangeMaximum, 0.5f - fractionOffset),
                    cutRangeMinimum, cutRangeMaximum, cutRangeGeometryEpsilon), cutRangeGeometryEpsilon);
            AddDistinctAxisPosition(candidateAxisPositions,
                ClampAxisPositionInsideRange(Mathf.Lerp(cutRangeMinimum, cutRangeMaximum, 0.5f + fractionOffset),
                    cutRangeMinimum, cutRangeMaximum, cutRangeGeometryEpsilon), cutRangeGeometryEpsilon);
        }

        string lastFailureReason = null;
        string lastSplitFailure = null;

        // 直交Planeが全て失敗した時だけ、中央を通る小さな傾きの候補を最大4つ試す。
        // Bounds内の最大軸方向変位を許容半幅より小さく制限する。
        Vector3 tangentA = cutRangeAxis == MeshCutRangeAxis.X ? Vector3.up : Vector3.right;
        Vector3 tangentB = Vector3.Cross(cutRangeAxisNormal, tangentA);
        float rangeHalfWidth = (cutRangeMaximum - cutRangeMinimum) * 0.5f;
        float tiltMargin = Mathf.Max(0.0f, rangeHalfWidth - cutRangeGeometryEpsilon * 2.0f) * 0.5f;
        int axisCandidateCount = candidateAxisPositions.Count;
        for (int candidateIndex = 0;
             candidateIndex < axisCandidateCount + 4;
             candidateIndex++)
        {
            bool isTilted = candidateIndex >= axisCandidateCount;
            float axisPosition = isTilted
                ? cutRangeMinimum + rangeHalfWidth
                : candidateAxisPositions[candidateIndex];
            Vector3 candidateNormalInRangeSpace = cutRangeAxisNormal;
            if (isTilted)
            {
                int tiltIndex = candidateIndex - axisCandidateCount;
                Vector3 tangent = tiltIndex < 2 ? tangentA : tangentB;
                Vector3 extents = cutRangeSpaceBounds.extents;
                float tangentRadius = Mathf.Abs(tangent.x) * extents.x +
                    Mathf.Abs(tangent.y) * extents.y + Mathf.Abs(tangent.z) * extents.z;
                if (tiltMargin <= 0.0f || tangentRadius <= cutRangeGeometryEpsilon)
                    continue;
                float tilt = Mathf.Min(0.2f, tiltMargin / tangentRadius);
                candidateNormalInRangeSpace += tangent * ((tiltIndex % 2 == 0) ? tilt : -tilt);
            }
            Vector3 planePointInCutRangeSpace =
                cutRangeSpaceBounds.center;

            SetAxisValue(
                ref planePointInCutRangeSpace,
                cutRangeAxis,
                axisPosition);

            // TransformPlaneは非単位Scaleで法線と距離の縮尺がずれる場合がある。
            // Plane上の点と逆転置法線から再構成し、Source空間での切断位置を維持する。
            Vector3 planePointInSourceSpace =
                cutRangeMatrices.RangeToSource.MultiplyPoint3x4(
                    planePointInCutRangeSpace);

            Vector3 planeNormalInSourceSpace =
                cutRangeMatrices.SourceToRangeTranspose.MultiplyVector(
                    candidateNormalInRangeSpace);

            Plane planeInSourceSpace =
                new Plane(
                    planeNormalInSourceSpace,
                    planePointInSourceSpace);

            if (!IsFinite(planePointInSourceSpace) ||
                !IsFinite(planeInSourceSpace.normal) ||
                planeInSourceSpace.normal.sqrMagnitude <=
                    MIN_DIRECTION_SQR_MAGNITUDE ||
                !IsFinite(planeInSourceSpace.distance))
            {
                lastFailureReason =
                    "代替PlaneをSource空間へ変換できませんでした。";
                continue;
            }

            if (!RegisterNewPlane(testedPlanes, planeInSourceSpace))
                continue;

            if (!TryValidateCutPlaneWithinRange(
                    sourceVertices,
                    sourceTrianglesBySubMesh,
                    sourceVertexPlaneDistances,
                    sourceVertexPlaneDistanceGenerations,
                    ref planeDistanceGeneration,
                    triangleClassificationsBySubMesh,
                    bvhFaces,
                    intersections,
                    planeInSourceSpace,
                    sourceToCutRangeSpace,
                    cutRangeAxis,
                    cutRangeMinimum,
                    cutRangeMaximum,
                    geometryEpsilon,
                    cutRangeGeometryEpsilon,
                    intersectionPointBuffer,
                    out bool hasPlaneTouchingEdges,
                    out int intersectionSegmentCount,
                    out string candidateFailureReason))
            {
                lastFailureReason =
                    candidateFailureReason;
                continue;
            }

            string splitFailure = trySplitCandidate(planeInSourceSpace, hasPlaneTouchingEdges, intersectionSegmentCount);

            if (splitFailure != null)
            {
                lastSplitFailure = splitFailure;
                continue;
            }

            failureReason = null;
            return true;
        }

        failureReason =
            lastSplitFailure ?? lastFailureReason ??
            "Cut Range内でMeshを2分割できる代替Plane候補がありませんでした。";

        return false;
    }

    private static bool RegisterNewPlane(List<Plane> testedPlanes, Plane plane)
    {
        // 近接Planeでも頂点の正負分類が変わることがあるため、完全一致だけを除外する。
        foreach (Plane testedPlane in testedPlanes)
        {
            if (testedPlane.normal.Equals(plane.normal) && testedPlane.distance == plane.distance)
                return false;
        }
        testedPlanes.Add(plane);
        return true;
    }

    private static float ClampAxisPositionInsideRange(
        float axisPosition,
        float cutRangeMinimum,
        float cutRangeMaximum,
        float cutRangeGeometryEpsilon)
    {
        float rangeWidth =
            cutRangeMaximum - cutRangeMinimum;

        float inset =
            Mathf.Min(
                cutRangeGeometryEpsilon * 2.0f,
                rangeWidth * 0.25f);

        float safeMinimum =
            cutRangeMinimum + inset;

        float safeMaximum =
            cutRangeMaximum - inset;

        if (safeMinimum >= safeMaximum)
        {
            return (cutRangeMinimum + cutRangeMaximum) * 0.5f;
        }

        return Mathf.Clamp(
            axisPosition,
            safeMinimum,
            safeMaximum);
    }

    private static void AddDistinctAxisPosition(
        List<float> axisPositions,
        float axisPosition,
        float cutRangeGeometryEpsilon)
    {
        for (int i = 0;
             i < axisPositions.Count;
             i++)
        {
            if (Mathf.Abs(
                    axisPositions[i] - axisPosition) <=
                cutRangeGeometryEpsilon)
            {
                return;
            }
        }

        axisPositions.Add(
            axisPosition);
    }

    private static Vector3 GetAxisDirection(
        MeshCutRangeAxis axis)
    {
        switch (axis)
        {
            case MeshCutRangeAxis.X:
                return Vector3.right;

            case MeshCutRangeAxis.Y:
                return Vector3.up;

            case MeshCutRangeAxis.Z:
                return Vector3.forward;

            default:
                return Vector3.up;
        }
    }

    internal static bool TryCalculateMeshBoundsInSpace(
        Mesh sourceMesh,
        Matrix4x4 sourceToTargetSpace,
        out Bounds bounds)
    {
        bounds = default;

        if (sourceMesh == null ||
            sourceMesh.vertexCount == 0)
        {
            return false;
        }

        Vector3[] sourceVertices =
            sourceMesh.vertices;

        return TryCalculateMeshBoundsInSpace(
            sourceVertices,
            sourceToTargetSpace,
            out bounds);
    }

    private static bool TryCalculateMeshBoundsInSpace(
        IReadOnlyList<Vector3> sourceVertices,
        Matrix4x4 sourceToTargetSpace,
        out Bounds bounds)
    {
        bounds = default;

        if (sourceVertices == null ||
            sourceVertices.Count == 0)
        {
            return false;
        }

        Vector3 firstVertex =
            sourceToTargetSpace.MultiplyPoint3x4(
                sourceVertices[0]);

        if (!IsFinite(firstVertex))
        {
            return false;
        }

        bounds =
            new Bounds(
                firstVertex,
                Vector3.zero);

        for (int i = 1; i < sourceVertices.Count; i++)
        {
            Vector3 vertex =
                sourceToTargetSpace.MultiplyPoint3x4(
                    sourceVertices[i]);

            if (!IsFinite(vertex))
            {
                return false;
            }

            bounds.Encapsulate(
                vertex);
        }

        return true;
    }

    private static bool IsFinite(
        Vector3 value)
    {
        return !float.IsNaN(value.x) &&
               !float.IsInfinity(value.x) &&
               !float.IsNaN(value.y) &&
               !float.IsInfinity(value.y) &&
               !float.IsNaN(value.z) &&
               !float.IsInfinity(value.z);
    }

    private static bool IsFinite(
        float value)
    {
        return !float.IsNaN(value) &&
               !float.IsInfinity(value);
    }

    /// <summary>
    /// Scene表示と実行時切断で同じ設定値を使えるよう、
    /// Mesh Bounds内の切断位置有効範囲をBoundsとして計算する。
    /// </summary>
    internal static bool TryCalculateCutRangeBounds(
        Bounds sourceBounds,
        MeshCutRangeAxis cutRangeAxis,
        float cutRangeMinimumNormalized,
        float cutRangeMaximumNormalized,
        out Bounds cutRangeBounds)
    {
        cutRangeBounds = default;

        if (cutRangeMinimumNormalized < 0.0f ||
            cutRangeMinimumNormalized > 1.0f ||
            cutRangeMaximumNormalized < 0.0f ||
            cutRangeMaximumNormalized > 1.0f ||
            cutRangeMinimumNormalized >= cutRangeMaximumNormalized)
        {
            return false;
        }

        Vector3 minimum =
            sourceBounds.min;

        Vector3 maximum =
            sourceBounds.max;

        float axisMinimum = GetAxisValue(
            minimum,
            cutRangeAxis);

        float axisMaximum = GetAxisValue(
            maximum,
            cutRangeAxis);

        if (axisMaximum <= axisMinimum)
        {
            return false;
        }

        SetAxisValue(
            ref minimum,
            cutRangeAxis,
            Mathf.Lerp(
                axisMinimum,
                axisMaximum,
                cutRangeMinimumNormalized));

        SetAxisValue(
            ref maximum,
            cutRangeAxis,
            Mathf.Lerp(
                axisMinimum,
                axisMaximum,
                cutRangeMaximumNormalized));

        cutRangeBounds.SetMinMax(
            minimum,
            maximum);

        return true;
    }

    private static float GetAxisValue(
        Vector3 value,
        MeshCutRangeAxis axis)
    {
        switch (axis)
        {
            case MeshCutRangeAxis.X:
                return value.x;

            case MeshCutRangeAxis.Y:
                return value.y;

            case MeshCutRangeAxis.Z:
                return value.z;

            default:
                return value.y;
        }
    }

    private static void SetAxisValue(
        ref Vector3 value,
        MeshCutRangeAxis axis,
        float axisValue)
    {
        switch (axis)
        {
            case MeshCutRangeAxis.X:
                value.x = axisValue;
                break;

            case MeshCutRangeAxis.Y:
                value.y = axisValue;
                break;

            case MeshCutRangeAxis.Z:
                value.z = axisValue;
                break;
        }
    }

    // 候補が共有するのは同じ要求の行列だけ。実際に使う変換を初回に求める。
    private struct CutRangeMatrices
    {
        internal readonly Matrix4x4 SourceToRange;
        private Matrix4x4? rangeToSource;
        private Matrix4x4? rangeToSourceTranspose;
        private Matrix4x4? sourceToRangeTranspose;

        internal CutRangeMatrices(Matrix4x4 sourceToRange)
        {
            SourceToRange = sourceToRange;
            rangeToSource = null;
            rangeToSourceTranspose = null;
            sourceToRangeTranspose = null;
        }

        internal Matrix4x4 RangeToSource
        {
            get
            {
                rangeToSource ??= SourceToRange.inverse;
                return rangeToSource.Value;
            }
        }

        internal Matrix4x4 RangeToSourceTranspose
        {
            get
            {
                rangeToSourceTranspose ??= RangeToSource.transpose;
                return rangeToSourceTranspose.Value;
            }
        }

        internal Matrix4x4 SourceToRangeTranspose
        {
            get
            {
                sourceToRangeTranspose ??= SourceToRange.transpose;
                return sourceToRangeTranspose.Value;
            }
        }
    }

    internal readonly struct CutBoundaryRange
    {
        private const string MissingBoundary = "最終切断境界点が取得できませんでした。";
        private const string InvalidPosition = "最終CutSegmentをCut Range空間へ変換できませんでした。";

        private readonly Matrix4x4 sourceToRange;
        private readonly MeshCutRangeAxis axis;
        private readonly float minimum;
        private readonly float maximum;
        private readonly float epsilon;

        internal CutBoundaryRange(Matrix4x4 sourceToRange, MeshCutRangeAxis axis,
            float minimum, float maximum, float epsilon)
        {
            this.sourceToRange = sourceToRange;
            this.axis = axis;
            this.minimum = minimum;
            this.maximum = maximum;
            this.epsilon = epsilon;
        }

        internal string ValidateSegments(List<MeshPlaneSplitter.CutSegment> segments)
        {
            if (segments.Count == 0)
                return MissingBoundary;

            float boundaryMinimum = float.PositiveInfinity;
            float boundaryMaximum = float.NegativeInfinity;
            foreach (var segment in segments)
            {
                if (!TryExpand(segment.First, ref boundaryMinimum, ref boundaryMaximum) ||
                    !TryExpand(segment.Second, ref boundaryMinimum, ref boundaryMaximum))
                    return InvalidPosition;
            }
            return ValidateExtents(boundaryMinimum, boundaryMaximum);
        }

        internal string ValidateNodes(List<CutBoundaryPlanarGraph.Node> nodes)
        {
            if (nodes.Count == 0)
                return MissingBoundary;

            float boundaryMinimum = float.PositiveInfinity;
            float boundaryMaximum = float.NegativeInfinity;
            foreach (var node in nodes)
            {
                if (!TryExpand(node.Position, ref boundaryMinimum, ref boundaryMaximum))
                    return InvalidPosition;
            }
            return ValidateExtents(boundaryMinimum, boundaryMaximum);
        }

        internal string ValidateRepairedEdges(Vector3 first, Vector3 sharedPoint, Vector3 last)
        {
            // 修復で入れ替わった2本の辺を、従来と同じ端点順で検証する。
            float boundaryMinimum = float.PositiveInfinity;
            float boundaryMaximum = float.NegativeInfinity;
            if (!TryExpand(first, ref boundaryMinimum, ref boundaryMaximum) ||
                !TryExpand(sharedPoint, ref boundaryMinimum, ref boundaryMaximum) ||
                !TryExpand(sharedPoint, ref boundaryMinimum, ref boundaryMaximum) ||
                !TryExpand(last, ref boundaryMinimum, ref boundaryMaximum))
                return InvalidPosition;
            return ValidateExtents(boundaryMinimum, boundaryMaximum);
        }

        private bool TryExpand(Vector3 point, ref float boundaryMinimum, ref float boundaryMaximum)
        {
            Vector3 pointInCutRangeSpace = sourceToRange.MultiplyPoint3x4(point);
            if (!IsFinite(pointInCutRangeSpace))
                return false;

            float axisPosition = GetAxisValue(pointInCutRangeSpace, axis);
            boundaryMinimum = Mathf.Min(boundaryMinimum, axisPosition);
            boundaryMaximum = Mathf.Max(boundaryMaximum, axisPosition);
            return true;
        }

        private string ValidateExtents(float boundaryMinimum, float boundaryMaximum)
        {
            float allowedMinimum = minimum - epsilon;
            float allowedMaximum = maximum + epsilon;
            if (boundaryMinimum < allowedMinimum || boundaryMaximum > allowedMaximum)
            {
                return "最終切断境界がCut Range外まで到達したため、Mesh生成を中止しました。" +
                    $" Boundary=[{boundaryMinimum:F6}, {boundaryMaximum:F6}]," +
                    $" Allowed=[{minimum:F6}, {maximum:F6}]," +
                    $" Axis={axis}";
            }
            return null;
        }
    }

    private static bool IsValidVertexIndex(
        int index,
        int vertexCount)
    {
        return index >= 0 &&
               index < vertexCount;
    }

    private static bool ArePositionsClose(
        Vector3 first,
        Vector3 second,
        float geometryEpsilon)
    {
        return (first - second).sqrMagnitude <=
               geometryEpsilon * geometryEpsilon;
    }
}

// 切断の同期呼び出しごとに別のListを貸し出す。極端に大きい入力の容量はシーンをまたいで保持しない。
internal static class EnemyCutListPool<T>
{
    private const int MaximumRetainedCapacity = 1024;
    private static readonly ObjectPool<List<T>> pool =
        new ObjectPool<List<T>>(() => new List<T>(), actionOnRelease: Release, maxSize: 8);

    internal static PooledObject<List<T>> Get(out List<T> list) => pool.Get(out list);

    private static void Release(List<T> list)
    {
        list.Clear();
        if (list.Capacity > MaximumRetainedCapacity)
            list.Capacity = 0;
    }
}

/// <summary>
/// EnemyMeshCutterが付いているEnemy本体のローカル空間で、切断位置の有効範囲を定義する軸。
/// </summary>
public enum MeshCutRangeAxis
{
    X,
    Y,
    Z
}
