using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 通常Enemyで共通して使用する死亡処理を担当する。
/// </summary>
/// <remarks>
/// 死亡原因AttackDataを確認し、通常攻撃死亡はMesh切断または既存モデルのPiece化をEnemyMeshCutterへ、
/// くい込み攻撃死亡と通常Mesh切断失敗時はEnemyDiggingMeshDeathEffectへ委譲する。
///
/// 死亡開始時にはEnemy本体と子階層に存在していたColliderを無効化し、
/// 設定された追加死亡Pieceだけを本体Pieceと同じ飛散・縮小対象として再有効化する。
/// Mesh分割アルゴリズム、切断片の具体的な物理挙動、State遷移、HP管理、
/// Enemy本体の最終破棄は担当しない。
/// </remarks>
[Serializable]
public sealed class StandardEnemyDeathStrategy :
    IEnemyDeathStrategy
{

    private const float COORDINATE_ROUND_TRIP_WARNING_THRESHOLD = 0.001f;
    private const float SCALE_DIFFERENCE_WARNING_THRESHOLD = 0.001f;

    [Header("通常攻撃Mesh分割")]
    [Tooltip(
        "Slash1 / Slash2 / Slash3など、通常攻撃ごとのBake済み軌跡Profile。" +
        "死亡原因のAttackDataを元アセットの参照、または振り抜き時の実行時コピー名で照合する。")]
    [SerializeField]
    private ChainsawAttackTrajectoryProfile[]
        chainsawAttackTrajectoryProfiles;

    [Tooltip("ONなら通常攻撃死亡時に既存の2モデルをそのまま物理Piece化する。" +
        "くい込み攻撃の分割方式は変更しない。")]
    [SerializeField]
    private bool useExistingModelsForNormalDeath;

    [Tooltip("通常攻撃死亡で独立したPieceにする2つのMeshFilter。" +
        "TurretEnemyでは砲台と土台のMeshFilterを指定する。")]
    [SerializeField]
    private MeshFilter[] existingNormalDeathModels;

    [Header("追加死亡Piece")]
    [Tooltip(
        "Enemy死亡時に本体の分割Pieceと同じ飛散・縮小へ参加させる、" +
        "事前配置済みの追加Piece。ChargeEnemyのShield_Piece_A / Bなどを設定する。" +
        "通常時はRigidbodyを持たせず、死亡時にRigidbodyを追加して物理Pieceへ切り替える。")]
    [SerializeField]
    private Transform[] additionalDeathPieces;

    [Header("くい込み攻撃Mesh分割")]
    [Tooltip("通常の敵食い込みと食い込み移動中の接触に使用する元AttackData。")]
    [SerializeField]
    private AttackData diggingAttackData;

    [Tooltip("弱攻撃の地上・空中食い込みなど、追加で食い込みとして判定する元AttackData。")]
    [SerializeField]
    private AttackData[] additionalDiggingAttackData;

    /// <summary>
    /// 通常の敵食い込み・移動接触に使用する既存のAttackData設定。
    /// </summary>
    public AttackData DiggingAttackData =>
        diggingAttackData;

    [Header("軌跡診断（追加設定）")]
    [Tooltip(
        "EnemyMeshCutterのEnable Diagnostic LogsがONの場合に限り、" +
        "Bake済みLocal座標→Runtime World座標→Local座標の往復誤差と、" +
        "Bake時/Runtime時の基準Transform、現在のChainsaw Tip / Rootとの距離を出力する。")]
    [SerializeField]
    private bool enableTrajectoryCoordinateValidation = false;

    [Tooltip(
        "Runtimeで復元したBake軌跡をDebug.DrawLineでScene Viewへ表示する。" +
        "Game Viewで見る場合はGizmos表示を有効にする。")]
    [SerializeField]
    private bool drawReconstructedTrajectory = false;

    [Tooltip("復元軌跡をScene Viewへ残す秒数。")]
    [Min(0.0f)]
    [SerializeField]
    private float reconstructedTrajectoryDrawDuration = 10.0f;

    private EnemyData enemyData;

    private EnemyHealth enemyHealth;

    private EnemyHealthBarTarget enemyHealthBarTarget;

    private EnemyAttackHitReceiver
        enemyAttackHitReceiver;

    private EnemyMeshCutter
        enemyMeshCutter;

    private EnemyDiggingMeshDeathEffect
        enemyDiggingMeshDeathEffect;

    private EnemyDiggingDeathBurst
        enemyDiggingDeathBurst;

    private EnemyCutPieceBurst
        enemyCutPieceBurst;

    private EnemyCutPieceShrink
        enemyCutPieceShrink;

    private Collider[] enemyColliders;

    private Collider[][] additionalDeathPieceColliders;

    private bool isDeathActive;

    private bool ShouldRunMeshCutDiagnostics
    {
        get
        {
            return enemyMeshCutter != null &&
                enemyMeshCutter.IsDiagnosticLoggingEnabled;
        }
    }

    private bool ShouldRunTrajectoryCoordinateValidation
    {
        get
        {
            return enableTrajectoryCoordinateValidation &&
                ShouldRunMeshCutDiagnostics;
        }
    }

    private bool ShouldDrawReconstructedTrajectory
    {
        get
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            return drawReconstructedTrajectory;
#else
            return false;
#endif
        }
    }

    public void Initialize(
        EnemyData enemyData,
        GameObject enemyObject)
    {
        this.enemyData = enemyData
            ? enemyData
            : throw new ArgumentNullException(
                nameof(enemyData));

        if (!enemyObject)
        {
            throw new ArgumentNullException(
                nameof(enemyObject));
        }

        enemyAttackHitReceiver =
            enemyObject.GetComponent<
                EnemyAttackHitReceiver>();

        enemyHealth =
            enemyObject.GetComponent<EnemyHealth>();

        enemyHealthBarTarget =
            enemyObject.GetComponent<EnemyHealthBarTarget>();

        enemyMeshCutter =
            enemyObject.GetComponent<
                EnemyMeshCutter>();

        enemyDiggingMeshDeathEffect =
            enemyObject.GetComponent<
                EnemyDiggingMeshDeathEffect>();

        enemyDiggingDeathBurst =
            enemyObject.GetComponent<
                EnemyDiggingDeathBurst>();

        enemyCutPieceBurst =
            enemyObject.GetComponent<
                EnemyCutPieceBurst>();

        enemyCutPieceShrink =
            enemyObject.GetComponent<
                EnemyCutPieceShrink>();

        // 死亡時に生成される切断片は対象にせず、
        // 死亡前から存在するColliderだけを無効化する。
        enemyColliders =
            enemyObject.GetComponentsInChildren<
                Collider>(
                true);

        CacheAdditionalDeathPieces(
            enemyObject);

        if (enemyAttackHitReceiver == null)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"{nameof(EnemyAttackHitReceiver)}が見つかりません。" +
                "死亡原因となった攻撃情報を取得できないため、" +
                "メッシュ分割死亡演出は実行されません。",
                enemyObject);
        }

        if (enemyMeshCutter == null)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"{nameof(EnemyMeshCutter)}が見つかりません。" +
                "通常攻撃Mesh分割死亡演出は実行されません。",
                enemyObject);
        }

        bool hasDiggingAttackSettings = diggingAttackData != null ||
            (additionalDiggingAttackData != null &&
             Array.Exists(additionalDiggingAttackData, data => data != null));

        if (hasDiggingAttackSettings &&
            enemyDiggingMeshDeathEffect == null)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"{nameof(EnemyDiggingMeshDeathEffect)}が見つかりません。" +
                "くい込み攻撃死亡時のMesh分割演出は実行されません。",
                enemyObject);
        }

        if (hasDiggingAttackSettings &&
            enemyDiggingDeathBurst == null)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"{nameof(EnemyDiggingDeathBurst)}が見つかりません。" +
                "くい込み攻撃死亡時の専用飛散は実行されません。",
                enemyObject);
        }

        if (enemyCutPieceBurst == null)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"{nameof(EnemyCutPieceBurst)}が見つかりません。" +
                "通常攻撃Mesh分割後の吹き飛ばしは実行されません。",
                enemyObject);
        }

        if (enemyCutPieceShrink == null)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"{nameof(EnemyCutPieceShrink)}が見つかりません。" +
                "Mesh分割死亡後の縮小は実行されません。",
                enemyObject);
        }
    }

    public void BeginDeath()
    {
        isDeathActive = true;

        DisableEnemyColliders();
        TryBeginDeathMeshEffect();
    }

    public bool UpdateDeath()
    {
        if (!isDeathActive)
        {
            return false;
        }

        bool hasCompletedShrink =
            enemyCutPieceShrink == null ||
            !enemyCutPieceShrink.IsShrinkActive;

        return
            hasCompletedShrink;
    }

    public void EndDeath()
    {
        isDeathActive = false;
        enemyCutPieceShrink?.StopShrink();
    }

    private void DisableEnemyColliders()
    {
        if (enemyColliders == null)
        {
            return;
        }

        foreach (
            Collider enemyCollider
            in enemyColliders)
        {
            if (enemyCollider != null)
            {
                enemyCollider.enabled =
                    false;
            }
        }
    }

    /// <summary>
    /// 事前配置済みの追加死亡Pieceを検証し、死亡後に使用するColliderを保持する。
    /// </summary>
    /// <remarks>
    /// 追加PieceはEnemy階層内に残し、死亡完了時にEnemy本体と一緒に破棄する。
    /// 生存中はRigidbodyを持たせず、死亡破片用Colliderだけを無効化して
    /// VisualRoot等の親Transformへ通常のTransform階層として追従させる。
    /// </remarks>
    private void CacheAdditionalDeathPieces(
        GameObject enemyObject)
    {
        if (additionalDeathPieces == null ||
            additionalDeathPieces.Length == 0)
        {
            additionalDeathPieceColliders =
                Array.Empty<Collider[]>();

            return;
        }

        int pieceCount =
            additionalDeathPieces.Length;

        additionalDeathPieceColliders =
            new Collider[pieceCount][];

        Transform enemyTransform =
            enemyObject.transform;

        for (int pieceIndex = 0;
             pieceIndex < pieceCount;
             pieceIndex++)
        {
            Transform pieceTransform =
                additionalDeathPieces[pieceIndex];

            if (pieceTransform == null)
            {
                Debug.LogWarning(
                    $"{nameof(StandardEnemyDeathStrategy)}: " +
                    $"追加死亡Piece[{pieceIndex}]が未設定です。",
                    enemyObject);

                additionalDeathPieceColliders[pieceIndex] =
                    Array.Empty<Collider>();

                continue;
            }

            if (!pieceTransform.IsChildOf(
                    enemyTransform))
            {
                Debug.LogWarning(
                    $"{nameof(StandardEnemyDeathStrategy)}: " +
                    $"追加死亡Piece '{pieceTransform.name}' はEnemy階層外にあるため使用しません。" +
                    "死亡完了時にEnemy本体と一緒に破棄できるよう、Enemy配下へ配置してください。",
                    pieceTransform);

                additionalDeathPieceColliders[pieceIndex] =
                    Array.Empty<Collider>();

                continue;
            }

            Collider[] pieceColliders =
                pieceTransform.GetComponents<Collider>();

            if (pieceColliders.Length == 0)
            {
                Debug.LogWarning(
                    $"{nameof(StandardEnemyDeathStrategy)}: " +
                    $"追加死亡Piece '{pieceTransform.name}' にColliderがありません。" +
                    "飛散自体は可能ですが、床・壁との衝突は発生しません。",
                    pieceTransform);
            }

            additionalDeathPieceColliders[pieceIndex] =
                pieceColliders;

            // 生存中は通常のTransform階層として盾を追従させる。
            // 死亡破片用Colliderだけを通常Gameplayへ参加させず、
            // Rigidbodyは死亡時に追加する。
            for (int colliderIndex = 0;
                 colliderIndex < pieceColliders.Length;
                 colliderIndex++)
            {
                Collider pieceCollider =
                    pieceColliders[colliderIndex];

                if (pieceCollider != null)
                {
                    pieceCollider.enabled =
                        false;
                }
            }
        }
    }

    /// <summary>
    /// 事前配置済みの追加死亡Pieceを物理Pieceへ切り替え、
    /// 本体の分割Piece一覧へ追加する。
    /// </summary>
    private void PrepareAndAppendAdditionalDeathPieces(
        List<Transform> pieceTransforms)
    {
        if (pieceTransforms == null ||
            additionalDeathPieces == null ||
            additionalDeathPieceColliders == null)
        {
            return;
        }

        int cutPieceLayer = LayerMask.NameToLayer("EnemyCutPiece");

        if (cutPieceLayer < 0 && additionalDeathPieces.Length > 0)
        {
            Debug.LogError(
                $"{nameof(StandardEnemyDeathStrategy)}: EnemyCutPieceレイヤーが未設定のため、" +
                "追加死亡PieceのColliderを無効のままにします。");
        }

        for (int pieceIndex = 0;
             pieceIndex < additionalDeathPieces.Length;
             pieceIndex++)
        {
            Transform pieceTransform =
                additionalDeathPieces[pieceIndex];

            if (pieceTransform == null)
            {
                continue;
            }

            if (!pieceTransform.gameObject.activeInHierarchy)
            {
                Debug.LogWarning(
                    $"{nameof(StandardEnemyDeathStrategy)}: " +
                    $"追加死亡Piece '{pieceTransform.name}' が非Activeのため、" +
                    "飛散・縮小対象へ追加できません。",
                    pieceTransform);

                continue;
            }

            // Colliderを再有効化する前に本体の分割Pieceと同じレイヤーへ移し、
            // 生存時の衝突設定でPlayerへ物理的な力が伝わることを防ぐ。
            if (cutPieceLayer >= 0)
            {
                pieceTransform.gameObject.layer = cutPieceLayer;
            }

            // 生存中のEnemy移動へShield PieceのPhysicsを混ぜないため、
            // Rigidbodyは死亡して物理Pieceへ切り替えるこの時点で初めて追加する。
            // 既にRigidbodyがあるPrefabでも二重追加しないよう既存Componentは再利用する。
            Rigidbody pieceRigidbody =
                pieceTransform.GetComponent<Rigidbody>();

            if (pieceRigidbody == null)
            {
                pieceRigidbody =
                    pieceTransform.gameObject.AddComponent<Rigidbody>();
            }

            // Colliderを再有効化する前に物理設定を確定し、
            // 途中状態のShield PieceがPhysicsへ参加しないようにする。
            pieceRigidbody.isKinematic =
                true;

            pieceRigidbody.useGravity =
                true;

            pieceRigidbody.detectCollisions =
                true;

            // EnemyMeshCutterが生成する本体切断Pieceと同じく、
            // 現在のゲームプレイ平面(X/Y)から外れるZ移動だけを固定する。
            // 回転は解放し、既存BurstのTorqueや床・壁との衝突を反映させる。
            pieceRigidbody.constraints =
                RigidbodyConstraints.FreezePositionZ;

            Collider[] pieceColliders =
                additionalDeathPieceColliders[pieceIndex];

            for (int colliderIndex = 0;
                 colliderIndex < pieceColliders.Length;
                 colliderIndex++)
            {
                Collider pieceCollider =
                    pieceColliders[colliderIndex];

                if (pieceCollider != null)
                {
                    pieceCollider.enabled =
                        cutPieceLayer >= 0;
                }
            }

            pieceRigidbody.isKinematic =
                false;

            // 死亡直前のEnemy本体の速度はShield Pieceへ引き継がず、
            // 既存Burstが与えるImpulseを初速として扱う。
            pieceRigidbody.linearVelocity =
                Vector3.zero;

            pieceRigidbody.angularVelocity =
                Vector3.zero;

            pieceRigidbody.WakeUp();

            if (!pieceTransforms.Contains(
                    pieceTransform))
            {
                pieceTransforms.Add(
                    pieceTransform);
            }
        }
    }

    /// <summary>
    /// 設定された食い込み攻撃データと、Playerが命中ごとに生成した実行時コピーを識別する。
    /// </summary>
    /// <remarks>
    /// Player側のChainsawAttack.GetScaledDiggingDataは、複製したAttackDataの名前を
    /// 「元アセット名_RuntimeDamage_適用ダメージ」に設定する。
    /// コピーには元アセットへの参照が残らないため、既存の命名規則と適用ダメージを併用して判別する。
    /// 同名の異なるAttackDataアセットを食い込み用と通常攻撃用に設定しないこと。
    /// </remarks>
    public bool IsDiggingAttackData(AttackData attackData)
    {
        if (attackData == null)
        {
            return false;
        }

        if (MatchesDiggingAttackData(diggingAttackData, attackData))
        {
            return true;
        }

        if (additionalDiggingAttackData != null)
        {
            foreach (AttackData source in additionalDiggingAttackData)
            {
                if (MatchesDiggingAttackData(source, attackData))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesDiggingAttackData(AttackData source, AttackData hit)
    {
        return source != null && (source == hit || MatchesRuntimeAttackData(source, hit));
    }

    private static bool MatchesRuntimeAttackData(AttackData source, AttackData hit)
    {
        return string.Equals(
            hit.name,
            source.name + "_RuntimeDamage_" + hit.damage,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// 死亡原因AttackDataから、通常攻撃死亡とくい込み攻撃死亡のどちらを開始するか選択する。
    /// </summary>
    private void TryBeginDeathMeshEffect()
    {
        {
            PlayerAttackHitData lethalHit = enemyHealth?.LethalPlayerAttackHitData;
            // HPのDied通知はTakeDamage内で同期実行される。受信直前に確定した
            // 実効AttackDataを使い、通常攻撃中の食い込みだけ通常2分割へ振り分ける。
            bool weakAttackDiggingLethalHit =
                lethalHit != null && enemyAttackHitReceiver != null &&
                ReferenceEquals(enemyAttackHitReceiver.LastPlayerAttackHitData, lethalHit) &&
                enemyAttackHitReceiver.LastHitWasWeakAttackDigging;
            if (weakAttackDiggingLethalHit)
            {
                TryCutDeathMesh(
                    lethalHit,
                    enemyAttackHitReceiver.LastEffectiveAttackData,
                    true);
                return;
            }

            if (lethalHit?.AttackData is AttackData attackData &&
                IsDiggingAttackData(attackData))
            {
                TryBeginDiggingDeathMesh();
                return;
            }

            TryCutDeathMesh(lethalHit);
        }
    }

    /// <summary>
    /// くい込み攻撃死亡時、または通常Mesh切断失敗時にEnemyをベイク済みの破片へ切り替える。
    /// チェンソー軌跡、通常攻撃用Cut Range、AttackVector、チェンソー回転数は使用しない。
    /// </summary>
    private void TryBeginDiggingDeathMesh()
    {
        {
        if (enemyDiggingMeshDeathEffect == null)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"{nameof(EnemyDiggingMeshDeathEffect)}がないため、" +
                "くい込み攻撃死亡の破片表示を開始できません。");

            return;
        }

        bool splitSucceeded =
            enemyDiggingMeshDeathEffect
                .TryCreatePieces();

        if (!splitSucceeded)
        {
            return;
        }

        var pieceTransforms =
            new List<Transform>();

        if (!enemyDiggingMeshDeathEffect
                .TryGetPieceTransforms(
                    pieceTransforms))
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                "くい込み死亡用に表示したPieceを取得できませんでした。");

            return;
        }

        PrepareAndAppendAdditionalDeathPieces(
            pieceTransforms);

        if (enemyDiggingDeathBurst == null)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"{nameof(EnemyDiggingDeathBurst)}がないため、" +
                "くい込み死亡Pieceの専用飛散は開始されません。");
        }
        else
        {
            enemyDiggingDeathBurst.BeginBurst(
                pieceTransforms);
        }

        // Enemy本体の破棄はShrink完了後にDeath State側で行われるため、
        // 飛散開始後も既存の共通縮小フローへそのまま接続する。
        TryBeginPieceShrink(
            pieceTransforms,
            "Death-Digging-04 Shrink");

        }
    }

    /// <summary>
    /// 死亡原因のAttackDataに対応するBake済みチェンソー軌跡をWorld空間へ復元し、
    /// 通常攻撃用のMesh分割死亡演出を開始する。
    /// </summary>
    private void TryCutDeathMesh(
        PlayerAttackHitData lethalHit,
        AttackData overrideAttackData = null,
        bool forceSinglePiecePerSide = false)
    {
        {
        if (ShouldRunMeshCutDiagnostics)
        {
            LogMeshCutDiagnostic(
                "Death-01 Start",
                "死亡原因に対応する通常攻撃用Profileの確認を開始しました。");
        }

        if (enemyAttackHitReceiver == null ||
            enemyMeshCutter == null)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "Death-01 Start",
                    $"必要Componentが不足しています。" +
                    $" EnemyAttackHitReceiver={(enemyAttackHitReceiver != null)}," +
                    $" EnemyMeshCutter={(enemyMeshCutter != null)}");
            }
            return;
        }

        if (lethalHit == null)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "Death-02 HitData",
                    "致死ダメージにPlayerAttackHitDataがないため、メッシュ分割を行いません。");
            }

            return;
        }

        ScriptableObject attackData =
            overrideAttackData != null ? overrideAttackData : lethalHit.AttackData;

        if (ShouldRunMeshCutDiagnostics)
        {
            LogMeshCutDiagnostic(
                "Death-02 HitData",
                attackData == null
                    ? "死亡原因AttackData=null"
                    : $"死亡原因AttackData='{attackData.name}' ({attackData.GetType().Name})");
        }

        ChainsawAttackTrajectoryProfile trajectoryProfile =
            FindTrajectoryProfile(
                attackData);

        if (trajectoryProfile == null)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                "死亡原因のAttackDataに対応する" +
                $"{nameof(ChainsawAttackTrajectoryProfile)}がありません。" +
                $" AttackData='{(attackData != null ? attackData.name : "<null>")}'。" +
                "食い込み用AttackDataの場合は追加の食い込み攻撃設定を確認してください。" +
                "通常攻撃のメッシュ切断は実行されません。",
                enemyAttackHitReceiver);

            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "Death-03 Profile",
                    "対応Profileを一意に解決できなかったため停止しました。");
            }

            return;
        }

        if (ShouldRunMeshCutDiagnostics)
        {
            LogMeshCutDiagnostic(
                "Death-03 Profile",
                $"Profile='{trajectoryProfile.name}', " +
                $"SourceClip='{(trajectoryProfile.SourceAnimationClip != null ? trajectoryProfile.SourceAnimationClip.name : "null")}', " +
                $"Samples={trajectoryProfile.SampleCount}, " +
                $"ReferencePath='{trajectoryProfile.TrajectoryReferencePath}'");
        }

        // 分割後にAnchorが移動する可能性があるため、表示位置は切断前に確定する。
        Vector3 healthBarWorldPosition = enemyHealthBarTarget != null
            ? enemyHealthBarTarget.HealthBarWorldPosition
            : Vector3.zero;

        // Profileは通常攻撃の識別にだけ使用する。既存モデル方式では
        // 軌跡の復元・Plane計算・Mesh切断を必要としない。
        if (useExistingModelsForNormalDeath)
        {
            if (enemyMeshCutter.TryCreateExistingModelPieces(existingNormalDeathModels))
            {
                EnemyHealthBarCanvas.PlaySplit(enemyHealthBarTarget, healthBarWorldPosition);
                TryBeginCutPieceEffects(lethalHit, forceSinglePiecePerSide, false);
            }

            return;
        }

        if (!trajectoryProfile.HasValidTrajectory)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"{trajectoryProfile.name}に有効なBake済み軌跡がありません。" +
                "2サンプル以上の軌跡をBakeしてください。");

            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "Death-03 Profile",
                    $"Bake済みSample数={trajectoryProfile.SampleCount}のため停止しました。");
            }

            return;
        }

        if (!enemyAttackHitReceiver
                .TryGetPlayerTransform(
                    out Transform playerTransform))
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                "Player Transformを取得できないため、" +
                "Bake済み軌跡をWorld空間へ復元できません。");

            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "Death-04 Reference",
                    "Player Transformを取得できなかったため停止しました。");
            }

            return;
        }

        if (!TryResolveTrajectoryReferenceTransform(
                playerTransform,
                trajectoryProfile,
                out Transform trajectoryReferenceTransform))
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "Death-04 Reference",
                    "Bake時のTrajectory Reference TransformをRuntime階層から解決できなかったため停止しました。");
            }
            return;
        }

        if (ShouldRunMeshCutDiagnostics)
        {
            LogMeshCutDiagnostic(
                "Death-04 Reference",
                $"Player='{playerTransform.name}', " +
                $"TrajectoryReference='{trajectoryReferenceTransform.name}', " +
                $"Position={FormatVector3(trajectoryReferenceTransform.position)}, " +
                $"RotationEuler={FormatVector3(trajectoryReferenceTransform.rotation.eulerAngles)}, " +
                $"LossyScale={FormatVector3(trajectoryReferenceTransform.lossyScale)}");
        }

        ChainsawAttackTrajectory worldTrajectory =
            CreateWorldTrajectory(
                trajectoryProfile,
                trajectoryReferenceTransform);

        if (ShouldRunTrajectoryCoordinateValidation)
        {
            ValidateTrajectoryCoordinateConversion(
                playerTransform,
                trajectoryReferenceTransform,
                trajectoryProfile,
                worldTrajectory);
        }

        if (ShouldDrawReconstructedTrajectory)
        {
            DrawTrajectoryCoordinateValidation(
                playerTransform,
                trajectoryProfile,
                worldTrajectory);
        }

        if (ShouldRunMeshCutDiagnostics)
        {
            LogMeshCutDiagnostic(
                "Death-05 WorldTrajectory",
                BuildWorldTrajectorySummary(
                    worldTrajectory));
        }

        bool cutSucceeded =
            enemyMeshCutter.TryCut(
                worldTrajectory,
                forceSinglePiecePerSide);

        if (!cutSucceeded)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "Death-06 CutterResult",
                    $"{nameof(EnemyMeshCutter)}.TryCutがfalseを返しました。" +
                    " ベイク済みの分割Pieceへ切り替えます。" +
                    " 詳細な停止地点は[Cutter-xx]ログとEnemyMeshCutterのfailureReasonを確認してください。");
            }

            // TryCut失敗時は元Rendererが維持されているため、既存の8分割死亡演出へ切り替えられる。
            // 飛散・縮小も既存経路に任せ、通常切断片用のEffectsは実行しない。
            TryBeginDiggingDeathMesh();
            return;
        }

        if (ShouldRunMeshCutDiagnostics)
        {
            LogMeshCutDiagnostic(
                "Death-06 CutterResult",
                "EnemyMeshCutter.TryCutが成功しました。切断片Effects開始へ進みます。");
        }

        EnemyHealthBarCanvas.PlaySplit(enemyHealthBarTarget, healthBarWorldPosition);
        TryBeginCutPieceEffects(lethalHit, forceSinglePiecePerSide);

        }
    }

    private ChainsawAttackTrajectoryProfile FindTrajectoryProfile(
        ScriptableObject attackData)
    {
        if (attackData is not AttackData hitAttackData ||
            hitAttackData == null ||
            chainsawAttackTrajectoryProfiles == null)
        {
            return null;
        }

        // 元アセットが渡された場合は参照一致を優先する。
        bool hasExactMatch = Array.Exists(
            chainsawAttackTrajectoryProfiles,
            profile => profile != null && profile.AttackData == hitAttackData);
        ChainsawAttackTrajectoryProfile matchedProfile =
            null;

        for (int i = 0;
             i < chainsawAttackTrajectoryProfiles.Length;
             i++)
        {
            ChainsawAttackTrajectoryProfile profile =
                chainsawAttackTrajectoryProfiles[i];

            if (profile == null || profile.AttackData == null)
            {
                continue;
            }

            // ChainsawAttackは振り抜き時にダメージ反映済みのコピーを送る。
            bool matches = hasExactMatch
                ? profile.AttackData == hitAttackData
                : MatchesRuntimeAttackData(profile.AttackData, hitAttackData);
            if (!matches)
            {
                continue;
            }

            if (matchedProfile == null ||
                matchedProfile == profile)
            {
                matchedProfile = profile;
                continue;
            }

            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                $"AttackData '{attackData.name}' に複数のTrajectory Profileが対応しています。" +
                "Slashを一意に判別できないため、メッシュ切断は実行しません。");

            return null;
        }

        return matchedProfile;
    }

    /// <summary>
    /// Bake時に保存したPlayer RootからのHierarchy Pathを使い、
    /// Runtimeの軌跡基準Transformを取得する。
    /// </summary>
    private bool TryResolveTrajectoryReferenceTransform(
        Transform playerTransform,
        ChainsawAttackTrajectoryProfile trajectoryProfile,
        out Transform trajectoryReferenceTransform)
    {
        string referencePath =
            trajectoryProfile.TrajectoryReferencePath;

        if (string.IsNullOrEmpty(referencePath))
        {
            trajectoryReferenceTransform =
                playerTransform;

            return true;
        }

        trajectoryReferenceTransform =
            playerTransform.Find(
                referencePath);

        if (trajectoryReferenceTransform != null)
        {
            return true;
        }

        Debug.LogWarning(
            $"{nameof(StandardEnemyDeathStrategy)}: " +
            $"Player階層から軌跡基準Transform '{referencePath}' を取得できません。" +
            "Player PrefabのHierarchyを変更した場合は軌跡を再Bakeしてください。");

        return false;
    }

    /// <summary>
    /// Profile内のローカル軌跡を、死亡時点のPlayer基準TransformからWorld空間へ復元する。
    /// </summary>
    private static ChainsawAttackTrajectory CreateWorldTrajectory(
        ChainsawAttackTrajectoryProfile trajectoryProfile,
        Transform trajectoryReferenceTransform)
    {
        var worldSamples =
            new List<ChainsawBladeTrajectorySample>(
                trajectoryProfile.SampleCount);

        IReadOnlyList<ChainsawBladeTrajectorySample> localSamples =
                trajectoryProfile.Samples;

        for (int i = 0; i < localSamples.Count; i++)
        {
            ChainsawBladeTrajectorySample localSample =
                localSamples[i];

            Vector3 worldTipPosition =
                trajectoryReferenceTransform.TransformPoint(
                    localSample.TipPosition);

            Vector3 worldRootPosition =
                trajectoryReferenceTransform.TransformPoint(
                    localSample.RootPosition);

            worldSamples.Add(
                new ChainsawBladeTrajectorySample(
                    worldTipPosition,
                    worldRootPosition,
                    localSample.SampleTime));
        }

        return new ChainsawAttackTrajectory(
            worldSamples);
    }

    /// <summary>
    /// Bake済みLocal座標をRuntimeのTrajectory ReferenceでWorldへ復元した結果を検証する。
    /// </summary>
    /// <remarks>
    /// 同じTransformでLocal→World→Localを往復した誤差だけでなく、
    /// Bake時に記録した基準情報とRuntimeの基準Transform、現在のChainsaw Tip / Root、
    /// Enemy位置に対する復元軌跡の距離も出力する。
    /// これにより「変換式そのもの」と「別Transformを基準にしている問題」を分けて確認できる。
    /// </remarks>
    private void ValidateTrajectoryCoordinateConversion(
        Transform playerTransform,
        Transform trajectoryReferenceTransform,
        ChainsawAttackTrajectoryProfile trajectoryProfile,
        ChainsawAttackTrajectory worldTrajectory)
    {
        if (playerTransform == null ||
            trajectoryReferenceTransform == null ||
            trajectoryProfile == null ||
            worldTrajectory == null ||
            trajectoryProfile.SampleCount == 0 ||
            worldTrajectory.SampleCount == 0)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "CoordinateValidation",
                    "座標変換検証に必要な参照またはサンプルが不足しています。");
            }
            return;
        }

        bool hasCoordinateDiagnosticMetadata =
            trajectoryProfile.HasCoordinateDiagnosticMetadata;

        if (!hasCoordinateDiagnosticMetadata)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "CoordinateValidation",
                    "Profileに今回追加した座標変換診断用Bake情報がありません。" +
                    "ChainsawAttackTrajectoryBakerでこのProfileを再Bakeしてください。" +
                    "Local→World→Localの往復誤差は確認できますが、Bake/Runtime基準比較と現在のTip/Root比較は行いません。");
            }
        }

        int sampleCount =
            Mathf.Min(
                trajectoryProfile.SampleCount,
                worldTrajectory.SampleCount);

        float maximumTipLocalRoundTripError = 0.0f;
        float maximumRootLocalRoundTripError = 0.0f;

        Vector3 worldMinimum =
            new Vector3(
                float.PositiveInfinity,
                float.PositiveInfinity,
                float.PositiveInfinity);

        Vector3 worldMaximum =
            new Vector3(
                float.NegativeInfinity,
                float.NegativeInfinity,
                float.NegativeInfinity);

        Vector3 enemyPosition =
            enemyMeshCutter != null
                ? enemyMeshCutter.transform.position
                : Vector3.zero;

        float nearestEnemyCenterDistance =
            float.PositiveInfinity;

        int nearestEnemySampleIndex = -1;

        for (int i = 0; i < sampleCount; i++)
        {
            ChainsawBladeTrajectorySample localSample =
                trajectoryProfile.Samples[i];

            ChainsawBladeTrajectorySample worldSample =
                worldTrajectory.Samples[i];

            Vector3 restoredTipLocalPosition =
                trajectoryReferenceTransform.InverseTransformPoint(
                    worldSample.TipPosition);

            Vector3 restoredRootLocalPosition =
                trajectoryReferenceTransform.InverseTransformPoint(
                    worldSample.RootPosition);

            maximumTipLocalRoundTripError =
                Mathf.Max(
                    maximumTipLocalRoundTripError,
                    Vector3.Distance(
                        localSample.TipPosition,
                        restoredTipLocalPosition));

            maximumRootLocalRoundTripError =
                Mathf.Max(
                    maximumRootLocalRoundTripError,
                    Vector3.Distance(
                        localSample.RootPosition,
                        restoredRootLocalPosition));

            worldMinimum =
                Vector3.Min(
                    worldMinimum,
                    worldSample.TipPosition);

            worldMinimum =
                Vector3.Min(
                    worldMinimum,
                    worldSample.RootPosition);

            worldMaximum =
                Vector3.Max(
                    worldMaximum,
                    worldSample.TipPosition);

            worldMaximum =
                Vector3.Max(
                    worldMaximum,
                    worldSample.RootPosition);

            Vector3 bladeCenter =
                GetBladeCenter(
                    worldSample.TipPosition,
                    worldSample.RootPosition);

            float enemyCenterDistance =
                Vector3.Distance(
                    enemyPosition,
                    bladeCenter);

            if (enemyCenterDistance <
                nearestEnemyCenterDistance)
            {
                nearestEnemyCenterDistance =
                    enemyCenterDistance;

                nearestEnemySampleIndex = i;
            }
        }

        bool liveTipResolved = false;
        bool liveRootResolved = false;
        Transform liveTipTransform = null;
        Transform liveRootTransform = null;

        if (hasCoordinateDiagnosticMetadata)
        {
            liveTipResolved =
                TryResolveRelativeTransform(
                    playerTransform,
                    trajectoryProfile.ChainsawTipPath,
                    out liveTipTransform);

            liveRootResolved =
                TryResolveRelativeTransform(
                    playerTransform,
                    trajectoryProfile.ChainsawRootPath,
                    out liveRootTransform);
        }

        string liveBladeSummary =
            BuildLiveBladeComparisonSummary(
                liveTipResolved
                    ? liveTipTransform
                    : null,
                liveRootResolved
                    ? liveRootTransform
                    : null,
                worldTrajectory);

        int middleIndex =
            sampleCount / 2;

        int lastIndex =
            sampleCount - 1;

        string message =
            "[TrajectoryCoordinateValidation][Runtime]\n" +
            $"Profile='{trajectoryProfile.name}', Samples={sampleCount}\n" +
            $"BakePlayerRoot='{trajectoryProfile.BakedPlayerRootName}', " +
            $"RuntimePlayerRoot='{playerTransform.name}', " +
            $"BakePlayerRootScale={FormatVector3(trajectoryProfile.BakedPlayerRootLossyScale)}, " +
            $"RuntimePlayerRootScale={FormatVector3(playerTransform.lossyScale)}\n" +
            $"BakeReference='{trajectoryProfile.BakedTrajectoryReferenceName}', " +
            $"RuntimeReference='{trajectoryReferenceTransform.name}', " +
            $"ReferencePath='{(string.IsNullOrEmpty(trajectoryProfile.TrajectoryReferencePath) ? "<Player Root>" : trajectoryProfile.TrajectoryReferencePath)}', " +
            $"BakeReferenceScale={FormatVector3(trajectoryProfile.BakedTrajectoryReferenceLossyScale)}, " +
            $"RuntimeReferenceScale={FormatVector3(trajectoryReferenceTransform.lossyScale)}\n" +
            $"RoundTripMaxLocalError: Tip={maximumTipLocalRoundTripError:F6}, " +
            $"Root={maximumRootLocalRoundTripError:F6}\n" +
            $"WorldBounds: Min={FormatVector3(worldMinimum)}, " +
            $"Max={FormatVector3(worldMaximum)}, " +
            $"Size={FormatVector3(worldMaximum - worldMinimum)}\n" +
            $"EnemyPosition={FormatVector3(enemyPosition)}, " +
            $"NearestTrajectoryCenterToEnemy: Index={nearestEnemySampleIndex}, " +
            $"Distance={nearestEnemyCenterDistance:F4}\n" +
            $"LiveTipPath='{trajectoryProfile.ChainsawTipPath}', Resolved={liveTipResolved}, " +
            $"LiveRootPath='{trajectoryProfile.ChainsawRootPath}', Resolved={liveRootResolved}\n" +
            $"{liveBladeSummary}\n" +
            $"First: {BuildRuntimeSampleDiagnostic(0, trajectoryProfile, worldTrajectory, trajectoryReferenceTransform)}\n" +
            $"Middle: {BuildRuntimeSampleDiagnostic(middleIndex, trajectoryProfile, worldTrajectory, trajectoryReferenceTransform)}\n" +
            $"Last: {BuildRuntimeSampleDiagnostic(lastIndex, trajectoryProfile, worldTrajectory, trajectoryReferenceTransform)}";

        Debug.Log(
            message);

        if (hasCoordinateDiagnosticMetadata &&
            !string.IsNullOrEmpty(
                trajectoryProfile.BakedPlayerRootName) &&
            trajectoryProfile.BakedPlayerRootName !=
                playerTransform.name)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "CoordinateValidation",
                    $"Bake時Player Root='{trajectoryProfile.BakedPlayerRootName}' と " +
                    $"RuntimeのPlayer Tag取得結果='{playerTransform.name}' が一致していません。" +
                    "別Transformを基準に座標復元している可能性があります。");
            }
        }

        if (hasCoordinateDiagnosticMetadata &&
            !string.IsNullOrEmpty(
                trajectoryProfile.BakedTrajectoryReferenceName) &&
            trajectoryProfile.BakedTrajectoryReferenceName !=
                trajectoryReferenceTransform.name)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "CoordinateValidation",
                    $"Bake時Trajectory Reference='{trajectoryProfile.BakedTrajectoryReferenceName}' と " +
                    $"Runtime解決結果='{trajectoryReferenceTransform.name}' が一致していません。");
            }
        }

        if (hasCoordinateDiagnosticMetadata)
        {
            float playerRootScaleDifference =
                Vector3.Distance(
                    trajectoryProfile.BakedPlayerRootLossyScale,
                    playerTransform.lossyScale);

            float referenceScaleDifference =
                Vector3.Distance(
                    trajectoryProfile.BakedTrajectoryReferenceLossyScale,
                    trajectoryReferenceTransform.lossyScale);

            if (playerRootScaleDifference >
                    SCALE_DIFFERENCE_WARNING_THRESHOLD ||
                referenceScaleDifference >
                    SCALE_DIFFERENCE_WARNING_THRESHOLD)
            {
                if (ShouldRunMeshCutDiagnostics)
                {
                    LogMeshCutDiagnosticWarning(
                        "CoordinateValidation",
                        $"Bake時とRuntimeで基準TransformのLossy Scaleが異なります。" +
                        $" PlayerRoot差={playerRootScaleDifference:F6}, " +
                        $"Reference差={referenceScaleDifference:F6}。" +
                        "TransformPointはScaleの影響を受けるため、復元位置が変わります。");
                }
            }
        }

        if (maximumTipLocalRoundTripError >
                COORDINATE_ROUND_TRIP_WARNING_THRESHOLD ||
            maximumRootLocalRoundTripError >
                COORDINATE_ROUND_TRIP_WARNING_THRESHOLD)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "CoordinateValidation",
                    "RuntimeのLocal→World→Local往復誤差が大きいです。" +
                    "Transform階層またはScaleを確認してください。");
            }
        }

        if (hasCoordinateDiagnosticMetadata &&
            (!liveTipResolved ||
             !liveRootResolved))
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "CoordinateValidation",
                    "Bake時に保存したChainsaw Tip / Root PathをRuntime Player Rootから解決できません。" +
                    "Bake時Player RootとRuntimeのPlayer Tag対象が異なる、またはPlayer階層が変更された可能性があります。" +
                    "この診断項目はProfileを再Bakeした後に有効になります。");
            }
        }
    }

    private static string BuildRuntimeSampleDiagnostic(
        int sampleIndex,
        ChainsawAttackTrajectoryProfile trajectoryProfile,
        ChainsawAttackTrajectory worldTrajectory,
        Transform trajectoryReferenceTransform)
    {
        ChainsawBladeTrajectorySample localSample =
            trajectoryProfile.Samples[sampleIndex];

        ChainsawBladeTrajectorySample worldSample =
            worldTrajectory.Samples[sampleIndex];

        Vector3 restoredTipLocalPosition =
            trajectoryReferenceTransform.InverseTransformPoint(
                worldSample.TipPosition);

        Vector3 restoredRootLocalPosition =
            trajectoryReferenceTransform.InverseTransformPoint(
                worldSample.RootPosition);

        return
            $"Index={sampleIndex}, Time={localSample.SampleTime:F4}, " +
            $"TipLocal={FormatVector3(localSample.TipPosition)}, " +
            $"TipWorld={FormatVector3(worldSample.TipPosition)}, " +
            $"TipRestoredLocal={FormatVector3(restoredTipLocalPosition)}, " +
            $"TipLocalError={Vector3.Distance(localSample.TipPosition, restoredTipLocalPosition):F6}, " +
            $"RootLocal={FormatVector3(localSample.RootPosition)}, " +
            $"RootWorld={FormatVector3(worldSample.RootPosition)}, " +
            $"RootRestoredLocal={FormatVector3(restoredRootLocalPosition)}, " +
            $"RootLocalError={Vector3.Distance(localSample.RootPosition, restoredRootLocalPosition):F6}";
    }

    private static string BuildLiveBladeComparisonSummary(
        Transform liveTipTransform,
        Transform liveRootTransform,
        ChainsawAttackTrajectory worldTrajectory)
    {
        if (liveTipTransform == null ||
            liveRootTransform == null ||
            worldTrajectory == null ||
            worldTrajectory.SampleCount == 0)
        {
            return
                "LiveBladeComparison=unavailable";
        }

        Vector3 liveTipPosition =
            liveTipTransform.position;

        Vector3 liveRootPosition =
            liveRootTransform.position;

        Vector3 liveBladeCenter =
            GetBladeCenter(
                liveTipPosition,
                liveRootPosition);

        float liveBladeLength =
            Vector3.Distance(
                liveTipPosition,
                liveRootPosition);

        float nearestDistance =
            float.PositiveInfinity;

        int nearestSampleIndex = -1;

        Vector3 nearestTrajectoryCenter =
            default;

        for (int i = 0;
             i < worldTrajectory.SampleCount;
             i++)
        {
            ChainsawBladeTrajectorySample sample =
                worldTrajectory.Samples[i];

            Vector3 sampleCenter =
                GetBladeCenter(
                    sample.TipPosition,
                    sample.RootPosition);

            float distance =
                Vector3.Distance(
                    liveBladeCenter,
                    sampleCenter);

            if (distance >= nearestDistance)
            {
                continue;
            }

            nearestDistance = distance;
            nearestSampleIndex = i;
            nearestTrajectoryCenter = sampleCenter;
        }

        float distanceToBladeLengthRatio =
            liveBladeLength > Mathf.Epsilon
                ? nearestDistance / liveBladeLength
                : float.PositiveInfinity;

        return
            $"LiveBlade: Tip={FormatVector3(liveTipPosition)}, " +
            $"Root={FormatVector3(liveRootPosition)}, " +
            $"Center={FormatVector3(liveBladeCenter)}, " +
            $"Length={liveBladeLength:F4}, " +
            $"NearestTrajectorySample={nearestSampleIndex}, " +
            $"NearestCenter={FormatVector3(nearestTrajectoryCenter)}, " +
            $"Distance={nearestDistance:F4}, " +
            $"Distance/BladeLength={distanceToBladeLengthRatio:F4}";
    }

    private void DrawTrajectoryCoordinateValidation(
        Transform playerTransform,
        ChainsawAttackTrajectoryProfile trajectoryProfile,
        ChainsawAttackTrajectory worldTrajectory)
    {
        if (worldTrajectory == null ||
            worldTrajectory.SampleCount == 0)
        {
            return;
        }

        float duration =
            Mathf.Max(
                0.0f,
                reconstructedTrajectoryDrawDuration);

        ChainsawBladeTrajectorySample firstSample =
            worldTrajectory.Samples[0];

        Vector3 previousTip =
            firstSample.TipPosition;

        Vector3 previousRoot =
            firstSample.RootPosition;

        for (int i = 0;
             i < worldTrajectory.SampleCount;
             i++)
        {
            ChainsawBladeTrajectorySample sample =
                worldTrajectory.Samples[i];

            Vector3 currentTip =
                sample.TipPosition;

            Vector3 currentRoot =
                sample.RootPosition;

            if (i > 0)
            {
                Debug.DrawLine(
                    previousTip,
                    currentTip,
                    Color.cyan,
                    duration,
                    false);

                Debug.DrawLine(
                    previousRoot,
                    currentRoot,
                    Color.yellow,
                    duration,
                    false);
            }

            Debug.DrawLine(
                currentRoot,
                currentTip,
                Color.white,
                duration,
                false);

            previousTip =
                currentTip;

            previousRoot =
                currentRoot;
        }

        if (!trajectoryProfile.HasCoordinateDiagnosticMetadata ||
            !TryResolveRelativeTransform(
                playerTransform,
                trajectoryProfile.ChainsawTipPath,
                out Transform liveTipTransform) ||
            !TryResolveRelativeTransform(
                playerTransform,
                trajectoryProfile.ChainsawRootPath,
                out Transform liveRootTransform))
        {
            return;
        }

        Vector3 liveTipPosition =
            liveTipTransform.position;

        Vector3 liveRootPosition =
            liveRootTransform.position;

        Vector3 liveBladeCenter =
            GetBladeCenter(
                liveTipPosition,
                liveRootPosition);

        Debug.DrawLine(
            liveRootPosition,
            liveTipPosition,
            Color.red,
            duration,
            false);

        float nearestDistance =
            float.PositiveInfinity;

        Vector3 nearestTrajectoryCenter =
            liveBladeCenter;

        for (int i = 0;
             i < worldTrajectory.SampleCount;
             i++)
        {
            ChainsawBladeTrajectorySample sample =
                worldTrajectory.Samples[i];

            Vector3 sampleCenter =
                GetBladeCenter(
                    sample.TipPosition,
                    sample.RootPosition);

            float distance =
                Vector3.Distance(
                    liveBladeCenter,
                    sampleCenter);

            if (distance >= nearestDistance)
            {
                continue;
            }

            nearestDistance = distance;
            nearestTrajectoryCenter = sampleCenter;
        }

        Debug.DrawLine(
            liveBladeCenter,
            nearestTrajectoryCenter,
            Color.magenta,
            duration,
            false);
    }

    private static bool TryResolveRelativeTransform(
        Transform root,
        string relativePath,
        out Transform resolvedTransform)
    {
        if (root == null)
        {
            resolvedTransform = null;
            return false;
        }

        if (string.IsNullOrEmpty(relativePath))
        {
            resolvedTransform = root;
            return true;
        }

        resolvedTransform =
            root.Find(
                relativePath);

        return resolvedTransform != null;
    }

    private static Vector3 GetBladeCenter(
        Vector3 tipPosition,
        Vector3 rootPosition)
    {
        return
            (tipPosition + rootPosition) * 0.5f;
    }

    private void TryBeginCutPieceEffects(
        PlayerAttackHitData lethalHit,
        bool isWeakAttackDigging,
        bool includeAdditionalDeathPieces = true)
    {
        var cutPieceTransforms =
            new List<Transform>();

        bool hasCutPieces =
            enemyMeshCutter
                .TryGetCutPieceTransforms(
                    cutPieceTransforms);

        if (!hasCutPieces)
        {
            Debug.LogWarning(
                $"{nameof(StandardEnemyDeathStrategy)}: " +
                "通常攻撃死亡Pieceの生成には成功しましたが、" +
                "生成された切断片を取得できませんでした。");

            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "Death-07 PieceEffects",
                    "TryGetCutPieceTransforms=falseのため切断片Effectsを開始できません。");
            }

            return;
        }

        int meshPieceCount = cutPieceTransforms.Count;
        // 既存2モデル方式では指定された2つだけを使用する。
        // 追加死亡Pieceは従来の切断方式とくい込み死亡時に限り従来どおり扱う。
        if (includeAdditionalDeathPieces)
        {
            PrepareAndAppendAdditionalDeathPieces(cutPieceTransforms);
        }

        if (ShouldRunMeshCutDiagnostics)
        {
            LogMeshCutDiagnostic(
                "Death-07 PieceEffects",
                $"通常攻撃死亡Pieceを{cutPieceTransforms.Count}個取得しました。");
        }

        if (enemyCutPieceBurst == null)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    "Death-08 Burst",
                    $"{nameof(EnemyCutPieceBurst)}がないため吹き飛ばしは開始されません。");
            }
        }
        else
        {
            float? capturedRatio = ReferenceEquals(enemyAttackHitReceiver.LastPlayerAttackHitData, lethalHit)
                ? enemyAttackHitReceiver.LastChainsawRotationRatio
                : null;
            if (!capturedRatio.HasValue && lethalHit.HasChainsawRotationRatio &&
                !float.IsNaN(lethalHit.ChainsawRotationRatio))
            {
                capturedRatio = lethalHit.ChainsawRotationRatio;
            }

            if (!capturedRatio.HasValue)
            {
                Debug.LogWarning(
                    $"{nameof(StandardEnemyDeathStrategy)}: " +
                    "死亡攻撃時のチェンソー回転率が命中情報にないため、" +
                    "切断片は最低回転速度で回転させます。");
            }

            float chainsawRotationRatio = capturedRatio.GetValueOrDefault();
            bool burstStarted =
                enemyCutPieceBurst.BeginBurst(
                    cutPieceTransforms,
                    enemyAttackHitReceiver
                        .LastResolvedKnockbackVelocity,
                    enemyAttackHitReceiver
                        .LastHitSourceDirectionSign,
                    chainsawRotationRatio,
                    meshPieceCount,
                    useLegacyBurst: isWeakAttackDigging);

            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnostic(
                    "Death-08 Burst",
                    $"BeginBurst result={burstStarted}, " +
                    $"PieceCount={cutPieceTransforms.Count}, " +
                    $"ResolvedKnockbackVelocity={enemyAttackHitReceiver.LastResolvedKnockbackVelocity}, " +
                    $"HitSourceDirectionSign={enemyAttackHitReceiver.LastHitSourceDirectionSign:F1}, " +
                    $"ChainsawRotationRatio={chainsawRotationRatio:F3}");
            }
        }

        TryBeginPieceShrink(
            cutPieceTransforms,
            "Death-09 Shrink");
    }

    /// <summary>
    /// 分割方式に依存しない死亡後Piece縮小を開始する。
    /// </summary>
    private void TryBeginPieceShrink(
        IReadOnlyList<Transform> pieceTransforms,
        string diagnosticStage)
    {
        if (enemyCutPieceShrink == null)
        {
            if (ShouldRunMeshCutDiagnostics)
            {
                LogMeshCutDiagnosticWarning(
                    diagnosticStage,
                    $"{nameof(EnemyCutPieceShrink)}がないため縮小処理は開始されません。");
            }
            return;
        }

        bool shrinkStarted =
            enemyCutPieceShrink.BeginShrink(
                pieceTransforms,
                enemyData.DeathShrinkDelay,
                enemyData.DeathShrinkDuration);

        if (ShouldRunMeshCutDiagnostics)
        {
            LogMeshCutDiagnostic(
                diagnosticStage,
                $"BeginShrink result={shrinkStarted}, " +
                $"PieceCount={pieceTransforms.Count}, " +
                $"IsShrinkActive={enemyCutPieceShrink.IsShrinkActive}, " +
                $"Delay={enemyData.DeathShrinkDelay:F3}, Duration={enemyData.DeathShrinkDuration:F3}");
        }
    }

    private static string BuildWorldTrajectorySummary(
        ChainsawAttackTrajectory trajectory)
    {
        if (trajectory == null ||
            trajectory.SampleCount == 0)
        {
            return "World軌跡にサンプルがありません。";
        }

        int lastIndex =
            trajectory.SampleCount - 1;

        ChainsawBladeTrajectorySample firstSample =
            trajectory.Samples[0];

        ChainsawBladeTrajectorySample lastSample =
            trajectory.Samples[lastIndex];

        Vector3 firstCenter =
            (firstSample.TipPosition +
             firstSample.RootPosition) * 0.5f;

        Vector3 lastCenter =
            (lastSample.TipPosition +
             lastSample.RootPosition) * 0.5f;

        return
            $"World軌跡: Samples={trajectory.SampleCount}, " +
            $"FirstCenter={FormatVector3(firstCenter)}, " +
            $"LastCenter={FormatVector3(lastCenter)}, " +
            $"LastTip={FormatVector3(lastSample.TipPosition)}, " +
            $"LastRoot={FormatVector3(lastSample.RootPosition)}, " +
            $"LastSampleTime={lastSample.SampleTime:F4}";
    }

    private static string FormatVector3(
        Vector3 value)
    {
        return
            $"({value.x:F4}, {value.y:F4}, {value.z:F4})";
    }

    private void LogMeshCutDiagnostic(
        string stage,
        string message)
    {
        if (!ShouldRunMeshCutDiagnostics)
        {
            return;
        }

        Debug.Log(
            $"[MeshCutDiagnostic][{stage}] {message}");
    }

    private void LogMeshCutDiagnosticWarning(
        string stage,
        string message)
    {
        if (!ShouldRunMeshCutDiagnostics)
        {
            return;
        }

        Debug.LogWarning(
            $"[MeshCutDiagnostic][{stage}] {message}");
    }
}
