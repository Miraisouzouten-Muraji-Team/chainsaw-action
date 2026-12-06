using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// 指定されたPlaneでMeshを2つへ分割し、切断面を生成する。
/// </summary>
/// <remarks>
/// Enemy、攻撃、チェンソー、死亡処理、Rigidbody、Collider、飛散、分割回数は扱わない。
/// 入力MeshとPlaneが同じ座標空間で表現されていることを前提とする。
/// </remarks>
public sealed class MeshPlaneSplitter
{

    private (bool CapAttempted, bool CapSucceeded, bool PieceGenerationStarted,
        bool FinalMeshGenerationStarted, int DeferredSourceTriangles) normalSplitProgress;
    internal (bool CapAttempted, bool CapSucceeded, bool PieceGenerationStarted,
        bool FinalMeshGenerationStarted, int DeferredSourceTriangles) LastNormalSplitProgress => normalSplitProgress;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    // 8分割1回のCreatePieceMeshBuildersだけを対象にする。途中で文字列/配列を生成しない。
    private static bool targetCountBuilderDiagnosticsEnabled;
    private static bool captureCreatePieceBuilders;
    private static int newBuilderCount;
    private static int reusedBuilderCount;
    private static int newSourceIndexMapCount;
    private static int grownSourceIndexMapCount;
    private static int grownPositionCount;
    private static int grownNormalCount;
    private static int grownUvCount;
    private static int grownTangentCount;
    private static int grownConnectivityCount;
    private static int newSubMeshIndexListCount;
    private static int newTriangleAreaListCount;
    private static int releasedTrackedBuilderCount;
    private static int maximumUnusedVertexCapacity;
    private static int maximumPositionCapacity;
    private static int maximumVertexCount;
    private static long requestedVertexCapacitySum;
    private static long releasedVertexCountSum;
    private static long releasedVertexCapacitySum;
    private static long releasedNormalCapacitySum;
    private static long releasedUvCapacitySum;
    private static long releasedTangentCapacitySum;
    private static long releasedConnectivityCapacitySum;
    private static long releasedSourceIndexMapLengthSum;

    // 1回のTargetCount分割内での「Builder取得」ごとに保存する固定長テーブル。
    // 分割の計測区間内ではこの配列への整数書き込みだけを行う。
    // リトライが多い場合は記録を打ち切り、欠落件数を明示する。
    private const int MAX_BUILDER_CAPACITY_RECORDS = 96;
    private const int BUILDER_CAPACITY_RECORD_FIELD_COUNT = 29;
    private const int DIAGNOSTIC_BUILDER_ID = 0;
    private const int DIAGNOSTIC_WAS_NEW = 1;
    private const int DIAGNOSTIC_SOURCE_VERTEX_COUNT = 2;
    private const int DIAGNOSTIC_REQUESTED_CAPACITY = 3;
    private const int DIAGNOSTIC_POSITION_BEFORE = 4;
    private const int DIAGNOSTIC_NORMAL_BEFORE = 5;
    private const int DIAGNOSTIC_UV_BEFORE = 6;
    private const int DIAGNOSTIC_TANGENT_BEFORE = 7;
    private const int DIAGNOSTIC_POSITION_PREPARED = 8;
    private const int DIAGNOSTIC_NORMAL_PREPARED = 9;
    private const int DIAGNOSTIC_UV_PREPARED = 10;
    private const int DIAGNOSTIC_TANGENT_PREPARED = 11;
    private const int DIAGNOSTIC_INDEX_MAP_BEFORE = 12;
    private const int DIAGNOSTIC_INDEX_MAP_PREPARED = 13;
    private const int DIAGNOSTIC_FINAL_VERTEX_COUNT = 14;
    private const int DIAGNOSTIC_FINAL_POSITION_CAPACITY = 15;
    private const int DIAGNOSTIC_FINAL_NORMAL_CAPACITY = 16;
    private const int DIAGNOSTIC_FINAL_UV_CAPACITY = 17;
    private const int DIAGNOSTIC_FINAL_TANGENT_CAPACITY = 18;
    private const int DIAGNOSTIC_FINAL_INDEX_MAP_LENGTH = 19;
    private const int DIAGNOSTIC_POSITION_GROWTHS_DURING_BUILD = 20;
    private const int DIAGNOSTIC_NORMAL_GROWTHS_DURING_BUILD = 21;
    private const int DIAGNOSTIC_UV_GROWTHS_DURING_BUILD = 22;
    private const int DIAGNOSTIC_TANGENT_GROWTHS_DURING_BUILD = 23;
    private const int DIAGNOSTIC_TRIANGLE_INDEX_GROWTHS = 24;
    private const int DIAGNOSTIC_TRIANGLE_AREA_GROWTHS = 25;
    private const int DIAGNOSTIC_FINAL_TRIANGLE_INDEX_COUNT = 26;
    private const int DIAGNOSTIC_FINAL_TRIANGLE_INDEX_CAPACITY = 27;
    private const int DIAGNOSTIC_RELEASED = 28;

    private static readonly int[,] builderCapacityRecords =
        new int[MAX_BUILDER_CAPACITY_RECORDS, BUILDER_CAPACITY_RECORD_FIELD_COUNT];
    private static int builderCapacityRecordCount;
    private static int omittedBuilderCapacityRecordCount;
    private static int nextDiagnosticBuilderId;

    private static void RecordBuilderAcquisitionDetails(
        PieceMeshBuilder builder,
        bool isNew,
        int sourceVertexCount,
        int requestedCapacity,
        int positionCapacityBefore,
        int normalCapacityBefore,
        int uvCapacityBefore,
        int tangentCapacityBefore,
        int indexMapLengthBefore)
    {
        // この関数はCreatePieceMeshBuilders内の取得だけに呼ばれる。
        // Source Builder取得、通常2分割、プールのWarmupは対象にしない。
        if (builderCapacityRecordCount == MAX_BUILDER_CAPACITY_RECORDS)
        {
            omittedBuilderCapacityRecordCount++;
            builder.DiagnosticRecordIndex = -1;
            return;
        }

        int index = builderCapacityRecordCount++;
        builder.DiagnosticRecordIndex = index;
        builder.DiagnosticPositionGrowthCount = 0;
        builder.DiagnosticNormalGrowthCount = 0;
        builder.DiagnosticUvGrowthCount = 0;
        builder.DiagnosticTangentGrowthCount = 0;
        builder.DiagnosticTriangleIndexGrowthCount = 0;
        builder.DiagnosticTriangleAreaGrowthCount = 0;

        builderCapacityRecords[index, DIAGNOSTIC_BUILDER_ID] = builder.DiagnosticBuilderId;
        builderCapacityRecords[index, DIAGNOSTIC_WAS_NEW] = isNew ? 1 : 0;
        builderCapacityRecords[index, DIAGNOSTIC_SOURCE_VERTEX_COUNT] = sourceVertexCount;
        builderCapacityRecords[index, DIAGNOSTIC_REQUESTED_CAPACITY] = requestedCapacity;
        builderCapacityRecords[index, DIAGNOSTIC_POSITION_BEFORE] = positionCapacityBefore;
        builderCapacityRecords[index, DIAGNOSTIC_NORMAL_BEFORE] = normalCapacityBefore;
        builderCapacityRecords[index, DIAGNOSTIC_UV_BEFORE] = uvCapacityBefore;
        builderCapacityRecords[index, DIAGNOSTIC_TANGENT_BEFORE] = tangentCapacityBefore;
        builderCapacityRecords[index, DIAGNOSTIC_POSITION_PREPARED] = builder.Vertices.Capacity;
        builderCapacityRecords[index, DIAGNOSTIC_NORMAL_PREPARED] = builder.Normals.Capacity;
        builderCapacityRecords[index, DIAGNOSTIC_UV_PREPARED] = builder.Uv.Capacity;
        builderCapacityRecords[index, DIAGNOSTIC_TANGENT_PREPARED] = builder.Tangents.Capacity;
        builderCapacityRecords[index, DIAGNOSTIC_INDEX_MAP_BEFORE] = indexMapLengthBefore;
        builderCapacityRecords[index, DIAGNOSTIC_INDEX_MAP_PREPARED] = builder.SourceIndexMapLength;
        builderCapacityRecords[index, DIAGNOSTIC_RELEASED] = 0;
    }

    private static void LogIndividualBuilderCapacities()
    {
        if (builderCapacityRecordCount == 0)
        {
            return;
        }

        // StringBuilder・補間文字列・Debug.LogはTargetCount.Totalのスコープ終了後にのみ実行する。
        var message = new StringBuilder(4096);
        long estimatedNewBufferPayloadBytes = 0;
        for (int index = 0; index < builderCapacityRecordCount; index++)
        {
            if (index % 6 == 0)
            {
                if (message.Length != 0)
                {
                    Debug.Log(message.ToString());
                    message.Clear();
                }
                message.Append("[EnemyMeshCutBuilderCapacity] 取得順 / Builder別の詳細（CountとCapacityは要素数）\n");
            }

            int sourceCount = builderCapacityRecords[index, DIAGNOSTIC_SOURCE_VERTEX_COUNT];
            int requested = builderCapacityRecords[index, DIAGNOSTIC_REQUESTED_CAPACITY];
            int finalCount = builderCapacityRecords[index, DIAGNOSTIC_FINAL_VERTEX_COUNT];
            int finalCapacity = builderCapacityRecords[index, DIAGNOSTIC_FINAL_POSITION_CAPACITY];
            int unused = finalCapacity - finalCount;
            bool released = builderCapacityRecords[index, DIAGNOSTIC_RELEASED] != 0;
            bool newBuilder = builderCapacityRecords[index, DIAGNOSTIC_WAS_NEW] != 0;

            // Prepare時の新規配列だけを推定する。拡張時は差分でなく配列全体を計上。
            long estimatedBufferPayloadBytes = 0;
            if (builderCapacityRecords[index, DIAGNOSTIC_POSITION_PREPARED] >
                builderCapacityRecords[index, DIAGNOSTIC_POSITION_BEFORE])
            {
                estimatedBufferPayloadBytes +=
                    (long)builderCapacityRecords[index, DIAGNOSTIC_POSITION_PREPARED] * 12;
            }
            if (builderCapacityRecords[index, DIAGNOSTIC_NORMAL_PREPARED] >
                builderCapacityRecords[index, DIAGNOSTIC_NORMAL_BEFORE])
            {
                estimatedBufferPayloadBytes +=
                    (long)builderCapacityRecords[index, DIAGNOSTIC_NORMAL_PREPARED] * 12;
            }
            if (builderCapacityRecords[index, DIAGNOSTIC_UV_PREPARED] >
                builderCapacityRecords[index, DIAGNOSTIC_UV_BEFORE])
            {
                estimatedBufferPayloadBytes +=
                    (long)builderCapacityRecords[index, DIAGNOSTIC_UV_PREPARED] * 8;
            }
            if (builderCapacityRecords[index, DIAGNOSTIC_TANGENT_PREPARED] >
                builderCapacityRecords[index, DIAGNOSTIC_TANGENT_BEFORE])
            {
                estimatedBufferPayloadBytes +=
                    (long)builderCapacityRecords[index, DIAGNOSTIC_TANGENT_PREPARED] * 16;
            }
            if (builderCapacityRecords[index, DIAGNOSTIC_INDEX_MAP_PREPARED] >
                builderCapacityRecords[index, DIAGNOSTIC_INDEX_MAP_BEFORE])
            {
                estimatedBufferPayloadBytes +=
                    (long)builderCapacityRecords[index, DIAGNOSTIC_INDEX_MAP_PREPARED] * 4;
            }
            estimatedNewBufferPayloadBytes += estimatedBufferPayloadBytes;

            message.Append($"#{index + 1} BuilderId={builderCapacityRecords[index, DIAGNOSTIC_BUILDER_ID]} " +
                $"Mode={(newBuilder ? "New" : "Reuse")} SourceVertices={sourceCount} " +
                $"Requested={requested} FinalCount={(released ? finalCount.ToString() : "Unreleased")} " +
                $"Unused={(released ? unused.ToString() : "N/A")} " +
                $"Usage={(released && finalCapacity > 0 ? (double)finalCount * 100.0 / finalCapacity : 0.0):F1}% " +
                $"EstimatedPreparedBufferPayload={estimatedBufferPayloadBytes / 1024.0:F1}KiB\n");
            message.Append($"  Position={builderCapacityRecords[index, DIAGNOSTIC_POSITION_BEFORE]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_POSITION_PREPARED]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_FINAL_POSITION_CAPACITY]}, " +
                $"Normal={builderCapacityRecords[index, DIAGNOSTIC_NORMAL_BEFORE]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_NORMAL_PREPARED]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_FINAL_NORMAL_CAPACITY]}, " +
                $"UV={builderCapacityRecords[index, DIAGNOSTIC_UV_BEFORE]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_UV_PREPARED]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_FINAL_UV_CAPACITY]}, " +
                $"Tangent={builderCapacityRecords[index, DIAGNOSTIC_TANGENT_BEFORE]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_TANGENT_PREPARED]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_FINAL_TANGENT_CAPACITY]}\n");
            message.Append($"  SourceIndexMap={builderCapacityRecords[index, DIAGNOSTIC_INDEX_MAP_BEFORE]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_INDEX_MAP_PREPARED]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_FINAL_INDEX_MAP_LENGTH]}, " +
                $"BuildGrowths[P/N/U/T]={builderCapacityRecords[index, DIAGNOSTIC_POSITION_GROWTHS_DURING_BUILD]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_NORMAL_GROWTHS_DURING_BUILD]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_UV_GROWTHS_DURING_BUILD]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_TANGENT_GROWTHS_DURING_BUILD]}, " +
                $"IndexGrowths={builderCapacityRecords[index, DIAGNOSTIC_TRIANGLE_INDEX_GROWTHS]}, " +
                $"AreaGrowths={builderCapacityRecords[index, DIAGNOSTIC_TRIANGLE_AREA_GROWTHS]}, " +
                $"IndexCount/Capacity={builderCapacityRecords[index, DIAGNOSTIC_FINAL_TRIANGLE_INDEX_COUNT]}/" +
                $"{builderCapacityRecords[index, DIAGNOSTIC_FINAL_TRIANGLE_INDEX_CAPACITY]}\n");
        }

        if (message.Length != 0)
        {
            Debug.Log(message.ToString());
        }

        Debug.Log("[EnemyMeshCutBuilderCapacity][Summary] " +
            $"Recorded={builderCapacityRecordCount}, Omitted={omittedBuilderCapacityRecordCount}, " +
            $"EstimatedPreparedBufferPayload={estimatedNewBufferPayloadBytes / 1048576.0:F3}MiB. " +
            "頂点属性4種類とSourceIndexMapの新規Backing配列の要素データのみの推定値。" +
            "オブジェクト管理領域、SubMesh/面積List、TriangleLoop以降の配列拡張は含まない。" +
            "同じBuilderの複数回取得は別レコードとして扱う。");
    }

    internal static void BeginTargetCountBuilderDiagnostics()
    {
        newBuilderCount = 0;
        reusedBuilderCount = 0;
        newSourceIndexMapCount = 0;
        grownSourceIndexMapCount = 0;
        grownPositionCount = 0;
        grownNormalCount = 0;
        grownUvCount = 0;
        grownTangentCount = 0;
        grownConnectivityCount = 0;
        newSubMeshIndexListCount = 0;
        newTriangleAreaListCount = 0;
        releasedTrackedBuilderCount = 0;
        maximumUnusedVertexCapacity = 0;
        maximumPositionCapacity = 0;
        maximumVertexCount = 0;
        requestedVertexCapacitySum = 0;
        releasedVertexCountSum = 0;
        releasedVertexCapacitySum = 0;
        releasedNormalCapacitySum = 0;
        releasedUvCapacitySum = 0;
        releasedTangentCapacitySum = 0;
        releasedConnectivityCapacitySum = 0;
        releasedSourceIndexMapLengthSum = 0;
        captureCreatePieceBuilders = false;
        builderCapacityRecordCount = 0;
        omittedBuilderCapacityRecordCount = 0;
        targetCountBuilderDiagnosticsEnabled = true;
    }

    internal static void FlushTargetCountBuilderDiagnostics()
    {
        // Count/Capacityの合計はBuilder取得1回ごとの値。同じBuilderの再取得は別件として数える。
        targetCountBuilderDiagnosticsEnabled = false;
        captureCreatePieceBuilders = false;
        if (newBuilderCount == 0 && reusedBuilderCount == 0)
        {
            return;
        }

        long unusedPositionCapacitySum =
            releasedVertexCapacitySum - releasedVertexCountSum;
        double positionUsageRate = releasedVertexCapacitySum > 0
            ? (double)releasedVertexCountSum * 100.0 / releasedVertexCapacitySum
            : 0.0;

        Debug.Log(
            "[EnemyMeshCutBuilderDiagnostic]\n" +
            $"Frame={Time.frameCount}, " +
            $"Acquire.New={newBuilderCount}, Acquire.Reused={reusedBuilderCount}, " +
            $"Released={releasedTrackedBuilderCount}\n" +
            "[Capacity / 取得1回ごとの累計] " +
            $"RequestedVertexCapacitySum={requestedVertexCapacitySum}, " +
            $"ReleasedVertexCountSum={releasedVertexCountSum}, " +
            $"ReleasedPositionCapacitySum={releasedVertexCapacitySum}\n" +
            "[未使用Capacity / 取得1回ごとの累計] " +
            $"UnusedPositionCapacitySum={unusedPositionCapacitySum}, " +
            $"PositionUsageRate={positionUsageRate:F1}%, " +
            $"MaximumPositionCapacity={maximumPositionCapacity}, " +
            $"MaximumVertexCount={maximumVertexCount}, " +
            $"MaximumUnusedPositionCapacity={maximumUnusedVertexCapacity}\n" +
            "[属性別Capacity / 取得1回ごとの累計] " +
            $"Normal={releasedNormalCapacitySum}, UV={releasedUvCapacitySum}, " +
            $"Tangent={releasedTangentCapacitySum}, " +
            $"Connectivity={releasedConnectivityCapacitySum}, " +
            $"SourceIndexMapLength={releasedSourceIndexMapLengthSum}\n" +
            "[配列生成・拡張回数] " +
            $"SourceIndexMap.New={newSourceIndexMapCount}, " +
            $"SourceIndexMap.Grown={grownSourceIndexMapCount}, " +
            $"Position.Grown={grownPositionCount}, " +
            $"Normal.Grown={grownNormalCount}, " +
            $"UV.Grown={grownUvCount}, " +
            $"Tangent.Grown={grownTangentCount}, " +
            $"Connectivity.Grown={grownConnectivityCount}, " +
            $"SubMesh.NewIndexLists={newSubMeshIndexListCount}, " +
            $"TriangleArea.NewLists={newTriangleAreaListCount}");
        LogIndividualBuilderCapacities();
    }

    private static void RecordBuilderReleaseDiagnostics(PieceMeshBuilder builder)
    {
        if (!targetCountBuilderDiagnosticsEnabled || !builder.TrackCreateBuilderDiagnostics)
        {
            return;
        }

        // 各Builder取得1回分の最終値。再取得された同一Builderも別の試行として集計する。
        builder.TrackCreateBuilderDiagnostics = false;
        int recordIndex = builder.DiagnosticRecordIndex;
        builder.DiagnosticRecordIndex = -1;
        if (recordIndex >= 0 && recordIndex < builderCapacityRecordCount)
        {
            builderCapacityRecords[recordIndex, DIAGNOSTIC_FINAL_VERTEX_COUNT] = builder.Vertices.Count;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_FINAL_POSITION_CAPACITY] = builder.Vertices.Capacity;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_FINAL_NORMAL_CAPACITY] = builder.Normals.Capacity;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_FINAL_UV_CAPACITY] = builder.Uv.Capacity;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_FINAL_TANGENT_CAPACITY] = builder.Tangents.Capacity;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_FINAL_INDEX_MAP_LENGTH] = builder.SourceIndexMapLength;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_POSITION_GROWTHS_DURING_BUILD] = builder.DiagnosticPositionGrowthCount;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_NORMAL_GROWTHS_DURING_BUILD] = builder.DiagnosticNormalGrowthCount;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_UV_GROWTHS_DURING_BUILD] = builder.DiagnosticUvGrowthCount;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_TANGENT_GROWTHS_DURING_BUILD] = builder.DiagnosticTangentGrowthCount;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_TRIANGLE_INDEX_GROWTHS] = builder.DiagnosticTriangleIndexGrowthCount;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_TRIANGLE_AREA_GROWTHS] = builder.DiagnosticTriangleAreaGrowthCount;
            int finalTriangleIndexCount = 0;
            int finalTriangleIndexCapacity = 0;
            foreach (List<int> indices in builder.TrianglesBySubMesh)
            {
                finalTriangleIndexCount += indices.Count;
                finalTriangleIndexCapacity += indices.Capacity;
            }
            builderCapacityRecords[recordIndex, DIAGNOSTIC_FINAL_TRIANGLE_INDEX_COUNT] = finalTriangleIndexCount;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_FINAL_TRIANGLE_INDEX_CAPACITY] = finalTriangleIndexCapacity;
            builderCapacityRecords[recordIndex, DIAGNOSTIC_RELEASED] = 1;
        }
        releasedTrackedBuilderCount++;
        releasedVertexCountSum += builder.Vertices.Count;
        releasedVertexCapacitySum += builder.Vertices.Capacity;
        releasedNormalCapacitySum += builder.Normals.Capacity;
        releasedUvCapacitySum += builder.Uv.Capacity;
        releasedTangentCapacitySum += builder.Tangents.Capacity;
        releasedConnectivityCapacitySum += builder.ConnectivityVertexIds.Capacity;
        releasedSourceIndexMapLengthSum += builder.SourceIndexMapLength;
        maximumPositionCapacity = Mathf.Max(maximumPositionCapacity, builder.Vertices.Capacity);
        maximumVertexCount = Mathf.Max(maximumVertexCount, builder.Vertices.Count);
        maximumUnusedVertexCapacity = Mathf.Max(
            maximumUnusedVertexCapacity,
            builder.Vertices.Capacity - builder.Vertices.Count);
    }
#endif

#if UNITY_EDITOR || DEVELOPMENT_BUILD
    // 診断専用。falseで新規カウンタとログを無効化できる。Releaseビルドには含めない。
    private const bool ENABLE_TRIANGLE_LOOP_DIAGNOSTICS = true;
    private const int MAX_TRIANGLE_LOOP_GROWTH_RECORDS = 96;
    private const int LOOP_POSITION = 0;
    private const int LOOP_NORMAL = 1;
    private const int LOOP_UV = 2;
    private const int LOOP_TANGENT = 3;
    private const int LOOP_CONNECTIVITY = 4;
    private const int LOOP_INDEX = 5;
    private const int LOOP_AREA = 6;
    private const int LOOP_SEGMENT = 7;
    private const int LOOP_CLIPPED_POLYGON = 8;
    private const int LOOP_CUT_POINT = 9;
    private const int LOOP_CUT_POINT_INDEX = 10;
    private const int LOOP_BUFFER_KIND_COUNT = 11;

    // MeshTargetCountSplitterごとの呼出し先インスタンスに保持する。
    // List/文字列の生成はTriangleLoop内で行わず、記録上限を超えた件数は明示する。
    private readonly int[,] triangleLoopGrowthRecords =
        new int[MAX_TRIANGLE_LOOP_GROWTH_RECORDS, 5];
    private readonly int[] triangleLoopGrowthCounts = new int[LOOP_BUFFER_KIND_COUNT];
    private readonly int[] triangleLoopPeakCounts = new int[LOOP_BUFFER_KIND_COUNT];
    private readonly int[] triangleLoopPeakCapacities = new int[LOOP_BUFFER_KIND_COUNT];
    private readonly int[] triangleLoopPeakUnusedCapacities = new int[LOOP_BUFFER_KIND_COUNT];
    private readonly long[] triangleLoopEstimatedGrowthBytes = new long[LOOP_BUFFER_KIND_COUNT];
    private bool triangleLoopDiagnosticsActive;
    private bool triangleLoopDiagnosticsInsideLoop;
    private int triangleLoopDiagnosticRunNumber;
    private int triangleLoopDiagnosticFrame;
    private int triangleLoopGrowthRecordCount;
    private int triangleLoopOmittedGrowthRecords;
    private int triangleLoopSplitAttempts;
    private int triangleLoopInputSourceVertices;
    private int triangleLoopInputSourceIndices;
    private long triangleLoopAttemptInputVertices;
    private long triangleLoopAttemptInputIndices;
    private long triangleLoopAttemptOutputVertices;
    private long triangleLoopAttemptOutputIndices;
    private int triangleLoopPeakBuilderVertices;
    private int triangleLoopPeakBuilderVertexCapacity;
    private int triangleLoopPeakBuilderIndices;
    private int triangleLoopPeakBuilderIndexCapacity;
    private int triangleLoopAcquiredNewBuilders;
    private int triangleLoopAcquiredReusedBuilders;
    private int triangleLoopReleasedBuilders;
    private int triangleLoopFinalOutputVertices;
    private int triangleLoopFinalOutputIndices;
    private int triangleLoopFinalOutputPieces;
    private int triangleLoopTemporaryNewLists;
    private int triangleLoopTemporarySourceArrayPoolRents;
    private int triangleLoopTemporaryDistanceArrayPoolRents;
    private int triangleLoopDedicatedSourceBufferUses;

    internal void BeginTriangleLoopDiagnostics()
    {
        if (!ENABLE_TRIANGLE_LOOP_DIAGNOSTICS)
        {
            triangleLoopDiagnosticsActive = false;
            return;
        }

        triangleLoopDiagnosticsActive = true;
        triangleLoopDiagnosticsInsideLoop = false;
        triangleLoopDiagnosticRunNumber++;
        triangleLoopDiagnosticFrame = Time.frameCount;
        triangleLoopGrowthRecordCount = 0;
        triangleLoopOmittedGrowthRecords = 0;
        triangleLoopSplitAttempts = 0;
        triangleLoopInputSourceVertices = 0;
        triangleLoopInputSourceIndices = 0;
        triangleLoopAttemptInputVertices = 0;
        triangleLoopAttemptInputIndices = 0;
        triangleLoopAttemptOutputVertices = 0;
        triangleLoopAttemptOutputIndices = 0;
        triangleLoopPeakBuilderVertices = 0;
        triangleLoopPeakBuilderVertexCapacity = 0;
        triangleLoopPeakBuilderIndices = 0;
        triangleLoopPeakBuilderIndexCapacity = 0;
        triangleLoopAcquiredNewBuilders = 0;
        triangleLoopAcquiredReusedBuilders = 0;
        triangleLoopReleasedBuilders = 0;
        triangleLoopFinalOutputVertices = 0;
        triangleLoopFinalOutputIndices = 0;
        triangleLoopFinalOutputPieces = 0;
        triangleLoopTemporaryNewLists = 0;
        triangleLoopTemporarySourceArrayPoolRents = 0;
        triangleLoopTemporaryDistanceArrayPoolRents = 0;
        triangleLoopDedicatedSourceBufferUses = 0;
        Array.Clear(triangleLoopGrowthCounts, 0, triangleLoopGrowthCounts.Length);
        Array.Clear(triangleLoopPeakCounts, 0, triangleLoopPeakCounts.Length);
        Array.Clear(triangleLoopPeakCapacities, 0, triangleLoopPeakCapacities.Length);
        Array.Clear(triangleLoopPeakUnusedCapacities, 0, triangleLoopPeakUnusedCapacities.Length);
        Array.Clear(triangleLoopEstimatedGrowthBytes, 0, triangleLoopEstimatedGrowthBytes.Length);
    }

    internal void RecordFinalTargetCountOutput(IReadOnlyList<PieceMeshBuilder> pieces)
    {
        if (!triangleLoopDiagnosticsActive)
        {
            return;
        }
        triangleLoopFinalOutputPieces = pieces.Count;
        for (int pieceIndex = 0; pieceIndex < pieces.Count; pieceIndex++)
        {
            PieceMeshBuilder piece = pieces[pieceIndex];
            triangleLoopFinalOutputVertices += piece.Vertices.Count;
            foreach (List<int> indices in piece.TrianglesBySubMesh)
            {
                triangleLoopFinalOutputIndices += indices.Count;
            }
        }
    }

    private void RecordTriangleLoopSource(PieceMeshBuilder source)
    {
        if (!triangleLoopDiagnosticsActive)
        {
            return;
        }
        triangleLoopInputSourceVertices = source.Vertices.Count;
        foreach (List<int> indices in source.TrianglesBySubMesh)
        {
            triangleLoopInputSourceIndices += indices.Count;
        }
    }

    private void RecordTriangleLoopAcquisition(bool isNew)
    {
        if (!triangleLoopDiagnosticsActive)
        {
            return;
        }
        if (isNew) triangleLoopAcquiredNewBuilders++;
        else triangleLoopAcquiredReusedBuilders++;
    }

    private void RecordTriangleLoopRelease(PieceMeshBuilder builder)
    {
        if (!triangleLoopDiagnosticsActive)
        {
            return;
        }
        triangleLoopReleasedBuilders++;
        // Release前の使用量。Source・中間Piece・最終Pieceを別途重複加算しない。
        triangleLoopPeakBuilderVertices = Mathf.Max(triangleLoopPeakBuilderVertices, builder.Vertices.Count);
        triangleLoopPeakBuilderVertexCapacity = Mathf.Max(triangleLoopPeakBuilderVertexCapacity, builder.Vertices.Capacity);
        int indexCount = 0;
        int indexCapacity = 0;
        foreach (List<int> indices in builder.TrianglesBySubMesh)
        {
            indexCount += indices.Count;
            indexCapacity += indices.Capacity;
        }
        triangleLoopPeakBuilderIndices = Mathf.Max(triangleLoopPeakBuilderIndices, indexCount);
        triangleLoopPeakBuilderIndexCapacity = Mathf.Max(triangleLoopPeakBuilderIndexCapacity, indexCapacity);
    }

    private void RecordTriangleLoopBegin(PieceMeshBuilder source)
    {
        if (!triangleLoopDiagnosticsActive)
        {
            return;
        }
        triangleLoopSplitAttempts++;
        triangleLoopAttemptInputVertices += source.Vertices.Count;
        foreach (List<int> indices in source.TrianglesBySubMesh)
        {
            triangleLoopAttemptInputIndices += indices.Count;
        }
        triangleLoopDiagnosticsInsideLoop = true;
    }

    private void RecordTriangleLoopEnd(
        PieceMeshBuilder first, PieceMeshBuilder second,
        List<CutSegment> segments, List<VertexData> polygon,
        List<Vector3> cutPoints, List<int> pointA, List<int> pointB, List<int> pointIds)
    {
        if (!triangleLoopDiagnosticsActive)
        {
            return;
        }
        triangleLoopDiagnosticsInsideLoop = false;
        RecordTriangleLoopBuilderUsage(first);
        RecordTriangleLoopBuilderUsage(second);
        RecordTriangleLoopBufferUsage(LOOP_SEGMENT, segments.Count, segments.Capacity);
        RecordTriangleLoopBufferUsage(LOOP_CLIPPED_POLYGON, polygon.Count, polygon.Capacity);
        RecordTriangleLoopBufferUsage(LOOP_CUT_POINT, cutPoints.Count, cutPoints.Capacity);
        RecordTriangleLoopBufferUsage(LOOP_CUT_POINT_INDEX, pointA.Count, pointA.Capacity);
        RecordTriangleLoopBufferUsage(LOOP_CUT_POINT_INDEX, pointB.Count, pointB.Capacity);
        RecordTriangleLoopBufferUsage(LOOP_CUT_POINT_INDEX, pointIds.Count, pointIds.Capacity);
    }

    private void RecordTriangleLoopBuilderUsage(PieceMeshBuilder builder)
    {
        triangleLoopAttemptOutputVertices += builder.Vertices.Count;
        RecordTriangleLoopBufferUsage(LOOP_POSITION, builder.Vertices.Count, builder.Vertices.Capacity);
        RecordTriangleLoopBufferUsage(LOOP_NORMAL, builder.Normals.Count, builder.Normals.Capacity);
        RecordTriangleLoopBufferUsage(LOOP_UV, builder.Uv.Count, builder.Uv.Capacity);
        if (builder.HasTangents)
        {
            RecordTriangleLoopBufferUsage(LOOP_TANGENT, builder.Tangents.Count, builder.Tangents.Capacity);
        }
        foreach (List<int> indices in builder.TrianglesBySubMesh)
        {
            triangleLoopAttemptOutputIndices += indices.Count;
            RecordTriangleLoopBufferUsage(LOOP_INDEX, indices.Count, indices.Capacity);
        }
        foreach (List<float> areas in builder.TriangleDoubleAreasBySubMesh)
        {
            RecordTriangleLoopBufferUsage(LOOP_AREA, areas.Count, areas.Capacity);
        }
    }

    private void RecordTriangleLoopBufferUsage(int kind, int count, int capacity)
    {
        triangleLoopPeakCounts[kind] = Mathf.Max(triangleLoopPeakCounts[kind], count);
        triangleLoopPeakCapacities[kind] = Mathf.Max(triangleLoopPeakCapacities[kind], capacity);
        // Count/Capacityを同じ観測点で比較。異なるBuilderの最大値同士を引かない。
        triangleLoopPeakUnusedCapacities[kind] = Mathf.Max(
            triangleLoopPeakUnusedCapacities[kind], capacity - count);
    }

    private void RecordTriangleLoopBufferGrowth(int kind, int before, int after, int builderId = 0)
    {
        if (!triangleLoopDiagnosticsActive || !triangleLoopDiagnosticsInsideLoop || after <= before)
        {
            return;
        }
        triangleLoopGrowthCounts[kind]++;
        int bytesPerElement = GetTriangleLoopElementSize(kind);
        if (bytesPerElement > 0)
        {
            // 新Backing Arrayのペイロード全体。差分ではなく新Capacity分を計上する。
            triangleLoopEstimatedGrowthBytes[kind] += (long)after * bytesPerElement;
        }
        triangleLoopPeakCapacities[kind] = Mathf.Max(triangleLoopPeakCapacities[kind], after);
        if (triangleLoopGrowthRecordCount < MAX_TRIANGLE_LOOP_GROWTH_RECORDS)
        {
            int index = triangleLoopGrowthRecordCount++;
            triangleLoopGrowthRecords[index, 0] = triangleLoopSplitAttempts;
            triangleLoopGrowthRecords[index, 1] = builderId;
            triangleLoopGrowthRecords[index, 2] = kind;
            triangleLoopGrowthRecords[index, 3] = before;
            triangleLoopGrowthRecords[index, 4] = after;
        }
        else
        {
            triangleLoopOmittedGrowthRecords++;
        }
    }

    private static int GetTriangleLoopElementSize(int kind)
    {
        switch (kind)
        {
            case LOOP_POSITION:
            case LOOP_NORMAL: return 12; // Vector3
            case LOOP_UV: return 8;       // Vector2
            case LOOP_TANGENT: return 16; // Vector4
            case LOOP_CONNECTIVITY:
            case LOOP_INDEX:
            case LOOP_CUT_POINT_INDEX:
            case LOOP_AREA: return 4;
            case LOOP_CUT_POINT: return 12;
            // CutSegment/VertexDataはレイアウトに依存するため概算に算入しない。
            default: return 0;
        }
    }

    private static string GetTriangleLoopBufferName(int kind)
    {
        switch (kind)
        {
            case LOOP_POSITION: return "Positions";
            case LOOP_NORMAL: return "Normals";
            case LOOP_UV: return "UV";
            case LOOP_TANGENT: return "Tangents";
            case LOOP_CONNECTIVITY: return "Connectivity";
            case LOOP_INDEX: return "TriangleIndices";
            case LOOP_AREA: return "TriangleAreas";
            case LOOP_SEGMENT: return "CutSegments";
            case LOOP_CLIPPED_POLYGON: return "ClippedPolygon";
            case LOOP_CUT_POINT: return "CutPoints";
            case LOOP_CUT_POINT_INDEX: return "CutPointIndices";
            default: return "Unknown";
        }
    }

    internal void FlushTriangleLoopDiagnostics()
    {
        if (!triangleLoopDiagnosticsActive)
        {
            return;
        }
        triangleLoopDiagnosticsInsideLoop = false;
        triangleLoopDiagnosticsActive = false;

        // このメソッドはTargetCount.Totalを抜けてからだけ呼ぶ。
        // ここでの文字列割り当てはTriangleLoopのGC Allocへ混入しない。
        var message = new StringBuilder(4096);
        message.Append("[EnemyMeshCutTriangleLoopDiagnostic] ")
            .Append("Frame=").Append(triangleLoopDiagnosticFrame)
            .Append(" Run=").Append(triangleLoopDiagnosticRunNumber)
            .Append(" Attempts=").Append(triangleLoopSplitAttempts)
            .Append(" (Run=1は同一Splitterの初回。事前Pool Warmupとは別)\n")
            .Append("Source V/I=").Append(triangleLoopInputSourceVertices).Append('/')
            .Append(triangleLoopInputSourceIndices)
            .Append(" | Attempts input V/I=").Append(triangleLoopAttemptInputVertices).Append('/')
            .Append(triangleLoopAttemptInputIndices)
            .Append(" | Loop output V/I(sum of attempts)=").Append(triangleLoopAttemptOutputVertices).Append('/')
            .Append(triangleLoopAttemptOutputIndices)
            .Append(" | Final output pieces/V/I=").Append(triangleLoopFinalOutputPieces).Append('/')
            .Append(triangleLoopFinalOutputVertices).Append('/').Append(triangleLoopFinalOutputIndices)
            .Append('\n')
            .Append("Builder acquired New/Reuse/Released=")
            .Append(triangleLoopAcquiredNewBuilders).Append('/')
            .Append(triangleLoopAcquiredReusedBuilders).Append('/')
            .Append(triangleLoopReleasedBuilders)
            .Append(" | Peak Builder V Count/Capacity(independent)=")
            .Append(triangleLoopPeakBuilderVertices).Append('/')
            .Append(triangleLoopPeakBuilderVertexCapacity)
            .Append(" | Peak Builder Index Count/Capacity(independent)=")
            .Append(triangleLoopPeakBuilderIndices).Append('/')
            .Append(triangleLoopPeakBuilderIndexCapacity).Append('\n');

        long estimatedBytes = 0;
        for (int kind = 0; kind < LOOP_BUFFER_KIND_COUNT; kind++)
        {
            estimatedBytes += triangleLoopEstimatedGrowthBytes[kind];
            message.Append(GetTriangleLoopBufferName(kind))
                .Append(" Growths=").Append(triangleLoopGrowthCounts[kind])
                .Append(" PeakCount/Capacity(independent)=").Append(triangleLoopPeakCounts[kind]).Append('/')
                .Append(triangleLoopPeakCapacities[kind])
                .Append(" MaxObservedUnusedCapacity=").Append(triangleLoopPeakUnusedCapacities[kind])
                .Append(" EstimatedNewArrayPayloadBytes=")
                .Append(triangleLoopEstimatedGrowthBytes[kind]).Append('\n');
        }
        message.Append("Temporary Lists new (pre-loop)=").Append(triangleLoopTemporaryNewLists)
            .Append(" | Source VertexData dedicated uses=").Append(triangleLoopDedicatedSourceBufferUses)
            .Append(" | Source VertexData ArrayPool rents=").Append(triangleLoopTemporarySourceArrayPoolRents)
            .Append(" | float distance ArrayPool rents=").Append(triangleLoopTemporaryDistanceArrayPoolRents)
            .Append(" (Rentが新規割当か既存再利用かはこのカウンタでは判定不可)\n")
            .Append("Loop array payload estimate bytes=").Append(estimatedBytes)
            .Append(" (Managed GC Alloc実測値ではない。配列ヘッダ/CutSegments等は除外)\n")
            .Append("Growth detail [Attempt BuilderId Buffer Before->After; BuilderId=0 is shared temporary buffer] Recorded=")
            .Append(triangleLoopGrowthRecordCount)
            .Append(" Omitted=").Append(triangleLoopOmittedGrowthRecords).Append('\n');
        for (int index = 0; index < triangleLoopGrowthRecordCount; index++)
        {
            message.Append('#').Append(index + 1).Append(" A")
                .Append(triangleLoopGrowthRecords[index, 0]).Append(" B")
                .Append(triangleLoopGrowthRecords[index, 1]).Append(':')
                .Append(GetTriangleLoopBufferName(triangleLoopGrowthRecords[index, 2]))
                .Append(' ').Append(triangleLoopGrowthRecords[index, 3])
                .Append("->").Append(triangleLoopGrowthRecords[index, 4]).Append('\n');
        }
        Debug.Log(message.ToString());
    }
#endif

    private const float GEOMETRY_EPSILON_RATIO = 0.00001f;
    private const float MIN_GEOMETRY_EPSILON = 0.000001f;
    private const float MIN_DIRECTION_SQR_MAGNITUDE = 0.00000001f;

    internal const byte TRIANGLE_CLASSIFICATION_POSITIVE = 1;
    internal const byte TRIANGLE_CLASSIFICATION_NEGATIVE = 2;
    internal const byte TRIANGLE_CLASSIFICATION_INTERSECTING = 3;
    internal const byte TRIANGLE_CLASSIFICATION_BULK_POSITIVE = 4;
    internal const byte TRIANGLE_CLASSIFICATION_BULK_NEGATIVE = 5;

    private const byte PLANE_TOUCHING_EDGE_POSITIVE_SIDE_MASK = 1;
    private const byte PLANE_TOUCHING_EDGE_NEGATIVE_SIDE_MASK = 2;
    private const byte PLANE_TOUCHING_EDGE_BOTH_SIDES_MASK =
        PLANE_TOUCHING_EDGE_POSITIVE_SIDE_MASK |
        PLANE_TOUCHING_EDGE_NEGATIVE_SIDE_MASK;

    private const int MAX_DEGENERATE_SEGMENT_DIAGNOSTIC_DETAILS = 30;
    private const float SOURCE_SPLIT_VERTEX_MATCH_EPSILON_SCALE = 0.1f;
    // 現在のProfiler結果と既知のSource Vertex数（約30,002）を収容する。
    // 通常のEnemy死亡ではこの専用Bufferを直接再利用し、ArrayPoolへ所有権を渡さない。
    private const int SOURCE_VERTEX_DATA_BUFFER_LENGTH = 32768;

    // MeshのVertex属性を配列Propertyで取得せず、Capacityを保持したListへ直接読み込むための調整値。
    // 通常攻撃はVertex位置をChainsawMeshCutProcessorから受け取るため、主にNormal / UV / Tangentで使用する。
    private const int SOURCE_MESH_ATTRIBUTE_LIST_WARMUP_CAPACITY = 32768;

    private const int NORMAL_SPLIT_OUTPUT_COUNT = 2;
    private const int NORMAL_SPLIT_INPUT_INDEX_WARMUP_CAPACITY = 124482;
    private const int CUT_SEGMENT_WARMUP_CAPACITY = 2048;

    private static VertexData[] sourceVertexDataBuffer;
    private static int sourceVertexDataBufferLeaseState;

    // 食い込み側もMesh属性をListへ直接取得して毎Planeの配列生成を避ける。
    private static readonly Stack<List<Vector3>> sourceVertexListPool =
        new Stack<List<Vector3>>();

    private static readonly Stack<List<int>> sourceTriangleIndexListPool =
        new Stack<List<int>>();

    // 分割試行ごとに使用する領域。Cap構築が終わるまで貸し出し、finallyで返却する。
    private static readonly Stack<List<CutSegment>> cutSegmentListPool =
        new Stack<List<CutSegment>>();
    private static readonly Stack<List<VertexData>> clippedPolygonListPool =
        new Stack<List<VertexData>>();
    private static readonly Stack<List<Vector3>> cutPointListPool =
        new Stack<List<Vector3>>();
    private static readonly Stack<List<int>> cutPointIndexListPool =
        new Stack<List<int>>();

    // 食い込み分割の境界構築中だけ借りるセル索引。ノードは既存ListのIndexで参照する。
    private static readonly Stack<Dictionary<Vector3Int, int>> boundarySpatialLookupPool =
        new Stack<Dictionary<Vector3Int, int>>();

    private static readonly Stack<List<Vector3>> sourceNormalListPool =
        new Stack<List<Vector3>>();

    private static readonly Stack<List<Vector2>> sourceUvListPool =
        new Stack<List<Vector2>>();

    private static readonly Stack<List<Vector4>> sourceTangentListPool =
        new Stack<List<Vector4>>();

    // 通常攻撃は各分割内で返却し、Editorでは最終Piece確定まで貸し出す。
    // 必要Capacityに合うBuilderを選ぶため、Pool内の空き要素を走査できるListで保持する。
    // 貸し出し中のBuilderはこのListへ含めず、同時分割でも共有しない。
    private static readonly List<PieceMeshBuilder> pieceMeshBuilderPool =
        new List<PieceMeshBuilder>(NORMAL_SPLIT_OUTPUT_COUNT);

    // Boundary診断がSource Triangleを再取得する場合だけ使用する。
    // 通常分割本体のTriangleはChainsawMeshCutProcessorから受け取るため、再取得しない。
    private static readonly Stack<List<int>> diagnosticTriangleIndexListPool =
        new Stack<List<int>>();

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void InitializeSourceVertexDataBuffer()
    {
        if (sourceVertexDataBuffer == null ||
            sourceVertexDataBuffer.Length < SOURCE_VERTEX_DATA_BUFFER_LENGTH)
        {
            sourceVertexDataBuffer =
                new VertexData[SOURCE_VERTEX_DATA_BUFFER_LENGTH];
        }

        sourceVertexDataBufferLeaseState = 0;

        EnsurePooledListAvailable(
            sourceVertexListPool,
            SOURCE_MESH_ATTRIBUTE_LIST_WARMUP_CAPACITY);

        EnsurePooledListAvailable(
            sourceTriangleIndexListPool,
            SOURCE_MESH_ATTRIBUTE_LIST_WARMUP_CAPACITY * 3);

        // 交差Triangleから生成するCutSegmentも1つの作業Listを繰り返し使用する。
        EnsurePooledListAvailable(cutSegmentListPool,
            CUT_SEGMENT_WARMUP_CAPACITY);
        EnsurePooledListAvailable(clippedPolygonListPool, 4);
        EnsurePooledListAvailable(cutPointListPool, 3);
        // 端点ごとの元Edge index 2種類＋接続IDの合計3本を同時に使用する。
        while (cutPointIndexListPool.Count < 3)
        {
            cutPointIndexListPool.Push(new List<int>(3));
        }

        EnsurePooledListAvailable(
            sourceNormalListPool,
            SOURCE_MESH_ATTRIBUTE_LIST_WARMUP_CAPACITY);

        EnsurePooledListAvailable(
            sourceUvListPool,
            SOURCE_MESH_ATTRIBUTE_LIST_WARMUP_CAPACITY);

        EnsurePooledListAvailable(
            sourceTangentListPool,
            SOURCE_MESH_ATTRIBUTE_LIST_WARMUP_CAPACITY);

        WarmupPieceMeshBuilderPool();
    }

    private readonly MeshConnectedComponentSplitter connectedComponentSplitter =
        new MeshConnectedComponentSplitter();

    // 目標数分割の同期呼び出し中だけ、Builderから出力Pieceの面積を取得する。
    private bool isTargetCountSplit;
    private bool collectTargetPieceSurfaceAreas;
    private float firstTargetPieceSurfaceArea;
    private float secondTargetPieceSurfaceArea;

    /// <summary>
    /// 食い込み分割用の入力を一度だけMeshから読み込み、以後はBuilderをPieceとして保持する。
    /// 呼び出し側は成功時に受け取ったBuilderを必ずReleaseTargetCountPieceで返却する。
    /// </summary>
    internal bool TryAcquireTargetCountSource(
        Mesh sourceMesh,
        out PieceMeshBuilder sourcePiece,
        out string failureReason)
    {
        sourcePiece = null;
        if (sourceMesh == null || sourceMesh.vertexCount == 0 ||
            sourceMesh.subMeshCount == 0)
        {
            failureReason = "分割対象Meshに有効な頂点またはSubMeshがありません。";
            return false;
        }

        PieceMeshBuilder builder = AcquirePieceMeshBuilder(
            sourceMesh.subMeshCount,
            sourceMesh.HasVertexAttribute(VertexAttribute.Tangent),
            sourceMesh.vertexCount,
            sourceMesh.vertexCount,
            true,
            this,
            null,
            sourceMesh);

        try
        {
            // Get*のList版へ直接読み込む。後続の分割試行はこのBuilderを読み取るだけ。
            sourceMesh.GetVertices(builder.Vertices);
            sourceMesh.GetNormals(builder.Normals);
            sourceMesh.GetUVs(0, builder.Uv);
            sourceMesh.GetTangents(builder.Tangents);

            if (builder.Normals.Count != builder.Vertices.Count ||
                (builder.Uv.Count != 0 && builder.Uv.Count != builder.Vertices.Count) ||
                (builder.Tangents.Count != 0 &&
                 builder.Tangents.Count != builder.Vertices.Count))
            {
                failureReason = "切断対象Meshの頂点属性数がVertex数と一致しません。";
                return false;
            }

            for (int subMeshIndex = 0;
                 subMeshIndex < sourceMesh.subMeshCount;
                 subMeshIndex++)
            {
                if (sourceMesh.GetTopology(subMeshIndex) != MeshTopology.Triangles)
                {
                    failureReason =
                        $"SubMesh {subMeshIndex} がTriangles topologyではありません。";
                    return false;
                }

                List<int> indices = builder.TrianglesBySubMesh[subMeshIndex];
                sourceMesh.GetTriangles(indices, subMeshIndex);
                if (indices.Count % 3 != 0)
                {
                    failureReason = $"SubMesh {subMeshIndex} のTriangle index数が不正です。";
                    return false;
                }
            }

            builder.ConnectivityVertexIds.AddRange(
                MeshConnectedComponentSplitter.BuildConnectedVertexIds(builder.Vertices, sourceMesh.bounds));

            // 初回の切断位置計算用に、SourceのTriangle面積を一度だけ求める。
            builder.EnableTriangleAreaCache();

            // 元MeshのBounds設定値を維持する。生成Pieceは従来どおり頂点から計算する。
            builder.SetSourceBounds(sourceMesh.bounds);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            RecordTriangleLoopSource(builder);
#endif
            sourcePiece = builder;
            builder = null;
            failureReason = null;
            return true;
        }
        finally
        {
            ReleasePieceMeshBuilder(builder);
        }
    }

    /// <summary>
    /// Builderを破壊せずPlane分割する。失敗時は入力Pieceを保持し、出力のみ返却する。
    /// 成功時の出力Builderの所有権は呼び出し側へ移る。
    /// </summary>
    internal bool TrySplitForTargetCount(
        PieceMeshBuilder sourcePiece,
        Plane cutPlane,
        float cutSurfaceUvScale,
        bool calculateSurfaceAreas,
        out PieceMeshBuilder firstPiece,
        out PieceMeshBuilder secondPiece,
        out float firstSurfaceArea,
        out float secondSurfaceArea,
        out string failureReason,
        List<CutSurfaceEmissionData.CapRegionSource> cutEmissionSources = null)
    {
        firstPiece = null;
        secondPiece = null;
        firstSurfaceArea = 0f;
        secondSurfaceArea = 0f;

        if (sourcePiece == null || sourcePiece.Vertices.Count == 0 ||
            sourcePiece.TrianglesBySubMesh.Count == 0 ||
            !IsFinite(cutPlane.normal) || !IsFinite(cutPlane.distance) ||
            cutPlane.normal.sqrMagnitude <= MIN_DIRECTION_SQR_MAGNITUDE ||
            cutSurfaceUvScale <= 0f)
        {
            failureReason = "食い込み分割の入力PieceまたはPlaneが不正です。";
            return false;
        }

        isTargetCountSplit = true;
        collectTargetPieceSurfaceAreas = calculateSurfaceAreas;
        firstTargetPieceSurfaceArea = 0f;
        secondTargetPieceSurfaceArea = 0f;
        int firstEmissionSource = cutEmissionSources?.Count ?? 0;
        bool succeeded = false;
        try
        {
            {
                succeeded = TrySplitMesh(
                    null,
                    sourcePiece,
                    cutPlane,
                    cutSurfaceUvScale,
                    CalculateGeometryEpsilon(sourcePiece.BuilderBounds),
                    null, null, null, null, null,
                    "MeshPlaneSplit_FirstPiece",
                    "MeshPlaneSplit_SecondPiece",
                    null, false, false, false, false,
                    out _, out _, out _,
                    out firstPiece, out secondPiece,
                    out failureReason,
                    cutEmissionSources: cutEmissionSources);
            }

            firstSurfaceArea = firstTargetPieceSurfaceArea;
            secondSurfaceArea = secondTargetPieceSurfaceArea;
            return succeeded;
        }
        finally
        {
            if (!succeeded && cutEmissionSources != null)
                cutEmissionSources.RemoveRange(firstEmissionSource, cutEmissionSources.Count - firstEmissionSource);
            collectTargetPieceSurfaceAreas = false;
            isTargetCountSplit = false;
        }
    }

    internal void ReleaseTargetCountPiece(PieceMeshBuilder piece)
    {
        ReleasePieceMeshBuilder(piece);
    }

    /// <summary>
    /// 指定PlaneでMeshを分割する。
    /// </summary>
    /// <param name="sourceMesh">分割対象。Planeと同じローカル空間で頂点を保持しているMesh。</param>
    /// <param name="cutPlane">sourceMeshと同じ空間で定義された切断Plane。</param>
    /// <param name="cutSurfaceUvScale">新しく生成する切断面UVのスケール。0より大きい値を指定する。</param>
    public bool TrySplit(
        Mesh sourceMesh,
        Plane cutPlane,
        float cutSurfaceUvScale,
        out Mesh firstPieceMesh,
        out Mesh secondPieceMesh,
        out string failureReason)
    {
        return TrySplit(
            sourceMesh,
            cutPlane,
            cutSurfaceUvScale,
            "MeshPlaneSplit_FirstPiece",
            "MeshPlaneSplit_SecondPiece",
            null,
            false,
            false,
            out firstPieceMesh,
            out secondPieceMesh,
            out failureReason);
    }

    /// <summary>
    /// Mesh分割に加えて、生成された切断境界へ利用側固有の制約を適用する。
    /// </summary>
    /// <remarks>
    /// 境界検証はCutSegment生成後かつCap生成前に行う。通常攻撃のCut Rangeのような
    /// 利用側固有ルールをMesh分割アルゴリズムへ依存させず、補正済みPlaneの実切断境界も検証するための内部入口。
    /// Plane上頂点fan対応は呼び出し側で必要な場合だけ有効にする。
    /// </remarks>
    internal bool TrySplit(
        Mesh sourceMesh,
        Plane cutPlane,
        float cutSurfaceUvScale,
        string firstPieceMeshName,
        string secondPieceMeshName,
        Func<IReadOnlyList<Vector3>, string> cutBoundaryValidator,
        bool enableDiagnostics,
        bool enablePlaneTouchingVertexFanHandling,
        out Mesh firstPieceMesh,
        out Mesh secondPieceMesh,
        out string failureReason)
    {
        return TrySplitInternal(
            sourceMesh,
            cutPlane,
            cutSurfaceUvScale,
            null,
            null,
            null,
            null,
            null,
            firstPieceMeshName,
            secondPieceMeshName,
            cutBoundaryValidator,
            enableDiagnostics,
            enablePlaneTouchingVertexFanHandling,
            false,
            false,
            out firstPieceMesh,
            out secondPieceMesh,
            out _,
            out failureReason);
    }

    /// <summary>
    /// 事前に同じPlaneで検証済みのTriangle情報を再利用してMeshを分割する。
    /// </summary>
    /// <remarks>
    /// 通常攻撃のCut Plane検証で確定済みの頂点距離とTriangle分類を再利用し、
    /// 採用Planeに対するGetTriangles・Plane距離計算・Triangle再分類を繰り返さない。
    /// Mesh構築、頂点属性補間、切断面生成は従来どおりこのクラスが担当する。
    /// </remarks>
    internal bool TrySplit(
        Mesh sourceMesh,
        Plane cutPlane,
        float cutSurfaceUvScale,
        IReadOnlyList<Vector3> sourceVertices,
        IReadOnlyList<List<int>> sourceTrianglesBySubMesh,
        float[] sourceVertexPlaneDistances,
        IReadOnlyList<byte[]> triangleClassificationsBySubMesh,
        string firstPieceMeshName,
        string secondPieceMeshName,
        Func<IReadOnlyList<Vector3>, string> cutBoundaryValidator,
        bool enableDiagnostics,
        out Mesh firstPieceMesh,
        out Mesh secondPieceMesh,
        out string failureReason)
    {
        return TrySplitInternal(
            sourceMesh,
            cutPlane,
            cutSurfaceUvScale,
            sourceVertices,
            sourceTrianglesBySubMesh,
            sourceVertexPlaneDistances,
            triangleClassificationsBySubMesh,
            null,
            firstPieceMeshName,
            secondPieceMeshName,
            cutBoundaryValidator,
            enableDiagnostics,
            false,
            false,
            false,
            out firstPieceMesh,
            out secondPieceMesh,
            out _,
            out failureReason);
    }

    // TryCutが同じ元Mesh（または1回のBake結果）を使う候補試行の間だけBufferを所有する。
    internal sealed class NormalSplitSourceData : IDisposable
    {
        private bool returnToPool;
        internal bool HasCurrentTriangleIndices { get; }
        internal VertexData[] Vertices { get; private set; }
        internal bool HasTangents { get; private set; }
        internal int FirstCutConnectivityVertexId { get; private set; }
        internal int DeferredTriangleCount { get; private set; }

        internal NormalSplitSourceData(bool hasCurrentTriangleIndices)
        {
            HasCurrentTriangleIndices = hasCurrentTriangleIndices;
        }

        internal void Store(VertexData[] vertices, bool pooled, bool hasTangents,
            int firstCutConnectivityVertexId, int deferredTriangleCount)
        {
            returnToPool = pooled;
            HasTangents = hasTangents;
            FirstCutConnectivityVertexId = firstCutConnectivityVertexId;
            DeferredTriangleCount = deferredTriangleCount;
            Vertices = vertices;
        }

        public void Dispose()
        {
            ReleaseSourceVertexDataBuffer(Vertices, returnToPool);
            Vertices = null;
        }
    }

    /// <summary>
    /// Plane分割結果から、連結成分単位またはPlaneの両側単位で最終Meshを直接生成する。
    /// </summary>
    /// <remarks>
    /// 通常攻撃死亡経路専用。Plane分割中に構築した頂点属性とTriangle indexを
    /// 通常はMeshConnectedComponentSplitterへ直接渡す。両側統合モードでは
    /// 同じ切断・境界構築結果から各側1つのMeshを生成し、Connected Component分離を省略する。
    /// </remarks>
    internal bool TrySplitConnectedPieces(
        Mesh sourceMesh,
        Plane cutPlane,
        float cutSurfaceUvScale,
        IReadOnlyList<Vector3> sourceVertices,
        IReadOnlyList<List<int>> sourceTrianglesBySubMesh,
        float[] sourceVertexPlaneDistances,
        IReadOnlyList<byte[]> triangleClassificationsBySubMesh,
        IReadOnlyList<int> sourceConnectivityVertexIds,
        string firstSideMeshNamePrefix,
        string secondSideMeshNamePrefix,
        Func<IReadOnlyList<Vector3>, string> cutBoundaryValidator,
        bool enableDiagnostics,
        bool enablePlaneTouchingVertexFanHandling,
        bool keepCutSidesAsSinglePieces,
        out List<Mesh> pieceMeshes,
        out string failureReason,
        Func<int[][]> getSourceSurfaceComponents = null,
        (int[] Generations, int Generation, bool[] Referenced) sourcePlaneDistanceCache = default,
        bool useCapFastPath = true,
        List<CutSurfaceEmissionData.CapRegionSource> cutEmissionSources = null,
        NormalSplitSourceData normalSplitSourceData = null)
    {
        normalSplitProgress = default;
        cutEmissionSources?.Clear();
        bool succeeded =
            TrySplitInternal(
                sourceMesh,
                cutPlane,
                cutSurfaceUvScale,
                sourceVertices,
                sourceTrianglesBySubMesh,
                sourceVertexPlaneDistances,
                triangleClassificationsBySubMesh,
                sourceConnectivityVertexIds,
                firstSideMeshNamePrefix,
                secondSideMeshNamePrefix,
                cutBoundaryValidator,
                enableDiagnostics,
                enablePlaneTouchingVertexFanHandling,
                true,
                keepCutSidesAsSinglePieces,
                out _,
                out _,
                out pieceMeshes,
                out failureReason,
                getSourceSurfaceComponents,
                sourcePlaneDistanceCache,
                useCapFastPath,
                cutEmissionSources,
                normalSplitSourceData);

        if (!succeeded && pieceMeshes == null)
        {
            pieceMeshes = new List<Mesh>();
        }

        return succeeded;
    }

    private bool TrySplitInternal(
        Mesh sourceMesh,
        Plane cutPlane,
        float cutSurfaceUvScale,
        IReadOnlyList<Vector3> sourceVertices,
        IReadOnlyList<List<int>> sourceTrianglesBySubMesh,
        float[] sourceVertexPlaneDistances,
        IReadOnlyList<byte[]> triangleClassificationsBySubMesh,
        IReadOnlyList<int> cachedSourceConnectivityVertexIds,
        string firstPieceMeshName,
        string secondPieceMeshName,
        Func<IReadOnlyList<Vector3>, string> cutBoundaryValidator,
        bool enableDiagnostics,
        bool enablePlaneTouchingVertexFanHandling,
        bool splitConnectedComponents,
        bool keepCutSidesAsSinglePieces,
        out Mesh firstPieceMesh,
        out Mesh secondPieceMesh,
        out List<Mesh> connectedPieceMeshes,
        out string failureReason,
        Func<int[][]> getSourceSurfaceComponents = null,
        (int[] Generations, int Generation, bool[] Referenced) sourcePlaneDistanceCache = default,
        bool useCapFastPath = false,
        List<CutSurfaceEmissionData.CapRegionSource> cutEmissionSources = null,
        NormalSplitSourceData normalSplitSourceData = null)
    {
        {
        firstPieceMesh = null;
        secondPieceMesh = null;
        connectedPieceMeshes = null;

#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
        enableDiagnostics = false;
#endif

        if (!ValidateInputs(
                sourceMesh,
                cutPlane,
                cutSurfaceUvScale,
                out failureReason))
        {
            return false;
        }

        bool hasCachedTriangleValidation =
            sourceVertices != null ||
            sourceTrianglesBySubMesh != null ||
            sourceVertexPlaneDistances != null ||
            triangleClassificationsBySubMesh != null;

        if (hasCachedTriangleValidation &&
            !ValidateCachedTriangleValidation(
                sourceMesh,
                sourceVertices,
                sourceTrianglesBySubMesh,
                sourceVertexPlaneDistances,
                triangleClassificationsBySubMesh,
                out failureReason))
        {
            if (splitConnectedComponents)
            {
                failureReason =
                    "通常攻撃の事前検証済みTriangle情報が不正なため、" +
                    "Source Meshの再走査へフォールバックせず分割を中止します。 " +
                    failureReason;
                return false;
            }

            // 従来の2Mesh分割経路では互換性を維持し、キャッシュ不整合時のみ再走査へ戻す。
            sourceVertices = null;
            sourceTrianglesBySubMesh = null;
            sourceVertexPlaneDistances = null;
            triangleClassificationsBySubMesh = null;
            failureReason = null;
        }

        float geometryEpsilon =
            CalculateGeometryEpsilon(sourceMesh.bounds);

        return TrySplitMesh(
            sourceMesh,
            null,
            cutPlane,
            cutSurfaceUvScale,
            geometryEpsilon,
            sourceVertices,
            sourceTrianglesBySubMesh,
            sourceVertexPlaneDistances,
            triangleClassificationsBySubMesh,
            cachedSourceConnectivityVertexIds,
            firstPieceMeshName,
            secondPieceMeshName,
            cutBoundaryValidator,
            enableDiagnostics,
            enablePlaneTouchingVertexFanHandling,
            splitConnectedComponents,
            keepCutSidesAsSinglePieces,
            out firstPieceMesh,
            out secondPieceMesh,
            out connectedPieceMeshes,
            out _,
            out _,
            out failureReason,
            getSourceSurfaceComponents,
            sourcePlaneDistanceCache,
            useCapFastPath,
            cutEmissionSources,
            normalSplitSourceData);

        }
    }

    internal static float CalculateGeometryEpsilon(Bounds bounds)
    {
        return Mathf.Max(
            bounds.size.magnitude * GEOMETRY_EPSILON_RATIO,
            MIN_GEOMETRY_EPSILON);
    }

    internal static byte ClassifyTriangle(
        float distanceA,
        float distanceB,
        float distanceC,
        float geometryEpsilon)
    {
        bool hasPositiveVertex =
            distanceA > geometryEpsilon ||
            distanceB > geometryEpsilon ||
            distanceC > geometryEpsilon;

        bool hasNegativeVertex =
            distanceA < -geometryEpsilon ||
            distanceB < -geometryEpsilon ||
            distanceC < -geometryEpsilon;

        // 従来処理と同じ優先順で、Plane上だけのTriangleはPositive側へ残す。
        if (!hasNegativeVertex)
        {
            return TRIANGLE_CLASSIFICATION_POSITIVE;
        }

        if (!hasPositiveVertex)
        {
            return TRIANGLE_CLASSIFICATION_NEGATIVE;
        }

        return TRIANGLE_CLASSIFICATION_INTERSECTING;
    }

    private static bool ValidateCachedTriangleValidation(
        Mesh sourceMesh,
        IReadOnlyList<Vector3> sourceVertices,
        IReadOnlyList<List<int>> sourceTrianglesBySubMesh,
        float[] sourceVertexPlaneDistances,
        IReadOnlyList<byte[]> triangleClassificationsBySubMesh,
        out string failureReason)
    {
        if (sourceVertices == null ||
            sourceVertices.Count != sourceMesh.vertexCount ||
            sourceVertexPlaneDistances == null ||
            sourceVertexPlaneDistances.Length < sourceVertices.Count ||
            sourceTrianglesBySubMesh == null ||
            sourceTrianglesBySubMesh.Count != sourceMesh.subMeshCount ||
            triangleClassificationsBySubMesh == null ||
            triangleClassificationsBySubMesh.Count != sourceMesh.subMeshCount)
        {
            failureReason =
                "事前検証済みTriangle情報がSource Meshの構成と一致していません。";
            return false;
        }

        for (int subMeshIndex = 0;
             subMeshIndex < sourceMesh.subMeshCount;
             subMeshIndex++)
        {
            List<int> triangles =
                sourceTrianglesBySubMesh[subMeshIndex];

            byte[] triangleClassifications =
                triangleClassificationsBySubMesh[subMeshIndex];

            if (triangles == null ||
                triangles.Count % 3 != 0 ||
                triangleClassifications == null ||
                triangleClassifications.Length < triangles.Count / 3)
            {
                failureReason =
                    $"SubMesh {subMeshIndex} の事前検証済みTriangle情報が不正です。";
                return false;
            }
        }

        failureReason = null;
        return true;
    }

    private static bool ValidateInputs(
        Mesh sourceMesh,
        Plane cutPlane,
        float cutSurfaceUvScale,
        out string failureReason)
    {
        if (sourceMesh == null)
        {
            failureReason = "分割対象Meshがnullです。";
            return false;
        }

        if (sourceMesh.vertexCount == 0)
        {
            failureReason = "分割対象Meshに頂点がありません。";
            return false;
        }

        if (sourceMesh.subMeshCount == 0)
        {
            failureReason = "分割対象MeshにSubMeshがありません。";
            return false;
        }

        if (!IsFinite(cutPlane.normal) ||
            !IsFinite(cutPlane.distance) ||
            cutPlane.normal.sqrMagnitude <= MIN_DIRECTION_SQR_MAGNITUDE)
        {
            failureReason = "切断Planeに有効なNormal / Distanceがありません。";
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

    private static bool IsFinite(float value)
    {
        return !float.IsNaN(value) &&
               !float.IsInfinity(value);
    }

    private static bool IsFinite(Vector3 value)
    {
        return IsFinite(value.x) &&
               IsFinite(value.y) &&
               IsFinite(value.z);
    }

    private bool TrySplitMesh(
        Mesh sourceMesh,
        PieceMeshBuilder sourceWorkingPiece,
        Plane cutPlane,
        float cutSurfaceUvScale,
        float geometryEpsilon,
        IReadOnlyList<Vector3> cachedSourceVertices,
        IReadOnlyList<List<int>> cachedSourceTrianglesBySubMesh,
        float[] cachedSourceVertexPlaneDistances,
        IReadOnlyList<byte[]> cachedTriangleClassificationsBySubMesh,
        IReadOnlyList<int> cachedSourceConnectivityVertexIds,
        string firstPieceMeshName,
        string secondPieceMeshName,
        Func<IReadOnlyList<Vector3>, string> cutBoundaryValidator,
        bool enableDiagnostics,
        bool enablePlaneTouchingVertexFanHandling,
        bool splitConnectedComponents,
        bool keepCutSidesAsSinglePieces,
        out Mesh firstPieceMesh,
        out Mesh secondPieceMesh,
        out List<Mesh> connectedPieceMeshes,
        out PieceMeshBuilder firstWorkingPiece,
        out PieceMeshBuilder secondWorkingPiece,
        out string failureReason,
        Func<int[][]> getSourceSurfaceComponents = null,
        (int[] Generations, int Generation, bool[] Referenced) sourcePlaneDistanceCache = default,
        bool useCapFastPath = false,
        List<CutSurfaceEmissionData.CapRegionSource> cutEmissionSources = null,
        NormalSplitSourceData normalSplitSourceData = null)
    {
        {
        firstPieceMesh = null;
        secondPieceMesh = null;
        connectedPieceMeshes = null;
        firstWorkingPiece = null;
        secondWorkingPiece = null;

        bool useWorkingPiece = sourceWorkingPiece != null;
        Bounds sourceBounds = useWorkingPiece
            ? sourceWorkingPiece.BuilderBounds
            : sourceMesh.bounds;
        IReadOnlyList<List<int>> effectiveSourceTrianglesBySubMesh =
            useWorkingPiece
                ? sourceWorkingPiece.TrianglesBySubMesh
                : cachedSourceTrianglesBySubMesh;

        bool useCachedTriangleValidation =
            cachedSourceVertices != null;
        bool deferUncutTriangles = splitConnectedComponents && useCachedTriangleValidation && !useWorkingPiece;

        IReadOnlyList<Vector3> sourceVertices = useWorkingPiece ? sourceWorkingPiece.Vertices : cachedSourceVertices;
        IReadOnlyList<Vector3> sourceNormals = null;
        IReadOnlyList<Vector2> sourceUv = null;
        IReadOnlyList<Vector4> sourceTangents = null;
        bool hasUv = false;
        bool hasTangents = normalSplitSourceData?.HasTangents ?? false;

        List<Vector3> sourceVertexBuffer = null;
        List<Vector3> sourceNormalBuffer = null;
        List<Vector2> sourceUvBuffer = null;
        List<Vector4> sourceTangentBuffer = null;
        List<int> triangleIndices = null;
        List<CutSegment> cutSegments = null;
        List<VertexData> clippedPolygon = null;
        List<Vector3> cutPoints = null;
        List<int> cutPointSourceEdgeVertexIndexA = null;
        List<int> cutPointSourceEdgeVertexIndexB = null;
        List<int> cutPointConnectivityVertexIds = null;

        PieceMeshBuilder firstBuilder = null;
        PieceMeshBuilder secondBuilder = null;
        // 通常分割の分類結果とSource indexを借用し、遠方のSurfaceは成功するまで展開しない。
        byte[] deferredTriangleSides = null;
        int[] deferredTriangleCounts = null;
        HashSet<int> planeSourceIds = null;
        List<CutBoundaryPlanarGraph> validatedCapGraphs = null;
        bool capFastPathSucceeded = false;
        VertexData[] sourceVertexDataByIndex = normalSplitSourceData?.Vertices;
        bool reuseSourceVertexData = sourceVertexDataByIndex != null;
        VertexData[] ownedSourceVertexData = null;
        bool returnSourceVertexDataBufferToPool = false;
        float[] sourcePlaneDistances = null;
        int deferredTriangleCursor = 0;
        int firstEstimatedVertexCapacity = 0;
        int secondEstimatedVertexCapacity = 0;

        try
        {
            if (sourceVertices == null)
            {
                sourceVertexBuffer = AcquireReusableList(sourceVertexListPool, sourceMesh.vertexCount);
                sourceMesh.GetVertices(sourceVertexBuffer);
                sourceVertices = sourceVertexBuffer;
            }

            if (!reuseSourceVertexData)
            {
                if (useWorkingPiece)
                {
                    // 中間Pieceを読み取る。Unity Mesh化もList間コピーも不要。
                    sourceNormals = sourceWorkingPiece.Normals;
                    sourceUv = sourceWorkingPiece.Uv;
                    sourceTangents = sourceWorkingPiece.Tangents;
                }
                else
                {
                    sourceNormalBuffer = AcquireReusableList(sourceNormalListPool, sourceVertices.Count);
                    sourceUvBuffer = AcquireReusableList(sourceUvListPool, sourceVertices.Count);
                    sourceTangentBuffer = AcquireReusableList(sourceTangentListPool, sourceVertices.Count);
                    sourceMesh.GetNormals(sourceNormalBuffer);
                    sourceMesh.GetUVs(0, sourceUvBuffer);
                    sourceMesh.GetTangents(sourceTangentBuffer);
                    sourceNormals = sourceNormalBuffer;
                    sourceUv = sourceUvBuffer;
                    sourceTangents = sourceTangentBuffer;
                }

                if (sourceNormals.Count != sourceVertices.Count)
                {
                    failureReason =
                        "切断対象Meshに頂点数と一致するNormalがありません。";
                    return false;
                }

                hasUv = sourceUv.Count > 0;
                if (hasUv && sourceUv.Count != sourceVertices.Count)
                {
                    failureReason =
                        "切断対象MeshのUV0数が頂点数と一致していません。";
                    return false;
                }

                hasTangents = sourceTangents.Count > 0;
                if (hasTangents && sourceTangents.Count != sourceVertices.Count)
                {
                    failureReason =
                        "切断対象MeshのTangent数が頂点数と一致していません。";
                    return false;
                }
            }

        int originalSubMeshCount = useWorkingPiece
            ? sourceWorkingPiece.TrianglesBySubMesh.Count
            : sourceMesh.subMeshCount;
        int cutSurfaceSubMeshIndex = originalSubMeshCount;

        if (cachedSourceConnectivityVertexIds != null &&
            cachedSourceConnectivityVertexIds.Count != sourceVertices.Count)
        {
            failureReason =
                "事前取得したSource Connectivity ID数がSource Vertex数と一致していません。";
            return false;
        }

        // 生成済み断面と外装の接続や、分離済みの頂点fanを次の切断にも引き継ぐ。
        IReadOnlyList<int> sourceConnectivityVertexIds = useWorkingPiece
            ? sourceWorkingPiece.ConnectivityVertexIds
            : cachedSourceConnectivityVertexIds ??
                MeshConnectedComponentSplitter.BuildConnectedVertexIds(sourceVertices, sourceBounds);

        int firstCutConnectivityVertexId = reuseSourceVertexData
            ? normalSplitSourceData.FirstCutConnectivityVertexId
            : GetNextConnectivityVertexId(sourceConnectivityVertexIds);
        int nextConnectivityVertexId = firstCutConnectivityVertexId;
        var cutConnectivityVertexIdsBySourceEdge = new Dictionary<long, int>();

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (isTargetCountSplit && triangleLoopDiagnosticsActive)
        {
            triangleLoopTemporaryNewLists += cutSegmentListPool.Count == 0 ? 1 : 0;
            triangleLoopTemporaryNewLists += clippedPolygonListPool.Count == 0 ? 1 : 0;
            triangleLoopTemporaryNewLists += cutPointListPool.Count == 0 ? 1 : 0;
            triangleLoopTemporaryNewLists += Mathf.Max(0, 3 - cutPointIndexListPool.Count);
        }
#endif
        cutSegments = AcquireReusableList(cutSegmentListPool, 0);

        // Triangle単位で一時Collectionを生成しないため、分割処理中だけ使う作業領域を再利用する。
        // List.Clear()後もCapacityは維持されるため、交差Triangle数に比例したManaged Allocationを避けられる。
        triangleIndices = useCachedTriangleValidation || useWorkingPiece
            ? null
            : AcquireReusableList(sourceTriangleIndexListPool, 0);

        clippedPolygon = AcquireReusableList(clippedPolygonListPool, 4);
        cutPoints = AcquireReusableList(cutPointListPool, 3);
        cutPointSourceEdgeVertexIndexA = AcquireReusableList(cutPointIndexListPool, 3);
        cutPointSourceEdgeVertexIndexB = AcquireReusableList(cutPointIndexListPool, 3);
        cutPointConnectivityVertexIds = AcquireReusableList(cutPointIndexListPool, 3);

        int positiveOnlyTriangleCount = 0;
        int negativeOnlyTriangleCount = 0;
        int intersectingTriangleCount = 0;
        int degenerateCutSegmentCount = 0;
        int loggedDegenerateCutSegmentCount = 0;

        int positiveSourceVertexCount = 0;
        int negativeSourceVertexCount = 0;
        int onPlaneSourceVertexCount = 0;

        void DeferTriangle(int index, int subMesh, byte side)
        {
            deferredTriangleSides[index] = side;
            int sideIndex = side == TRIANGLE_CLASSIFICATION_POSITIVE ? 0 : 1;
            deferredTriangleCounts[subMesh * 2 + sideIndex]++;
            if (enableDiagnostics)
            {
                normalSplitProgress.DeferredSourceTriangles++;
                if (side == TRIANGLE_CLASSIFICATION_POSITIVE) positiveOnlyTriangleCount++;
                else negativeOnlyTriangleCount++;
            }
        }

        {
                if (!reuseSourceVertexData)
                {
                    sourceVertexDataByIndex = ownedSourceVertexData =
                        AcquireSourceVertexDataBuffer(
                            sourceVertices.Count,
                            out returnSourceVertexDataBufferToPool);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    if (isTargetCountSplit && triangleLoopDiagnosticsActive)
                    {
                        if (returnSourceVertexDataBufferToPool)
                            triangleLoopTemporarySourceArrayPoolRents++;
                        else
                            triangleLoopDedicatedSourceBufferUses++;
                    }
#endif
                }

                if (isTargetCountSplit && !useCachedTriangleValidation)
                {
                    sourcePlaneDistances = ArrayPool<float>.Shared.Rent(sourceVertices.Count);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    if (triangleLoopDiagnosticsActive)
                    {
                        triangleLoopTemporaryDistanceArrayPoolRents++;
                    }
#endif
                }

                int deferredTriangleCount = 0;
                if (deferUncutTriangles)
                {
                    if (reuseSourceVertexData)
                        deferredTriangleCount = normalSplitSourceData.DeferredTriangleCount;
                    else
                        foreach (var indices in cachedSourceTrianglesBySubMesh)
                            deferredTriangleCount = checked(deferredTriangleCount + indices.Count / 3);
                    deferredTriangleSides = ArrayPool<byte>.Shared.Rent(deferredTriangleCount);
                    deferredTriangleCounts = ArrayPool<int>.Shared.Rent(checked(originalSubMeshCount * 2));
                    Array.Clear(deferredTriangleCounts, 0, originalSubMeshCount * 2);
                }

                bool collectPlaneSourceIds = deferUncutTriangles && enablePlaneTouchingVertexFanHandling;
                if (!reuseSourceVertexData || collectPlaneSourceIds || sourcePlaneDistances != null)
                {
#if UNITY_EDITOR
                    List<Vector3> sourceEmissionUv = sourceWorkingPiece?.GetEmissionUv();
#endif
                    for (int sourceVertexIndex = 0; sourceVertexIndex < sourceVertices.Count; sourceVertexIndex++)
                    {
                        if (!reuseSourceVertexData)
                        {
                            VertexData vertex = CreateVertexData(sourceVertexIndex, sourceVertices, sourceNormals,
                                sourceUv, sourceTangents, hasUv, hasTangents, sourceConnectivityVertexIds);
#if UNITY_EDITOR
                            if (sourceEmissionUv != null && sourceEmissionUv[sourceVertexIndex].z > 0f)
                                vertex = vertex.WithEmissionUv(sourceEmissionUv[sourceVertexIndex]);
#endif
                            ownedSourceVertexData[sourceVertexIndex] = vertex;
                        }
                        // Plane上Edge用の経路では鞍点走査をしないため、ここで近傍IDを収集する。
                        if (collectPlaneSourceIds &&
                            Mathf.Abs(GetSourcePlaneDistance(sourceVertexIndex, sourceVertices, cutPlane,
                                cachedSourceVertexPlaneDistances, sourcePlaneDistanceCache, onlyNearPlane: true)) <= geometryEpsilon)
                        {
                            planeSourceIds ??= new HashSet<int>();
                            planeSourceIds.Add(sourceConnectivityVertexIds[sourceVertexIndex]);
                        }
                        if (sourcePlaneDistances != null)
                        {
                            float signedDistance =
                                cutPlane.GetDistanceToPoint(sourceVertices[sourceVertexIndex]);
                            sourcePlaneDistances[sourceVertexIndex] = signedDistance;

                            // 食い込み分割で既に計算する距離を利用する。Triangleの再走査は不要。
                            // Plane上のSource頂点は両側で使われ得るため別に数える。
                            if (signedDistance > geometryEpsilon)
                            {
                                positiveSourceVertexCount++;
                            }
                            else if (signedDistance < -geometryEpsilon)
                            {
                                negativeSourceVertexCount++;
                            }
                            else
                            {
                                onPlaneSourceVertexCount++;
                            }
                        }
                    }
                }
                if (ownedSourceVertexData != null && normalSplitSourceData != null)
                {
                    // 全要素を初期化してから要求側へ所有権を移す。以後の試行は読み取り専用。
                    normalSplitSourceData.Store(ownedSourceVertexData, returnSourceVertexDataBufferToPool,
                        hasTangents, firstCutConnectivityVertexId, deferredTriangleCount);
                    ownedSourceVertexData = null;
                }

            // 許容幅内の非ゼロ距離をPlane上とみなすと、鞍点で正負の境界fanの組が異なる。
            // 孤立した該当頂点は、最初から実際の符号でClipする。
            var preciseCutVertices = !enablePlaneTouchingVertexFanHandling
                ? FindIsolatedCutSaddles(sourceMesh, originalSubMeshCount, effectiveSourceTrianglesBySubMesh,
                    sourceVertices, sourceConnectivityVertexIds, cutPlane, geometryEpsilon,
                    deferUncutTriangles, out planeSourceIds,
                    cachedSourceVertexPlaneDistances ?? sourcePlaneDistances, sourcePlaneDistanceCache)
                : null;

            firstEstimatedVertexCapacity =
                CalculateInitialPieceVertexCapacity(sourceVertices.Count);
            secondEstimatedVertexCapacity = firstEstimatedVertexCapacity;
            if (sourcePlaneDistances != null)
            {
                // 固定の半数予約では、偏ったPlaneの大きい側で拡張が発生し、
                // 小さい側では使用されない配列を確保してしまう。
                // 交差頂点・Cap頂点は事前に正確に数えられないため、
                // 小さい側のSource頂点数の1/4を控えめな予備とし、不足時は通常拡張する。
                int cutVertexAllowance =
                    Mathf.Min(positiveSourceVertexCount, negativeSourceVertexCount) / 4;
                firstEstimatedVertexCapacity =
                    CalculateEstimatedSideVertexCapacity(
                        positiveSourceVertexCount,
                        onPlaneSourceVertexCount,
                        cutVertexAllowance);
                secondEstimatedVertexCapacity =
                    CalculateEstimatedSideVertexCapacity(
                        negativeSourceVertexCount,
                        onPlaneSourceVertexCount,
                        cutVertexAllowance);
            }

            if (splitConnectedComponents && !deferUncutTriangles)
                normalSplitProgress.PieceGenerationStarted = true;
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                // 通常分割やTargetCountのSource取得を集計から除外する。
                bool recordBuilderAcquisitions =
                    targetCountBuilderDiagnosticsEnabled && isTargetCountSplit;
                if (recordBuilderAcquisitions)
                {
                    captureCreatePieceBuilders = true;
                }
                try
                {
#endif
                // 大きい出力側を先に取得し、容量の大きいPool Builderを小さい側へ
                // 誤って割り当てないようにする。返却後のCapacityは維持される。
                if (firstEstimatedVertexCapacity >= secondEstimatedVertexCapacity)
                {
                    firstBuilder = AcquirePieceMeshBuilder(
                        originalSubMeshCount + 1,
                        hasTangents,
                        sourceVertices.Count,
                        firstEstimatedVertexCapacity,
                        true,
                        isTargetCountSplit ? this : null,
                        useWorkingPiece ? sourceWorkingPiece.TrianglesBySubMesh : null,
                        deferVertexCapacityReservation: deferUncutTriangles);
                    secondBuilder = AcquirePieceMeshBuilder(
                        originalSubMeshCount + 1,
                        hasTangents,
                        sourceVertices.Count,
                        secondEstimatedVertexCapacity,
                        true,
                        isTargetCountSplit ? this : null,
                        useWorkingPiece ? sourceWorkingPiece.TrianglesBySubMesh : null,
                        deferVertexCapacityReservation: deferUncutTriangles);
                }
                else
                {
                    secondBuilder = AcquirePieceMeshBuilder(
                        originalSubMeshCount + 1,
                        hasTangents,
                        sourceVertices.Count,
                        secondEstimatedVertexCapacity,
                        true,
                        isTargetCountSplit ? this : null,
                        useWorkingPiece ? sourceWorkingPiece.TrianglesBySubMesh : null,
                        deferVertexCapacityReservation: deferUncutTriangles);
                    firstBuilder = AcquirePieceMeshBuilder(
                        originalSubMeshCount + 1,
                        hasTangents,
                        sourceVertices.Count,
                        firstEstimatedVertexCapacity,
                        true,
                        isTargetCountSplit ? this : null,
                        useWorkingPiece ? sourceWorkingPiece.TrianglesBySubMesh : null,
                        deferVertexCapacityReservation: deferUncutTriangles);
                }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
                }
                finally
                {
                    if (recordBuilderAcquisitions)
                    {
                        captureCreatePieceBuilders = false;
                    }
                }
#endif
            }

            {
            // CDTの制約となる短い境界辺もSurface側に残す。
            const float clippedVertexMergeEpsilon = 0f;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            bool recordThisTriangleLoop = isTargetCountSplit && triangleLoopDiagnosticsActive;
            if (recordThisTriangleLoop)
            {
                RecordTriangleLoopBegin(sourceWorkingPiece);
            }
            try
            {
#endif
            for (int subMeshIndex = 0;
                 subMeshIndex < originalSubMeshCount;
                 subMeshIndex++)
            {
                if (!useWorkingPiece &&
                    sourceMesh.GetTopology(subMeshIndex) != MeshTopology.Triangles)
                {
                    failureReason =
                        $"SubMesh {subMeshIndex} がTriangles topologyではありません。";
                    return false;
                }

                IReadOnlyList<int> sourceTriangleIndices;

                if (useWorkingPiece)
                {
                    sourceTriangleIndices =
                        sourceWorkingPiece.TrianglesBySubMesh[subMeshIndex];
                }
                else if (useCachedTriangleValidation)
                {
                    // Cut Plane検証で取得済みのSubMesh index配列をそのまま使い、
                    // 採用Planeの分割開始時にGetTrianglesを再実行しない。
                    sourceTriangleIndices =
                        cachedSourceTrianglesBySubMesh[subMeshIndex];
                }
                else
                {
                    // 事前検証キャッシュを使わない既存経路では、従来どおり作業Listへ取得する。
                    sourceMesh.GetTriangles(
                        triangleIndices,
                        subMeshIndex);

                    sourceTriangleIndices =
                        triangleIndices;
                }

                if (sourceTriangleIndices.Count % 3 != 0)
                {
                    failureReason =
                        $"SubMesh {subMeshIndex} のTriangle index数が不正です。";
                    return false;
                }

                int estimatedSubMeshIndexCapacity =
                    CalculateInitialPieceTriangleIndexCapacity(
                        sourceTriangleIndices.Count);

                if (!deferUncutTriangles)
                {
                firstBuilder.SetInitialSubMeshIndexCapacity(
                    subMeshIndex,
                    estimatedSubMeshIndexCapacity);

                secondBuilder.SetInitialSubMeshIndexCapacity(
                    subMeshIndex,
                    estimatedSubMeshIndexCapacity);
                }

                for (int triangleIndex = 0;
                     triangleIndex < sourceTriangleIndices.Count;
                     triangleIndex += 3)
                {
                    // Rent直後の配列に残っている値は読まない。全Triangleの使用範囲を上書きする。
                    int deferredIndex = deferUncutTriangles ? deferredTriangleCursor++ : -1;
                    if (deferUncutTriangles) deferredTriangleSides[deferredIndex] = 0;
                    byte cachedClassification = useCachedTriangleValidation
                        ? cachedTriangleClassificationsBySubMesh[subMeshIndex][triangleIndex / 3] : (byte)0;
                    bool bulkClassified = cachedClassification == TRIANGLE_CLASSIFICATION_BULK_POSITIVE ||
                        cachedClassification == TRIANGLE_CLASSIFICATION_BULK_NEGATIVE;
                    if (bulkClassified)
                    {
                        cachedClassification = cachedClassification == TRIANGLE_CLASSIFICATION_BULK_POSITIVE
                            ? TRIANGLE_CLASSIFICATION_POSITIVE : TRIANGLE_CLASSIFICATION_NEGATIVE;
                        // Plane近傍の溶接IDがある場合だけ、離れた面も境界fanへ入るか既存規則で調べる。
                        if (deferUncutTriangles && planeSourceIds == null)
                        {
                            DeferTriangle(deferredIndex, subMeshIndex, cachedClassification);
                            continue;
                        }
                    }

                    int indexA;
                    int indexB;
                    int indexC;
                    VertexData vertexA;
                    VertexData vertexB;
                    VertexData vertexC;

                        indexA = sourceTriangleIndices[triangleIndex];
                        indexB = sourceTriangleIndices[triangleIndex + 1];
                        indexC = sourceTriangleIndices[triangleIndex + 2];

                        if (!IsValidVertexIndex(indexA, sourceVertices.Count) ||
                            !IsValidVertexIndex(indexB, sourceVertices.Count) ||
                            !IsValidVertexIndex(indexC, sourceVertices.Count))
                        {
                            failureReason =
                                $"SubMesh {subMeshIndex} に範囲外の頂点indexがあります。";
                            return false;
                        }

                        vertexA = sourceVertexDataByIndex[indexA];
                        vertexB = sourceVertexDataByIndex[indexB];
                        vertexC = sourceVertexDataByIndex[indexC];

                    float distanceA;
                    float distanceB;
                    float distanceC;
                    byte triangleClassification;
                    float clippingEpsilon = geometryEpsilon;

                        if (bulkClassified)
                        {
                            // AABBで片側と分かっている。候補検証はこの面の距離を計算していない。
                            distanceA = distanceB = distanceC = 0f;
                            triangleClassification = cachedClassification;
                        }
                        else if (useCachedTriangleValidation)
                        {
                            // Cut Plane検証時と同じ距離・分類を使う。
                            // ここではGetDistanceToPointとPositive/Negative判定を再実行しない。
                            distanceA =
                                cachedSourceVertexPlaneDistances[indexA];

                            distanceB =
                                cachedSourceVertexPlaneDistances[indexB];

                            distanceC =
                                cachedSourceVertexPlaneDistances[indexC];

                            triangleClassification = cachedClassification;
                        }
                        else
                        {
                            distanceA = sourcePlaneDistances != null
                                ? sourcePlaneDistances[indexA]
                                : cutPlane.GetDistanceToPoint(vertexA.Position);
                            distanceB = sourcePlaneDistances != null
                                ? sourcePlaneDistances[indexB]
                                : cutPlane.GetDistanceToPoint(vertexB.Position);
                            distanceC = sourcePlaneDistances != null
                                ? sourcePlaneDistances[indexC]
                                : cutPlane.GetDistanceToPoint(vertexC.Position);

                            triangleClassification =
                                ClassifyTriangle(
                                    distanceA,
                                    distanceB,
                                    distanceC,
                                    geometryEpsilon);
                        }

                        if (!IsFinite(distanceA) ||
                            !IsFinite(distanceB) ||
                            !IsFinite(distanceC))
                        {
                            failureReason =
                                "PlaneとTriangleの距離計算結果にNaN / Infinityを検出しました。";
                            return false;
                        }

                    // 一括分類済みなら全頂点が同じ符号。鞍点用にepsilonを縮めても分類は変化しない。
                    if (!bulkClassified && preciseCutVertices != null &&
                        (preciseCutVertices[indexA] || preciseCutVertices[indexB] || preciseCutVertices[indexC]))
                    {
                        clippingEpsilon = Mathf.Min(Mathf.Abs(distanceA), Mathf.Abs(distanceB), Mathf.Abs(distanceC)) * 0.5f;
                        triangleClassification = ClassifyTriangle(distanceA, distanceB, distanceC, clippingEpsilon);
                    }

                    // Plane近傍IDに接続する全Triangleは残す。元頂点の接触fanを修復するとき、
                    // 交差TriangleだけではUV seamを含む全入射面が揃わないため。
                    if (deferUncutTriangles &&
                        (triangleClassification == TRIANGLE_CLASSIFICATION_POSITIVE ||
                         triangleClassification == TRIANGLE_CLASSIFICATION_NEGATIVE) &&
                        (planeSourceIds == null ||
                         (!planeSourceIds.Contains(vertexA.ConnectivityVertexId) &&
                          !planeSourceIds.Contains(vertexB.ConnectivityVertexId) &&
                          !planeSourceIds.Contains(vertexC.ConnectivityVertexId))))
                    {
                        DeferTriangle(deferredIndex, subMeshIndex, triangleClassification);
                        continue;
                    }

                    if (triangleClassification ==
                        TRIANGLE_CLASSIFICATION_POSITIVE)
                    {
                        if (enableDiagnostics)
                        {
                            positiveOnlyTriangleCount++;
                        }

                            firstBuilder.AddTriangle(
                                vertexA,
                                vertexB,
                                vertexC,
                                subMeshIndex,
                                false);

                        continue;
                    }

                    if (triangleClassification ==
                        TRIANGLE_CLASSIFICATION_NEGATIVE)
                    {
                        if (enableDiagnostics)
                        {
                            negativeOnlyTriangleCount++;
                        }

                            secondBuilder.AddTriangle(
                                vertexA,
                                vertexB,
                                vertexC,
                                subMeshIndex,
                                false);

                        continue;
                    }

                    if (triangleClassification !=
                        TRIANGLE_CLASSIFICATION_INTERSECTING)
                    {
                        failureReason =
                            "Triangle分類結果に未定義値が含まれています。";
                        return false;
                    }

                    if (enableDiagnostics)
                    {
                        intersectingTriangleCount++;
                    }

                            TriangleIntersectionData triangleIntersections =
                                ResolveTriangleIntersections(
                                    vertexA,
                                    vertexB,
                                    vertexC,
                                    distanceA,
                                    distanceB,
                                    distanceC,
                                    clippingEpsilon,
                                    cutConnectivityVertexIdsBySourceEdge,
                                    ref nextConnectivityVertexId);

#if UNITY_EDITOR || DEVELOPMENT_BUILD
                            int clippedPolygonCapacityBefore = recordThisTriangleLoop
                                ? clippedPolygon.Capacity : 0;
#endif
                            ClipTriangle(
                                vertexA,
                                vertexB,
                                vertexC,
                                distanceA,
                                distanceB,
                                distanceC,
                                true,
                                clippingEpsilon,
                                clippedVertexMergeEpsilon,
                                clippedPolygon,
                                in triangleIntersections);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                            if (recordThisTriangleLoop)
                            {
                                RecordTriangleLoopBufferGrowth(LOOP_CLIPPED_POLYGON,
                                    clippedPolygonCapacityBefore, clippedPolygon.Capacity);
                                RecordTriangleLoopBufferUsage(LOOP_CLIPPED_POLYGON,
                                    clippedPolygon.Count, clippedPolygon.Capacity);
                            }
#endif

                            firstBuilder.AddConvexPolygon(
                                clippedPolygon,
                                subMeshIndex,
                                false);

#if UNITY_EDITOR || DEVELOPMENT_BUILD
                            int clippedPolygonCapacityBeforeSecond = recordThisTriangleLoop
                                ? clippedPolygon.Capacity : 0;
#endif
                            ClipTriangle(
                                vertexA,
                                vertexB,
                                vertexC,
                                distanceA,
                                distanceB,
                                distanceC,
                                false,
                                clippingEpsilon,
                                clippedVertexMergeEpsilon,
                                clippedPolygon,
                                in triangleIntersections);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                            if (recordThisTriangleLoop)
                            {
                                RecordTriangleLoopBufferGrowth(LOOP_CLIPPED_POLYGON,
                                    clippedPolygonCapacityBeforeSecond, clippedPolygon.Capacity);
                                RecordTriangleLoopBufferUsage(LOOP_CLIPPED_POLYGON,
                                    clippedPolygon.Count, clippedPolygon.Capacity);
                            }
#endif

                            secondBuilder.AddConvexPolygon(
                                clippedPolygon,
                                subMeshIndex,
                                false);

#if UNITY_EDITOR || DEVELOPMENT_BUILD
                            int cutPointCapacityBefore = recordThisTriangleLoop ? cutPoints.Capacity : 0;
                            int cutPointIndexACapacityBefore = recordThisTriangleLoop
                                ? cutPointSourceEdgeVertexIndexA.Capacity : 0;
                            int cutPointIndexBCapacityBefore = recordThisTriangleLoop
                                ? cutPointSourceEdgeVertexIndexB.Capacity : 0;
                            int cutPointIdCapacityBefore = recordThisTriangleLoop
                                ? cutPointConnectivityVertexIds.Capacity : 0;
#endif
                            bool foundCutSegment = TryGetCutSegment(
                                    vertexA,
                                    vertexB,
                                    vertexC,
                                    indexA,
                                    indexB,
                                    indexC,
                                    distanceA,
                                    distanceB,
                                    distanceC,
                                    clippingEpsilon,
                                    in triangleIntersections,
                                    cutPoints,
                                    cutPointSourceEdgeVertexIndexA,
                                    cutPointSourceEdgeVertexIndexB,
                                    cutPointConnectivityVertexIds,
                                    out CutSegment cutSegment,
                                    out bool isDegenerateSegment);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                            if (recordThisTriangleLoop)
                            {
                                RecordTriangleLoopBufferGrowth(LOOP_CUT_POINT,
                                    cutPointCapacityBefore, cutPoints.Capacity);
                                RecordTriangleLoopBufferGrowth(LOOP_CUT_POINT_INDEX,
                                    cutPointIndexACapacityBefore, cutPointSourceEdgeVertexIndexA.Capacity);
                                RecordTriangleLoopBufferGrowth(LOOP_CUT_POINT_INDEX,
                                    cutPointIndexBCapacityBefore, cutPointSourceEdgeVertexIndexB.Capacity);
                                RecordTriangleLoopBufferGrowth(LOOP_CUT_POINT_INDEX,
                                    cutPointIdCapacityBefore, cutPointConnectivityVertexIds.Capacity);
                                RecordTriangleLoopBufferUsage(LOOP_CUT_POINT,
                                    cutPoints.Count, cutPoints.Capacity);
                                RecordTriangleLoopBufferUsage(LOOP_CUT_POINT_INDEX,
                                    cutPointSourceEdgeVertexIndexA.Count, cutPointSourceEdgeVertexIndexA.Capacity);
                                RecordTriangleLoopBufferUsage(LOOP_CUT_POINT_INDEX,
                                    cutPointSourceEdgeVertexIndexB.Count, cutPointSourceEdgeVertexIndexB.Capacity);
                                RecordTriangleLoopBufferUsage(LOOP_CUT_POINT_INDEX,
                                    cutPointConnectivityVertexIds.Count, cutPointConnectivityVertexIds.Capacity);
                            }
#endif
                            if (!foundCutSegment)
                            {
                                // 交点が1点しか得られないTriangleは、Planeが頂点へ接触しただけ等で
                                // 境界Edgeを構成しない局所的な縮退として扱う。
                                // 2交点が得られている場合は、距離が短くてもTopologyを維持するため
                                // TryGetCutSegment側でCutSegmentとして残す。
                                if (isDegenerateSegment)
                                {
                                    if (enableDiagnostics)
                                    {
                                        degenerateCutSegmentCount++;

                                        if (loggedDegenerateCutSegmentCount <
                                            MAX_DEGENERATE_SEGMENT_DIAGNOSTIC_DETAILS)
                                        {
                                            LogDegenerateCutSegmentDiagnostic(
                                                subMeshIndex,
                                                triangleIndex / 3,
                                                triangleIndex,
                                                vertexA,
                                                vertexB,
                                                vertexC,
                                                indexA,
                                                indexB,
                                                indexC,
                                                distanceA,
                                                distanceB,
                                                distanceC,
                                                geometryEpsilon);

                                            loggedDegenerateCutSegmentCount++;
                                        }
                                    }

                                    continue;
                                }

                                failureReason =
                                    "交差Triangleの切断線分計算中にNaN / Infinity等の不正値を検出しました。";
                                return false;
                            }

                            // CutSegmentの各端点には、生成元の元Mesh Vertex / Edgeを保持する。
                            // Boundary Nodeの同一性はこの生成元Topologyを主条件として判定し、
                            // 近接した別Edge由来の交点を誤結合しない。
                            cutSegment =
                                new CutSegment(
                                    cutSegment.First,
                                    cutSegment.Second,
                                    cutSegment.FirstSourceEdgeVertexIndexA,
                                    cutSegment.FirstSourceEdgeVertexIndexB,
                                    cutSegment.SecondSourceEdgeVertexIndexA,
                                    cutSegment.SecondSourceEdgeVertexIndexB,
                                    cutSegment.FirstConnectivityVertexId,
                                    cutSegment.SecondConnectivityVertexId,
                                    subMeshIndex,
                                    triangleIndex / 3,
                                    indexA,
                                    indexB,
                                    indexC);

                            AddWithGrowthTracking(cutSegments, cutSegment
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                                , recordThisTriangleLoop ? this : null, LOOP_SEGMENT
#endif
                                );
                }
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            }
            finally
            {
                if (recordThisTriangleLoop)
                {
                    RecordTriangleLoopEnd(firstBuilder, secondBuilder, cutSegments,
                        clippedPolygon, cutPoints, cutPointSourceEdgeVertexIndexA,
                        cutPointSourceEdgeVertexIndexB, cutPointConnectivityVertexIds);
                }
            }
#endif
            }
        }

        if (!deferUncutTriangles)
        {
            if (sourcePlaneDistances != null)
            {
                ArrayPool<float>.Shared.Return(sourcePlaneDistances);
                sourcePlaneDistances = null;
            }
            ReleaseSourceVertexDataBuffer(ownedSourceVertexData, returnSourceVertexDataBufferToPool);
            ownedSourceVertexData = null;
            sourceVertexDataByIndex = null;
        }

        // Plane上頂点を含むfanでは、Plane上Edgeが正負両側のTriangleを隔てる場合がある。
        // この追加Topology走査は、平面上の辺を境界候補として扱う場合だけ実行する。
        if (enablePlaneTouchingVertexFanHandling)
        {
            // 事前生成したIndexは同じレイアウトでの書き換えを検出できないため、fanでは実Meshから読む。
            if (!TryAddPlaneTouchingVertexFanBoundarySegments(
                    sourceMesh,
                    normalSplitSourceData?.HasCurrentTriangleIndices == true ? cachedSourceTrianglesBySubMesh : null,
                    sourceVertices,
                    cutPlane,
                    geometryEpsilon,
                    sourceConnectivityVertexIds,
                    cutSegments,
                    out failureReason))
            {
                return false;
            }
        }

        if (enableDiagnostics && !deferUncutTriangles)
        {
            LogSplitDiagnostic(
                geometryEpsilon,
                positiveOnlyTriangleCount,
                negativeOnlyTriangleCount,
                intersectingTriangleCount,
                cutSegments.Count,
                degenerateCutSegmentCount,
                firstBuilder.OriginalTriangleCount,
                secondBuilder.OriginalTriangleCount);
        }

        if (firstBuilder.OriginalTriangleCount == 0)
        {
            failureReason = "切断後のFirst Pieceが空です。";
            return false;
        }

        if (secondBuilder.OriginalTriangleCount == 0)
        {
            failureReason = "切断後のSecond Pieceが空です。";
            return false;
        }

        if (cutSegments.Count == 0)
        {
            failureReason = "有効な切断境界が存在しません。";
            return false;
        }

        // 切断境界に対する利用側固有の制約は、Mesh分割処理へ持ち込まず呼び出し側で検証する。
        // 通常攻撃では候補選定時のPlane補正後も、実切断境界がCut Range内かここで最終検証する。
        if (cutBoundaryValidator != null)
        {
            var cutBoundaryPoints =
                new List<Vector3>(cutSegments.Count * 2);

            for (int segmentIndex = 0;
                 segmentIndex < cutSegments.Count;
                 segmentIndex++)
            {
                CutSegment segment =
                    cutSegments[segmentIndex];

                cutBoundaryPoints.Add(segment.First);
                cutBoundaryPoints.Add(segment.Second);
            }

            string boundaryValidationFailure =
                cutBoundaryValidator(cutBoundaryPoints);

            if (!string.IsNullOrEmpty(boundaryValidationFailure))
            {
                failureReason =
                    boundaryValidationFailure;
                return false;
            }
        }

        if (splitConnectedComponents)
            normalSplitProgress.CapAttempted = true;

        // 過去の断面を含む入力全体をSurfaceとして扱い、今回の断面には新しいSubMeshを使う。
        int[][] sourceComponents = getSourceSurfaceComponents != null
            ? getSourceSurfaceComponents()
            : BuildSourceSurfaceComponents(sourceMesh, originalSubMeshCount,
                effectiveSourceTrianglesBySubMesh, sourceConnectivityVertexIds);
        CreatePlaneBasis(cutPlane.normal, out Vector3 axisU, out Vector3 axisV);
        firstBuilder.SetInitialSubMeshIndexCapacity(cutSurfaceSubMeshIndex, cutSegments.Count * 3);
        secondBuilder.SetInitialSubMeshIndexCapacity(cutSurfaceSubMeshIndex, cutSegments.Count * 3);
        if (!MeshCutCapGenerator.TryGenerate(cutSegments, sourceComponents, sourceVertices.Count,
                firstBuilder, secondBuilder, cutPlane, axisU, axisV, cutSurfaceUvScale,
                geometryEpsilon, cutSurfaceSubMeshIndex, firstCutConnectivityVertexId, nextConnectivityVertexId,
                cutBoundaryValidator, enableDiagnostics, useCapFastPath || useWorkingPiece, deferUncutTriangles,
                out capFastPathSucceeded, out failureReason, out validatedCapGraphs, cutEmissionSources))
        {
            return false;
        }

        if (isTargetCountSplit &&
            (firstBuilder.TrianglesBySubMesh[cutSurfaceSubMeshIndex].Count < 3 ||
             secondBuilder.TrianglesBySubMesh[cutSurfaceSubMeshIndex].Count < 3))
        {
            failureReason = "今回のPlaneで両側にCDT断面を生成できませんでした。";
            return false;
        }

        if (splitConnectedComponents)
            normalSplitProgress.CapSucceeded = true;

        if (deferUncutTriangles)
        {
            normalSplitProgress.PieceGenerationStarted = true;
            {
                firstBuilder.ReserveVertexAttributeCapacity(firstEstimatedVertexCapacity);
                secondBuilder.ReserveVertexAttributeCapacity(secondEstimatedVertexCapacity);
                {
                    for (int sub = 0; sub < originalSubMeshCount; sub++)
                    {
                        firstBuilder.ReserveAdditionalSurfaceIndices(sub, checked(deferredTriangleCounts[sub * 2] * 3));
                        secondBuilder.ReserveAdditionalSurfaceIndices(sub, checked(deferredTriangleCounts[sub * 2 + 1] * 3));
                    }
                }
                // 局所Builderに適用済みのCDT/境界修復をそのまま最終Pieceへ引き継ぐ。
                // 保留Triangleは元Indexと確定した側だけを参照し、交差点・分類・属性補間は再計算しない。
                int cursor = 0;
                for (int sub = 0; sub < originalSubMeshCount; sub++)
                {
                    var indices = cachedSourceTrianglesBySubMesh[sub];
                    for (int offset = 0; offset < indices.Count; offset += 3)
                    {
                        byte side = deferredTriangleSides[cursor++];
                        if (side == 0) continue;
                        PieceMeshBuilder builder = side == TRIANGLE_CLASSIFICATION_POSITIVE ? firstBuilder : secondBuilder;
                        builder.AddTriangle(sourceVertexDataByIndex[indices[offset]],
                            sourceVertexDataByIndex[indices[offset + 1]], sourceVertexDataByIndex[indices[offset + 2]], sub, false);
                    }
                }
            }
            // 以後はBuilderのみで完結する。要求側が所有するBufferは試行終了後も保持する。
            ReleaseSourceVertexDataBuffer(ownedSourceVertexData, returnSourceVertexDataBufferToPool);
            ownedSourceVertexData = null;
            sourceVertexDataByIndex = null;
            if (!capFastPathSucceeded)
            {
                if (!CutPieceBoundaryUpdater.ValidateFinalPieces(firstBuilder, secondBuilder,
                        validatedCapGraphs, cutSurfaceSubMeshIndex))
                {
                    failureReason = "最終PieceのSurfaceとCDT断面の境界が一致しません。";
                    return false;
                }
                if (enableDiagnostics) Debug.Log("[MeshCutBoundaryDiagnostic][FinalValidation] Runs=1");
            }
            if (enableDiagnostics)
            {
                LogSplitDiagnostic(geometryEpsilon, positiveOnlyTriangleCount, negativeOnlyTriangleCount,
                    intersectingTriangleCount, cutSegments.Count, degenerateCutSegmentCount,
                    firstBuilder.OriginalTriangleCount, secondBuilder.OriginalTriangleCount);
            }
        }

        if (splitConnectedComponents)
        {
            normalSplitProgress.FinalMeshGenerationStarted = true;
        }
        if (splitConnectedComponents && keepCutSidesAsSinglePieces)
        {
            // 既存の切断境界・Cap生成・Builder Poolを維持したまま、
            // 非連結部分だけは独立Piece化せず同じ側のMeshへ含める。
            Mesh positiveSideMesh =
                firstBuilder.BuildMesh(firstPieceMeshName);

            Mesh negativeSideMesh =
                secondBuilder.BuildMesh(secondPieceMeshName);

            if (positiveSideMesh == null || negativeSideMesh == null)
            {
                DestroyMeshes(new[] { positiveSideMesh, negativeSideMesh });
                failureReason =
                    "切断Planeの両側から2個のMeshを生成できませんでした。";
                return false;
            }

            connectedPieceMeshes = new List<Mesh>(2)
            {
                positiveSideMesh,
                negativeSideMesh
            };

            failureReason = null;
            return true;
        }

        if (splitConnectedComponents)
        {
            if (!connectedComponentSplitter.TrySplitTrustedWorkingData(
                    firstBuilder.Vertices,
                    firstBuilder.Normals,
                    firstBuilder.Uv,
                    firstBuilder.Tangents,
                    firstBuilder.HasTangents,
                    firstBuilder.TrianglesBySubMesh,
                    firstBuilder.ConnectivityVertexIds,
                    firstBuilder.TotalTriangleCount,
                    firstBuilder.BuilderBounds,
                    firstPieceMeshName,
                    out List<Mesh> firstSideComponents,
                    out string firstSideFailureReason,
                    firstBuilder.GetEmissionUv()))
            {
                failureReason =
                    "Positive側のConnected Component判定に失敗しました。" +
                    $" {firstSideFailureReason}";
                return false;
            }

            if (!connectedComponentSplitter.TrySplitTrustedWorkingData(
                    secondBuilder.Vertices,
                    secondBuilder.Normals,
                    secondBuilder.Uv,
                    secondBuilder.Tangents,
                    secondBuilder.HasTangents,
                    secondBuilder.TrianglesBySubMesh,
                    secondBuilder.ConnectivityVertexIds,
                    secondBuilder.TotalTriangleCount,
                    secondBuilder.BuilderBounds,
                    secondPieceMeshName,
                    out List<Mesh> secondSideComponents,
                    out string secondSideFailureReason,
                    secondBuilder.GetEmissionUv()))
            {
                DestroyMeshes(firstSideComponents);

                failureReason =
                    "Negative側のConnected Component判定に失敗しました。" +
                    $" {secondSideFailureReason}";
                return false;
            }

            connectedPieceMeshes =
                new List<Mesh>(
                    firstSideComponents.Count +
                    secondSideComponents.Count);

            connectedPieceMeshes.AddRange(firstSideComponents);
            connectedPieceMeshes.AddRange(secondSideComponents);

            if (connectedPieceMeshes.Count < 2)
            {
                DestroyMeshes(connectedPieceMeshes);
                connectedPieceMeshes.Clear();

                failureReason =
                    "Connected Component確定後に2個以上の最終Pieceを生成できませんでした。";
                return false;
            }

            failureReason = null;
            return true;
        }

        if (collectTargetPieceSurfaceAreas)
        {
            // CDTによる境界修復が完了した頂点とIndexを使って、次の分割用の面積を確定する。
            firstBuilder.EnableTriangleAreaCache();
            secondBuilder.EnableTriangleAreaCache();
            firstTargetPieceSurfaceArea = firstBuilder.CalculateSurfaceArea();
            secondTargetPieceSurfaceArea = secondBuilder.CalculateSurfaceArea();
        }

        if (useWorkingPiece)
        {
            // 成功時だけBuilderの所有権を呼び出し側へ移す。finallyでPoolへ返さない。
            firstBuilder.WorkingMeshName = firstPieceMeshName;
            secondBuilder.WorkingMeshName = secondPieceMeshName;
            firstWorkingPiece = firstBuilder;
            secondWorkingPiece = secondBuilder;
            firstBuilder = null;
            secondBuilder = null;
            failureReason = null;
            return true;
        }

        firstPieceMesh =
            firstBuilder.BuildMesh(firstPieceMeshName);

        secondPieceMesh =
            secondBuilder.BuildMesh(secondPieceMeshName);

        if (firstPieceMesh == null ||
            secondPieceMesh == null)
        {
            // 片側のMesh生成だけが成功した場合も呼出元に中間成果物を残さない。
            DestroyMeshes(new[] { firstPieceMesh, secondPieceMesh });
            firstPieceMesh = null;
            secondPieceMesh = null;
            failureReason =
                "有効な2つの分割Meshを生成できませんでした。";
            return false;
        }

        failureReason = null;
        return true;
        }
        finally
        {
            if (deferredTriangleSides != null)
                ArrayPool<byte>.Shared.Return(deferredTriangleSides);
            if (deferredTriangleCounts != null)
                ArrayPool<int>.Shared.Return(deferredTriangleCounts);
            if (sourcePlaneDistances != null)
                ArrayPool<float>.Shared.Return(sourcePlaneDistances);
            ReleaseSourceVertexDataBuffer(ownedSourceVertexData, returnSourceVertexDataBufferToPool);
            // 通常攻撃・食い込み攻撃の双方がここでBuilderの所有権を返す。
            // 途中returnや例外でも保持済みの作業領域を解放する。
            ReleasePieceMeshBuilder(secondBuilder);
            ReleasePieceMeshBuilder(firstBuilder);
            ReleaseReusableList(cutPointIndexListPool, cutPointConnectivityVertexIds);
            ReleaseReusableList(cutPointIndexListPool, cutPointSourceEdgeVertexIndexB);
            ReleaseReusableList(cutPointIndexListPool, cutPointSourceEdgeVertexIndexA);
            ReleaseReusableList(cutPointListPool, cutPoints);
            ReleaseReusableList(clippedPolygonListPool, clippedPolygon);
            ReleaseReusableList(cutSegmentListPool, cutSegments);
            ReleaseReusableList(sourceTriangleIndexListPool, triangleIndices);
            ReleaseReusableList(sourceVertexListPool, sourceVertexBuffer);

            ReleaseReusableList(
                sourceTangentListPool,
                sourceTangentBuffer);

            ReleaseReusableList(
                sourceUvListPool,
                sourceUvBuffer);

            ReleaseReusableList(
                sourceNormalListPool,
                sourceNormalBuffer);
        }

        }
    }

    private static void DestroyMeshes(
        IReadOnlyList<Mesh> meshes)
    {
        if (meshes == null)
        {
            return;
        }

        for (int meshIndex = 0;
             meshIndex < meshes.Count;
             meshIndex++)
        {
            Mesh mesh = meshes[meshIndex];

            if (mesh == null)
            {
                continue;
            }

            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(mesh);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }
    }


    private static bool IsValidVertexIndex(
        int index,
        int vertexCount)
    {
        return index >= 0 &&
               index < vertexCount;
    }

    private static int GetNextConnectivityVertexId(
        IReadOnlyList<int> connectivityVertexIds)
    {
        int maximumConnectivityVertexId = -1;

        for (int i = 0;
             i < connectivityVertexIds.Count;
             i++)
        {
            maximumConnectivityVertexId =
                Mathf.Max(
                    maximumConnectivityVertexId,
                    connectivityVertexIds[i]);
        }

        return maximumConnectivityVertexId + 1;
    }



    private static void EnsurePooledListAvailable<T>(
        Stack<List<T>> pool,
        int warmupCapacity)
    {
        foreach (List<T> list in pool)
        {
            if (list.Capacity >= warmupCapacity)
            {
                return;
            }
        }

        pool.Push(
            new List<T>(warmupCapacity));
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

    // 容量拡張の有無を返し、診断用の拡張回数集計に利用する。
    private static bool AddWithGrowthTracking<T>(
        List<T> list, T value
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        , MeshPlaneSplitter diagnosticOwner = null, int bufferKind = 0,
        int diagnosticBuilderId = 0
#endif
        )
    {
        if (list.Count == list.Capacity)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            int capacityBefore = list.Capacity;
#endif
            list.Add(value);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (diagnosticOwner != null)
            {
                diagnosticOwner.RecordTriangleLoopBufferGrowth(
                    bufferKind, capacityBefore, list.Capacity, diagnosticBuilderId);
            }
#endif
            return true;
        }

        list.Add(value);
        return false;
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

    private static void WarmupPieceMeshBuilderPool()
    {
        // 通常のPlane分割に必要な正側・負側のBuilderと三角形Index領域を用意する。
        // Editorの反復分割では同じPoolから借り、不足する分を必要時に追加する。
        const int warmupSubMeshCount = 2;
        int vertexCapacity = CalculateInitialPieceVertexCapacity(SOURCE_VERTEX_DATA_BUFFER_LENGTH);

        while (pieceMeshBuilderPool.Count < NORMAL_SPLIT_OUTPUT_COUNT)
        {
            var builder = new PieceMeshBuilder(warmupSubMeshCount, true,
                SOURCE_VERTEX_DATA_BUFFER_LENGTH, vertexCapacity, true, true);
            builder.WarmupNormalSplitIndexBuffers();
            pieceMeshBuilderPool.Add(builder);
        }
    }

    private static PieceMeshBuilder AcquirePieceMeshBuilder(
        int subMeshCount,
        bool hasTangents,
        int sourceVertexCount,
        int estimatedVertexCapacity,
        bool storeConnectivityVertexIds,
        MeshPlaneSplitter diagnosticOwner = null,
        IReadOnlyList<List<int>> sourceTrianglesBySubMesh = null,
        Mesh sourceMeshForIndexSelection = null,
        bool deferVertexCapacityReservation = false)
    {
        // Pool選択は従来の最終容量推定を使う。新規確保・拡張だけを局所処理用の初期容量に抑える。
        // Warmup済みの大容量Builderは縮小せず再利用し、断面成功後に不足分を予約する。
        const int LOCAL_BOUNDARY_INITIAL_VERTEX_CAPACITY = 1024;
        int initialVertexCapacity = deferVertexCapacityReservation
            ? Math.Min(estimatedVertexCapacity, LOCAL_BOUNDARY_INITIAL_VERTEX_CAPACITY)
            : estimatedVertexCapacity;
        if (pieceMeshBuilderPool.Count == 0)
        {
            // 同時使用中のBuilderは再利用しない。Poolを使い切った場合だけ追加生成する。
            {
                PieceMeshBuilder newBuilder = new PieceMeshBuilder(
                    subMeshCount,
                    hasTangents,
                    sourceVertexCount,
                    initialVertexCapacity,
                    true,
                    storeConnectivityVertexIds);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (captureCreatePieceBuilders)
                {
                    newBuilderCount++;
                    requestedVertexCapacitySum += estimatedVertexCapacity;
                    newBuilder.TrackCreateBuilderDiagnostics = true;
                    RecordBuilderAcquisitionDetails(
                        newBuilder, true, sourceVertexCount, estimatedVertexCapacity,
                        0, 0, 0, 0, 0);
                }
#endif
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (diagnosticOwner != null && diagnosticOwner.triangleLoopDiagnosticsActive)
                {
                    newBuilder.DiagnosticOwner = diagnosticOwner;
                    diagnosticOwner.RecordTriangleLoopAcquisition(true);
                }
#endif
                return newBuilder;
            }
        }

        // 通常2分割では従来の頂点属性Capacityによる選択を維持する。
        // 8分割では頂点数だけで選ぶとIndex用Backing Arrayが小さいBuilderを
        // 取得してしまうため、実際の入力SubMeshに対するIndex不足も考慮する。
        int selectedIndex = 0;
        if (sourceTrianglesBySubMesh == null && sourceMeshForIndexSelection == null)
        {
            int selectedCapacity = -1;
            for (int index = 0; index < pieceMeshBuilderPool.Count; index++)
            {
                PieceMeshBuilder candidate = pieceMeshBuilderPool[index];
                int candidateCapacity = candidate.GetReusableVertexCapacity(
                    hasTangents, storeConnectivityVertexIds);
                bool candidateFits = candidateCapacity >= estimatedVertexCapacity;
                bool selectedFits = selectedCapacity >= estimatedVertexCapacity;
                if ((candidateFits && !selectedFits) ||
                    (candidateFits && candidateCapacity < selectedCapacity) ||
                    (!candidateFits && !selectedFits && candidateCapacity > selectedCapacity))
                {
                    selectedIndex = index;
                    selectedCapacity = candidateCapacity;
                }
            }
        }
        else
        {
            long leastEstimatedGrowthBytes = long.MaxValue;
            long leastReservedCapacityBytes = long.MaxValue;
            for (int index = 0; index < pieceMeshBuilderPool.Count; index++)
            {
                PieceMeshBuilder candidate = pieceMeshBuilderPool[index];
                int availableVertexCapacity = candidate.GetReusableVertexCapacity(
                    hasTangents, storeConnectivityVertexIds);
                int missingVertices = Mathf.Max(0,
                    estimatedVertexCapacity - availableVertexCapacity);
                long availableIndexCapacity;
                long missingIndices = sourceMeshForIndexSelection != null
                    ? candidate.GetSourceMeshIndexCapacityShortfall(
                        sourceMeshForIndexSelection, out availableIndexCapacity)
                    : candidate.GetTriangleIndexCapacityShortfall(
                        sourceTrianglesBySubMesh, out availableIndexCapacity);
                // 頂点属性とIndex/Areaの概算ペイロード。成長量ゼロの候補を優先し、
                // 同点なら小さめのBuilderを先に使用して大容量を残す。
                long estimatedGrowthBytes = (long)missingVertices * 48L +
                    missingIndices * 6L;
                long reservedBytes = (long)availableVertexCapacity * 48L +
                    availableIndexCapacity * 4L;
                if (estimatedGrowthBytes < leastEstimatedGrowthBytes ||
                    (estimatedGrowthBytes == leastEstimatedGrowthBytes &&
                     reservedBytes < leastReservedCapacityBytes))
                {
                    selectedIndex = index;
                    leastEstimatedGrowthBytes = estimatedGrowthBytes;
                    leastReservedCapacityBytes = reservedBytes;
                }
            }
        }

        PieceMeshBuilder builder = pieceMeshBuilderPool[selectedIndex];
        pieceMeshBuilderPool.RemoveAt(selectedIndex);

        try
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            int positionCapacityBefore = builder.Vertices.Capacity;
            int normalCapacityBefore = builder.Normals.Capacity;
            int uvCapacityBefore = builder.Uv.Capacity;
            int tangentCapacityBefore = builder.Tangents.Capacity;
            int indexMapLengthBefore = builder.SourceIndexMapLength;
#endif
            {
                builder.PrepareForUse(
                    subMeshCount,
                    hasTangents,
                    sourceVertexCount,
                    initialVertexCapacity,
                    storeConnectivityVertexIds);
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (captureCreatePieceBuilders)
            {
                reusedBuilderCount++;
                requestedVertexCapacitySum += estimatedVertexCapacity;
                builder.TrackCreateBuilderDiagnostics = true;
                RecordBuilderAcquisitionDetails(
                    builder, false, sourceVertexCount, estimatedVertexCapacity,
                    positionCapacityBefore, normalCapacityBefore,
                    uvCapacityBefore, tangentCapacityBefore, indexMapLengthBefore);
            }
#endif
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (diagnosticOwner != null && diagnosticOwner.triangleLoopDiagnosticsActive)
            {
                builder.DiagnosticOwner = diagnosticOwner;
                diagnosticOwner.RecordTriangleLoopAcquisition(false);
            }
#endif
            return builder;
        }
        catch
        {
            // Prepare中に例外が発生しても、取得済みBuilderをPoolから失わない。
            pieceMeshBuilderPool.Add(builder);
            throw;
        }
    }

    private static void ReleasePieceMeshBuilder(
        PieceMeshBuilder builder)
    {
        if (builder == null)
        {
            return;
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        RecordBuilderReleaseDiagnostics(builder);
        if (builder.DiagnosticOwner != null)
        {
            builder.DiagnosticOwner.RecordTriangleLoopRelease(builder);
            builder.DiagnosticOwner = null;
        }
#endif
        builder.ClearForPool();
        pieceMeshBuilderPool.Add(builder);
    }

    private static VertexData[] AcquireSourceVertexDataBuffer(
        int requiredLength,
        out bool returnToPool)
    {
        VertexData[] retainedBuffer =
            sourceVertexDataBuffer;

        if (retainedBuffer != null &&
            requiredLength <= retainedBuffer.Length &&
            Interlocked.CompareExchange(
                ref sourceVertexDataBufferLeaseState,
                1,
                0) == 0)
        {
            returnToPool = false;
            return retainedBuffer;
        }

        // 32,768頂点超過または想定外の再入時だけ、従来のPool経路へ退避する。
        // 通常のEnemy死亡ではBeforeSceneLoadで保持した専用Bufferを使用する。
        returnToPool = true;
        return ArrayPool<VertexData>.Shared.Rent(requiredLength);
    }

    private static void ReleaseSourceVertexDataBuffer(
        VertexData[] buffer,
        bool returnToPool)
    {
        if (buffer == null)
        {
            return;
        }

        if (returnToPool)
        {
            ArrayPool<VertexData>.Shared.Return(
                buffer,
                false);
            return;
        }

        Interlocked.Exchange(
            ref sourceVertexDataBufferLeaseState,
            0);
    }

    private static VertexData CreateVertexData(
        int index,
        IReadOnlyList<Vector3> vertices,
        IReadOnlyList<Vector3> normals,
        IReadOnlyList<Vector2> uv,
        IReadOnlyList<Vector4> tangents,
        bool hasUv,
        bool hasTangents,
        IReadOnlyList<int> sourceConnectivityVertexIds)
    {
        return new VertexData(
            vertices[index],
            normals[index],
            hasUv
                ? uv[index]
                : Vector2.zero,
            hasTangents
                ? tangents[index]
                : Vector4.zero,
            sourceConnectivityVertexIds[index],
            index);
    }

    private static TriangleIntersectionData ResolveTriangleIntersections(
        VertexData vertexA,
        VertexData vertexB,
        VertexData vertexC,
        float distanceA,
        float distanceB,
        float distanceC,
        float geometryEpsilon,
        Dictionary<long, int> cutConnectivityVertexIdsBySourceEdge,
        ref int nextConnectivityVertexId)
    {
        // Positive側Clipが従来処理していたEdge順(C-A, A-B, B-C)で解決する。
        // 厳密交差Edgeで新しいConnectivity IDが必要な場合も、割り当て順を変えない。
        bool hasEdgeCAIntersection =
            TryResolveClippingIntersection(
                vertexC,
                vertexA,
                distanceC,
                distanceA,
                geometryEpsilon,
                cutConnectivityVertexIdsBySourceEdge,
                ref nextConnectivityVertexId,
                out VertexData edgeCAIntersection);

        bool hasEdgeABIntersection =
            TryResolveClippingIntersection(
                vertexA,
                vertexB,
                distanceA,
                distanceB,
                geometryEpsilon,
                cutConnectivityVertexIdsBySourceEdge,
                ref nextConnectivityVertexId,
                out VertexData edgeABIntersection);

        bool hasEdgeBCIntersection =
            TryResolveClippingIntersection(
                vertexB,
                vertexC,
                distanceB,
                distanceC,
                geometryEpsilon,
                cutConnectivityVertexIdsBySourceEdge,
                ref nextConnectivityVertexId,
                out VertexData edgeBCIntersection);

        return new TriangleIntersectionData(
            hasEdgeABIntersection,
            edgeABIntersection,
            hasEdgeBCIntersection,
            edgeBCIntersection,
            hasEdgeCAIntersection,
            edgeCAIntersection);
    }

    private static bool TryResolveClippingIntersection(
        VertexData first,
        VertexData second,
        float firstDistance,
        float secondDistance,
        float geometryEpsilon,
        Dictionary<long, int> cutConnectivityVertexIdsBySourceEdge,
        ref int nextConnectivityVertexId,
        out VertexData intersection)
    {
        bool positiveSideChanges =
            IsInsideHalfSpace(
                firstDistance,
                true,
                geometryEpsilon) !=
            IsInsideHalfSpace(
                secondDistance,
                true,
                geometryEpsilon);

        bool negativeSideChanges =
            IsInsideHalfSpace(
                firstDistance,
                false,
                geometryEpsilon) !=
            IsInsideHalfSpace(
                secondDistance,
                false,
                geometryEpsilon);

        if (!positiveSideChanges &&
            !negativeSideChanges)
        {
            intersection = default;
            return false;
        }

        // CutSegmentと同じ元頂点を使い、Surfaceにも同じ位置と属性を残す。
        if (Mathf.Abs(firstDistance) <= geometryEpsilon)
        {
            intersection = first;
        }
        else if (Mathf.Abs(secondDistance) <= geometryEpsilon)
        {
            intersection = second;
        }
        else if (firstDistance > 0.0f)
        {
            intersection = InterpolateToPlane(
                first, second, firstDistance, secondDistance,
                cutConnectivityVertexIdsBySourceEdge, ref nextConnectivityVertexId);
        }
        else
        {
            // 隣接Triangleが逆向きに共有Edgeを参照しても、補間の丸めを一致させる。
            intersection = InterpolateToPlane(
                second, first, secondDistance, firstDistance,
                cutConnectivityVertexIdsBySourceEdge, ref nextConnectivityVertexId);
        }

        return true;
    }

    private static void ClipTriangle(
        VertexData vertexA,
        VertexData vertexB,
        VertexData vertexC,
        float distanceA,
        float distanceB,
        float distanceC,
        bool keepPositiveSide,
        float geometryEpsilon,
        float clippedVertexMergeEpsilon,
        List<VertexData> output,
        in TriangleIntersectionData intersections)
    {
        // TriangleごとにListを生成せず、呼び出し側が分割処理中に再利用する作業領域へ書き込む。
        output.Clear();

        AddClippedEdge(
            vertexC,
            vertexA,
            distanceC,
            distanceA,
            keepPositiveSide,
            geometryEpsilon,
            clippedVertexMergeEpsilon,
            output,
            intersections.HasEdgeCAIntersection,
            intersections.EdgeCAIntersection);

        AddClippedEdge(
            vertexA,
            vertexB,
            distanceA,
            distanceB,
            keepPositiveSide,
            geometryEpsilon,
            clippedVertexMergeEpsilon,
            output,
            intersections.HasEdgeABIntersection,
            intersections.EdgeABIntersection);

        AddClippedEdge(
            vertexB,
            vertexC,
            distanceB,
            distanceC,
            keepPositiveSide,
            geometryEpsilon,
            clippedVertexMergeEpsilon,
            output,
            intersections.HasEdgeBCIntersection,
            intersections.EdgeBCIntersection);

        if (output.Count >= 2 &&
            ArePositionsClose(
                output[0].Position,
                output[output.Count - 1].Position,
                clippedVertexMergeEpsilon))
        {
            output.RemoveAt(
                output.Count - 1);
        }
    }

    private static void AddClippedEdge(
        VertexData previousVertex,
        VertexData currentVertex,
        float previousDistance,
        float currentDistance,
        bool keepPositiveSide,
        float geometryEpsilon,
        float clippedVertexMergeEpsilon,
        List<VertexData> output,
        bool hasIntersection,
        VertexData intersection)
    {
        bool previousInside =
            IsInsideHalfSpace(
                previousDistance,
                keepPositiveSide,
                geometryEpsilon);

        bool currentInside =
            IsInsideHalfSpace(
                currentDistance,
                keepPositiveSide,
                geometryEpsilon);

        if (currentInside)
        {
            if (!previousInside)
            {
                // ResolveTriangleIntersectionsは同じinside判定から必要Edgeだけを先に解決するため、
                // この分岐へ入るEdgeには必ず対応する補間結果が存在する。
                if (hasIntersection)
                {
                    AddDistinctPolygonVertex(
                        output,
                        intersection,
                        clippedVertexMergeEpsilon);
                }
            }

            AddDistinctPolygonVertex(
                output,
                currentVertex,
                clippedVertexMergeEpsilon);

            return;
        }

        if (!previousInside)
        {
            return;
        }

        if (hasIntersection)
        {
            AddDistinctPolygonVertex(
                output,
                intersection,
                clippedVertexMergeEpsilon);
        }
    }

    private static bool IsInsideHalfSpace(
        float signedDistance,
        bool keepPositiveSide,
        float geometryEpsilon)
    {
        return keepPositiveSide
            ? signedDistance >= -geometryEpsilon
            : signedDistance <= geometryEpsilon;
    }

    private static void AddDistinctPolygonVertex(
        List<VertexData> vertices,
        VertexData vertex,
        float geometryEpsilon)
    {
        if (vertices.Count == 0 ||
            !ArePositionsClose(
                vertices[vertices.Count - 1].Position,
                vertex.Position,
                geometryEpsilon))
        {
            vertices.Add(vertex);
        }
    }

    private static VertexData InterpolateToPlane(
        VertexData from,
        VertexData to,
        float fromDistance,
        float toDistance,
        Dictionary<long, int> cutConnectivityVertexIdsBySourceEdge,
        ref int nextConnectivityVertexId)
    {
            float denominator =
                fromDistance - toDistance;

            float interpolation =
                Mathf.Abs(denominator) <= Mathf.Epsilon
                    ? 0.5f
                    : fromDistance / denominator;

            interpolation =
                Mathf.Clamp01(interpolation);

            int connectivityVertexId =
                GetCutConnectivityVertexId(
                    from,
                    to,
                    cutConnectivityVertexIdsBySourceEdge,
                    ref nextConnectivityVertexId);

            return VertexData.Lerp(
                from,
                to,
                interpolation,
                connectivityVertexId);
    }

    private static int GetCutConnectivityVertexId(
        VertexData first,
        VertexData second,
        Dictionary<long, int> cutConnectivityVertexIdsBySourceEdge,
        ref int nextConnectivityVertexId)
    {
        long sourceEdgeKey =
            CreateEdgeKey(
                first.ConnectivityVertexId,
                second.ConnectivityVertexId);

        if (cutConnectivityVertexIdsBySourceEdge.TryGetValue(
                sourceEdgeKey,
                out int connectivityVertexId))
        {
            return connectivityVertexId;
        }

        connectivityVertexId =
            nextConnectivityVertexId++;

        cutConnectivityVertexIdsBySourceEdge.Add(
            sourceEdgeKey,
            connectivityVertexId);

        return connectivityVertexId;
    }

    /// <summary>
    /// Plane上Edgeを含むTriangle fanを確認し、正側と負側のSurfaceを隔てるEdgeだけを
    /// Cut Boundaryへ補完する。
    /// </summary>
    /// <remarks>
    /// Planeへ接しているだけのTriangleを一律Boundary化せず、同一の幾何Edgeに
    /// strict positive側とstrict negative側の隣接Triangleが実在するときだけ追加する。
    /// UV seam等でSource Vertex indexが分離されている場合はConnectivity IDを候補検索に使うが、
    /// 最終的なEdge同一性は既存SourceOrigin判定と同等のより厳しい位置許容値で再確認する。
    /// </remarks>
    private static bool TryAddPlaneTouchingVertexFanBoundarySegments(
        Mesh sourceMesh,
        IReadOnlyList<List<int>> cachedSourceTrianglesBySubMesh,
        IReadOnlyList<Vector3> sourceVertices,
        Plane cutPlane,
        float geometryEpsilon,
        IReadOnlyList<int> sourceConnectivityVertexIds,
        List<CutSegment> cutSegments,
        out string failureReason)
    {
        if (sourceMesh == null ||
            sourceVertices == null ||
            cutSegments == null)
        {
            failureReason =
                "Plane上頂点fan解析に必要なSource Mesh情報が不足しています。";
            return false;
        }

        if (sourceVertices.Count != sourceMesh.vertexCount)
        {
            failureReason =
                "Plane上頂点fan解析のSource Vertex数がMeshと一致していません。";
            return false;
        }

        float sourceSplitVertexMatchEpsilon =
            geometryEpsilon *
            SOURCE_SPLIT_VERTEX_MATCH_EPSILON_SCALE;

        // UV seam / hard edgeでindexが分かれていても同じ幾何Edgeを候補として探せるようにする。
        // このIDだけでEdgeを確定せず、下の位置比較で既存Boundaryと同等の厳しい条件へ絞り込む。
        var sourceVertexPlaneDistances =
            new float[sourceVertices.Count];

        for (int vertexIndex = 0;
             vertexIndex < sourceVertices.Count;
             vertexIndex++)
        {
            float distance =
                cutPlane.GetDistanceToPoint(
                    sourceVertices[vertexIndex]);

            if (!IsFinite(distance))
            {
                failureReason =
                    "Plane上頂点fan解析中の距離計算でNaN / Infinityを検出しました。";
                return false;
            }

            sourceVertexPlaneDistances[vertexIndex] =
                distance;
        }

        var candidateSegments =
            new List<CutSegment>();

        var candidateSideMasks =
            new List<byte>();

        var candidateHasCoplanarNeighbor =
            new List<bool>();

        var candidateIndicesByConnectivityEdge =
            new Dictionary<long, List<int>>();

        var scratch = cachedSourceTrianglesBySubMesh == null ? new List<int>() : null;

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

            if (scratch != null)
            {
                scratch.Clear();
                sourceMesh.GetTriangles(scratch, subMeshIndex);
            }
            var triangleIndices = scratch ?? cachedSourceTrianglesBySubMesh[subMeshIndex];

            if (triangleIndices.Count % 3 != 0)
            {
                failureReason =
                    $"SubMesh {subMeshIndex} のTriangle index数が不正です。";
                return false;
            }

            for (int triangleIndexBufferOffset = 0;
                 triangleIndexBufferOffset < triangleIndices.Count;
                 triangleIndexBufferOffset += 3)
            {
                int indexA =
                    triangleIndices[triangleIndexBufferOffset];

                int indexB =
                    triangleIndices[triangleIndexBufferOffset + 1];

                int indexC =
                    triangleIndices[triangleIndexBufferOffset + 2];

                if (!IsValidVertexIndex(
                        indexA,
                        sourceVertices.Count) ||
                    !IsValidVertexIndex(
                        indexB,
                        sourceVertices.Count) ||
                    !IsValidVertexIndex(
                        indexC,
                        sourceVertices.Count))
                {
                    failureReason =
                        $"SubMesh {subMeshIndex} に範囲外の頂点indexがあります。";
                    return false;
                }

                RecordPlaneTouchingEdgeCandidate(
                    indexA,
                    indexB,
                    indexC,
                    sourceVertexPlaneDistances[indexA],
                    sourceVertexPlaneDistances[indexB],
                    sourceVertexPlaneDistances[indexC],
                    subMeshIndex,
                    triangleIndexBufferOffset,
                    geometryEpsilon,
                    sourceSplitVertexMatchEpsilon,
                    sourceVertices,
                    sourceConnectivityVertexIds,
                    candidateSegments,
                    candidateSideMasks,
                    candidateHasCoplanarNeighbor,
                    candidateIndicesByConnectivityEdge);

                RecordPlaneTouchingEdgeCandidate(
                    indexB,
                    indexC,
                    indexA,
                    sourceVertexPlaneDistances[indexB],
                    sourceVertexPlaneDistances[indexC],
                    sourceVertexPlaneDistances[indexA],
                    subMeshIndex,
                    triangleIndexBufferOffset,
                    geometryEpsilon,
                    sourceSplitVertexMatchEpsilon,
                    sourceVertices,
                    sourceConnectivityVertexIds,
                    candidateSegments,
                    candidateSideMasks,
                    candidateHasCoplanarNeighbor,
                    candidateIndicesByConnectivityEdge);

                RecordPlaneTouchingEdgeCandidate(
                    indexC,
                    indexA,
                    indexB,
                    sourceVertexPlaneDistances[indexC],
                    sourceVertexPlaneDistances[indexA],
                    sourceVertexPlaneDistances[indexB],
                    subMeshIndex,
                    triangleIndexBufferOffset,
                    geometryEpsilon,
                    sourceSplitVertexMatchEpsilon,
                    sourceVertices,
                    sourceConnectivityVertexIds,
                    candidateSegments,
                    candidateSideMasks,
                    candidateHasCoplanarNeighbor,
                    candidateIndicesByConnectivityEdge);
            }
        }

        for (int candidateIndex = 0;
             candidateIndex < candidateSegments.Count;
             candidateIndex++)
        {
            if (candidateSideMasks[candidateIndex] !=
                PLANE_TOUCHING_EDGE_BOTH_SIDES_MASK)
            {
                continue;
            }

            // このPlane上Edgeは正側Surfaceと負側Surfaceの境界なので、
            // Intersecting Triangle由来のSegmentと同じCut Boundaryへ接続する。
            cutSegments.Add(
                candidateSegments[candidateIndex]);
        }

        AddCoplanarBridgeSegmentsBetweenDegreeOneBoundaryNodes(
            sourceVertices,
            geometryEpsilon,
            sourceSplitVertexMatchEpsilon,
            cutSegments,
            candidateSegments,
            candidateSideMasks,
            candidateHasCoplanarNeighbor);

        failureReason = null;
        return true;
    }

    private static void RecordPlaneTouchingEdgeCandidate(
        int firstVertexIndex,
        int secondVertexIndex,
        int oppositeVertexIndex,
        float firstDistance,
        float secondDistance,
        float oppositeDistance,
        int sourceSubMeshIndex,
        int sourceTriangleIndexBufferOffset,
        float geometryEpsilon,
        float sourceSplitVertexMatchEpsilon,
        IReadOnlyList<Vector3> sourceVertices,
        IReadOnlyList<int> sourceConnectivityVertexIds,
        List<CutSegment> candidateSegments,
        List<byte> candidateSideMasks,
        List<bool> candidateHasCoplanarNeighbor,
        Dictionary<long, List<int>> candidateIndicesByConnectivityEdge)
    {
        if (Mathf.Abs(firstDistance) > geometryEpsilon ||
            Mathf.Abs(secondDistance) > geometryEpsilon)
        {
            return;
        }

        byte sideMask;
        bool hasCoplanarNeighbor;

        if (oppositeDistance > geometryEpsilon)
        {
            sideMask =
                PLANE_TOUCHING_EDGE_POSITIVE_SIDE_MASK;

            hasCoplanarNeighbor = false;
        }
        else if (oppositeDistance < -geometryEpsilon)
        {
            sideMask =
                PLANE_TOUCHING_EDGE_NEGATIVE_SIDE_MASK;

            hasCoplanarNeighbor = false;
        }
        else
        {
            // 全頂点がepsilon帯に入るTriangle自体では正負を確定できない。
            // ただし隣接するstrict側Triangleと組み合わさったとき、
            // Degree1同士をTopology上の実Edgeで閉じるための候補として保持する。
            sideMask = 0;
            hasCoplanarNeighbor = true;
        }

        int firstConnectivityVertexId =
            sourceConnectivityVertexIds[firstVertexIndex];

        int secondConnectivityVertexId =
            sourceConnectivityVertexIds[secondVertexIndex];

        if (firstConnectivityVertexId ==
            secondConnectivityVertexId)
        {
            return;
        }

        long connectivityEdgeKey =
            CreateEdgeKey(
                firstConnectivityVertexId,
                secondConnectivityVertexId);

        if (!candidateIndicesByConnectivityEdge.TryGetValue(
                connectivityEdgeKey,
                out List<int> candidateIndices))
        {
            candidateIndices =
                new List<int>(1);

            candidateIndicesByConnectivityEdge.Add(
                connectivityEdgeKey,
                candidateIndices);
        }

        Vector3 firstPosition =
            sourceVertices[firstVertexIndex];

        Vector3 secondPosition =
            sourceVertices[secondVertexIndex];

        for (int candidateListIndex = 0;
             candidateListIndex < candidateIndices.Count;
             candidateListIndex++)
        {
            int candidateIndex =
                candidateIndices[candidateListIndex];

            CutSegment candidateSegment =
                candidateSegments[candidateIndex];

            if (!AreEquivalentPlaneTouchingEdges(
                    candidateSegment,
                    firstPosition,
                    secondPosition,
                    sourceSplitVertexMatchEpsilon))
            {
                continue;
            }

            candidateSideMasks[candidateIndex] =
                (byte)(candidateSideMasks[candidateIndex] |
                       sideMask);

            if (hasCoplanarNeighbor)
            {
                candidateHasCoplanarNeighbor[candidateIndex] =
                    true;
            }

            return;
        }

        int newCandidateIndex =
            candidateSegments.Count;

        // Capを既存Surfaceの頂点と同じIDへ接続する。
        candidateSegments.Add(
            new CutSegment(
                firstPosition,
                secondPosition,
                firstVertexIndex,
                firstVertexIndex,
                secondVertexIndex,
                secondVertexIndex,
                firstConnectivityVertexId,
                secondConnectivityVertexId,
                sourceSubMeshIndex,
                sourceTriangleIndexBufferOffset / 3,
                firstVertexIndex,
                secondVertexIndex,
                oppositeVertexIndex));

        candidateSideMasks.Add(
            sideMask);

        candidateHasCoplanarNeighbor.Add(
            hasCoplanarNeighbor);

        candidateIndices.Add(
            newCandidateIndex);
    }

    /// <summary>
    /// strict片側TriangleとCoplanarWithinEpsilon Triangleが共有するPlane上Edgeのうち、
    /// 既存BoundaryでDegree1になっている2頂点を直接結ぶ実Edgeだけを補完する。
    /// </summary>
    /// <remarks>
    /// Coplanar Triangleの全EdgeをBoundary化すると分岐を作るため、
    /// すでに形成済みのBoundary終端2点を同時に解消できるEdgeだけに限定する。
    /// この処理はPlane上頂点fan対応ON時にしか呼ばれない。
    /// </remarks>
    private static void AddCoplanarBridgeSegmentsBetweenDegreeOneBoundaryNodes(
        IReadOnlyList<Vector3> sourceVertices,
        float geometryEpsilon,
        float sourceSplitVertexMatchEpsilon,
        List<CutSegment> cutSegments,
        IReadOnlyList<CutSegment> candidateSegments,
        IReadOnlyList<byte> candidateSideMasks,
        IReadOnlyList<bool> candidateHasCoplanarNeighbor)
    {
        if (cutSegments.Count == 0 ||
            candidateSegments.Count == 0)
        {
            return;
        }

        var nodes =
            new List<BoundaryNode>();

        var uniqueEdges =
            new HashSet<long>();

        for (int segmentIndex = 0;
             segmentIndex < cutSegments.Count;
             segmentIndex++)
        {
            CutSegment cutSegment =
                cutSegments[segmentIndex];

            int firstNodeIndex =
                FindOrCreateBoundaryNode(
                    nodes,
                    cutSegment.First,
                    cutSegment.FirstSourceEdgeVertexIndexA,
                    cutSegment.FirstSourceEdgeVertexIndexB,
                    cutSegment.FirstConnectivityVertexId,
                    sourceVertices,
                    geometryEpsilon,
                    sourceSplitVertexMatchEpsilon);

            int secondNodeIndex =
                FindOrCreateBoundaryNode(
                    nodes,
                    cutSegment.Second,
                    cutSegment.SecondSourceEdgeVertexIndexA,
                    cutSegment.SecondSourceEdgeVertexIndexB,
                    cutSegment.SecondConnectivityVertexId,
                    sourceVertices,
                    geometryEpsilon,
                    sourceSplitVertexMatchEpsilon);

            if (firstNodeIndex == secondNodeIndex)
            {
                continue;
            }

            long edgeKey =
                CreateEdgeKey(
                    firstNodeIndex,
                    secondNodeIndex);

            if (!uniqueEdges.Add(edgeKey))
            {
                continue;
            }

            nodes[firstNodeIndex]
                .Neighbors
                .Add(secondNodeIndex);

            nodes[secondNodeIndex]
                .Neighbors
                .Add(firstNodeIndex);
        }

        var repairedNodeIndices =
            new HashSet<int>();

        for (int candidateIndex = 0;
             candidateIndex < candidateSegments.Count;
             candidateIndex++)
        {
            byte sideMask =
                candidateSideMasks[candidateIndex];

            if (!candidateHasCoplanarNeighbor[candidateIndex] ||
                sideMask == 0 ||
                sideMask == PLANE_TOUCHING_EDGE_BOTH_SIDES_MASK)
            {
                continue;
            }

            CutSegment candidateSegment =
                candidateSegments[candidateIndex];

            int firstNodeIndex =
                FindMatchingDegreeOneBoundaryNode(
                    nodes,
                    candidateSegment.First,
                    candidateSegment.FirstSourceEdgeVertexIndexA,
                    sourceVertices,
                    geometryEpsilon,
                    sourceSplitVertexMatchEpsilon);

            int secondNodeIndex =
                FindMatchingDegreeOneBoundaryNode(
                    nodes,
                    candidateSegment.Second,
                    candidateSegment.SecondSourceEdgeVertexIndexA,
                    sourceVertices,
                    geometryEpsilon,
                    sourceSplitVertexMatchEpsilon);

            if (firstNodeIndex < 0 ||
                secondNodeIndex < 0 ||
                firstNodeIndex == secondNodeIndex ||
                repairedNodeIndices.Contains(firstNodeIndex) ||
                repairedNodeIndices.Contains(secondNodeIndex))
            {
                continue;
            }

            long edgeKey =
                CreateEdgeKey(
                    firstNodeIndex,
                    secondNodeIndex);

            if (!uniqueEdges.Add(edgeKey))
            {
                continue;
            }

            // strict片側だけではBoundaryと断定しない。
            // Coplanar隣接を持ち、かつ現在のDegree1終端2点を同時に閉じる実Edgeだけを採用する。
            cutSegments.Add(candidateSegment);

            nodes[firstNodeIndex]
                .Neighbors
                .Add(secondNodeIndex);

            nodes[secondNodeIndex]
                .Neighbors
                .Add(firstNodeIndex);

            repairedNodeIndices.Add(firstNodeIndex);
            repairedNodeIndices.Add(secondNodeIndex);
        }
    }

    private static int FindMatchingDegreeOneBoundaryNode(
        IReadOnlyList<BoundaryNode> nodes,
        Vector3 position,
        int sourceVertexIndex,
        IReadOnlyList<Vector3> sourceVertices,
        float geometryEpsilon,
        float sourceSplitVertexMatchEpsilon)
    {
        for (int nodeIndex = 0;
             nodeIndex < nodes.Count;
             nodeIndex++)
        {
            BoundaryNode node =
                nodes[nodeIndex];

            if (node.Neighbors.Count != 1)
            {
                continue;
            }

            if (IsMatchingBoundaryNode(
                    node,
                    position,
                    sourceVertexIndex,
                    sourceVertexIndex,
                    sourceVertices,
                    geometryEpsilon,
                    sourceSplitVertexMatchEpsilon))
            {
                return nodeIndex;
            }
        }

        return -1;
    }

    private static bool AreEquivalentPlaneTouchingEdges(
        CutSegment candidateSegment,
        Vector3 firstPosition,
        Vector3 secondPosition,
        float sourceSplitVertexMatchEpsilon)
    {
        bool sameDirection =
            ArePositionsClose(
                candidateSegment.First,
                firstPosition,
                sourceSplitVertexMatchEpsilon) &&
            ArePositionsClose(
                candidateSegment.Second,
                secondPosition,
                sourceSplitVertexMatchEpsilon);

        if (sameDirection)
        {
            return true;
        }

        return
            ArePositionsClose(
                candidateSegment.First,
                secondPosition,
                sourceSplitVertexMatchEpsilon) &&
            ArePositionsClose(
                candidateSegment.Second,
                firstPosition,
                sourceSplitVertexMatchEpsilon);
    }

    private static bool TryGetCutSegment(
        VertexData vertexA,
        VertexData vertexB,
        VertexData vertexC,
        int sourceVertexIndexA,
        int sourceVertexIndexB,
        int sourceVertexIndexC,
        float distanceA,
        float distanceB,
        float distanceC,
        float geometryEpsilon,
        in TriangleIntersectionData intersections,
        List<Vector3> points,
        List<int> pointSourceEdgeVertexIndexA,
        List<int> pointSourceEdgeVertexIndexB,
        List<int> pointConnectivityVertexIds,
        out CutSegment cutSegment,
        out bool isDegenerateSegment)
    {
        cutSegment = default;
        isDegenerateSegment = false;

        if (!IsFinite(geometryEpsilon) ||
            geometryEpsilon <= 0.0f ||
            points == null ||
            pointSourceEdgeVertexIndexA == null ||
            pointSourceEdgeVertexIndexB == null ||
            pointConnectivityVertexIds == null)
        {
            return false;
        }

        // 交差TriangleごとにListを生成せず、TrySplitMeshで確保した作業領域を再利用する。
        points.Clear();
        pointSourceEdgeVertexIndexA.Clear();
        pointSourceEdgeVertexIndexB.Clear();
        pointConnectivityVertexIds.Clear();

        if (!TryAddCutPointsForEdge(
                vertexA,
                vertexB,
                sourceVertexIndexA,
                sourceVertexIndexB,
                distanceA,
                distanceB,
                geometryEpsilon,
                intersections.HasEdgeABIntersection,
                intersections.EdgeABIntersection,
                points,
                pointSourceEdgeVertexIndexA,
                pointSourceEdgeVertexIndexB,
                pointConnectivityVertexIds) ||
            !TryAddCutPointsForEdge(
                vertexB,
                vertexC,
                sourceVertexIndexB,
                sourceVertexIndexC,
                distanceB,
                distanceC,
                geometryEpsilon,
                intersections.HasEdgeBCIntersection,
                intersections.EdgeBCIntersection,
                points,
                pointSourceEdgeVertexIndexA,
                pointSourceEdgeVertexIndexB,
                pointConnectivityVertexIds) ||
            !TryAddCutPointsForEdge(
                vertexC,
                vertexA,
                sourceVertexIndexC,
                sourceVertexIndexA,
                distanceC,
                distanceA,
                geometryEpsilon,
                intersections.HasEdgeCAIntersection,
                intersections.EdgeCAIntersection,
                points,
                pointSourceEdgeVertexIndexA,
                pointSourceEdgeVertexIndexB,
                pointConnectivityVertexIds))
        {
            return false;
        }

        if (points.Count < 2)
        {
            isDegenerateSegment = true;
            return false;
        }

        if (points.Count == 2)
        {
            float sqrDistance =
                (points[0] - points[1]).sqrMagnitude;

            if (!IsFinite(sqrDistance))
            {
                return false;
            }

            // 交点間の距離がgeometryEpsilon以下でも、異なる元Edge / Vertex由来なら
            // TriangleとPlaneの交差Topologyを構成する実在の境界線分として保持する。
            // ここで短さだけを理由に捨てると、隣接Triangle側の線分だけが残って
            // Boundary NodeがDegree=1になり、閉じた切断境界が途切れる。
            cutSegment =
                new CutSegment(
                    points[0],
                    points[1],
                    pointSourceEdgeVertexIndexA[0],
                    pointSourceEdgeVertexIndexB[0],
                    pointSourceEdgeVertexIndexA[1],
                    pointSourceEdgeVertexIndexB[1],
                    pointConnectivityVertexIds[0],
                    pointConnectivityVertexIds[1]);

            return true;
        }

        float greatestSqrDistance =
            -1.0f;

        int firstPointIndex = -1;
        int secondPointIndex = -1;

        for (int candidateFirstIndex = 0;
             candidateFirstIndex < points.Count - 1;
             candidateFirstIndex++)
        {
            for (int candidateSecondIndex = candidateFirstIndex + 1;
                 candidateSecondIndex < points.Count;
                 candidateSecondIndex++)
            {
                float sqrDistance =
                    (points[candidateFirstIndex] -
                     points[candidateSecondIndex]).sqrMagnitude;

                if (!IsFinite(sqrDistance))
                {
                    return false;
                }

                if (sqrDistance <=
                    greatestSqrDistance)
                {
                    continue;
                }

                greatestSqrDistance =
                    sqrDistance;

                firstPointIndex =
                    candidateFirstIndex;

                secondPointIndex =
                    candidateSecondIndex;
            }
        }

        if (firstPointIndex < 0 ||
            secondPointIndex < 0)
        {
            isDegenerateSegment = true;
            return false;
        }

        cutSegment =
            new CutSegment(
                points[firstPointIndex],
                points[secondPointIndex],
                pointSourceEdgeVertexIndexA[firstPointIndex],
                pointSourceEdgeVertexIndexB[firstPointIndex],
                pointSourceEdgeVertexIndexA[secondPointIndex],
                pointSourceEdgeVertexIndexB[secondPointIndex],
                pointConnectivityVertexIds[firstPointIndex],
                pointConnectivityVertexIds[secondPointIndex]);

        return true;
    }

    private static bool TryAddCutPointsForEdge(
        VertexData currentVertex,
        VertexData nextVertex,
        int currentSourceVertexIndex,
        int nextSourceVertexIndex,
        float currentDistance,
        float nextDistance,
        float geometryEpsilon,
        bool hasIntersection,
        VertexData intersection,
        List<Vector3> points,
        List<int> pointSourceEdgeVertexIndexA,
        List<int> pointSourceEdgeVertexIndexB,
        List<int> pointConnectivityVertexIds)
    {
        if (!IsFinite(currentVertex.Position) ||
            !IsFinite(nextVertex.Position) ||
            !IsFinite(currentDistance) ||
            !IsFinite(nextDistance))
        {
            return false;
        }

        if (Mathf.Abs(currentDistance) <=
            geometryEpsilon)
        {
            // Plane上の元頂点は (vertex, vertex) として保持する。
            // 交差Edgeとは区別し、隣接Triangle間では同じ元頂点として接続する。
            AddDistinctCutPoint(
                points,
                pointSourceEdgeVertexIndexA,
                pointSourceEdgeVertexIndexB,
                currentVertex.Position,
                currentSourceVertexIndex,
                currentSourceVertexIndex,
                currentVertex.ConnectivityVertexId,
                pointConnectivityVertexIds);
        }

        bool crossesPlane =
            (currentDistance > geometryEpsilon &&
             nextDistance < -geometryEpsilon) ||
            (currentDistance < -geometryEpsilon &&
             nextDistance > geometryEpsilon);

        if (!crossesPlane)
        {
            return true;
        }

        // 厳密交差EdgeはClip用に解決済みの同一VertexDataを使う。
        // Plane上扱いVertexはこの分岐へ入らず、従来どおり元VertexをCutPointとして保持する。
        if (!hasIntersection ||
            !IsFinite(intersection.Position))
        {
            return false;
        }

        GetCanonicalEdgeVertexIndices(
            currentSourceVertexIndex,
            nextSourceVertexIndex,
            out int sourceEdgeVertexIndexA,
            out int sourceEdgeVertexIndexB);

        AddDistinctCutPoint(
            points,
            pointSourceEdgeVertexIndexA,
            pointSourceEdgeVertexIndexB,
            intersection.Position,
            sourceEdgeVertexIndexA,
            sourceEdgeVertexIndexB,
            intersection.ConnectivityVertexId,
            pointConnectivityVertexIds);

        return true;
    }

    private static void AddDistinctCutPoint(
        List<Vector3> points,
        List<int> pointSourceEdgeVertexIndexA,
        List<int> pointSourceEdgeVertexIndexB,
        Vector3 point,
        int sourceEdgeVertexIndexA,
        int sourceEdgeVertexIndexB,
        int connectivityVertexId,
        List<int> pointConnectivityVertexIds)
    {
        // 同一Triangle内では、位置の近さではなく生成元Topologyで交点の同一性を判定する。
        // Planeが元Vertexのすぐ近くを通った場合、異なる2本のEdge上の正しい交点が
        // geometryEpsilon以内へ接近することがあるため、位置だけで潰してはいけない。
        for (int i = 0;
             i < points.Count;
             i++)
        {
            if (pointSourceEdgeVertexIndexA[i] ==
                    sourceEdgeVertexIndexA &&
                pointSourceEdgeVertexIndexB[i] ==
                    sourceEdgeVertexIndexB)
            {
                return;
            }
        }

        points.Add(point);
        pointSourceEdgeVertexIndexA.Add(sourceEdgeVertexIndexA);
        pointSourceEdgeVertexIndexB.Add(sourceEdgeVertexIndexB);
        pointConnectivityVertexIds.Add(connectivityVertexId);
    }

    private static void GetCanonicalEdgeVertexIndices(
        int firstVertexIndex,
        int secondVertexIndex,
        out int edgeVertexIndexA,
        out int edgeVertexIndexB)
    {
        if (firstVertexIndex <= secondVertexIndex)
        {
            edgeVertexIndexA = firstVertexIndex;
            edgeVertexIndexB = secondVertexIndex;
            return;
        }

        edgeVertexIndexA = secondVertexIndex;
        edgeVertexIndexB = firstVertexIndex;
    }

    private static bool ArePositionsClose(
        Vector3 first,
        Vector3 second,
        float geometryEpsilon)
    {
        return (first - second).sqrMagnitude <=
               geometryEpsilon * geometryEpsilon;
    }

    /// <summary>
    /// 交差Triangleから有効なCutSegmentを作れなかった場合に、
    /// Planeとの距離と元Edgeを残す。
    /// </summary>
    private static void LogDegenerateCutSegmentDiagnostic(
        int subMeshIndex,
        int triangleIndex,
        int triangleIndexBufferOffset,
        VertexData vertexA,
        VertexData vertexB,
        VertexData vertexC,
        int sourceVertexIndexA,
        int sourceVertexIndexB,
        int sourceVertexIndexC,
        float distanceA,
        float distanceB,
        float distanceC,
        float geometryEpsilon)
    {
        var edgeDetails =
            new List<string>(3);

        AddDegenerateCutSegmentEdgeDiagnostic(
            edgeDetails,
            0,
            vertexA,
            vertexB,
            sourceVertexIndexA,
            sourceVertexIndexB,
            distanceA,
            distanceB,
            geometryEpsilon);

        AddDegenerateCutSegmentEdgeDiagnostic(
            edgeDetails,
            1,
            vertexB,
            vertexC,
            sourceVertexIndexB,
            sourceVertexIndexC,
            distanceB,
            distanceC,
            geometryEpsilon);

        AddDegenerateCutSegmentEdgeDiagnostic(
            edgeDetails,
            2,
            vertexC,
            vertexA,
            sourceVertexIndexC,
            sourceVertexIndexA,
            distanceC,
            distanceA,
            geometryEpsilon);

        Debug.LogWarning(
            "[MeshCutBoundaryDiagnostic][DegenerateCutSegment]\n" +
            $"SubMesh={subMeshIndex}, " +
            $"Triangle={triangleIndex}, " +
            $"TriangleIndexBufferOffset={triangleIndexBufferOffset}, " +
            $"SourceVertexIndices=({sourceVertexIndexA}, {sourceVertexIndexB}, {sourceVertexIndexC}), " +
            $"GeometryEpsilon={geometryEpsilon:E6}\n" +
            $"Vertex[0]={FormatDiagnosticVector3(vertexA.Position)}, Distance={distanceA:E6}\n" +
            $"Vertex[1]={FormatDiagnosticVector3(vertexB.Position)}, Distance={distanceB:E6}\n" +
            $"Vertex[2]={FormatDiagnosticVector3(vertexC.Position)}, Distance={distanceC:E6}\n" +
            string.Join("\n", edgeDetails));
    }

    private static void AddDegenerateCutSegmentEdgeDiagnostic(
        List<string> edgeDetails,
        int edgeIndex,
        VertexData currentVertex,
        VertexData nextVertex,
        int currentSourceVertexIndex,
        int nextSourceVertexIndex,
        float currentDistance,
        float nextDistance,
        float geometryEpsilon)
    {
        GetCanonicalEdgeVertexIndices(
            currentSourceVertexIndex,
            nextSourceVertexIndex,
            out int edgeVertexIndexA,
            out int edgeVertexIndexB);

        bool crossesPlane =
            (currentDistance > geometryEpsilon &&
             nextDistance < -geometryEpsilon) ||
            (currentDistance < -geometryEpsilon &&
             nextDistance > geometryEpsilon);

        bool currentOnPlane =
            Mathf.Abs(currentDistance) <= geometryEpsilon;

        bool nextOnPlane =
            Mathf.Abs(nextDistance) <= geometryEpsilon;

        edgeDetails.Add(
            $"  Edge[{edgeIndex}]: SourceEdge=({edgeVertexIndexA}, {edgeVertexIndexB}), " +
            $"Distance=({currentDistance:E6}, {nextDistance:E6}), " +
            $"CurrentOnPlane={currentOnPlane}, " +
            $"NextOnPlane={nextOnPlane}, " +
            $"CrossesPlane={crossesPlane}, " +
            $"PositionA={FormatDiagnosticVector3(currentVertex.Position)}, " +
            $"PositionB={FormatDiagnosticVector3(nextVertex.Position)}");
    }

    /// <summary>
    /// Triangle分類と切断線分生成の結果を、境界ループ構築前にまとめて出力する。
    /// </summary>
    private static void LogSplitDiagnostic(
        float geometryEpsilon,
        int positiveOnlyTriangleCount,
        int negativeOnlyTriangleCount,
        int intersectingTriangleCount,
        int validCutSegmentCount,
        int degenerateCutSegmentCount,
        int firstPieceTriangleCount,
        int secondPieceTriangleCount)
    {
        Debug.Log(
            "[MeshCutBoundaryDiagnostic][SplitSummary] " +
            $"GeometryEpsilon={geometryEpsilon:E6}, " +
            $"PositiveOnlyTriangles={positiveOnlyTriangleCount}, " +
            $"NegativeOnlyTriangles={negativeOnlyTriangleCount}, " +
            $"IntersectingTriangles={intersectingTriangleCount}, " +
            $"ValidCutSegments={validCutSegmentCount}, " +
            $"DegenerateSegments={degenerateCutSegmentCount}, " +
            $"FirstPieceOriginalTriangles={firstPieceTriangleCount}, " +
            $"SecondPieceOriginalTriangles={secondPieceTriangleCount}");
    }

    private static string FormatDiagnosticVector3(
        Vector3 value)
    {
        return
            $"({value.x:F6}, {value.y:F6}, {value.z:F6})";
    }

    private static int FindOrCreateBoundaryNode(
        List<BoundaryNode> nodes,
        Vector3 position,
        int sourceEdgeVertexIndexA,
        int sourceEdgeVertexIndexB,
        int connectivityVertexId,
        IReadOnlyList<Vector3> sourceVertices,
        float geometryEpsilon,
        float sourceSplitVertexMatchEpsilon)
    {
        for (int i = 0;
             i < nodes.Count;
             i++)
        {
            BoundaryNode node =
                nodes[i];

            if (connectivityVertexId >= 0 &&
                node.ConnectivityVertexId >= 0 &&
                node.ConnectivityVertexId != connectivityVertexId)
            {
                continue;
            }

            if (!IsMatchingBoundaryNode(
                    node,
                    position,
                    sourceEdgeVertexIndexA,
                    sourceEdgeVertexIndexB,
                    sourceVertices,
                    geometryEpsilon,
                    sourceSplitVertexMatchEpsilon))
            {
                continue;
            }

            node.AddSourceOrigin(
                sourceEdgeVertexIndexA,
                sourceEdgeVertexIndexB);

            return i;
        }

        return AddBoundaryNode(
            nodes,
            position,
            sourceEdgeVertexIndexA,
            sourceEdgeVertexIndexB,
            connectivityVertexId);
    }

    private static bool IsMatchingBoundaryNode(
        BoundaryNode node,
        Vector3 position,
        int sourceEdgeVertexIndexA,
        int sourceEdgeVertexIndexB,
        IReadOnlyList<Vector3> sourceVertices,
        float geometryEpsilon,
        float sourceSplitVertexMatchEpsilon)
    {
        if (!ArePositionsClose(
                node.Position,
                position,
                geometryEpsilon))
        {
            return false;
        }

        return node.HasEquivalentSourceOrigin(
            sourceEdgeVertexIndexA,
            sourceEdgeVertexIndexB,
            sourceVertices,
            sourceSplitVertexMatchEpsilon);
    }

    private static int AddBoundaryNode(
        List<BoundaryNode> nodes,
        Vector3 position,
        int sourceEdgeVertexIndexA,
        int sourceEdgeVertexIndexB,
        int connectivityVertexId)
    {
        nodes.Add(
            new BoundaryNode(
                position,
                sourceEdgeVertexIndexA,
                sourceEdgeVertexIndexB,
                connectivityVertexId));

        return nodes.Count - 1;
    }

    private static bool AreSourceOriginsEquivalent(
        int firstOriginVertexIndexA,
        int firstOriginVertexIndexB,
        int secondOriginVertexIndexA,
        int secondOriginVertexIndexB,
        IReadOnlyList<Vector3> sourceVertices,
        float sourceSplitVertexMatchEpsilon)
    {
        if (firstOriginVertexIndexA < 0 ||
            firstOriginVertexIndexB < 0 ||
            secondOriginVertexIndexA < 0 ||
            secondOriginVertexIndexB < 0)
        {
            return false;
        }

        if (firstOriginVertexIndexA == secondOriginVertexIndexA &&
            firstOriginVertexIndexB == secondOriginVertexIndexB)
        {
            return true;
        }

        if (!IsValidVertexIndex(
                firstOriginVertexIndexA,
                sourceVertices.Count) ||
            !IsValidVertexIndex(
                firstOriginVertexIndexB,
                sourceVertices.Count) ||
            !IsValidVertexIndex(
                secondOriginVertexIndexA,
                sourceVertices.Count) ||
            !IsValidVertexIndex(
                secondOriginVertexIndexB,
                sourceVertices.Count))
        {
            return false;
        }

        bool firstIsVertex =
            firstOriginVertexIndexA ==
            firstOriginVertexIndexB;

        bool secondIsVertex =
            secondOriginVertexIndexA ==
            secondOriginVertexIndexB;

        if (firstIsVertex != secondIsVertex)
        {
            return false;
        }

        if (firstIsVertex)
        {
            return ArePositionsClose(
                sourceVertices[firstOriginVertexIndexA],
                sourceVertices[secondOriginVertexIndexA],
                sourceSplitVertexMatchEpsilon);
        }

        Vector3 firstEdgeA =
            sourceVertices[firstOriginVertexIndexA];

        Vector3 firstEdgeB =
            sourceVertices[firstOriginVertexIndexB];

        Vector3 secondEdgeA =
            sourceVertices[secondOriginVertexIndexA];

        Vector3 secondEdgeB =
            sourceVertices[secondOriginVertexIndexB];

        bool sameDirection =
            ArePositionsClose(
                firstEdgeA,
                secondEdgeA,
                sourceSplitVertexMatchEpsilon) &&
            ArePositionsClose(
                firstEdgeB,
                secondEdgeB,
                sourceSplitVertexMatchEpsilon);

        if (sameDirection)
        {
            return true;
        }

        return
            ArePositionsClose(
                firstEdgeA,
                secondEdgeB,
                sourceSplitVertexMatchEpsilon) &&
            ArePositionsClose(
                firstEdgeB,
                secondEdgeA,
                sourceSplitVertexMatchEpsilon);
    }

    private static long CreateEdgeKey(
        int firstNode,
        int secondNode)
    {
        int minimum =
            Mathf.Min(
                firstNode,
                secondNode);

        int maximum =
            Mathf.Max(
                firstNode,
                secondNode);

        return ((long)minimum << 32) |
               (uint)maximum;
    }

    private static float GetSourcePlaneDistance(
        int index, IReadOnlyList<Vector3> positions, Plane plane, float[] distances,
        (int[] Generations, int Generation, bool[] Referenced) cache, bool onlyNearPlane = false)
    {
        if (cache.Generations != null)
        {
            if (cache.Generations[index] == cache.Generation)
                return distances[index];
            // 採用候補で未計算の参照頂点は、BVHでepsilon帯の外と証明済み。
            // 未参照頂点は溶接IDを介してfan判定に影響し得るため、実距離を使用する。
            if (onlyNearPlane && cache.Referenced[index])
                return float.PositiveInfinity;
        }
        return plane.GetDistanceToPoint(positions[index]);
    }

    private static bool[] FindIsolatedCutSaddles(
        Mesh mesh,
        int subMeshCount,
        IReadOnlyList<List<int>> cachedTriangles,
        IReadOnlyList<Vector3> positions,
        IReadOnlyList<int> ids,
        Plane plane,
        float epsilon,
        bool collectPlaneSourceIds,
        out HashSet<int> planeSourceIds,
        float[] cachedDistances,
        (int[] Generations, int Generation, bool[] Referenced) distanceCache)
    {
        planeSourceIds = null;
        Dictionary<int, (Vector3 Position, int Crossings, bool Blocked)> candidates = null;
        for (int i = 0; i < positions.Count; i++)
        {
            float distance = Mathf.Abs(GetSourcePlaneDistance(i, positions, plane,
                cachedDistances, distanceCache, onlyNearPlane: true));
            // 鞍点の既存走査を使い、接触Fanに必要な元IDを全て確保する。
            if (collectPlaneSourceIds && distance <= epsilon)
            {
                planeSourceIds ??= new HashSet<int>();
                planeSourceIds.Add(ids[i]);
            }
            if (!(distance > 0f && distance <= epsilon)) continue;
            candidates ??= new Dictionary<int, (Vector3, int, bool)>();
            candidates.TryAdd(ids[i], (positions[i], 0, false));
        }
        if (candidates == null) return null;

        var scratch = cachedTriangles == null ? new List<int>() : null;
        for (int subMesh = 0; subMesh < subMeshCount; subMesh++)
        {
            if (mesh != null && mesh.GetTopology(subMesh) != MeshTopology.Triangles) continue;
            if (cachedTriangles == null) mesh.GetTriangles(scratch, subMesh);
            var indices = cachedTriangles == null ? scratch : cachedTriangles[subMesh];
            for (int offset = 0; offset + 2 < indices.Count; offset += 3)
            {
                int a = indices[offset], b = indices[offset + 1], c = indices[offset + 2];
                if (!IsValidVertexIndex(a, positions.Count) ||
                    !IsValidVertexIndex(b, positions.Count) || !IsValidVertexIndex(c, positions.Count))
                    continue;
                CountCrossing(a, b, c);
                CountCrossing(b, c, a);
                CountCrossing(c, a, b);
            }
        }

        bool[] result = null;
        for (int i = 0; i < ids.Count; i++)
        {
            if (!candidates.TryGetValue(ids[i], out var candidate) || candidate.Blocked || candidate.Crossings <= 2)
                continue;
            result ??= new bool[ids.Count];
            result[i] = true;
        }
        return result;

        void CountCrossing(int vertex, int first, int second)
        {
            int id = ids[vertex];
            if (!candidates.TryGetValue(id, out var candidate) || candidate.Blocked) return;
            float a = GetSourcePlaneDistance(first, positions, plane, cachedDistances, distanceCache);
            float b = GetSourcePlaneDistance(second, positions, plane, cachedDistances, distanceCache);
            if (!candidate.Position.Equals(positions[vertex]) || Mathf.Abs(a) <= epsilon || Mathf.Abs(b) <= epsilon)
                candidate.Blocked = true;
            else if ((a < 0f) != (b < 0f))
                candidate.Crossings++;
            candidates[id] = candidate;
        }
    }

    /// <summary>
    /// 共有辺で接続するSource Triangleの成分をCDT断面生成用に求める。
    /// 頂点だけを共有する別Surfaceを同一領域としてWinding集計しない。
    /// </summary>
    internal static int[][] BuildSourceSurfaceComponents(
        Mesh sourceMesh,
        int sourceSubMeshCount,
        IReadOnlyList<List<int>> cachedSourceTrianglesBySubMesh,
        IReadOnlyList<int> sourceConnectivityVertexIds)
    {
        var components = new int[sourceSubMeshCount][];
        int triangleCount = 0;
        for (int sub = 0; sub < sourceSubMeshCount; sub++)
        {
            int count = cachedSourceTrianglesBySubMesh != null
                ? cachedSourceTrianglesBySubMesh[sub].Count / 3
                : (int)(sourceMesh.GetIndexCount(sub) / 3);
            components[sub] = new int[count];
            triangleCount += count;
        }

        // SourceのConnectivity IDを使うことでUV seamを跨ぐ共有辺は維持する。
        // 非多様体辺に複数の面が接続する場合も分離を推測せず、同一成分に残す。
        // ValueTupleは両端のIDを混ぜてハッシュ化する。連番の頂点IDをlongに詰めると、
        // long.GetHashCode()の上位・下位32bitのXORでは、近傍の辺が同じバケットに集中する。
        var ownerByEdge = new Dictionary<(int, int), int>(triangleCount + triangleCount / 2);
        var parents = new int[triangleCount];
        var sizes = new int[triangleCount];
        var scratch = cachedSourceTrianglesBySubMesh == null ? new List<int>() : null;
        int face = 0;
        for (int sub = 0; sub < sourceSubMeshCount; sub++)
        {
            IReadOnlyList<int> indices;
            if (cachedSourceTrianglesBySubMesh != null)
            {
                indices = cachedSourceTrianglesBySubMesh[sub];
            }
            else
            {
                sourceMesh.GetTriangles(scratch, sub);
                indices = scratch;
            }

            for (int offset = 0; offset < indices.Count; offset += 3, face++)
            {
                parents[face] = face;
                sizes[face] = 1;
                components[sub][offset / 3] = face;
                int a = sourceConnectivityVertexIds[indices[offset]];
                int b = sourceConnectivityVertexIds[indices[offset + 1]];
                int c = sourceConnectivityVertexIds[indices[offset + 2]];
                RegisterSourceSurfaceEdge(a, b, face, ownerByEdge, parents, sizes);
                RegisterSourceSurfaceEdge(b, c, face, ownerByEdge, parents, sizes);
                RegisterSourceSurfaceEdge(c, a, face, ownerByEdge, parents, sizes);
            }
        }
        foreach (var sub in components)
            for (int i = 0; i < sub.Length; i++)
                sub[i] = FindSourceComponentRoot(parents, sub[i]);
        return components;
    }

    private static void RegisterSourceSurfaceEdge(int a, int b, int face,
        Dictionary<(int, int), int> ownerByEdge, int[] parents, int[] sizes)
    {
        if (a == b) return;
        var key = a < b ? (a, b) : (b, a);
        if (ownerByEdge.TryGetValue(key, out int owner))
            UnionSourceComponentVertices(parents, sizes, face, owner);
        else
            ownerByEdge.Add(key, face);
    }

    private static int FindSourceComponentRoot(int[] parents, int vertexIndex)
    {
        while (parents[vertexIndex] != vertexIndex)
        {
            parents[vertexIndex] = parents[parents[vertexIndex]];
            vertexIndex = parents[vertexIndex];
        }
        return vertexIndex;
    }

    private static void UnionSourceComponentVertices(
        int[] parents,
        int[] componentSizes,
        int first,
        int second)
    {
        int firstRoot = FindSourceComponentRoot(parents, first);
        int secondRoot = FindSourceComponentRoot(parents, second);
        if (firstRoot == secondRoot)
        {
            return;
        }

        // 大きい連結成分を代表にして長いParent連鎖を防ぐ。
        if (componentSizes[firstRoot] < componentSizes[secondRoot])
        {
            int previousFirstRoot = firstRoot;
            firstRoot = secondRoot;
            secondRoot = previousFirstRoot;
        }

        parents[secondRoot] = firstRoot;
        componentSizes[firstRoot] += componentSizes[secondRoot];
    }

    private static void CreatePlaneBasis(
        Vector3 planeNormal,
        out Vector3 planeAxisU,
        out Vector3 planeAxisV)
    {
        Vector3 referenceAxis =
            Mathf.Abs(
                Vector3.Dot(
                    planeNormal,
                    Vector3.up)) < 0.95f
                ? Vector3.up
                : Vector3.right;

        planeAxisU =
            Vector3.Cross(
                referenceAxis,
                planeNormal).normalized;

        if (planeAxisU.sqrMagnitude <=
            MIN_DIRECTION_SQR_MAGNITUDE)
        {
            referenceAxis =
                Vector3.forward;

            planeAxisU =
                Vector3.Cross(
                    referenceAxis,
                    planeNormal).normalized;
        }

        planeAxisV =
            Vector3.Cross(
                planeNormal,
                planeAxisU).normalized;
    }

    internal static void AddCapTriangle(
        PieceMeshBuilder builder,
        int cutSurfaceSubMeshIndex,
        Vector3 pointA,
        Vector3 pointB,
        Vector3 pointC,
        int connectivityVertexIdA,
        int connectivityVertexIdB,
        int connectivityVertexIdC,
        Vector3 desiredNormal,
        Vector3 planeAxisU,
        Vector3 planeAxisV,
        float cutSurfaceUvScale,
        Vector3 emissionA = default,
        Vector3 emissionB = default,
        Vector3 emissionC = default)
    {
        Vector3 actualNormal =
            Vector3.Cross(
                pointB - pointA,
                pointC - pointA);

        if (Vector3.Dot(
                actualNormal,
                desiredNormal) < 0.0f)
        {
            Vector3 temporary =
                pointB;

            pointB =
                pointC;

            pointC =
                temporary;

            int temporaryConnectivityVertexId =
                connectivityVertexIdB;

            connectivityVertexIdB =
                connectivityVertexIdC;

            connectivityVertexIdC =
                temporaryConnectivityVertexId;

            (emissionB, emissionC) = (emissionC, emissionB);
        }

        Vector4 tangent =
            new Vector4(
                planeAxisU.x,
                planeAxisU.y,
                planeAxisU.z,
                1.0f);

        VertexData vertexA =
            CreateCapVertex(
                pointA,
                connectivityVertexIdA,
                desiredNormal,
                tangent,
                planeAxisU,
                planeAxisV,
                cutSurfaceUvScale);

        VertexData vertexB =
            CreateCapVertex(
                pointB,
                connectivityVertexIdB,
                desiredNormal,
                tangent,
                planeAxisU,
                planeAxisV,
                cutSurfaceUvScale);

        VertexData vertexC =
            CreateCapVertex(
                pointC,
                connectivityVertexIdC,
                desiredNormal,
                tangent,
                planeAxisU,
                planeAxisV,
                cutSurfaceUvScale);

        builder.AddTriangle(
            vertexA,
            vertexB,
            vertexC,
            cutSurfaceSubMeshIndex,
            true);

        if (emissionA.z > 0f)
            builder.AppendCapEmissionUv(emissionA, emissionB, emissionC);
    }

    private static VertexData CreateCapVertex(
        Vector3 position,
        int connectivityVertexId,
        Vector3 normal,
        Vector4 tangent,
        Vector3 planeAxisU,
        Vector3 planeAxisV,
        float cutSurfaceUvScale)
    {
        Vector2 uv =
            new Vector2(
                Vector3.Dot(
                    position,
                    planeAxisU) *
                cutSurfaceUvScale,
                Vector3.Dot(
                    position,
                    planeAxisV) *
                cutSurfaceUvScale);

        return new VertexData(
            position,
            normal,
            uv,
            tangent,
            connectivityVertexId);
    }

    private readonly struct TriangleIntersectionData
    {
        public bool HasEdgeABIntersection { get; }
        public VertexData EdgeABIntersection { get; }
        public bool HasEdgeBCIntersection { get; }
        public VertexData EdgeBCIntersection { get; }
        public bool HasEdgeCAIntersection { get; }
        public VertexData EdgeCAIntersection { get; }

        public TriangleIntersectionData(
            bool hasEdgeABIntersection,
            VertexData edgeABIntersection,
            bool hasEdgeBCIntersection,
            VertexData edgeBCIntersection,
            bool hasEdgeCAIntersection,
            VertexData edgeCAIntersection)
        {
            HasEdgeABIntersection = hasEdgeABIntersection;
            EdgeABIntersection = edgeABIntersection;
            HasEdgeBCIntersection = hasEdgeBCIntersection;
            EdgeBCIntersection = edgeBCIntersection;
            HasEdgeCAIntersection = hasEdgeCAIntersection;
            EdgeCAIntersection = edgeCAIntersection;
        }
    }

    internal readonly struct VertexData
    {
        private const int NO_SOURCE_VERTEX_INDEX = -1;

        public Vector3 Position { get; }
        public Vector3 Normal { get; }
        public Vector2 Uv { get; }
        public Vector4 Tangent { get; }
        public int ConnectivityVertexId { get; }
        public int SourceVertexIndex { get; }
#if UNITY_EDITOR
        public Vector3 EmissionUv { get; }

        private VertexData(VertexData vertex, Vector3 emissionUv)
            : this(vertex.Position, vertex.Normal, vertex.Uv, vertex.Tangent,
                vertex.ConnectivityVertexId, vertex.SourceVertexIndex)
        {
            EmissionUv = emissionUv;
        }

        public VertexData WithEmissionUv(Vector3 value) => new VertexData(this, value);
#endif
        public bool HasSourceVertexIndex =>
            SourceVertexIndex != NO_SOURCE_VERTEX_INDEX;

        public VertexData(
            Vector3 position,
            Vector3 normal,
            Vector2 uv,
            Vector4 tangent)
            : this(
                position,
                normal,
                uv,
                tangent,
                -1,
                NO_SOURCE_VERTEX_INDEX)
        {
        }

        public VertexData(
            Vector3 position,
            Vector3 normal,
            Vector2 uv,
            Vector4 tangent,
            int connectivityVertexId)
            : this(
                position,
                normal,
                uv,
                tangent,
                connectivityVertexId,
                NO_SOURCE_VERTEX_INDEX)
        {
        }

        public VertexData(
            Vector3 position,
            Vector3 normal,
            Vector2 uv,
            Vector4 tangent,
            int connectivityVertexId,
            int sourceVertexIndex)
        {
            Position = position;
            Normal = normal;
            Uv = uv;
            Tangent = tangent;
            ConnectivityVertexId = connectivityVertexId;
            SourceVertexIndex = sourceVertexIndex;
#if UNITY_EDITOR
            EmissionUv = default;
#endif
        }

        public static VertexData Lerp(
            VertexData first,
            VertexData second,
            float interpolation,
            int connectivityVertexId)
        {
            Vector3 normal =
                Vector3.Lerp(
                    first.Normal,
                    second.Normal,
                    interpolation);

            if (normal.sqrMagnitude >
                MIN_DIRECTION_SQR_MAGNITUDE)
            {
                normal.Normalize();
            }

            Vector4 tangent =
                Vector4.Lerp(
                    first.Tangent,
                    second.Tangent,
                    interpolation);

            Vector3 tangentDirection =
                new Vector3(
                    tangent.x,
                    tangent.y,
                    tangent.z);

            if (tangentDirection.sqrMagnitude >
                MIN_DIRECTION_SQR_MAGNITUDE)
            {
                tangentDirection.Normalize();

                tangent.x =
                    tangentDirection.x;

                tangent.y =
                    tangentDirection.y;

                tangent.z =
                    tangentDirection.z;
            }

            tangent.w =
                tangent.w < 0.0f
                    ? -1.0f
                    : 1.0f;

            var vertex = new VertexData(
                Vector3.Lerp(
                    first.Position,
                    second.Position,
                    interpolation),
                normal,
                Vector2.Lerp(
                    first.Uv,
                    second.Uv,
                    interpolation),
                tangent,
                connectivityVertexId);
#if UNITY_EDITOR
            if (first.EmissionUv.z > 0f && first.EmissionUv.z == second.EmissionUv.z)
            {
                Vector3 cutUv = Vector3.Lerp(first.EmissionUv, second.EmissionUv, interpolation);
                cutUv.z = first.EmissionUv.z;
                return vertex.WithEmissionUv(cutUv);
            }
#endif
            return vertex;
        }
    }

    internal readonly struct CutSegment
    {
        public Vector3 First { get; }
        public Vector3 Second { get; }

        // (A, B) は、この端点を生成した元Mesh Vertex / Edgeの識別情報。
        // A == B の場合はPlane上の元頂点、A != B の場合は元Mesh Edgeを表す。
        public int FirstSourceEdgeVertexIndexA { get; }
        public int FirstSourceEdgeVertexIndexB { get; }
        public int SecondSourceEdgeVertexIndexA { get; }
        public int SecondSourceEdgeVertexIndexB { get; }
        public int FirstConnectivityVertexId { get; }
        public int SecondConnectivityVertexId { get; }

        // CDTの境界を生成元Surfaceにグループ化するためのTriangle情報。
        public int SourceSubMeshIndex { get; }
        public int SourceTriangleIndex { get; }
        public int SourceVertexIndexA { get; }
        public int SourceVertexIndexB { get; }
        public int SourceVertexIndexC { get; }

        public CutSegment(
            Vector3 first,
            Vector3 second,
            int firstSourceEdgeVertexIndexA,
            int firstSourceEdgeVertexIndexB,
            int secondSourceEdgeVertexIndexA,
            int secondSourceEdgeVertexIndexB,
            int firstConnectivityVertexId,
            int secondConnectivityVertexId)
            : this(
                first,
                second,
                firstSourceEdgeVertexIndexA,
                firstSourceEdgeVertexIndexB,
                secondSourceEdgeVertexIndexA,
                secondSourceEdgeVertexIndexB,
                firstConnectivityVertexId,
                secondConnectivityVertexId,
                -1,
                -1,
                -1,
                -1,
                -1)
        {
        }

        public CutSegment(
            Vector3 first,
            Vector3 second,
            int firstSourceEdgeVertexIndexA,
            int firstSourceEdgeVertexIndexB,
            int secondSourceEdgeVertexIndexA,
            int secondSourceEdgeVertexIndexB,
            int firstConnectivityVertexId,
            int secondConnectivityVertexId,
            int sourceSubMeshIndex,
            int sourceTriangleIndex,
            int sourceVertexIndexA,
            int sourceVertexIndexB,
            int sourceVertexIndexC)
        {
            First = first;
            Second = second;
            FirstSourceEdgeVertexIndexA = firstSourceEdgeVertexIndexA;
            FirstSourceEdgeVertexIndexB = firstSourceEdgeVertexIndexB;
            SecondSourceEdgeVertexIndexA = secondSourceEdgeVertexIndexA;
            SecondSourceEdgeVertexIndexB = secondSourceEdgeVertexIndexB;
            FirstConnectivityVertexId = firstConnectivityVertexId;
            SecondConnectivityVertexId = secondConnectivityVertexId;
            SourceSubMeshIndex = sourceSubMeshIndex;
            SourceTriangleIndex = sourceTriangleIndex;
            SourceVertexIndexA = sourceVertexIndexA;
            SourceVertexIndexB = sourceVertexIndexB;
            SourceVertexIndexC = sourceVertexIndexC;
        }
    }

    private sealed class BoundaryNode
    {
        public Vector3 Position { get; }
        public int ConnectivityVertexId { get; }
        public List<int> Neighbors { get; }

        private readonly List<int> sourceOriginVertexIndexA;
        private readonly List<int> sourceOriginVertexIndexB;

        public BoundaryNode(
            Vector3 position,
            int sourceEdgeVertexIndexA,
            int sourceEdgeVertexIndexB,
            int connectivityVertexId)
        {
            Position = position;
            ConnectivityVertexId = connectivityVertexId;

            Neighbors =
                new List<int>(2);

            sourceOriginVertexIndexA =
                new List<int>(2);

            sourceOriginVertexIndexB =
                new List<int>(2);

            AddSourceOrigin(
                sourceEdgeVertexIndexA,
                sourceEdgeVertexIndexB);
        }

        public bool HasEquivalentSourceOrigin(
            int sourceEdgeVertexIndexA,
            int sourceEdgeVertexIndexB,
            IReadOnlyList<Vector3> sourceVertices,
            float sourceSplitVertexMatchEpsilon)
        {
            for (int i = 0;
                 i < sourceOriginVertexIndexA.Count;
                 i++)
            {
                if (AreSourceOriginsEquivalent(
                        sourceOriginVertexIndexA[i],
                        sourceOriginVertexIndexB[i],
                        sourceEdgeVertexIndexA,
                        sourceEdgeVertexIndexB,
                        sourceVertices,
                        sourceSplitVertexMatchEpsilon))
                {
                    return true;
                }
            }

            return false;
        }

        public void AddSourceOrigin(
            int sourceEdgeVertexIndexA,
            int sourceEdgeVertexIndexB)
        {
            for (int i = 0;
                 i < sourceOriginVertexIndexA.Count;
                 i++)
            {
                if (sourceOriginVertexIndexA[i] == sourceEdgeVertexIndexA &&
                    sourceOriginVertexIndexB[i] == sourceEdgeVertexIndexB)
                {
                    return;
                }
            }

            sourceOriginVertexIndexA.Add(
                sourceEdgeVertexIndexA);

            sourceOriginVertexIndexB.Add(
                sourceEdgeVertexIndexB);
        }
    }

    private static int CalculateInitialPieceVertexCapacity(
        int sourceVertexCount)
    {
        // Source Vertexは基本的に切断Planeのどちらか一方へ分かれるため、
        // 両BuilderへSource Mesh全頂点数を予約せず、半数を初期推定値とする。
        // 偏った切断や交点Vertex追加で超過した場合はListの通常拡張へ任せる。
        return sourceVertexCount / 2 +
               sourceVertexCount % 2;
    }

    private static int CalculateEstimatedSideVertexCapacity(
        int sideSourceVertexCount,
        int onPlaneSourceVertexCount,
        int cutVertexAllowance)
    {
        // 大きすぎる推定値でintを超えないよう上限を設ける。
        return (int)Math.Min(
            int.MaxValue,
            (long)sideSourceVertexCount + onPlaneSourceVertexCount + cutVertexAllowance);
    }

    private static int CalculateInitialPieceTriangleIndexCapacity(
        int sourceIndexCount)
    {
        int sourceTriangleCount =
            sourceIndexCount / 3;

        int estimatedTriangleCount =
            sourceTriangleCount / 2 +
            sourceTriangleCount % 2;

        return estimatedTriangleCount * 3;
    }

    // 既存Builderを食い込み分割中のPiece保持にも使用する。新しいデータ型は作らない。
    internal sealed class PieceMeshBuilder
    {
        private readonly List<Vector3> vertices;

        private readonly List<Vector3> normals;

        private readonly List<Vector2> uv;
        private List<Vector3> emissionUv;

        private readonly List<Vector4> tangents;

        private readonly List<int> connectivityVertexIds;

        private readonly List<List<int>>
            trianglesBySubMesh;

        // 食い込み側だけ使用する。SubMeshごとにTriangle index順と1:1で対応させる。
        // Crossのmagnitudeを保持し、表面積集計と次の切断位置の重み付けで使い回す。
        private readonly List<List<float>> triangleDoubleAreasBySubMesh =
            new List<List<float>>();

        private bool cacheTriangleAreas;

        // SubMesh数が減った場合もList本体とBacking Arrayを捨てず、
        // 次にSubMesh数が増えたときへ再利用する。Pool Builderが保持する。
        private readonly Stack<List<int>>
            spareTrianglesBySubMesh;

        // Source頂点だけを再利用する。位置一致では統合せず、
        // UV seam / hard edgeとして分離された別Source Vertex Indexは維持する。
        // 0を未登録として使えるよう、実際のOutput Vertex Index + 1を格納する。
        private int[]
            outputVertexIndexBySourceVertexIndex;

        private bool hasTangents;
        private bool storeConnectivityVertexIds;

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        // Builderごとの最終Count/CapacityはPoolへ返す直前に一度だけ集計する。
        internal MeshPlaneSplitter DiagnosticOwner { get; set; }
        internal bool TrackCreateBuilderDiagnostics { get; set; }
        internal int SourceIndexMapLength => outputVertexIndexBySourceVertexIndex.Length;
        internal int DiagnosticBuilderId { get; private set; }
        internal int DiagnosticRecordIndex { get; set; } = -1;
        internal int DiagnosticPositionGrowthCount { get; set; }
        internal int DiagnosticNormalGrowthCount { get; set; }
        internal int DiagnosticUvGrowthCount { get; set; }
        internal int DiagnosticTangentGrowthCount { get; set; }
        internal int DiagnosticTriangleIndexGrowthCount { get; set; }
        internal int DiagnosticTriangleAreaGrowthCount { get; set; }
#endif

        private bool hasBounds;
        private Vector3 minimumPosition;
        private Vector3 maximumPosition;

        public int OriginalTriangleCount
        {
            get;
            private set;
        }

        public int TotalTriangleCount
        {
            get;
            private set;
        }

        public List<Vector3> Vertices => vertices;
        public List<Vector3> Normals => normals;
        public List<Vector2> Uv => uv;
        public List<Vector4> Tangents => tangents;
        public List<int> ConnectivityVertexIds => connectivityVertexIds;
        public List<List<int>> TrianglesBySubMesh => trianglesBySubMesh;
        public IReadOnlyList<List<float>> TriangleDoubleAreasBySubMesh =>
            triangleDoubleAreasBySubMesh;
        public bool HasTangents => hasTangents;

        // 全ての使用属性Listが再確保なしで保持できる頂点数を返す。
        public int GetReusableVertexCapacity(
            bool useTangents,
            bool useConnectivityVertexIds)
        {
            int reusableCapacity = Mathf.Min(
                vertices.Capacity, normals.Capacity);
            reusableCapacity = Mathf.Min(reusableCapacity, uv.Capacity);
            if (useTangents)
            {
                reusableCapacity = Mathf.Min(reusableCapacity, tangents.Capacity);
            }
            if (useConnectivityVertexIds)
            {
                reusableCapacity = Mathf.Min(
                    reusableCapacity, connectivityVertexIds.Capacity);
            }
            return reusableCapacity;
        }

        // 8分割で現在の入力SubMeshから想定される両側の初期Index予約量を比較する。
        // SubMesh別のCapacityを評価し、合計Capacityが足りても一部が不足する場合を検知する。
        public long GetTriangleIndexCapacityShortfall(
            IReadOnlyList<List<int>> sourceTrianglesBySubMesh,
            out long availableCapacity)
        {
            long shortfall = 0;
            availableCapacity = 0;
            int subMeshIndex = 0;
            // PrepareForUseで一時的に外されたSubMesh用ListもStackに残っている。
            // 新しい分割に再割り当てされる順で確認し、実際に使用可能な容量を評価する。
            for (; subMeshIndex < trianglesBySubMesh.Count &&
                   subMeshIndex < sourceTrianglesBySubMesh.Count; subMeshIndex++)
            {
                int capacity = trianglesBySubMesh[subMeshIndex].Capacity;
                int required = CalculateInitialPieceTriangleIndexCapacity(
                    sourceTrianglesBySubMesh[subMeshIndex].Count);
                availableCapacity += capacity;
                if (capacity < required)
                {
                    shortfall += (long)required - capacity;
                }
            }
            if (spareTrianglesBySubMesh != null)
            {
                foreach (List<int> spareIndices in spareTrianglesBySubMesh)
                {
                    if (subMeshIndex >= sourceTrianglesBySubMesh.Count)
                    {
                        break;
                    }
                    int capacity = spareIndices.Capacity;
                    int required = CalculateInitialPieceTriangleIndexCapacity(
                        sourceTrianglesBySubMesh[subMeshIndex].Count);
                    availableCapacity += capacity;
                    if (capacity < required)
                    {
                        shortfall += (long)required - capacity;
                    }
                    subMeshIndex++;
                }
            }
            // 未生成のSubMesh Listは取得時に新規作成されるため容量ゼロとして扱う。
            for (; subMeshIndex < sourceTrianglesBySubMesh.Count; subMeshIndex++)
            {
                shortfall += CalculateInitialPieceTriangleIndexCapacity(
                    sourceTrianglesBySubMesh[subMeshIndex].Count);
            }
            return shortfall;
        }

        public void WarmupNormalSplitIndexBuffers()
        {
            trianglesBySubMesh[0].Capacity =
                CalculateInitialPieceTriangleIndexCapacity(NORMAL_SPLIT_INPUT_INDEX_WARMUP_CAPACITY);
            trianglesBySubMesh[1].Capacity = NORMAL_SPLIT_INPUT_INDEX_WARMUP_CAPACITY / 16;
        }

        public long GetSourceMeshIndexCapacityShortfall(
            Mesh sourceMesh, out long availableCapacity)
        {
            long shortfall = 0;
            availableCapacity = 0;
            for (int subMeshIndex = 0;
                 subMeshIndex < sourceMesh.subMeshCount; subMeshIndex++)
            {
                int capacity = GetReusableSubMeshIndexCapacity(subMeshIndex);
                int required = (int)Math.Min(int.MaxValue,
                    (long)sourceMesh.GetIndexCount(subMeshIndex));
                availableCapacity += capacity;
                if (capacity < required)
                {
                    shortfall += (long)required - capacity;
                }
            }
            return shortfall;
        }

        // 縮小中にStackへ退避したSubMeshのBacking ArrayもCapacity評価に含める。
        private int GetReusableSubMeshIndexCapacity(int subMeshIndex)
        {
            if (subMeshIndex < trianglesBySubMesh.Count)
            {
                return trianglesBySubMesh[subMeshIndex].Capacity;
            }
            if (spareTrianglesBySubMesh == null)
            {
                return 0;
            }
            int spareIndex = trianglesBySubMesh.Count;
            foreach (List<int> indices in spareTrianglesBySubMesh)
            {
                if (spareIndex == subMeshIndex)
                {
                    return indices.Capacity;
                }
                spareIndex++;
            }
            return 0;
        }

        public string WorkingMeshName { get; set; }
        public Bounds BuilderBounds =>
            hasBounds
                ? new Bounds(
                    (minimumPosition + maximumPosition) * 0.5f,
                    maximumPosition - minimumPosition)
                : default;

        public PieceMeshBuilder(
            int subMeshCount,
            bool hasTangents,
            int sourceVertexCount,
            int estimatedVertexCapacity,
            bool supportsReuse,
            bool storeConnectivityVertexIds)
        {
            this.hasTangents = hasTangents;
            this.storeConnectivityVertexIds = storeConnectivityVertexIds;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            DiagnosticBuilderId = ++nextDiagnosticBuilderId;
#endif

            {
                vertices = new List<Vector3>(estimatedVertexCapacity);
            }
            {
                normals = new List<Vector3>(estimatedVertexCapacity);
            }
            {
                uv = new List<Vector2>(estimatedVertexCapacity);
            }
            {
                tangents = new List<Vector4>(hasTangents ? estimatedVertexCapacity : 0);
            }
            {
                connectivityVertexIds = new List<int>(
                    storeConnectivityVertexIds ? estimatedVertexCapacity : 0);
            }
            {
                outputVertexIndexBySourceVertexIndex = new int[sourceVertexCount];
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (captureCreatePieceBuilders)
            {
                newSourceIndexMapCount++;
            }
#endif
            {
                trianglesBySubMesh = new List<List<int>>(subMeshCount);
                spareTrianglesBySubMesh =
                    supportsReuse ? new Stack<List<int>>() : null;
                for (int i = 0; i < subMeshCount; i++)
                {
                    trianglesBySubMesh.Add(new List<int>());
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    if (captureCreatePieceBuilders)
                    {
                        newSubMeshIndexListCount++;
                    }
#endif
                }
            }
        }

        public void PrepareForUse(
            int subMeshCount,
            bool useTangents,
            int sourceVertexCount,
            int estimatedVertexCapacity,
            bool storeConnectivityVertexIds)
        {
            // Poolから取得するたびに保存設定とデータをリセットする。
            this.storeConnectivityVertexIds = storeConnectivityVertexIds;
            cacheTriangleAreas = false;
            foreach (List<float> triangleAreas in triangleDoubleAreasBySubMesh)
            {
                triangleAreas.Clear();
            }

            vertices.Clear();
            normals.Clear();
            uv.Clear();
            emissionUv?.Clear();
            tangents.Clear();
            connectivityVertexIds.Clear();

            if (vertices.Capacity < estimatedVertexCapacity)
            {
                {
                    vertices.Capacity = estimatedVertexCapacity;
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (captureCreatePieceBuilders)
                {
                    grownPositionCount++;
                }
#endif
            }

            if (normals.Capacity < estimatedVertexCapacity)
            {
                {
                    normals.Capacity = estimatedVertexCapacity;
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (captureCreatePieceBuilders)
                {
                    grownNormalCount++;
                }
#endif
            }

            if (uv.Capacity < estimatedVertexCapacity)
            {
                {
                    uv.Capacity = estimatedVertexCapacity;
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (captureCreatePieceBuilders)
                {
                    grownUvCount++;
                }
#endif
            }

            if (useTangents &&
                tangents.Capacity < estimatedVertexCapacity)
            {
                {
                    tangents.Capacity = estimatedVertexCapacity;
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (captureCreatePieceBuilders)
                {
                    grownTangentCount++;
                }
#endif
            }

            if (storeConnectivityVertexIds &&
                connectivityVertexIds.Capacity < estimatedVertexCapacity)
            {
                {
                    connectivityVertexIds.Capacity = estimatedVertexCapacity;
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (captureCreatePieceBuilders)
                {
                    grownConnectivityCount++;
                }
#endif
            }

            if (outputVertexIndexBySourceVertexIndex.Length < sourceVertexCount)
            {
                // 旧内容は引き継ぐ必要がないため、Array.Resizeによるコピーは行わない。
                {
                    outputVertexIndexBySourceVertexIndex =
                        new int[sourceVertexCount];
                }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (captureCreatePieceBuilders)
                {
                    grownSourceIndexMapCount++;
                }
#endif
            }
            else
            {
                // 0を未登録値として使うため、今回参照し得るSource Vertex範囲だけ初期化する。
                Array.Clear(
                    outputVertexIndexBySourceVertexIndex,
                    0,
                    sourceVertexCount);
            }

            {
                ResetSubMeshTriangleLists(subMeshCount);
            }

            hasTangents = useTangents;
            WorkingMeshName = null;
            OriginalTriangleCount = 0;
            TotalTriangleCount = 0;
            hasBounds = false;
            minimumPosition = default;
            maximumPosition = default;
        }

        /// <summary>
        /// 次の分割処理で使うTriangle面積を保持する。
        /// Source MeshのようにIndex設定済みならここで計算し、生成途中のPieceでは
        /// 以降のAddTriangle時に求める。通常分割には適用しない。
        /// </summary>
        public void EnableTriangleAreaCache()
        {
            for (int subMeshIndex = 0;
                 subMeshIndex < trianglesBySubMesh.Count;
                 subMeshIndex++)
            {
                if (triangleDoubleAreasBySubMesh.Count <= subMeshIndex)
                {
                    {
                        triangleDoubleAreasBySubMesh.Add(new List<float>());
                    }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    if (captureCreatePieceBuilders)
                    {
                        newTriangleAreaListCount++;
                    }
#endif
                }

                List<float> triangleAreas = triangleDoubleAreasBySubMesh[subMeshIndex];
                triangleAreas.Clear();

                List<int> indices = trianglesBySubMesh[subMeshIndex];
                for (int index = 0; index < indices.Count; index += 3)
                {
                    Vector3 a = vertices[indices[index]];
                    Vector3 b = vertices[indices[index + 1]];
                    Vector3 c = vertices[indices[index + 2]];
                    triangleAreas.Add(Vector3.Cross(b - a, c - a).magnitude);
                }
            }

            cacheTriangleAreas = true;
        }

        public void SetSourceBounds(Bounds bounds)
        {
            minimumPosition = bounds.min;
            maximumPosition = bounds.max;
            hasBounds = true;
        }

        // Poolへ戻す際に件数をゼロにする。ListのCapacityは再利用する。
        public void ClearForPool()
        {
            cacheTriangleAreas = false;
            foreach (List<float> triangleAreas in triangleDoubleAreasBySubMesh)
            {
                triangleAreas.Clear();
            }

            vertices.Clear();
            normals.Clear();
            uv.Clear();
            emissionUv?.Clear();
            tangents.Clear();
            connectivityVertexIds.Clear();
            foreach (List<int> triangles in trianglesBySubMesh)
            {
                triangles.Clear();
            }
            WorkingMeshName = null;
            hasBounds = false;
            OriginalTriangleCount = 0;
            TotalTriangleCount = 0;
        }

        private void ResetSubMeshTriangleLists(
            int requiredSubMeshCount)
        {
            for (int subMeshIndex = 0;
                 subMeshIndex < trianglesBySubMesh.Count;
                 subMeshIndex++)
            {
                trianglesBySubMesh[subMeshIndex].Clear();
            }

            if (trianglesBySubMesh.Count > requiredSubMeshCount)
            {
                // Pool Builderは減ったSubMeshのListも次の分割用に退避する。
                while (trianglesBySubMesh.Count > requiredSubMeshCount)
                {
                    int lastIndex =
                        trianglesBySubMesh.Count - 1;

                    List<int> spareTriangles =
                        trianglesBySubMesh[lastIndex];

                    trianglesBySubMesh.RemoveAt(lastIndex);
                    spareTrianglesBySubMesh.Push(spareTriangles);
                }
            }

            if (trianglesBySubMesh.Capacity < requiredSubMeshCount)
            {
                trianglesBySubMesh.Capacity = requiredSubMeshCount;
            }

            while (trianglesBySubMesh.Count < requiredSubMeshCount)
            {
                bool createNewList = spareTrianglesBySubMesh.Count == 0;
                List<int> triangles =
                    createNewList
                        ? new List<int>()
                        : spareTrianglesBySubMesh.Pop();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (createNewList && captureCreatePieceBuilders)
                {
                    newSubMeshIndexListCount++;
                }
#endif
                triangles.Clear();
                trianglesBySubMesh.Add(triangles);
            }
        }

        internal void ReserveVertexAttributeCapacity(int estimatedVertexCapacity)
        {
            if (vertices.Capacity < estimatedVertexCapacity) vertices.Capacity = estimatedVertexCapacity;
            if (normals.Capacity < estimatedVertexCapacity) normals.Capacity = estimatedVertexCapacity;
            if (uv.Capacity < estimatedVertexCapacity) uv.Capacity = estimatedVertexCapacity;
            if (hasTangents && tangents.Capacity < estimatedVertexCapacity) tangents.Capacity = estimatedVertexCapacity;
            if (storeConnectivityVertexIds && connectivityVertexIds.Capacity < estimatedVertexCapacity)
                connectivityVertexIds.Capacity = estimatedVertexCapacity;
        }

        internal void ReserveAdditionalSurfaceIndices(int subMeshIndex, int additionalIndexCount)
        {
            // 境界修復済みIndexを維持したまま、保留分を含む必要容量だけ予約する。
            var indices = trianglesBySubMesh[subMeshIndex];
            int required = checked(indices.Count + additionalIndexCount);
            if (indices.Capacity < required) indices.Capacity = required;
        }

        public void SetInitialSubMeshIndexCapacity(
            int subMeshIndex,
            int estimatedIndexCapacity)
        {
            List<int> triangles =
                trianglesBySubMesh[subMeshIndex];

            // このメソッドは対象SubMeshへTriangleを追加する前にだけ呼ぶ。
            // Capacityは上限ではなく初期予約値なので、予測超過時はListの通常拡張を許容する。
            if (triangles.Count == 0 &&
                triangles.Capacity < estimatedIndexCapacity)
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                int capacityBefore = triangles.Capacity;
#endif
                triangles.Capacity =
                    estimatedIndexCapacity;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (DiagnosticOwner != null)
                {
                    DiagnosticOwner.RecordTriangleLoopBufferGrowth(
                        LOOP_INDEX, capacityBefore, triangles.Capacity, DiagnosticBuilderId);
                }
#endif
            }
        }

        public void AddConvexPolygon(
            IReadOnlyList<VertexData> polygon,
            int subMeshIndex,
            bool isCap)
        {
            if (polygon == null ||
                polygon.Count < 3)
            {
                return;
            }

            for (int i = 1;
                 i < polygon.Count - 1;
                 i++)
            {
                AddTriangle(
                    polygon[0],
                    polygon[i],
                    polygon[i + 1],
                    subMeshIndex,
                    isCap);
            }
        }

        internal bool CanMoveCapBoundaryVertex(int previousId, int vertexId, int nextId, Vector3 position, Vector3 target)
        {
            var link = new Dictionary<int, int>();
            for (int subMesh = 0; subMesh < trianglesBySubMesh.Count; subMesh++)
            {
                var triangles = trianglesBySubMesh[subMesh];
                for (int i = 0; i < triangles.Count; i += 3)
                {
                    int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                    int idA = connectivityVertexIds[a], idB = connectivityVertexIds[b], idC = connectivityVertexIds[c];
                    if (idA != vertexId && idB != vertexId && idC != vertexId) continue;
                    if (idA == idB || idB == idC || idC == idA || !TryAddFoldLink(link, idA, idB, idC, vertexId))
                        return false;

                    int center = idA == vertexId ? a : idB == vertexId ? b : c;
                    if (!vertices[center].Equals(position)) return false;
                    Vector3 first = vertices[a], second = vertices[b], third = vertices[c];
                    Vector3 normal = Vector3.Cross(second - first, third - first);
                    if (center == a) first = target;
                    else if (center == b) second = target;
                    else third = target;
                    if (!(Vector3.Dot(normal, Vector3.Cross(second - first, third - first)) > 0f))
                        return false;
                }
            }
            return IsSingleFoldVertexFan(link, previousId, nextId);
        }

        internal void MoveCapBoundaryVertex(int id, Vector3 target)
        {
            for (int i = 0; i < connectivityVertexIds.Count; i++)
                if (connectivityVertexIds[i] == id) vertices[i] = target;
            UpdateBounds(target);
        }

        internal bool TryPlanBoundaryFoldCollapse(
            (int Previous, int First, int Second, int Next) ids,
            (Vector3 First, Vector3 Second, Vector3 Intersection) positions,
            float matchEpsilon,
            out (int SubMesh, int Offset) removedFace,
            out string failureReason)
        {
            removedFace = (-1, -1);
            failureReason = null;
            if (cacheTriangleAreas || !storeConnectivityVertexIds)
            {
                failureReason = "境界修復に対応しないBuilderの構成です。";
                return false;
            }
            var firstLink = new Dictionary<int, int>();
            var secondLink = new Dictionary<int, int>();
            int oppositeId = -1;
            for (int subMesh = 0; subMesh < trianglesBySubMesh.Count; subMesh++)
            {
                List<int> indices = trianglesBySubMesh[subMesh];
                for (int i = 0; i < indices.Count; i += 3)
                {
                    int a = connectivityVertexIds[indices[i]];
                    int b = connectivityVertexIds[indices[i + 1]];
                    int c = connectivityVertexIds[indices[i + 2]];
                    bool hasFirst = a == ids.First || b == ids.First || c == ids.First;
                    bool hasSecond = a == ids.Second || b == ids.Second || c == ids.Second;
                    if (!hasFirst && !hasSecond)
                    {
                        continue;
                    }

                    if (a == b || b == c || a == c ||
                        (hasFirst && !TryAddFoldLink(firstLink, a, b, c, ids.First)) ||
                        (hasSecond && !TryAddFoldLink(secondLink, a, b, c, ids.Second)))
                    {
                        failureReason = "折り返しの頂点に重複面または分岐する面があります。";
                        return false;
                    }

                    Vector3 oldA = vertices[indices[i]];
                    Vector3 oldB = vertices[indices[i + 1]];
                    Vector3 oldC = vertices[indices[i + 2]];
                    if (!TryMapFoldVertex(a, oldA, ids, positions, matchEpsilon, out Vector3 newA) ||
                        !TryMapFoldVertex(b, oldB, ids, positions, matchEpsilon, out Vector3 newB) ||
                        !TryMapFoldVertex(c, oldC, ids, positions, matchEpsilon, out Vector3 newC))
                    {
                        failureReason = "同じConnectivity IDに別位置のSurface頂点があります。";
                        return false;
                    }

                    if (hasFirst && hasSecond)
                    {
                        if (removedFace.SubMesh >= 0)
                        {
                            failureReason = "折り返し辺に片側から複数の面が接続しています。";
                            return false;
                        }
                        removedFace = (subMesh, i);
                        oppositeId = a != ids.First && a != ids.Second ? a
                            : b != ids.First && b != ids.Second ? b : c;
                        continue;
                    }

                    Vector3 originalNormal = Vector3.Cross(oldB - oldA, oldC - oldA);
                    Vector3 updatedNormal = Vector3.Cross(newB - newA, newC - newA);
                    if (!(Vector3.Dot(originalNormal, updatedNormal) > 0.0f))
                    {
                        failureReason = "交差点への縮約で既存のSurface三角形が反転または縮退します。";
                        return false;
                    }
                }
            }

            // 各頂点のリンクは両隣の境界Vertexを結ぶ単一の面Fanでなければならない。
            // 2つのリンクが共有できるVertexは、除くTriangleの対角Vertexだけ。
            if (removedFace.SubMesh < 0 ||
                !IsSingleFoldVertexFan(firstLink, ids.Previous, ids.Second) ||
                !IsSingleFoldVertexFan(secondLink, ids.First, ids.Next) ||
                (ids.Previous != oppositeId && secondLink.ContainsKey(ids.Previous)))
            {
                failureReason = "切断片側で折り返し辺を挟む一意な境界面Fanを確認できません。";
                return false;
            }
            // 有向Fanの終点はDictionaryのKeyに現れない。両端を含むリンク集合で
            // 共通隣接頂点を検証し、連続する縮約で意図しない辺の統合が起きないようにする。
            var secondNeighbors = new HashSet<int>(secondLink.Keys);
            secondNeighbors.UnionWith(secondLink.Values);
            foreach (var link in firstLink)
            {
                if ((link.Key != oppositeId && secondNeighbors.Contains(link.Key)) ||
                    (link.Value != oppositeId && secondNeighbors.Contains(link.Value)))
                {
                    failureReason = "縮約で複数のSurface辺が意図せず同一の辺になります。";
                    return false;
                }
            }

            return true;
        }

        private static bool TryAddFoldLink(Dictionary<int, int> links, int a, int b, int c, int center)
        {
            if (a == center) return links.TryAdd(b, c);
            if (b == center) return links.TryAdd(c, a);
            return links.TryAdd(a, b);
        }

        private static bool IsSingleFoldVertexFan(Dictionary<int, int> links, int first, int second)
        {
            int start = links.ContainsKey(first) ? first : second;
            int end = start == first ? second : first;
            int visited = 0;
            while (links.TryGetValue(start, out int next) && visited < links.Count)
            {
                start = next;
                visited++;
            }
            return start == end && visited == links.Count && !links.ContainsKey(end);
        }

        private static bool TryMapFoldVertex(
            int id,
            Vector3 position,
            (int Previous, int First, int Second, int Next) ids,
            (Vector3 First, Vector3 Second, Vector3 Intersection) positions,
            float matchEpsilon,
            out Vector3 mapped)
        {
            if (id == ids.First || id == ids.Second)
            {
                mapped = positions.Intersection;
                return ArePositionsClose(position, id == ids.First ? positions.First : positions.Second, matchEpsilon);
            }
            mapped = position;
            return true;
        }

        internal int ApplyBoundaryFoldCollapse(int firstId, int secondId, Vector3 intersection,
            (int SubMesh, int Offset) removedFace)
        {
            List<int> indices = trianglesBySubMesh[removedFace.SubMesh];
            VertexData first = default, second = default;
            for (int j = 0; j < 3; j++)
            {
                int index = indices[removedFace.Offset + j];
                int id = connectivityVertexIds[index];
                var vertex = new VertexData(vertices[index], normals[index], uv[index],
                    hasTangents ? tangents[index] : default, id);
#if UNITY_EDITOR
                vertex = vertex.WithEmissionUv(ReadEmissionUv(index));
#endif
                if (id == firstId) first = vertex;
                else if (id == secondId) second = vertex;
            }
            Vector3 edge = second.Position - first.Position;
            float squaredLength = edge.sqrMagnitude;
            float interpolation = squaredLength > 0.0f
                ? Mathf.Clamp01(Vector3.Dot(intersection - first.Position, edge) / squaredLength)
                : 0.5f;
            VertexData merged = VertexData.Lerp(first, second, interpolation, firstId);

            int updatedVertices = 0;
            for (int i = 0; i < connectivityVertexIds.Count; i++)
            {
                int id = connectivityVertexIds[i];
                if (id != firstId && id != secondId)
                {
                    continue;
                }
                vertices[i] = intersection;
                connectivityVertexIds[i] = firstId;
                // 除去する面の両端と属性が連続していた頂点にだけ補間結果を使う。
                // 既存のUV seamやhard edgeを表す別属性の頂点は、その属性のまま保持する。
                VertexData original = id == firstId ? first : second;
                if (normals[i].Equals(original.Normal)) normals[i] = merged.Normal;
                if (uv[i].Equals(original.Uv)) uv[i] = merged.Uv;
                if (hasTangents && tangents[i].Equals(original.Tangent)) tangents[i] = merged.Tangent;
#if UNITY_EDITOR
                if (merged.EmissionUv.z > 0f && ReadEmissionUv(i).Equals(original.EmissionUv))
                    emissionUv[i] = merged.EmissionUv;
#endif
                updatedVertices++;
            }
            UpdateBounds(intersection);
            indices.RemoveRange(removedFace.Offset, 3);
            OriginalTriangleCount--;
            TotalTriangleCount--;
            return updatedVertices;
        }

        internal bool DoRepairedCapEdgesMatch(
            IReadOnlyDictionary<long, (Vector3 Low, Vector3 High)> expectedEdges,
            HashSet<int> repairedVertexIds,
            int capSubMeshIndex)
        {
            const int SURFACE_MASK = 3;
            const int CAP_MASK = 12;
            var observedEdges = new Dictionary<long, int>(expectedEdges.Count);
            var internalEdges = new Dictionary<long, (int SurfaceCount, int SurfaceBalance, int CapCount, int CapBalance)>();
            for (int subMesh = 0; subMesh < trianglesBySubMesh.Count; subMesh++)
            {
                List<int> indices = trianglesBySubMesh[subMesh];
                bool isCap = subMesh == capSubMeshIndex;
                int mask = isCap ? CAP_MASK : SURFACE_MASK;
                for (int i = 0; i < indices.Count; i += 3)
                {
                    if (!repairedVertexIds.Contains(connectivityVertexIds[indices[i]]) &&
                        !repairedVertexIds.Contains(connectivityVertexIds[indices[i + 1]]) &&
                        !repairedVertexIds.Contains(connectivityVertexIds[indices[i + 2]]))
                    {
                        continue;
                    }
                    for (int j = 0; j < 3; j++)
                    {
                        int a = indices[i + j], b = indices[i + (j + 1) % 3];
                        int firstId = connectivityVertexIds[a], secondId = connectivityVertexIds[b];
                        long key = CreateEdgeKey(firstId, secondId);
                        if (!expectedEdges.TryGetValue(key, out var expected))
                        {
                            if (repairedVertexIds.Contains(firstId) || repairedVertexIds.Contains(secondId))
                            {
                                if (firstId == secondId)
                                {
                                    return false;
                                }
                                internalEdges.TryGetValue(key, out var incidence);
                                int orientation = firstId < secondId ? 1 : -1;
                                if (isCap)
                                {
                                    incidence.CapCount++;
                                    incidence.CapBalance += orientation;
                                }
                                else
                                {
                                    incidence.SurfaceCount++;
                                    incidence.SurfaceBalance += orientation;
                                }
                                internalEdges[key] = incidence;
                            }
                            continue;
                        }
                        bool forward = firstId < secondId;
                        if (!vertices[forward ? a : b].Equals(expected.Low) ||
                            !vertices[forward ? b : a].Equals(expected.High))
                        {
                            return false;
                        }
                        observedEdges.TryGetValue(key, out int directions);
                        if ((directions & mask) != 0)
                        {
                            return false;
                        }
                        int direction = forward ? 1 : 2;
                        observedEdges[key] = directions | (isCap ? direction << 2 : direction);
                    }
                }
            }

            foreach (long key in expectedEdges.Keys)
            {
                if (!observedEdges.TryGetValue(key, out int directions) ||
                    (directions != 9 && directions != 6))
                {
                    return false;
                }
            }
            // 修復で移動した頂点に接する非境界辺は、それぞれSurface内またはCap内で
            // 逆方向の2面に共有される必要がある。新しい開放辺や非多様体辺を拒否する。
            foreach (var incidence in internalEdges.Values)
            {
                if (!((incidence.SurfaceCount == 2 && incidence.SurfaceBalance == 0 && incidence.CapCount == 0) ||
                      (incidence.CapCount == 2 && incidence.CapBalance == 0 && incidence.SurfaceCount == 0)))
                {
                    return false;
                }
            }
            return true;
        }

        // 既存のSurface三角形を、境界辺上の頂点列に沿って局所的に分割する。
        // 元のIndex位置を保持し、追加分だけ末尾に置くため、他の分割計画のOffsetが無効にならない。
        internal bool TrySplitCapBoundaryEdge(int subMesh, int offset, int edgeSlot,
            IReadOnlyList<VertexData> insertedVertices)
        {
            if (cacheTriangleAreas || insertedVertices.Count == 0 ||
                subMesh < 0 || subMesh >= trianglesBySubMesh.Count || edgeSlot < 0 || edgeSlot > 2)
                return false;
            List<int> indices = trianglesBySubMesh[subMesh];
            if (offset < 0 || offset + 2 >= indices.Count || offset % 3 != 0)
                return false;
            int a = indices[offset + edgeSlot];
            int b = indices[offset + (edgeSlot + 1) % 3];
            int c = indices[offset + (edgeSlot + 2) % 3];
            Vector3 originalNormal = Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]);
            Vector3 previous = vertices[a];
            for (int i = 0; i <= insertedVertices.Count; i++)
            {
                Vector3 next = i == insertedVertices.Count ? vertices[b] : insertedVertices[i].Position;
                if (!(Vector3.Dot(Vector3.Cross(next - previous, vertices[c] - previous), originalNormal) > 0f))
                    return false;
                previous = next;
            }
            int previousIndex = a;
            for (int i = 0; i <= insertedVertices.Count; i++)
            {
                int nextIndex = i == insertedVertices.Count ? b : AddVertex(insertedVertices[i]);
                if (i == 0)
                {
                    indices[offset] = previousIndex;
                    indices[offset + 1] = nextIndex;
                    indices[offset + 2] = c;
                }
                else
                {
                    indices.Add(previousIndex);
                    indices.Add(nextIndex);
                    indices.Add(c);
                    OriginalTriangleCount++;
                    TotalTriangleCount++;
                }
                previousIndex = nextIndex;
            }
            return true;
        }

        public void AddTriangle(
            VertexData first,
            VertexData second,
            VertexData third,
            int subMeshIndex,
            bool isCap)
        {
            int firstIndex;
            int secondIndex;
            int thirdIndex;

                firstIndex =
                    AddVertex(first);

                secondIndex =
                    AddVertex(second);

                thirdIndex =
                    AddVertex(third);

                bool firstIndexGrew = AddWithGrowthTracking(trianglesBySubMesh[subMeshIndex], firstIndex
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    , DiagnosticOwner, LOOP_INDEX, DiagnosticBuilderId
#endif
                    );
                bool secondIndexGrew = AddWithGrowthTracking(trianglesBySubMesh[subMeshIndex], secondIndex
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    , DiagnosticOwner, LOOP_INDEX, DiagnosticBuilderId
#endif
                    );
                bool thirdIndexGrew = AddWithGrowthTracking(trianglesBySubMesh[subMeshIndex], thirdIndex
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    , DiagnosticOwner, LOOP_INDEX, DiagnosticBuilderId
#endif
                    );
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (TrackCreateBuilderDiagnostics)
                {
                    DiagnosticTriangleIndexGrowthCount += (firstIndexGrew ? 1 : 0) +
                        (secondIndexGrew ? 1 : 0) + (thirdIndexGrew ? 1 : 0);
                }
#endif

            // Connected Component入口でSubMesh全Indexを再走査してTriangle数を数え直さないため、
            // BuilderがTriangle追加時点で総数を保持する。Capも連結判定対象なので総数へ含める。
            TotalTriangleCount++;

            if (cacheTriangleAreas)
            {
                bool areaGrew = AddWithGrowthTracking(triangleDoubleAreasBySubMesh[subMeshIndex],
                    Vector3.Cross(
                        second.Position - first.Position,
                        third.Position - first.Position).magnitude
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    , DiagnosticOwner, LOOP_AREA, DiagnosticBuilderId
#endif
                    );
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                if (TrackCreateBuilderDiagnostics && areaGrew)
                {
                    DiagnosticTriangleAreaGrowthCount++;
                }
#endif
            }

            if (!isCap)
            {
                OriginalTriangleCount++;
            }
        }

        public float CalculateSurfaceArea()
        {
            float totalArea = 0f;
            for (int subMeshIndex = 0; subMeshIndex < trianglesBySubMesh.Count; subMeshIndex++)
            {
                if (cacheTriangleAreas)
                {
                    List<float> doubleAreas = triangleDoubleAreasBySubMesh[subMeshIndex];
                    for (int index = 0; index < doubleAreas.Count; index++)
                    {
                        totalArea += doubleAreas[index] * 0.5f;
                    }
                }
                else
                {
                    // 通常分割やキャッシュを使わない呼出元の結果は従来どおり計算する。
                    List<int> indices = trianglesBySubMesh[subMeshIndex];
                    for (int index = 0; index < indices.Count; index += 3)
                    {
                        Vector3 a = vertices[indices[index]];
                        Vector3 b = vertices[indices[index + 1]];
                        Vector3 c = vertices[indices[index + 2]];
                        totalArea += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                    }
                }
            }
            return totalArea;
        }

        internal void AppendCapEmissionUv(Vector3 a, Vector3 b, Vector3 c)
        {
            // 断面頂点は外装と共有せず、追加順で末尾の3頂点に対応する。
            // 外装の頂点生成ループに発光データ処理を持ち込まず、間の要素だけ0で埋める。
            emissionUv ??= new List<Vector3>();
            if (emissionUv.Count == 0 && emissionUv.Capacity < vertices.Capacity)
                emissionUv.Capacity = vertices.Capacity;
            while (emissionUv.Count < vertices.Count - 3)
                emissionUv.Add(default);
            emissionUv.Add(a);
            emissionUv.Add(b);
            emissionUv.Add(c);
        }

        internal List<Vector3> GetEmissionUv()
        {
            if (emissionUv == null || emissionUv.Count == 0)
                return null;

            if (emissionUv.Capacity < vertices.Count)
                emissionUv.Capacity = vertices.Count;
            while (emissionUv.Count < vertices.Count)
                emissionUv.Add(default);
            return emissionUv;
        }

#if UNITY_EDITOR
        internal Vector3 ReadEmissionUv(int index) =>
            emissionUv != null && index < emissionUv.Count ? emissionUv[index] : default;

        internal void MergeCutSurfaceSubMeshes(int cutSubMesh)
        {
            // 境界検証中は新旧の断面を区別し、最終出力時にMaterial Slotを一つにまとめる。
            while (trianglesBySubMesh.Count > cutSubMesh + 1)
            {
                int last = trianglesBySubMesh.Count - 1;
                List<int> triangles = trianglesBySubMesh[last];
                trianglesBySubMesh[cutSubMesh].AddRange(triangles);
                trianglesBySubMesh.RemoveAt(last);
                triangles.Clear();
                spareTrianglesBySubMesh.Push(triangles);
            }
        }
#endif

        public Mesh BuildMesh(
            string meshName)
        {
            {
            if (vertices.Count == 0)
            {
                return null;
            }

            var mesh =
                new Mesh
                {
                    name = meshName,
                    indexFormat =
                        vertices.Count >
                        ushort.MaxValue
                            ? IndexFormat.UInt32
                            : IndexFormat.UInt16
                };

            try
            {
            mesh.SetVertices(
                vertices);

            mesh.SetNormals(
                normals);

            mesh.SetUVs(
                0,
                uv);

            List<Vector3> cutUv = GetEmissionUv();
            if (cutUv != null)
                mesh.SetUVs(1, cutUv);

            if (hasTangents)
            {
                mesh.SetTangents(
                    tangents);
            }

            mesh.subMeshCount =
                trianglesBySubMesh.Count;

            for (int subMeshIndex = 0;
                 subMeshIndex <
                 trianglesBySubMesh.Count;
                 subMeshIndex++)
            {
                mesh.SetTriangles(
                    trianglesBySubMesh[
                        subMeshIndex],
                    subMeshIndex,
                    false);
            }

            mesh.bounds = BuilderBounds;

            return mesh;
            }
            catch
            {
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(mesh);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(mesh);
                }
                throw;
            }

            }
        }

        private int AddVertex(
            VertexData vertex)
        {
            if (vertex.HasSourceVertexIndex)
            {
                int storedOutputIndex =
                    outputVertexIndexBySourceVertexIndex[
                        vertex.SourceVertexIndex];

                if (storedOutputIndex != 0)
                {
                    return storedOutputIndex - 1;
                }
            }

            int index =
                vertices.Count;

            bool positionGrew = AddWithGrowthTracking(vertices, vertex.Position
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                , DiagnosticOwner, LOOP_POSITION, DiagnosticBuilderId
#endif
                );
            bool normalGrew = AddWithGrowthTracking(normals, vertex.Normal
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                , DiagnosticOwner, LOOP_NORMAL, DiagnosticBuilderId
#endif
                );
            bool uvGrew = AddWithGrowthTracking(uv, vertex.Uv
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                , DiagnosticOwner, LOOP_UV, DiagnosticBuilderId
#endif
                );
            bool tangentGrew = false;
            if (hasTangents)
            {
                tangentGrew = AddWithGrowthTracking(tangents, vertex.Tangent
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    , DiagnosticOwner, LOOP_TANGENT, DiagnosticBuilderId
#endif
                    );
            }
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (TrackCreateBuilderDiagnostics)
            {
                DiagnosticPositionGrowthCount += positionGrew ? 1 : 0;
                DiagnosticNormalGrowthCount += normalGrew ? 1 : 0;
                DiagnosticUvGrowthCount += uvGrew ? 1 : 0;
                DiagnosticTangentGrowthCount += tangentGrew ? 1 : 0;
            }
#endif

            if (storeConnectivityVertexIds)
            {
                AddWithGrowthTracking(connectivityVertexIds, vertex.ConnectivityVertexId
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    , DiagnosticOwner, LOOP_CONNECTIVITY, DiagnosticBuilderId
#endif
                    );
            }

            UpdateBounds(vertex.Position);

#if UNITY_EDITOR
            if (vertex.EmissionUv.z > 0f)
            {
                emissionUv ??= new List<Vector3>(vertices.Capacity);
                while (emissionUv.Count < index)
                    emissionUv.Add(default);
                emissionUv.Add(vertex.EmissionUv);
            }
#endif

            if (vertex.HasSourceVertexIndex)
            {
                outputVertexIndexBySourceVertexIndex[
                    vertex.SourceVertexIndex] =
                    index + 1;
            }

            return index;
        }

        private void UpdateBounds(Vector3 position)
        {
            if (!hasBounds)
            {
                minimumPosition = position;
                maximumPosition = position;
                hasBounds = true;
                return;
            }

            minimumPosition =
                Vector3.Min(minimumPosition, position);

            maximumPosition =
                Vector3.Max(maximumPosition, position);
        }
    }
}
