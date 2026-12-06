using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

/// <summary>
/// Enemy死亡時に切断対象Meshを取得し、
/// チェンソー軌跡で分割したMesh、または指定された既存Meshを物理死亡Pieceとして表示する。
/// </summary>
/// <remarks>
/// SkinnedMeshRendererの場合は死亡時の現在姿勢をBakeしてから切断する。
/// MeshFilter + MeshRendererの場合はMeshFilterのMeshを切断する。
///
/// HP計算、死亡判定、攻撃受信、チェンソー軌跡記録、
/// Triangle分割アルゴリズム、Connected Componentによる追加分離、
/// 切断片への飛散速度・方向付与は担当しない。
/// </remarks>
public sealed class EnemyMeshCutter : MonoBehaviour
{

    [Header("切断対象")]

    [Tooltip(
        "SkinnedMeshRendererを使用するEnemyの切断対象。"
        + "MeshFilterと同時には設定しない。")]
    [SerializeField]
    private SkinnedMeshRenderer targetSkinnedMeshRenderer;

    [Tooltip(
        "MeshFilter + MeshRendererを使用するEnemyの切断対象。"
        + "同じGameObjectにMeshRendererが必要。"
        + "SkinnedMeshRendererと同時には設定しない。")]
    [SerializeField]
    private MeshFilter targetMeshFilter;

    [Tooltip("切断面専用SubMeshへ設定するMaterial。")]
    [SerializeField]
    private Material cutSurfaceMaterial;

    [Header("分割片サイズ")]

    [Tooltip("分割前のサイズを基準とした各分割片の拡大倍率。Colliderにも適用し、Massは変更しない。1で元のサイズ。")]
    [SerializeField, Min(0.01f)]
    private float pieceScaleMultiplier = 1.2f;

    [Header("分割片物理")]

    [Tooltip(
        "Mesh.boundsから求めた疑似体積へ掛ける密度係数。" +
        "疑似体積 × Density ScaleをMassの基準値として使用する。")]
    [SerializeField]
    [Min(0f)]
    private float densityScale = 1f;

    [Tooltip("疑似体積から求めたMassの下限。")]
    [SerializeField]
    [Min(0.0001f)]
    private float minimumPieceMass = 0.1f;

    [Tooltip("疑似体積から求めたMassの上限。")]
    [SerializeField]
    [Min(0.0001f)]
    private float maximumPieceMass = 10f;

    [Header("分割片の疑似押し出し")]

    [Tooltip("プレイヤーColliderと分割片Colliderの表面間で、押し出しを開始できる距離（m）。接近検出Triggerにも反映する。")]
    [SerializeField, Min(0f)]
    private float playerPushReactionDistance = 0.08f;

    [Tooltip("プレイヤーの水平速度に掛ける押し出し速度の倍率。")]
    [SerializeField, Min(0f)]
    private float playerPushSpeedMultiplier = 0.85f;

    [Tooltip("押し出しによる分割片の目標水平速度の上限（m/s）。吹き飛ばし速度そのものは制限しない。")]
    [SerializeField, Min(0f)]
    private float playerPushMaximumSpeed = 4f;

    [Tooltip("1物理ステップで押し出しが加える速度変化の上限（m/s）。")]
    [SerializeField, Min(0f)]
    private float playerPushMaximumVelocityChangePerStep = 1.5f;

    [Tooltip("上下方向の重なりに必要な、両Colliderの低い方の高さに対する割合。大きいほどジャンプ中の反応を抑える。")]
    [SerializeField, Range(0f, 1f)]
    private float playerPushMinimumSideOverlapRatio = 0.25f;

    [Tooltip("疑似押し出し時に質量中心から上へずらして力を加える割合。0なら追加回転なし。")]
    [SerializeField, Range(0f, 0.5f)]
    private float playerPushRollingLeverArmRatio = 0.1f;

    [Tooltip("死亡直後の吹き飛ばしと干渉しないよう、押し出し開始を遅らせる秒数。")]
    [SerializeField, Min(0f)]
    private float playerPushInitialDelay = 0.15f;

    [Header("分割片コライダー")]

    [Tooltip(
        "最長辺が、残り2軸の長い方の何倍以上ならCapsuleColliderを使うか。" +
        "満たさない分割片はBoxColliderにする。")]
    [SerializeField]
    [Min(1.1f)]
    private float minimumCapsuleAspectRatio = 1.5f;

    [Header("分割片事前生成")]

    [Tooltip(
        "通常攻撃死亡用Piece GameObjectを死亡前に準備する個数。" +
        "Connected Componentにより最終Piece数はモデルと切断位置で変化する。" +
        "不足分だけ死亡時に従来方式で追加生成する。")]
    [SerializeField]
    [Min(0)]
    private int preGeneratedPieceCount;

    [Header("切断Piece構成")]

    [Tooltip(
        "ONなら切断Planeの両側をそれぞれ1Pieceにまとめる。" +
        "非連結部分も同じ側のMeshに保持し、通常切断で2Pieceだけ生成する。" +
        "OFFなら従来どおりConnected Componentごとに分割する。")]
    [SerializeField]
    private bool keepCutSidesAsSinglePieces = false;

    [Header("切断Plane設定")]

    [Tooltip("Bake済み軌跡からCut Plane候補を作る際、各候補位置の代表刃方向・代表移動方向の算出に使用するサンプル数。")]
    [Min(2)]
    [SerializeField]
    private int cutDirectionSampleCount = 4;

    [Tooltip("EnemyMeshCutterが付いているEnemy本体のローカル空間で、実際の切断境界全体を収める範囲の軸。範囲外ではPlaneの位置・傾きを補正する。Yなら上下分割位置、Xなら左右分割位置の制御に使う。")]
    [SerializeField]
    private MeshCutRangeAxis cutRangeAxis = MeshCutRangeAxis.Y;

    [Tooltip("Cut Range Axis方向のMesh Boundsに対して、実際の切断境界全体を収める範囲の下限。0がBounds最小、1がBounds最大。")]
    [Range(0.0f, 1.0f)]
    [SerializeField]
    private float cutRangeMinimumNormalized = 0.2f;

    [Tooltip("Cut Range Axis方向のMesh Boundsに対して、実際の切断境界全体を収める範囲の上限。0がBounds最小、1がBounds最大。")]
    [Range(0.0f, 1.0f)]
    [SerializeField]
    private float cutRangeMaximumNormalized = 0.8f;

    [Tooltip("切断Plane上へ生成する断面UVのスケール。")]
    [Min(0.0001f)]
    [SerializeField]
    private float cutSurfaceUvScale = 1.0f;

    [Header("通常メッシュ分割の最適化")]

    [Tooltip("元Meshの頂点接続とSurface所属を初期化時に構築し、同じMeshを使う敵で共有する。")]
    [SerializeField]
    private bool usePrebuiltConnectivity = true;

    [Tooltip("Read/Write無効のSkinnedMesh用にEditorで生成した元Meshの接続データ。")]
    [SerializeField]
    private TextAsset skinnedConnectivityAsset;

    [Tooltip("接続データを抽出した元Mesh。RendererのsharedMeshと同じ場合にだけ接続データを使う。")]
    [SerializeField]
    private Mesh skinnedConnectivitySource;

    [Tooltip("正常な切断境界では修復用データを省略し、複雑な境界は従来の断面生成へ渡す。")]
    [SerializeField]
    private bool useCapFastPath = true;

    [Tooltip("通常切断のPlane候補をBVHで探索する。OFFでは従来の全三角形判定を使用する。")]
    [SerializeField]
    private bool useTriangleBvh = true;

    [Header("Scene表示")]

    [Tooltip("選択中のEnemyに、実際の切断境界全体を収めるCut Rangeを赤く表示する。")]
    [SerializeField]
    private bool showCutRangeGizmo = false;

    [Header("診断ログ")]

    [Tooltip(
        "通常攻撃の切断失敗時の追加警告、軌跡座標の検証、切断範囲Gizmoの警告を制御する。" +
        "EditorとDevelopment Buildのみ有効。")]
    [SerializeField]
    private bool enableDiagnosticLogs = false;

    private readonly ChainsawMeshCutProcessor cutProcessor =
        new ChainsawMeshCutProcessor();

    private Texture2D cutBoundaryTexture;
    // SetPropertyBlockは値をコピーする。Piece有効化中の再入でも使用中のBlockを共有しない。
    private static readonly ObjectPool<MaterialPropertyBlock> cutPropertyBlockPool =
        new ObjectPool<MaterialPropertyBlock>(() => new MaterialPropertyBlock(), actionOnRelease: block => block.Clear());

    private readonly List<Mesh> runtimePieceMeshes =
        new List<Mesh>();

    private readonly List<GameObject> pieceObjects =
        new List<GameObject>();

    // 死亡フレームでGameObject生成とAddComponentを行わないための事前生成殻。
    // Mesh依存のTransform・Renderer・Collider・Rigidbody設定は死亡時まで確定しない。
    private readonly List<EnemyCutPieceShell> preGeneratedPieceObjects =
        new List<EnemyCutPieceShell>();

    private readonly EnemyPlayerReference playerReference =
        new EnemyPlayerReference();

    private bool hasCompletedCut;
    private bool isCreatingPieces;
    private bool sourcePreparationDeferred;

    internal bool IsCutInProgressOrComplete => isCreatingPieces || hasCompletedCut;

    /// <summary>
    /// 通常Mesh分割の診断ログを出力するかを、死亡Strategyにも共有する。
    /// 実際の出力はEditorまたはDevelopment Buildに限定する。
    /// </summary>
    public bool IsDiagnosticLoggingEnabled => ShouldRunDiagnostics;

    private bool ShouldRunDiagnostics
    {
        get
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            return enableDiagnosticLogs;
#else
            return false;
#endif
        }
    }

#if UNITY_EDITOR
    // Scene Viewは再描画のたびにOnDrawGizmosSelectedを呼ぶため、
    // 同じ診断内容を毎回Consoleへ流さないよう段階ごとの最終メッセージを保持する。
    private Dictionary<string, string> lastGizmoDiagnosticMessages;
#endif

    private void Awake()
    {
        PreGeneratePieceObjects();
    }

    private void OnEnable()
    {
        // 死亡方式はシリアライズ済みの設定から読み取り、StateMachineのAwake順序に依存しない。
        sourcePreparationDeferred = TryGetComponent(out EnemyStateMachine stateMachine) &&
            stateMachine.UsesExistingModelsForNormalDeath;
        if (!sourcePreparationDeferred)
            PrepareCutSource();
    }

    private void PrepareCutSource()
    {
        Mesh sharedMesh = targetSkinnedMeshRenderer != null
            ? targetSkinnedMeshRenderer.sharedMesh
            : targetMeshFilter != null ? targetMeshFilter.sharedMesh : null;
        ChainsawMeshCutProcessor.PrepareSourceMesh(sharedMesh, targetSkinnedMeshRenderer, gameObject.scene,
            usePrebuiltConnectivity, useTriangleBvh,
            sharedMesh == skinnedConnectivitySource ? skinnedConnectivityAsset : null);
    }

    /// <summary>
    /// 確定済みチェンソー軌跡を使ってEnemy Meshの切断を試みる。
    /// </summary>
    /// <param name="trajectory">
    /// 死亡させたチェンソー攻撃が保持している確定済み軌跡。
    /// </param>
    /// <returns>
    /// 2個以上の物理切断片生成と表示切り替えまで成功した場合はtrue。
    /// </returns>
    public bool TryCut(ChainsawAttackTrajectory trajectory)
    {
        return TryCut(trajectory, false);
    }

    /// <summary>
    /// 指定された命中だけ、Inspector設定とは独立して両側を各1Pieceにできる切断処理。
    /// </summary>
    /// <param name="forceSinglePiecePerSide">
    /// trueなら切断Planeの両側をそれぞれ1Pieceとして生成する。
    /// </param>
    public bool TryCut(ChainsawAttackTrajectory trajectory, bool forceSinglePiecePerSide)
    {
        return TryCutSamples(trajectory?.Samples, forceSinglePiecePerSide);
    }

    // 死亡処理が所有するWorld軌跡を同期処理中だけ読む。
    internal bool TryCutSamples(IReadOnlyList<ChainsawBladeTrajectorySample> trajectory, bool forceSinglePiecePerSide)
    {
        bool useSinglePiecePerSide = keepCutSidesAsSinglePieces || forceSinglePiecePerSide;
        {
        if (IsCutInProgressOrComplete)
        {
            Debug.LogWarning(
                $"{nameof(EnemyMeshCutter)}: "
                + "このEnemyはMesh分割中または分割済みです。",
                this);

            return false;
        }

        using var pieceMeshesLease = EnemyCutListPool<Mesh>.Get(out var finalPieceMeshes);
        Mesh sourceMesh = null;
        Renderer sourceRenderer = null;
        bool destroySourceMeshAfterCut = false;
        bool hasStartedHidingSource = false;
        bool sourceWasEnabled = false;
        List<Vector4> cutEmissionData = null;
        MaterialPropertyBlock cutProperties = null;
        isCreatingPieces = true;
        try
        {
            if (!ValidateCutRequest(trajectory, out string failureReason))
            {
                LogCutFailure(failureReason);
                return false;
            }

            if (sourcePreparationDeferred)
            {
                PrepareCutSource();
                sourcePreparationDeferred = false;
            }

            if (!TryGetCutSource(out sourceMesh, out sourceRenderer,
                    out Matrix4x4 sourceMeshLocalToWorldMatrix, out destroySourceMeshAfterCut, out failureReason))
            {
                LogCutFailure(failureReason);
                return false;
            }

            using var materialsLease = EnemyCutListPool<Material>.Get(out var pieceMaterials);
            if (!ValidateSourceMeshMaterialLayout(
                    sourceMesh,
                    sourceRenderer,
                    pieceMaterials,
                    out failureReason))
            {
                LogCutFailure(failureReason);
                return false;
            }

            using var tipPositionsLease = EnemyCutListPool<Vector3>.Get(out var localTipPositions);
            using var rootPositionsLease = EnemyCutListPool<Vector3>.Get(out var localRootPositions);
            ConvertTrajectoryToSourceMeshLocalSpace(
                trajectory,
                sourceMeshLocalToWorldMatrix.inverse,
                localTipPositions,
                localRootPositions);

            Matrix4x4 sourceToCutRangeSpace =
                transform.worldToLocalMatrix
                * sourceMeshLocalToWorldMatrix;

            Mesh skinnedSharedMesh = targetSkinnedMeshRenderer != null ? targetSkinnedMeshRenderer.sharedMesh : null;
            if (cutSurfaceMaterial.HasProperty(CutSurfaceEmissionData.BoundaryTextureId) &&
                SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat))
            {
                cutEmissionData = ListPool<Vector4>.Get();
            }
            bool succeeded = cutProcessor.TryCutInto(
                sourceMesh,
                usePrebuiltConnectivity,
                useSinglePiecePerSide,
                localTipPositions,
                localRootPositions,
                cutDirectionSampleCount,
                sourceToCutRangeSpace,
                cutRangeAxis,
                cutRangeMinimumNormalized,
                cutRangeMaximumNormalized,
                cutSurfaceUvScale,
                finalPieceMeshes,
                out failureReason,
                useTriangleBvh,
                skinnedSharedMesh,
                skinnedSharedMesh == skinnedConnectivitySource ? skinnedConnectivityAsset : null,
                useCapFastPath,
                cutEmissionData);

            if (!succeeded)
            {
                LogCutFailure(failureReason);
                return false;
            }

            if (finalPieceMeshes.Count < 2)
            {
                failureReason =
                    "MeshPlaneSplitterの成功後に2個以上の切断Pieceを取得できませんでした。";

                LogCutFailure(failureReason);
                return false;
            }

            if (cutEmissionData != null && cutEmissionData.Count > 0)
            {
                try
                {
                    cutBoundaryTexture = CutSurfaceEmissionData.CreateTexture(cutEmissionData);
                    if (cutBoundaryTexture != null)
                    {
                        cutProperties = cutPropertyBlockPool.Get();
                        CutSurfaceEmissionData.SetBoundaryProperties(cutProperties, cutBoundaryTexture);
                    }
                }
                catch (System.Exception exception) when (EnemyDeathException.IsRecoverable(exception))
                {
                    if (cutProperties != null)
                        cutPropertyBlockPool.Release(cutProperties);
                    cutProperties = null;
                    ReleaseCutBoundaryTexture();
                    Debug.LogException(exception, this);
                }
            }
            // Apply後にパック済みListは不要。Piece有効化の前に次の切断へ再利用できるよう返す。
            if (cutEmissionData != null)
            {
                ListPool<Vector4>.Release(cutEmissionData);
                cutEmissionData = null;
            }

            // 発光生成の例外ログは外部の購読処理を呼び得る。Rendererへ設定する直前に再取得する。
            sourceRenderer.GetSharedMaterials(pieceMaterials);
            pieceMaterials.Add(cutSurfaceMaterial);

            int pieceCount =
                finalPieceMeshes.Count;

            {
            for (int pieceIndex = 0;
                 pieceIndex < pieceCount;
                 pieceIndex++)
            {
                Mesh pieceMesh =
                    finalPieceMeshes[pieceIndex];

                EnemyCutPieceShell piece =
                    GetOrCreatePieceObject(
                        pieceIndex);

                // Configure中に失敗したPieceも後片付けの対象にする。
                pieceObjects.Add(piece.Object);
                ConfigurePieceObject(
                    piece,
                    $"Piece_{pieceIndex:D2}",
                    pieceMesh,
                    pieceMaterials,
                    sourceRenderer,
                    cutProperties: cutProperties);

            }
            }

            sourceWasEnabled = sourceRenderer.enabled;
            hasStartedHidingSource = true;
            sourceRenderer.enabled = false;
            // 表示の確定までは一時ListだけがMeshを所有する。
            runtimePieceMeshes.AddRange(finalPieceMeshes);
            hasCompletedCut = true;

            return true;
        }
        finally
        {
            try
            {
                if (!hasCompletedCut)
                {
                    try
                    {
                        RollbackPieces();
                    }
                    finally
                    {
                        if (hasStartedHidingSource && sourceRenderer != null)
                            sourceRenderer.enabled = sourceWasEnabled;
                        DestroyRuntimeMeshes(finalPieceMeshes);
                        ReleaseCutBoundaryTexture();
                    }
                }
            }
            finally
            {
                isCreatingPieces = false;
                if (cutProperties != null)
                    cutPropertyBlockPool.Release(cutProperties);
                if (cutEmissionData != null)
                    ListPool<Vector4>.Release(cutEmissionData);
                if (destroySourceMeshAfterCut)
                    DestroyRuntimeObject(sourceMesh);
            }
        }

        }
    }

    /// <summary>
    /// 既存の2モデルを切断せず、通常攻撃死亡用の物理Pieceへ切り替える。
    /// </summary>
    /// <remarks>
    /// 元Meshを共有し、Runtime Meshの所有リストへ登録しない。
    /// 生存モデルのColliderや照準用Transformは流用せず、通常切断用のPiece殻を使う。
    /// </remarks>
    public bool TryCreateExistingModelPieces(IReadOnlyList<MeshFilter> sourceModels)
    {
        if (IsCutInProgressOrComplete)
        {
            return false;
        }

        if (sourceModels == null || sourceModels.Count != 2 ||
            sourceModels[0] == null || sourceModels[1] == null ||
            sourceModels[0] == sourceModels[1])
        {
            Debug.LogWarning(
                $"{nameof(EnemyMeshCutter)}: 既存モデル死亡には異なる2つのMeshFilterが必要です。",
                this);
            return false;
        }

        if (LayerMask.NameToLayer("EnemyCutPiece") < 0 ||
            LayerMask.NameToLayer("EnemyCutPieceSensor") < 0)
        {
            Debug.LogWarning(
                $"{nameof(EnemyMeshCutter)}: 死亡Piece用の既存レイヤーが設定されていません。",
                this);
            return false;
        }

        using var sourceRenderersLease = EnemyCutListPool<MeshRenderer>.Get(out var sourceRenderers);
        // 片方だけ表示を切り替えないよう、2モデルとも生成前に検証する。
        for (int i = 0; i < sourceModels.Count; i++)
        {
            MeshFilter source = sourceModels[i];
            MeshRenderer renderer = source.GetComponent<MeshRenderer>();
            if (source.transform == transform || !source.transform.IsChildOf(transform) ||
                !source.gameObject.activeInHierarchy || source.sharedMesh == null ||
                renderer == null || !renderer.enabled)
            {
                Debug.LogWarning(
                    $"{nameof(EnemyMeshCutter)}: '{source.name}' は有効なEnemy配下のMeshFilter / MeshRendererではありません。",
                    this);
                return false;
            }

            Vector3 size = source.sharedMesh.bounds.size;
            if (!float.IsFinite(size.x) || !float.IsFinite(size.y) || !float.IsFinite(size.z) ||
                size.x <= 0f || size.y <= 0f || size.z <= 0f)
            {
                Debug.LogWarning(
                    $"{nameof(EnemyMeshCutter)}: '{source.name}' のMesh Boundsが物理Pieceに使用できません。",
                    this);
                return false;
            }

            sourceRenderers.Add(renderer);
        }

        bool hasStartedHidingSources = false;
        isCreatingPieces = true;
        try
        {
            using var materialsLease = EnemyCutListPool<Material>.Get(out var materials);
            for (int i = 0; i < sourceModels.Count; i++)
            {
                MeshRenderer sourceRenderer = sourceRenderers[i];
                EnemyCutPieceShell piece = GetOrCreatePieceObject(i);
                pieceObjects.Add(piece.Object);

                // sharedMeshの所有権は元モデルに残す。
                Mesh mesh = sourceModels[i].sharedMesh;
                sourceRenderer.GetSharedMaterials(materials);
                ConfigurePieceObject(piece, $"Existing_{i:D2}", mesh, materials, sourceRenderer, true);
            }

            hasStartedHidingSources = true;
            foreach (MeshRenderer sourceRenderer in sourceRenderers)
                sourceRenderer.enabled = false;

            hasCompletedCut = true;
            return true;
        }
        finally
        {
            try
            {
                if (!hasCompletedCut)
                {
                    try
                    {
                        RollbackPieces();
                    }
                    finally
                    {
                        if (hasStartedHidingSources)
                        {
                            foreach (MeshRenderer sourceRenderer in sourceRenderers)
                            {
                                if (sourceRenderer != null)
                                    sourceRenderer.enabled = true;
                            }
                        }
                    }
                }
            }
            finally
            {
                isCreatingPieces = false;
            }
        }
    }

    /// <summary>
    /// 通常攻撃死亡で生成された全Pieceを取得する。
    /// </summary>
    /// <param name="destination">
    /// 呼び出し側が所有する格納先。呼び出し時に内容をクリアしてから現在有効な切断片を追加する。
    /// </param>
    /// <returns>
    /// Mesh分割済みで、1つ以上の切断片が存在する場合はtrue。
    /// </returns>
    public bool TryGetCutPieceTransforms(
        List<Transform> destination)
    {
        if (destination == null)
        {
            Debug.LogWarning(
                $"{nameof(EnemyMeshCutter)}: "
                + "切断片の格納先Listがnullです。",
                this);

            return false;
        }

        destination.Clear();

        if (!hasCompletedCut)
        {
            return false;
        }

        for (int i = 0;
             i < pieceObjects.Count;
             i++)
        {
            GameObject pieceObject =
                pieceObjects[i];

            if (pieceObject != null)
            {
                destination.Add(
                    pieceObject.transform);
            }
        }

        return destination.Count > 0;
    }

    /// <summary>
    /// 切断要求に必要な設定と入力を検証する。
    /// </summary>
    private bool ValidateCutRequest(
        IReadOnlyList<ChainsawBladeTrajectorySample> trajectory,
        out string failureReason)
    {
        bool hasSkinnedMeshTarget =
            targetSkinnedMeshRenderer != null;

        bool hasMeshFilterTarget =
            targetMeshFilter != null;

        if (!hasSkinnedMeshTarget &&
            !hasMeshFilterTarget)
        {
            failureReason =
                "切断対象が設定されていません。"
                + "Target Skinned Mesh Rendererまたは"
                + "Target Mesh Filterのどちらかを設定してください。";

            return false;
        }

        if (hasSkinnedMeshTarget &&
            hasMeshFilterTarget)
        {
            failureReason =
                "Target Skinned Mesh Rendererと"
                + "Target Mesh Filterの両方が設定されています。"
                + "切断対象はどちらか一方だけ設定してください。";

            return false;
        }

        if (hasSkinnedMeshTarget)
        {
            if (targetSkinnedMeshRenderer.sharedMesh == null)
            {
                failureReason =
                    "Target Skinned Mesh Rendererに"
                    + "sharedMeshがありません。";

                return false;
            }
        }
        else
        {
            if (targetMeshFilter.sharedMesh == null)
            {
                failureReason =
                    "Target Mesh FilterにsharedMeshがありません。";

                return false;
            }

            MeshRenderer targetMeshRenderer =
                targetMeshFilter.GetComponent<MeshRenderer>();

            if (targetMeshRenderer == null)
            {
                failureReason =
                    "Target Mesh Filterと同じGameObjectに"
                    + "MeshRendererがありません。";

                return false;
            }

            if (!targetMeshFilter.sharedMesh.isReadable)
            {
                failureReason =
                    "Target Mesh FilterのMeshが読み取り不可です。"
                    + "Mesh切断では頂点・Triangle情報を読み取るため、"
                    + "Model Import Settingsの"
                    + "Read/Write Enabledを有効にしてください。";

                return false;
            }
        }

        if (cutRangeMinimumNormalized < 0.0f ||
            cutRangeMinimumNormalized > 1.0f ||
            cutRangeMaximumNormalized < 0.0f ||
            cutRangeMaximumNormalized > 1.0f)
        {
            failureReason =
                "切断位置有効範囲は0～1の範囲で設定してください。";

            return false;
        }

        if (cutRangeMinimumNormalized >=
            cutRangeMaximumNormalized)
        {
            failureReason =
                "Cut Range MinimumはCut Range Maximumより小さい値にしてください。";

            return false;
        }

        if (cutSurfaceMaterial == null)
        {
            failureReason =
                "Cut Surface Materialが設定されていません。";

            return false;
        }

        if (trajectory == null)
        {
            failureReason =
                "ChainsawAttackTrajectoryがnullです。";

            return false;
        }

        if (trajectory.Count < 2)
        {
            failureReason =
                "Mesh切断には2サンプル以上の"
                + "チェンソー軌跡が必要です。";

            return false;
        }

        failureReason = null;
        return true;
    }

    /// <summary>
    /// 現在設定されている切断対象から、
    /// ChainsawMeshCutProcessorへ渡すMeshとRendererを取得する。
    /// </summary>
    /// <remarks>
    /// SkinnedMeshRendererの場合は現在姿勢をRuntime MeshへBakeする。
    /// MeshFilterの場合はsharedMeshを読み取り専用の入力として使用する。
    /// </remarks>
    private bool TryGetCutSource(
        out Mesh sourceMesh,
        out Renderer sourceRenderer,
        out Matrix4x4 sourceMeshLocalToWorldMatrix,
        out bool destroySourceMeshAfterCut,
        out string failureReason)
    {
        sourceMesh = null;
        sourceRenderer = null;
        sourceMeshLocalToWorldMatrix = Matrix4x4.identity;
        destroySourceMeshAfterCut = false;

        if (targetSkinnedMeshRenderer != null)
        {
            // BakeMesh自体が例外を出しても、呼び出し側のfinallyが一時Meshを破棄する。
            sourceMesh = new Mesh();
            destroySourceMeshAfterCut = true;
            sourceMesh.name = $"{targetSkinnedMeshRenderer.name}_DeathBake";

            // useScale=falseではRendererのTransform Scaleが頂点へ反映される。
            // Scaleを含まない位置・回転だけの行列をMesh LocalToWorldとして使用し、
            // 軌跡・Cut Range・Piece表示を同じScale焼き込み済み座標へ統一する。
            targetSkinnedMeshRenderer.BakeMesh(
                sourceMesh,
                false);

            sourceMesh.RecalculateBounds();

            sourceRenderer = targetSkinnedMeshRenderer;
            sourceMeshLocalToWorldMatrix =
                CreateScaleBakedMeshLocalToWorldMatrix(
                    targetSkinnedMeshRenderer.transform);

            failureReason = null;
            return true;
        }

        if (targetMeshFilter != null)
        {
            MeshRenderer meshRenderer =
                targetMeshFilter.GetComponent<MeshRenderer>();

            if (meshRenderer == null)
            {
                failureReason =
                    "Target Mesh Filterと同じGameObjectに"
                    + "MeshRendererがありません。";

                return false;
            }

            sourceMesh =
                targetMeshFilter.sharedMesh;

            sourceRenderer =
                meshRenderer;

            sourceMeshLocalToWorldMatrix =
                meshRenderer.transform.localToWorldMatrix;

            // sharedMeshはProject AssetまたはUnityが管理するMeshなので、
            // このEnemyMeshCutterからDestroyしてはいけない。
            destroySourceMeshAfterCut = false;

            failureReason = null;
            return true;
        }

        failureReason =
            "切断対象からMeshを取得できませんでした。";

        return false;

    }

    /// <summary>
    /// BakeMesh(false)でScaleが頂点へ反映されたMeshをWorldへ戻す行列を作る。
    /// BakeMeshが補正するRendererの位置・回転だけを再適用し、Scaleは重ねない。
    /// </summary>
    private static Matrix4x4 CreateScaleBakedMeshLocalToWorldMatrix(
        Transform rendererTransform)
    {
        return Matrix4x4.TRS(
            rendererTransform.position,
            rendererTransform.rotation,
            Vector3.one);
    }

    /// <summary>
    /// 元MeshのSubMesh数とRendererのMaterial数が一致しているか確認する。
    /// </summary>
    private bool ValidateSourceMeshMaterialLayout(
        Mesh sourceMesh,
        Renderer sourceRenderer,
        List<Material> sourceMaterials,
        out string failureReason)
    {
        if (sourceMesh == null)
        {
            failureReason =
                "切断対象Meshがnullです。";

            return false;
        }

        if (sourceRenderer == null)
        {
            failureReason =
                "切断対象Rendererがnullです。";

            return false;
        }

        sourceRenderer.GetSharedMaterials(sourceMaterials);

        if (sourceMaterials.Count == 0)
        {
            failureReason =
                "切断対象RendererにMaterialがありません。";

            return false;
        }

        if (sourceMaterials.Count !=
            sourceMesh.subMeshCount)
        {
            failureReason =
                "元Material数とMeshのSubMesh数が"
                + "一致していません。"
                + "切断後のMaterial対応を安全に"
                + "維持できないため処理を中止します。";

            return false;
        }

        failureReason = null;
        return true;
    }

    /// <summary>
    /// World座標で記録されたチェンソー軌跡を、
    /// Processorへ渡すSource MeshのLocal座標へ変換する。
    /// </summary>
    private static void ConvertTrajectoryToSourceMeshLocalSpace(
        IReadOnlyList<ChainsawBladeTrajectorySample> trajectory,
        Matrix4x4 worldToSourceMeshLocalMatrix,
        List<Vector3> localTipPositions,
        List<Vector3> localRootPositions)
    {
        int sampleCount = trajectory.Count;
        if (localTipPositions.Capacity < sampleCount)
            localTipPositions.Capacity = sampleCount;
        if (localRootPositions.Capacity < sampleCount)
            localRootPositions.Capacity = sampleCount;

        for (int i = 0; i < sampleCount; i++)
        {
            ChainsawBladeTrajectorySample sample =
                trajectory[i];

            localTipPositions.Add(
                worldToSourceMeshLocalMatrix.MultiplyPoint3x4(
                    sample.TipPosition));

            localRootPositions.Add(
                worldToSourceMeshLocalMatrix.MultiplyPoint3x4(
                    sample.RootPosition));
        }

    }

    /// <summary>
    /// 死亡前に通常攻撃Piece用GameObjectと必要Componentだけを生成する。
    /// </summary>
    private void PreGeneratePieceObjects()
    {
        int resolvedCount =
            Mathf.Max(
                0,
                preGeneratedPieceCount);

        for (int pieceIndex = 0;
             pieceIndex < resolvedCount;
             pieceIndex++)
        {
            EnemyCutPieceShell piece =
                CreatePieceShell(
                    $"{name}_PreGeneratedCutPiece_{pieceIndex:D2}");

            preGeneratedPieceObjects.Add(
                piece);
        }
    }

    /// <summary>
    /// 事前生成範囲内なら既存の殻を返し、不足時だけ死亡フレームで追加生成する。
    /// </summary>
    private EnemyCutPieceShell GetOrCreatePieceObject(
        int pieceIndex)
    {
        if (pieceIndex < preGeneratedPieceObjects.Count)
        {
            EnemyCutPieceShell piece = preGeneratedPieceObjects[pieceIndex];
            if (!piece.TryResolveComponents(requiresBoxCollider: true))
            {
                GameObject unusablePiece = piece.Object;
                piece = CreatePieceShell($"{name}_FallbackCutPiece_{pieceIndex:D2}");
                DestroyRuntimeObject(unusablePiece);
            }
            preGeneratedPieceObjects[pieceIndex] = piece;
            return piece;
        }

        return CreatePieceShell(
            $"{name}_FallbackCutPiece_{pieceIndex:D2}");
    }

    /// <summary>
    /// Meshを持たない通常攻撃Piece用の殻を作る。
    /// </summary>
    /// <remarks>
    /// GameObjectを先に非アクティブ化してからCollider/Rigidbodyを追加し、
    /// 使用前の殻がPhysicsシミュレーションへ参加しないようにする。
    /// </remarks>
    private EnemyCutPieceShell CreatePieceShell(
        string objectName)
    {
        var pieceObject = new GameObject(objectName);
        try
        {
            pieceObject.SetActive(false);
            pieceObject.transform.SetParent(transform, false);
            MeshFilter meshFilter = pieceObject.AddComponent<MeshFilter>();
            MeshRenderer meshRenderer = pieceObject.AddComponent<MeshRenderer>();

            // 死亡時のAddComponentを避けるため、両方のCollider候補を用意する。
            CapsuleCollider capsuleCollider = pieceObject.AddComponent<CapsuleCollider>();
            BoxCollider boxCollider = pieceObject.AddComponent<BoxCollider>();
            capsuleCollider.enabled = false;
            boxCollider.enabled = false;

            Rigidbody rigidbody = pieceObject.AddComponent<Rigidbody>();
            EnemyCutPiecePlayerPushReaction.CreateForPiece(pieceObject, out var pushReaction);
            return new EnemyCutPieceShell(pieceObject, meshFilter, meshRenderer,
                capsuleCollider, rigidbody, pushReaction, boxCollider);
        }
        catch
        {
            // まだ呼び出し側のPieceリストへ登録されていない。
            DestroyRuntimeObject(pieceObject);
            throw;
        }
    }

    /// <summary>
    /// 事前生成済み、または不足時に追加生成した殻へ死亡時固有のPiece設定を適用する。
    /// </summary>
    private void ConfigurePieceObject(
        EnemyCutPieceShell piece,
        string suffix,
        Mesh mesh,
        List<Material> materials,
        Renderer sourceRenderer,
        bool detachFromSourceHierarchy = false,
        MaterialPropertyBlock cutProperties = null)
    {
        GameObject pieceObject = piece.Object;
        pieceObject.name =
            $"{sourceRenderer.name}_Cut_{suffix}";

        Transform pieceTransform =
            pieceObject.transform;

        if (sourceRenderer is SkinnedMeshRenderer)
        {
            Transform sourceTransform =
                sourceRenderer.transform;

            Transform sourceParent =
                sourceTransform.parent;
            if (sourceParent == null || (sourceParent != transform && !sourceParent.IsChildOf(transform)))
                sourceParent = transform;

            // BakeMesh(false)の頂点にはRendererのTransform Scaleが既に含まれる。
            // まずScale 1のWorld Transformへ置き、元の親へworldPositionStays=trueで
            // 戻すことで、親Scaleを再適用せず既存の親子関係も維持する。
            pieceTransform.SetParent(
                null,
                false);

            pieceTransform.SetPositionAndRotation(
                sourceTransform.position,
                sourceTransform.rotation);

            pieceTransform.localScale =
                Vector3.one;

            pieceTransform.SetParent(
                sourceParent,
                true);
        }
        else
        {
            // MeshFilter経路ではMeshへRenderer ScaleをBakeしていないため、
            // 従来どおり元Rendererの子として同じTransformを継承する。
            pieceTransform.SetParent(
                sourceRenderer.transform,
                false);

            pieceTransform.localPosition =
                Vector3.zero;

            pieceTransform.localRotation =
                Quaternion.identity;

            pieceTransform.localScale =
                Vector3.one;
        }

        if (detachFromSourceHierarchy)
        {
            // 砲台の照準回転やVisualRootの変形に追従させない。
            // 死亡完了時に本体と一緒に破棄できるようEnemy直下に残す。
            pieceTransform.SetParent(transform, true);
        }

        piece.MeshFilter.sharedMesh =
            mesh;

        MeshRenderer meshRenderer = piece.MeshRenderer;

        CopyRendererSettings(
            sourceRenderer,
            meshRenderer);

        meshRenderer.SetSharedMaterials(materials);

        if (cutProperties != null && mesh.GetIndexCount(materials.Count - 1) > 0)
            meshRenderer.SetPropertyBlock(cutProperties, materials.Count - 1);

        Bounds meshBounds =
            mesh.bounds;

        // 元Rendererの原点ではなく各分割片のBounds中心を維持して拡大する。
        // ベイク済みScale補正や親Transformの設定を済ませた後、物理形状の確定前に適用する。
        float scaleMultiplier = Mathf.Max(0.01f, pieceScaleMultiplier);
        Vector3 pieceWorldCenter = pieceTransform.TransformPoint(meshBounds.center);
        pieceTransform.localScale *= scaleMultiplier;
        pieceTransform.position +=
            pieceWorldCenter - pieceTransform.TransformPoint(meshBounds.center);

        CapsuleCollider capsuleCollider = piece.CapsuleCollider;
        BoxCollider boxCollider = piece.BoxCollider;

        // 分割片ごとにBoundsの縦横比を判定する。
        // 無効な方を物理判定へ参加させず、Rigidbodyの慣性計算前に形状を確定する。
        capsuleCollider.enabled = false;
        boxCollider.enabled = false;

        Collider pieceCollider;

        if (TryConfigureCapsuleColliderFromBounds(
                capsuleCollider,
                meshBounds))
        {
            pieceCollider = capsuleCollider;
        }
        else
        {
            // Mesh.boundsとBoxColliderは同じローカル空間を使う。
            boxCollider.center = meshBounds.center;
            boxCollider.size = meshBounds.size;
            pieceCollider = boxCollider;
        }

        pieceCollider.isTrigger = false;
        pieceCollider.enabled = true;

        Rigidbody pieceRigidbody = piece.Rigidbody;

        // 分割片の移動はTransformで上書きせず、
        // 重力とCollider接触を含めてUnity Physicsへ任せる。
        pieceRigidbody.useGravity =
            true;

        pieceRigidbody.isKinematic =
            false;

        // 再利用したPieceに以前の押し出し・回転速度を残さない。
        // この後の死亡演出が今回の吹き飛ばし初速度を付与する。
        pieceRigidbody.linearVelocity = Vector3.zero;
        pieceRigidbody.angularVelocity = Vector3.zero;

        // 疑似体積は分割片生成時に1回だけ計算する。
        // Massを慣性テンソル再計算より先に設定することで、
        // サイズとMassの両方を反映した回転しにくさをUnity Physicsへ引き継ぐ。
        pieceRigidbody.mass =
            CalculatePieceMass(
                meshBounds);

        // 分割後Pieceはゲームプレイ上の奥行き移動だけを固定する。
        // 回転は制限せず、床・壁との衝突で倒れる、傾く、転がる挙動をUnity Physicsへ任せる。
        // EnemyCutPieceBurstで設定する初期回転にも、床・壁との衝突が反映される。
        pieceRigidbody.constraints =
            RigidbodyConstraints.FreezePositionZ;

        // 以前は回転Constraintを慣性空間へ合わせるため慣性テンソルを手動固定していた。
        // 回転をPhysicsへ解放したため、Collider形状に基づくUnityの自動計算へ戻す。
        pieceRigidbody.automaticInertiaTensor =
            true;

        pieceRigidbody.ResetInertiaTensor();

        playerReference.TryGetPlayerTransform(out Transform playerRoot);
        piece.PushReaction.Configure(
            pieceRigidbody,
            pieceCollider,
            playerRoot,
            playerPushReactionDistance,
            playerPushSpeedMultiplier,
            playerPushMaximumSpeed,
            playerPushMaximumVelocityChangePerStep,
            playerPushMinimumSideOverlapRatio,
            playerPushRollingLeverArmRatio,
            playerPushInitialDelay);

        // 本体とSensorのレイヤーを確定してから物理シミュレーションへ参加させる。
        pieceObject.SetActive(
            true);

    }

    /// <summary>
    /// 分割MeshのローカルBoundsを疑似体積として扱い、切断片のMassを決定する。
    /// </summary>
    /// <remarks>
    /// 正確なMesh体積計算は行わず、Boundsの各辺長の積だけを使用する。
    /// この値は切断片生成時に1回だけ計算し、毎フレーム更新しない。
    /// </remarks>
    private float CalculatePieceMass(
        Bounds meshBounds)
    {
        Vector3 boundsSize =
            meshBounds.size;

        float approximateVolume =
            boundsSize.x *
            boundsSize.y *
            boundsSize.z;

        float resolvedMinimumMass =
            Mathf.Max(
                0.0001f,
                minimumPieceMass);

        float resolvedMaximumMass =
            Mathf.Max(
                resolvedMinimumMass,
                maximumPieceMass);

        float calculatedMass =
            approximateVolume *
            Mathf.Max(
                0f,
                densityScale);

        return Mathf.Clamp(
            calculatedMass,
            resolvedMinimumMass,
            resolvedMaximumMass);
    }

    /// <summary>
    /// 分割メッシュが十分細長い場合だけ、ローカルBoundsをCapsuleColliderで近似する。
    /// </summary>
    /// <remarks>
    /// 最長軸をカプセルの長辺にする。全高が直径に近いと球形になるため、
    /// 最長辺と残りの最大辺の比率が設定値未満ならBoxColliderへ切り替える。
    /// </remarks>
    private bool TryConfigureCapsuleColliderFromBounds(
        CapsuleCollider capsuleCollider,
        Bounds meshBounds)
    {
        Vector3 size =
            meshBounds.size;

        int direction =
            GetLongestBoundsAxis(size);

        float height;
        float transverseSizeA;
        float transverseSizeB;

        switch (direction)
        {
            case 0:
                height = size.x;
                transverseSizeA = size.y;
                transverseSizeB = size.z;
                break;

            case 1:
                height = size.y;
                transverseSizeA = size.x;
                transverseSizeB = size.z;
                break;

            default:
                height = size.z;
                transverseSizeA = size.x;
                transverseSizeB = size.y;
                break;
        }

        float diameter =
            Mathf.Max(transverseSizeA, transverseSizeB);

        if (diameter <= 0f ||
            height < diameter * Mathf.Max(1.1f, minimumCapsuleAspectRatio))
        {
            return false;
        }

        float radius = diameter * 0.5f;

        capsuleCollider.center =
            meshBounds.center;

        capsuleCollider.direction =
            direction;

        capsuleCollider.radius =
            radius;

        // ここに到達する時点で全高が直径の指定倍率以上ある。
        capsuleCollider.height = height;

        return true;
    }

    private static int GetLongestBoundsAxis(
        Vector3 size)
    {
        if (size.x >= size.y &&
            size.x >= size.z)
        {
            return 0;
        }

        if (size.y >= size.z)
        {
            return 1;
        }

        return 2;
    }

    /// <summary>
    /// 元Rendererから切断後Rendererへ、
    /// 表示に必要な共通設定をコピーする。
    /// </summary>
    private static void CopyRendererSettings(
        Renderer source,
        MeshRenderer destination)
    {
        destination.shadowCastingMode =
            source.shadowCastingMode;

        destination.receiveShadows =
            source.receiveShadows;

        destination.lightProbeUsage =
            source.lightProbeUsage;

        destination.reflectionProbeUsage =
            source.reflectionProbeUsage;

        destination.probeAnchor =
            source.probeAnchor;

        destination.sortingLayerID =
            source.sortingLayerID;

        destination.sortingOrder =
            source.sortingOrder;
    }

    private static string BuildMeshSummary(
        Mesh mesh)
    {
        if (mesh == null)
        {
            return "Mesh=null";
        }

        long triangleCount = 0;

        for (int subMeshIndex = 0;
             subMeshIndex < mesh.subMeshCount;
             subMeshIndex++)
        {
            if (mesh.GetTopology(subMeshIndex) !=
                MeshTopology.Triangles)
            {
                continue;
            }

            triangleCount +=
                mesh.GetIndexCount(subMeshIndex) / 3;
        }

        Bounds bounds =
            mesh.bounds;

        return
            $"Mesh='{mesh.name}', Vertices={mesh.vertexCount}, " +
            $"Triangles={triangleCount}, SubMeshes={mesh.subMeshCount}, " +
            $"Readable={mesh.isReadable}, " +
            $"BoundsCenter={FormatVector3(bounds.center)}, " +
            $"BoundsSize={FormatVector3(bounds.size)}";
    }

    private static string FormatVector3(
        Vector3 value)
    {
        return
            $"({value.x:F4}, {value.y:F4}, {value.z:F4})";
    }

    /// <summary>
    /// Mesh切断失敗理由をConsoleへ出力する。
    /// </summary>
    private void LogCutFailure(
        string failureReason)
    {
        Debug.LogWarning(
            $"{nameof(EnemyMeshCutter)}: "
            + "Mesh分割に失敗しました。"
            + $" 理由: {failureReason}",
            this);
    }

    private void OnDestroy()
    {
        ReleaseCutBoundaryTexture();
        DestroyRuntimeMeshes(
            runtimePieceMeshes);

        runtimePieceMeshes.Clear();
        pieceObjects.Clear();
        preGeneratedPieceObjects.Clear();
    }

    private void RollbackPieces()
    {
        for (int i = 0; i < pieceObjects.Count; i++)
        {
            GameObject pieceObject = pieceObjects[i];
            if (pieceObject == null)
                continue;

            // Destroyがフレーム末まで遅れても、代替Pieceと同時に描画・衝突しないようにする。
            pieceObject.SetActive(false);
            if (i >= preGeneratedPieceObjects.Count || preGeneratedPieceObjects[i].Object != pieceObject)
            {
                DestroyRuntimeObject(pieceObject);
                continue;
            }

            EnemyCutPieceShell piece = preGeneratedPieceObjects[i];
            if (piece.MeshRenderer != null)
            {
                if (cutBoundaryTexture != null)
                {
                    int materialCount = piece.MeshRenderer.sharedMaterials.Length;
                    for (int slot = 0; slot < materialCount; slot++)
                        piece.MeshRenderer.SetPropertyBlock(null, slot);
                }
                piece.MeshRenderer.sharedMaterials = System.Array.Empty<Material>();
            }
            if (piece.MeshFilter != null)
                piece.MeshFilter.sharedMesh = null;
            if (piece.CapsuleCollider != null)
                piece.CapsuleCollider.enabled = false;
            if (piece.BoxCollider != null)
                piece.BoxCollider.enabled = false;
            pieceObject.transform.SetParent(transform, false);
        }
        pieceObjects.Clear();
    }

    private void ReleaseCutBoundaryTexture()
    {
        if (cutBoundaryTexture == null)
            return;
        if (Application.isPlaying)
            Destroy(cutBoundaryTexture);
        else
            DestroyImmediate(cutBoundaryTexture);
        cutBoundaryTexture = null;
    }

    private static void DestroyRuntimeMeshes(
        IReadOnlyList<Mesh> meshes)
    {
        if (meshes == null)
        {
            return;
        }

        for (int i = 0;
             i < meshes.Count;
             i++)
        {
            DestroyRuntimeObject(
                meshes[i]);
        }
    }

    /// <summary>
    /// EnemyMeshCutterが所有する実行時オブジェクトを破棄する。
    /// </summary>
    private static void DestroyRuntimeObject(
        UnityEngine.Object runtimeObject)
    {
        if (runtimeObject == null)
        {
            return;
        }

        if (Application.isPlaying)
        {
            Destroy(runtimeObject);
        }
        else
        {
            DestroyImmediate(runtimeObject);
        }
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        pieceScaleMultiplier = Mathf.Max(0.01f, pieceScaleMultiplier);

        minimumCapsuleAspectRatio =
            Mathf.Max(
                1.1f,
                minimumCapsuleAspectRatio);

        preGeneratedPieceCount =
            Mathf.Max(
                0,
                preGeneratedPieceCount);

        cutDirectionSampleCount =
            Mathf.Max(
                2,
                cutDirectionSampleCount);

        cutRangeMinimumNormalized =
            Mathf.Clamp01(
                cutRangeMinimumNormalized);

        cutRangeMaximumNormalized =
            Mathf.Clamp01(
                cutRangeMaximumNormalized);

        if (cutRangeMinimumNormalized >=
            cutRangeMaximumNormalized)
        {
            const float minimumNormalizedRangeWidth = 0.01f;

            if (cutRangeMinimumNormalized >= 1.0f)
            {
                cutRangeMinimumNormalized =
                    1.0f - minimumNormalizedRangeWidth;
            }

            cutRangeMaximumNormalized =
                Mathf.Min(
                    1.0f,
                    cutRangeMinimumNormalized
                    + minimumNormalizedRangeWidth);
        }

        cutSurfaceUvScale =
            Mathf.Max(
                0.0001f,
                cutSurfaceUvScale);

        densityScale =
            Mathf.Max(
                0f,
                densityScale);

        minimumPieceMass =
            Mathf.Max(
                0.0001f,
                minimumPieceMass);

        maximumPieceMass =
            Mathf.Max(
                minimumPieceMass,
                maximumPieceMass);

        playerPushReactionDistance = Mathf.Max(0f, playerPushReactionDistance);
        playerPushSpeedMultiplier = Mathf.Max(0f, playerPushSpeedMultiplier);
        playerPushMaximumSpeed = Mathf.Max(0f, playerPushMaximumSpeed);
        playerPushMaximumVelocityChangePerStep = Mathf.Max(0f, playerPushMaximumVelocityChangePerStep);
        playerPushMinimumSideOverlapRatio = Mathf.Clamp01(playerPushMinimumSideOverlapRatio);
        playerPushRollingLeverArmRatio = Mathf.Clamp(playerPushRollingLeverArmRatio, 0f, 0.5f);
        playerPushInitialDelay = Mathf.Max(0f, playerPushInitialDelay);
    }
#endif

    private void OnDrawGizmosSelected()
    {
        // Scene View再描画ごとのBakeMeshを避けるため、表示OFFなら最初に終了する。
        if (!showCutRangeGizmo)
        {
            return;
        }

        if (!TryGetPreviewBounds(
                out Bounds sourceBounds,
                out string previewFailureReason))
        {
#if UNITY_EDITOR
            if (ShouldRunDiagnostics)
            {
                LogGizmoDiagnosticWarning(
                    "Gizmo-02 PreviewBounds",
                    "切断対象MeshのPreview Bounds取得で停止しました。 " +
                    previewFailureReason);
            }
#endif
            return;
        }

        if (!ChainsawMeshCutProcessor.TryCalculateCutRangeBounds(
                sourceBounds,
                cutRangeAxis,
                cutRangeMinimumNormalized,
                cutRangeMaximumNormalized,
                out Bounds cutRangeBounds))
        {
#if UNITY_EDITOR
            if (ShouldRunDiagnostics)
            {
                LogGizmoDiagnosticWarning(
                    "Gizmo-03 CutRangeBounds",
                    BuildCutRangeBoundsFailureReason(
                        sourceBounds));
            }
#endif
            return;
        }

        Matrix4x4 previousMatrix =
            Gizmos.matrix;

        Color previousColor =
            Gizmos.color;

        // Cut Range AxisはEnemyMeshCutterが付いている本体のローカル軸。
        // SkinnedMeshRenderer子階層のFBX回転に引きずられないよう、
        // Gizmoも同じ基準空間で描画する。
        Gizmos.matrix =
            transform.localToWorldMatrix;

        Gizmos.color =
            new Color(
                1.0f,
                0.0f,
                0.0f,
                0.18f);

        Gizmos.DrawCube(
            cutRangeBounds.center,
            cutRangeBounds.size);

        Gizmos.color =
            new Color(
                1.0f,
                0.0f,
                0.0f,
                1.0f);

        Gizmos.DrawWireCube(
            cutRangeBounds.center,
            cutRangeBounds.size);

        Gizmos.matrix =
            previousMatrix;

        Gizmos.color =
            previousColor;

    }

    /// <summary>
    /// Sceneビューで最終切断境界の許可範囲を表示するため、
    /// 切断対象Meshの現在形状をEnemyMeshCutterローカル空間のBoundsへ変換する。
    /// </summary>
    private bool TryGetPreviewBounds(
        out Bounds sourceBounds,
        out string failureReason)
    {
        if (targetMeshFilter != null)
        {
            if (targetMeshFilter.sharedMesh == null)
            {
                sourceBounds = default;
                failureReason =
                    "Target Mesh Filterは設定されていますがsharedMesh=nullです。";
                return false;
            }

            return TryCalculateBoundsInCutRangeSpace(
                targetMeshFilter.sharedMesh,
                targetMeshFilter.transform.localToWorldMatrix,
                targetMeshFilter.transform,
                out sourceBounds,
                out failureReason);
        }

        if (targetSkinnedMeshRenderer != null)
        {
            if (targetSkinnedMeshRenderer.sharedMesh == null)
            {
                sourceBounds = default;
                failureReason =
                    "Target Skinned Mesh Rendererは設定されていますがsharedMesh=nullです。";
                return false;
            }

            var previewMesh = new Mesh
            {
                name =
                    $"{targetSkinnedMeshRenderer.name}_CutRangePreview",
                hideFlags = HideFlags.HideAndDontSave
            };

            try
            {
                // Runtime切断と同じScale補償条件でBakeする。
                // 切断片生成時とPreviewで座標系を一致させたうえで、
                // EnemyMeshCutterローカル空間へ変換してBoundsを求める。
                targetSkinnedMeshRenderer.BakeMesh(
                    previewMesh,
                    false);

                previewMesh.RecalculateBounds();

                bool succeeded =
                    TryCalculateBoundsInCutRangeSpace(
                        previewMesh,
                        CreateScaleBakedMeshLocalToWorldMatrix(
                            targetSkinnedMeshRenderer.transform),
                        targetSkinnedMeshRenderer.transform,
                        out sourceBounds,
                        out failureReason);

                return succeeded;
            }
            catch (System.Exception exception)
            {
                sourceBounds = default;
                failureReason =
                    "SkinnedMeshRenderer.BakeMeshまたはPreview Bounds計算中に例外が発生しました。 " +
                    $"{exception.GetType().Name}: {exception.Message}";

#if UNITY_EDITOR
                if (ShouldRunDiagnostics)
                {
                    LogGizmoDiagnosticWarning(
                        "Gizmo-02B BakeMesh",
                        failureReason + "\n" + exception.StackTrace);
                }
#endif
                return false;
            }
            finally
            {
                DestroyRuntimeObject(
                    previewMesh);
            }
        }

        sourceBounds = default;
        failureReason =
            "Target Mesh Filter / Target Skinned Mesh Rendererのどちらも設定されていません。";
        return false;
    }

    /// <summary>
    /// sourceTransformローカルのMesh頂点をEnemyMeshCutterローカル空間へ変換し、
    /// Cut Range表示・判定に使用するBoundsを求める。
    /// </summary>
    private bool TryCalculateBoundsInCutRangeSpace(
        Mesh mesh,
        Matrix4x4 sourceMeshLocalToWorldMatrix,
        Transform sourceTransform,
        out Bounds bounds,
        out string failureReason)
    {
        bounds = default;

        if (mesh == null)
        {
            failureReason =
                "Bounds計算対象Meshがnullです。";
            return false;
        }

        if (sourceTransform == null)
        {
            failureReason =
                "Bounds計算対象のsourceTransformがnullです。";
            return false;
        }

        if (!mesh.isReadable)
        {
            failureReason =
                $"Mesh '{mesh.name}' が読み取り不可です。 " +
                "頂点配列を取得できないためPreview Boundsを計算できません。";
            return false;
        }

        if (mesh.vertexCount == 0)
        {
            failureReason =
                $"Mesh '{mesh.name}' のvertexCount=0です。";
            return false;
        }

        Matrix4x4 sourceToCutRangeSpace =
            transform.worldToLocalMatrix
            * sourceMeshLocalToWorldMatrix;

        if (!ChainsawMeshCutProcessor.TryCalculateMeshBoundsInSpace(
                mesh,
                sourceToCutRangeSpace,
                out bounds))
        {
            failureReason =
                "ChainsawMeshCutProcessor.TryCalculateMeshBoundsInSpace=falseでした。 " +
                "Meshには頂点が存在するため、変換後頂点にNaN / Infinityが含まれる可能性があります。 " +
                $"Mesh={BuildMeshSummary(mesh)}, " +
                $"MatrixDeterminant={sourceToCutRangeSpace.determinant:F8}";
            return false;
        }

        if (!IsFinite(bounds.center) ||
            !IsFinite(bounds.size))
        {
            failureReason =
                "計算後BoundsにNaN / Infinityが含まれています。 " +
                $"Center={FormatVector3(bounds.center)}, Size={FormatVector3(bounds.size)}";
            return false;
        }

        failureReason = null;
        return true;
    }

    private string BuildCutRangeBoundsFailureReason(
        Bounds sourceBounds)
    {
        if (cutRangeMinimumNormalized < 0.0f ||
            cutRangeMinimumNormalized > 1.0f ||
            cutRangeMaximumNormalized < 0.0f ||
            cutRangeMaximumNormalized > 1.0f)
        {
            return
                "Cut Range正規化値が0～1の範囲外です。 " +
                $"Minimum={cutRangeMinimumNormalized:F4}, " +
                $"Maximum={cutRangeMaximumNormalized:F4}";
        }

        if (cutRangeMinimumNormalized >=
            cutRangeMaximumNormalized)
        {
            return
                "Cut Range Minimum >= Maximumのため計算できません。 " +
                $"Minimum={cutRangeMinimumNormalized:F4}, " +
                $"Maximum={cutRangeMaximumNormalized:F4}";
        }

        float axisMinimum =
            GetAxisValueForDiagnostic(
                sourceBounds.min,
                cutRangeAxis);

        float axisMaximum =
            GetAxisValueForDiagnostic(
                sourceBounds.max,
                cutRangeAxis);

        if (axisMaximum <= axisMinimum)
        {
            return
                "Source BoundsのCut Range軸方向に有効な幅がありません。 " +
                $"Axis={cutRangeAxis}, " +
                $"AxisMinimum={axisMinimum:F6}, " +
                $"AxisMaximum={axisMaximum:F6}, " +
                $"BoundsCenter={FormatVector3(sourceBounds.center)}, " +
                $"BoundsSize={FormatVector3(sourceBounds.size)}";
        }

        return
            "TryCalculateCutRangeBounds=falseでしたが、入力値の事前診断では原因を特定できませんでした。 " +
            $"Axis={cutRangeAxis}, " +
            $"Minimum={cutRangeMinimumNormalized:F4}, " +
            $"Maximum={cutRangeMaximumNormalized:F4}, " +
            $"BoundsCenter={FormatVector3(sourceBounds.center)}, " +
            $"BoundsSize={FormatVector3(sourceBounds.size)}";
    }

    private static float GetAxisValueForDiagnostic(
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

#if UNITY_EDITOR
    private void LogGizmoDiagnosticWarning(
        string stage,
        string message)
    {
        if (!ShouldRunDiagnostics)
        {
            return;
        }

        if (lastGizmoDiagnosticMessages == null)
        {
            lastGizmoDiagnosticMessages =
                new Dictionary<string, string>();
        }

        if (lastGizmoDiagnosticMessages.TryGetValue(
                stage,
                out string previousMessage) &&
            previousMessage == message)
        {
            return;
        }

        lastGizmoDiagnosticMessages[stage] =
            message;

        string formattedMessage =
            $"[MeshCutDiagnostic][{stage}] {message}";

        Debug.LogWarning(
            formattedMessage,
            this);
    }
#endif

}
