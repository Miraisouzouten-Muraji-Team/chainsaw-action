using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 突進エネミーの攻撃Stateで使用する突進攻撃Strategy。
/// </summary>
/// <remarks>
/// 責務:
/// ・Preparation中は停止し、設定時間経過か予備動作モーション終了の早い方で突進を開始可能にする。
/// ・突進開始地点からChargeDistanceまでを1回の攻撃として扱う。
/// ・Playerに命中しても突進は継続し、指定距離の終端に向けて減速する。
/// ・Stage壁による進行阻害、崖・段差等の進行不能で現在の攻撃を終了する。
/// ・Player命中時に攻撃情報を1回だけ送信する。
/// ・突進中のEffect再生と、終了・中断時の停止を行う。
///
/// 担当しない責務:
/// ・Stateの保持やState遷移。
/// ・攻撃完了後に次の攻撃を継続するかの判定。
/// ・PlayerのHP変更。
/// ・共通のEnemy設定値の保持。
/// </remarks>
[Serializable]
public sealed class ChargeEnemyAttackStrategy :
    IEnemyAttackStrategy,
    IEnemyDebugRayProvider
{
    private const float DIRECTION_EPSILON = 0.001f;
    private const float CHARGE_ARRIVAL_TOLERANCE = 0.01f;
    private const float BLOCKING_NORMAL_THRESHOLD = 0.5f;
    private const float GROUND_NORMAL_TRANSITION_ANGLE = 2f;
    private const int ANIMATION_BASE_LAYER_INDEX = 0;
    internal const string PREPARATION_ANIMATION_TAG = "ChargeEnemyPreparation";
    private static readonly int PreparationSpeedParameterHash =
        Animator.StringToHash("PreparationSpeed");

    [Header("攻撃アニメーション")]
    [Tooltip("予備動作開始時に再生するAnimator Stateのフルパス（例: Base Layer.Preparation）。")]
    [SerializeField]
    private string preparationAnimationStateName = "Base Layer.Preparation";

    [Tooltip("突進開始時に再生するAnimator Stateのフルパス（例: Base Layer.Attack）。")]
    [SerializeField]
    private string attackAnimationStateName = "Base Layer.Attack";

    [SerializeField, Min(0f)]
    [Tooltip("Walkから予備動作へ切り替えるブレンド時間（秒）。")]
    private float walkToPreparationBlendDuration = 0.15f;

    [SerializeField, Min(0f)]
    [Tooltip("連続攻撃時に突進から予備動作へ切り替えるブレンド時間（秒）。")]
    private float attackToPreparationBlendDuration = 0.15f;

    [SerializeField, Min(0f)]
    [Tooltip("予備動作から突進へ切り替えるブレンド時間（秒）。")]
    private float preparationToAttackBlendDuration = 0.10f;

    [Tooltip(
        "1回の突進開始地点から進める最大距離。" +
        "初回はChargeEnemyDataのCharge Distanceを初期値として使用し、" +
        "以降はこのEnemy個体の設定値として保持する。")]
    [SerializeField]
    [Min(0f)]
    private float chargeDistance;

    [Tooltip(
        "突進終端の何m手前から減速するか。0の場合は減速せず従来どおりの速度で進む。" +
        "突進距離より大きい場合は開始時から減速する。")]
    [SerializeField]
    [Min(0f)]
    private float chargeDecelerationDistance = 3f;

    [SerializeField]
    [HideInInspector]
    private bool hasChargeDistanceBeenInitialized;

    [Header("衝突エフェクト")]
    [Tooltip("Stage壁に衝突したときの単発エフェクト。ローカル-Xを壁の外向き法線に合わせる。")]
    [SerializeField]
    private GameObject wallCollisionEffectPrefab;

    [Tooltip("壁用エフェクトの生成から破棄までの秒数。最後の粒子が消えるまでの時間を指定する。")]
    [SerializeField, Min(0.01f)]
    private float wallCollisionEffectLifetime = 2f;

    [Tooltip("Playerへの初回命中時の単発エフェクト。ローカル-Xを接触面の外向き法線に合わせる。")]
    [SerializeField]
    private GameObject playerCollisionEffectPrefab;

    [Tooltip("Player用エフェクトの生成から破棄までの秒数。最後の粒子が消えるまでの時間を指定する。")]
    [SerializeField, Min(0.01f)]
    private float playerCollisionEffectLifetime = 2f;

    [Header("突進中エフェクト")]
    [Tooltip("突進中だけ再生するEffect Prefab。ParticleSystemは実行時にループ再生する。")]
    [SerializeField]
    private GameObject chargeEffectPrefab;

    [Tooltip("Effectの発生位置と向きの基準。未設定ならVisualRootを使用する。")]
    [SerializeField]
    private Transform chargeEffectOrigin;

    private GameObject chargeEffectInstance;
    private ParticleSystem[] chargeEffectParticleSystems;
    private ParticleSystemRenderer[] chargeEffectRenderers;
    private float[] chargeEffectOriginalFlipX;

    private ChargeEnemyData enemyData;

    private GameObject enemyObject;
    private EnemySound enemySound;
    private Transform visualRoot;
    private Rigidbody enemyRigidbody;
    private Collider enemyCollider;
    private Animator animator;

    private int preparationAnimationStateHash;
    private int attackAnimationStateHash;
    private float animatorSpeedBeforePreparation = 1f;
    private AnimatorUpdateMode animatorUpdateModeBeforePreparation;
    private bool hasChangedAnimatorUpdateMode;
    private bool hasAdjustedPreparationAnimationSpeed;
    private bool hasAdjustedPreparationStateSpeed;

    private EnemyPlayerReference playerReference;
    private ChargeEnemyGroundChecker groundChecker;
    private ChargeEnemyShieldClearanceAdjuster shieldClearanceAdjuster;

    private float preparationElapsedTime;
    private float attackDirectionSign = 1f;
    private float chargeStartPositionX;

    private bool isPreparationActive;
    private bool isAttackActive;
    private bool isAttackComplete;
    private bool hasStartedChargeMovement;
    private bool hasDamagedPlayerThisAttack;
    private bool hasWarnedMissingPlayerReceiver;

    /// <summary>
    /// 共通MotorがPlayerへの移動制限を解除してよい、突進中の状態かを返す。
    /// </summary>
    public bool IsAttackMovementActive => isAttackActive && !isAttackComplete;

    public void Initialize(
        EnemyData enemyData,
        GameObject enemyObject,
        Transform visualRoot)
    {
        this.enemyData = enemyData as ChargeEnemyData
            ?? throw new InvalidOperationException(
                $"{nameof(ChargeEnemyAttackStrategy)}には" +
                $"{nameof(ChargeEnemyData)}が必要です。");

        InitializeChargeDistanceIfNeeded(
            this.enemyData.ChargeDistance);

        this.enemyObject = enemyObject
            ? enemyObject
            : throw new ArgumentNullException(nameof(enemyObject));

        enemySound = enemyObject.GetComponent<EnemySound>();

        this.visualRoot = visualRoot
            ? visualRoot
            : throw new InvalidOperationException(
                $"{nameof(ChargeEnemyAttackStrategy)}を使用するEnemyには" +
                "VisualRootの設定が必要です。");

        enemyRigidbody =
            enemyObject.GetComponent<Rigidbody>();

        if (enemyRigidbody == null)
        {
            throw new InvalidOperationException(
                $"{nameof(ChargeEnemyAttackStrategy)}を使用するEnemyには" +
                $"{nameof(Rigidbody)}が必要です。");
        }

        if (enemyRigidbody.isKinematic)
        {
            throw new InvalidOperationException(
                $"{nameof(ChargeEnemyAttackStrategy)}は" +
                "非KinematicのRigidbodyを使用する前提です。");
        }

        // 本体のTrigger Capsuleを選ぶ。死亡時の飛散用Colliderは選択しない。
        enemyCollider = null;
        CapsuleCollider[] bodyColliders = enemyObject.GetComponentsInChildren<CapsuleCollider>();
        foreach (CapsuleCollider candidate in bodyColliders)
        {
            if (candidate.enabled && candidate.isTrigger &&
                candidate.attachedRigidbody == enemyRigidbody)
            {
                enemyCollider = candidate;
                break;
            }
        }

        if (enemyCollider == null)
        {
            throw new InvalidOperationException(
                $"{nameof(ChargeEnemyAttackStrategy)}を使用するEnemyには" +
                $"有効なTriggerの{nameof(CapsuleCollider)}が必要です。");
        }

        shieldClearanceAdjuster =
            enemyObject.GetComponent<ChargeEnemyShieldClearanceAdjuster>();

        InitializeAnimations();

        playerReference =
            new EnemyPlayerReference();

        groundChecker =
            new ChargeEnemyGroundChecker(
                this.enemyData,
                enemyObject.transform,
                enemyRigidbody,
                enemyCollider);

        playerReference.TryGetPlayerTransform(
            out _);
    }

    public void BeginPreparation(
        float initialAttackDirectionSign)
    {
        RestoreAnimatorSettings();
        ResetRuntimeState();
        groundChecker?.ClearDebugRays();

        attackDirectionSign =
            NormalizeDirectionSign(
                initialAttackDirectionSign);

        isPreparationActive = true;
        enemySound?.PlayChargeWindup();
        if (shieldClearanceAdjuster != null)
        {
            shieldClearanceAdjuster.SetAdjustmentActive(true);
        }

        playerReference.TryGetPlayerTransform(
            out _);

        FaceAttackDirection();
        StopHorizontalMovement();

        if (preparationAnimationStateHash == 0 ||
            animator == null ||
            !animator.isActiveAndEnabled)
        {
            return;
        }

        float blendDuration = GetAnimationTargetStateInfo().fullPathHash == attackAnimationStateHash
            ? attackToPreparationBlendDuration
            : walkToPreparationBlendDuration;
        // EnemyStateMachineのAwake時点では、Animatorのパラメーターがまだ初期化されていないことがある。
        bool hasPreparationSpeedParameter = Array.Exists(animator.parameters, parameter =>
            parameter.nameHash == PreparationSpeedParameterHash &&
            parameter.type == AnimatorControllerParameterType.Float);

        if (enemyData.AttackPreparationDuration <= 0f)
        {
            if (hasPreparationSpeedParameter)
            {
                animator.SetFloat(PreparationSpeedParameterHash, 1f);
            }

            PlayAnimation(preparationAnimationStateHash, blendDuration);
            return;
        }

        animatorSpeedBeforePreparation = animator.speed;
        animatorUpdateModeBeforePreparation = animator.updateMode;

        // 予備動作の経過時間はFixedUpdateで計測するため、
        // この間だけAnimatorも物理更新と同じ周期にそろえる。
        if (animator.updateMode != AnimatorUpdateMode.Fixed)
        {
            animator.updateMode = AnimatorUpdateMode.Fixed;
            hasChangedAnimatorUpdateMode = true;
        }

        float preparationSpeed = Mathf.Max(0f, enemyData.PreparationAnimationSpeed);
        // Stateの速度だけを変え、予備動作を停止する設定でもブレンドは進める。
        if (hasPreparationSpeedParameter)
        {
            animator.SetFloat(PreparationSpeedParameterHash, preparationSpeed);
            hasAdjustedPreparationStateSpeed = true;
            animator.speed = 1f;
        }
        else
        {
            // 速度パラメーターを持たないControllerでは従来の速度設定を使う。
            animator.speed = preparationSpeed;
        }

        hasAdjustedPreparationAnimationSpeed = true;
        PlayAnimation(preparationAnimationStateHash, blendDuration);
    }

    public bool UpdatePreparation()
    {
        StopHorizontalMovement();

        if (!isPreparationActive)
        {
            return true;
        }

        float preparationDuration =
            enemyData.AttackPreparationDuration;

        if (preparationDuration <=
            DIRECTION_EPSILON)
        {
            isPreparationActive = false;
            return true;
        }

        preparationElapsedTime +=
            Time.fixedDeltaTime;

        bool hasReachedPreparationDuration =
            preparationElapsedTime >= preparationDuration ||
            Mathf.Approximately(
                preparationElapsedTime,
                preparationDuration);

        // アニメーションが先に終わった場合は、設定した待機時間を残して突進する。
        // Animatorが未設定・無効の場合は、従来どおり時間経過で終了する。
        if (!hasReachedPreparationDuration &&
            !HasPreparationAnimationFinished())
        {
            return false;
        }

        LogPreparationAnimationCompletion();
        isPreparationActive = false;
        return true;
    }

    public void BeginAttack()
    {
        // Animator全体に適用した予備動作用の速度と更新モードを突進前に戻す。
        RestoreAnimatorSettings();
        isPreparationActive = false;
        if (shieldClearanceAdjuster != null)
        {
            shieldClearanceAdjuster.SetAdjustmentActive(false);
        }

        isAttackActive = true;
        isAttackComplete = false;
        hasStartedChargeMovement = false;
        hasDamagedPlayerThisAttack = false;
        hasWarnedMissingPlayerReceiver = false;

        chargeStartPositionX =
            enemyRigidbody.position.x;

        Debug.Log(
            $"[ChargeEnemyReturnDebug] 突進開始。 " +
            $"startX={chargeStartPositionX:F3}, direction={attackDirectionSign:F0}, " +
            $"chargeDistance={chargeDistance:F3}",
            enemyObject);

        FaceAttackDirection();
        PlayAnimation(attackAnimationStateHash, preparationToAttackBlendDuration);
        PlayChargeEffect();
        enemyRigidbody.WakeUp();
    }

    public bool UpdateAttack()
    {
        if (isAttackComplete)
        {
            return true;
        }

        if (!isAttackActive)
        {
            return false;
        }

        UpdateCharge();
        return isAttackComplete;
    }

    public void HandleCollisionEnter(
        EnemyContactInfo collision)
    {
        HandleCollision(collision);
    }

    public void HandleCollisionStay(
        EnemyContactInfo collision)
    {
        HandleCollision(collision);
    }

    private void HandleCollision(EnemyContactInfo collision)
    {
        if (!IsAttackMovementActive || !collision.IsValid)
        {
            return;
        }

        if (playerReference.IsPlayerCollider(
                collision.OtherCollider))
        {
            HandlePlayerCollision(
                collision);
            return;
        }

        if (!IsStageCollider(
                collision.OtherCollider) ||
            !TryGetBlockingContact(
                collision,
                attackDirectionSign,
                out EnemyContactInfo blockingContact))
        {
            return;
        }

        // Stage Layerへの接触だけでは床接触も含まれるため、
        // 現在の突進方向を実際に塞ぐContactがある場合だけ攻撃終了とする。
        CompleteAttack(
            $"Stage壁で進行阻害: collider={collision.OtherCollider.name}, layer={collision.OtherCollider.gameObject.layer}",
            blockingContact);
    }

    public void EndAttack()
    {
        groundChecker?.ClearDebugRays();
        RestoreAnimatorSettings();
        // Death StateでShield PieceへRigidbodyが付く前に、盾の位置補正を解除する。
        if (shieldClearanceAdjuster != null)
        {
            shieldClearanceAdjuster.ResetAdjustment();
        }

        if (isAttackActive || isAttackComplete)
        {
            StopChargeMovement();
        }
        else
        {
            StopHorizontalMovement();
        }

        ResetRuntimeState();
    }

    /// <summary>
    /// 突進で実際に使用した地面判定Rayを提供する。
    /// </summary>
    public void CollectDebugRays(
        List<EnemyDebugRay> debugRays)
    {
        if (debugRays == null)
        {
            throw new ArgumentNullException(
                nameof(debugRays));
        }

        groundChecker?.CollectDebugRays(
            debugRays);
    }

    /// <summary>
    /// 個体側の突進距離がまだ初期化されていない場合だけ、
    /// ChargeEnemyDataの値を初期値としてコピーする。
    /// </summary>
    /// <remarks>
    /// 初期化後はScriptableObjectを継続参照せず、
    /// Enemy個体にシリアライズされた値を攻撃距離として使用する。
    /// </remarks>
    private void InitializeChargeDistanceIfNeeded(
        float defaultChargeDistance)
    {
        if (hasChargeDistanceBeenInitialized)
        {
            return;
        }

        chargeDistance =
            Mathf.Max(
                0f,
                defaultChargeDistance);

        hasChargeDistanceBeenInitialized = true;
    }

    private void UpdateCharge()
    {
        if (enemyData.AttackMoveSpeed <=
            DIRECTION_EPSILON)
        {
            CompleteAttack("AttackMoveSpeedが0以下");
            return;
        }

        float traveledDistance =
            Mathf.Max(
                0f,
                (enemyRigidbody.position.x -
                 chargeStartPositionX) *
                attackDirectionSign);

        float remainingDistance =
            chargeDistance -
            traveledDistance;

        if (remainingDistance <=
            CHARGE_ARRIVAL_TOLERANCE)
        {
            CompleteAttack("ChargeDistance到達");
            return;
        }

        float targetChargeSpeed =
            CalculateChargeSpeed(remainingDistance);

        float maximumStepDistance =
            targetChargeSpeed *
            Time.fixedDeltaTime;

        float expectedMovementDistance =
            Mathf.Min(
                maximumStepDistance,
                remainingDistance);

        bool isGrounded = groundChecker.TryGetCurrentGroundNormal(
            out Vector3 supportingGroundNormal);
        if (!groundChecker.TryGetTraversableGroundNormal(
                attackDirectionSign,
                expectedMovementDistance,
                out Vector3 forwardGroundNormal,
                out EnemyContactInfo blockingWall))
        {
            // 崖・段差・許容外の坂など、既存GroundCheckerが進行不能とした時点で
            // 同一Attack内の方向再評価は行わず再索敵へ返す。
            CompleteAttack(
                $"GroundChecker移動不可: {groundChecker.LastFailureReason}",
                blockingWall);
            return;
        }

        if (!isGrounded)
        {
            // 斜面の継ぎ目等で一時的に非接地ならY速度は重力に任せる。
            float horizontalSpeed = targetChargeSpeed;
            if (Time.fixedDeltaTime > DIRECTION_EPSILON)
            {
                horizontalSpeed = Mathf.Min(
                    horizontalSpeed, remainingDistance / Time.fixedDeltaTime);
            }

            SetHorizontalVelocity(attackDirectionSign * horizontalSpeed);
            PlayChargeMovementStart();
            return;
        }

        Vector3 forwardNormal = new Vector3(
            forwardGroundNormal.x, forwardGroundNormal.y, 0f).normalized;
        Vector3 supportNormal = new Vector3(
            supportingGroundNormal.x, supportingGroundNormal.y, 0f).normalized;

        // 通行確認済みの前方が支持面より急な上り坂なら、その法線で登坂速度を作る。
        // 下り坂や上り勾配が緩くなる境界は支持法線を優先して急な上下動を抑える。
        float forwardRise = -forwardNormal.x * attackDirectionSign;
        float supportRise = -supportNormal.x * attackDirectionSign;
        bool isSteeperUphillAhead = forwardRise > DIRECTION_EPSILON &&
            forwardRise > supportRise + DIRECTION_EPSILON;
        Vector3 movementNormal = isSteeperUphillAhead ||
            Vector3.Angle(forwardNormal, supportNormal) <= GROUND_NORMAL_TRANSITION_ANGLE
                ? forwardNormal : supportNormal;
        Vector3 movementDirection = Vector3.ProjectOnPlane(
            Vector3.right * attackDirectionSign, movementNormal).normalized;

        float horizontalSpeedRatio = Mathf.Abs(movementDirection.x);
        if (horizontalSpeedRatio <= DIRECTION_EPSILON)
        {
            CompleteAttack("斜面の進行方向を計算できません");
            return;
        }

        float targetSpeed = targetChargeSpeed;
        if (Time.fixedDeltaTime > DIRECTION_EPSILON)
        {
            // ChargeDistanceは従来どおりX変位で測るため、X成分で終端速度を制限する。
            targetSpeed = Mathf.Min(
                targetSpeed,
                remainingDistance / (horizontalSpeedRatio * Time.fixedDeltaTime));
        }

        // 法線切替時、旧水平速度を新しい斜面への食い込み速度として保持しない。
        SetChargeVelocity(movementDirection, supportNormal, targetSpeed);
        PlayChargeMovementStart();
    }

    private void PlayChargeMovementStart()
    {
        if (hasStartedChargeMovement)
        {
            return;
        }

        hasStartedChargeMovement = true;
        enemySound?.PlayCharge();
    }

    /// <summary>
    /// 設定された残距離から突進速度を決定する。
    /// 終端付近の速度を残距離の平方根に比例させ、急停止せず減速させる。
    /// </summary>
    private float CalculateChargeSpeed(float remainingDistance)
    {
        float maximumSpeed = enemyData.AttackMoveSpeed;
        if (chargeDecelerationDistance <= DIRECTION_EPSILON ||
            remainingDistance >= chargeDecelerationDistance)
        {
            return maximumSpeed;
        }

        return maximumSpeed * Mathf.Sqrt(
            Mathf.Clamp01(remainingDistance / chargeDecelerationDistance));
    }

    /// <summary>
    /// Playerへの初回命中だけダメージとEffectを適用する。命中後も突進は続ける。
    /// </summary>
    private void HandlePlayerCollision(
        EnemyContactInfo collision)
    {
        if (hasDamagedPlayerThisAttack)
        {
            return;
        }

        hasDamagedPlayerThisAttack = true;
        enemySound?.PlayCrash();
        // HP変更通知でPlayerが移動・無効化される前に、命中時点の表面座標を確定する。
        Vector3 impactPoint = default;
        bool hasImpactPoint = playerCollisionEffectPrefab != null &&
            groundChecker.TryGetImpactPoint(collision, attackDirectionSign, out impactPoint);

        float damage = enemyData.AttackPower * (enemyData.AttackContactDamagePercent / 100f);
        if (damage > 0f)
        {
            if (playerReference.TryGetAttackHitReceiver(
                    requireActiveAndEnabled: true,
                    out IAttackHitReceiver playerAttackHitReceiver,
                    out _))
            {
                playerAttackHitReceiver.ReceiveAttackHit(
                    new EnemyAttackHitData(
                        enemyData,
                        damage));
            }
            else if (!hasWarnedMissingPlayerReceiver)
            {
                Debug.LogWarning(
                    $"{nameof(ChargeEnemyAttackStrategy)}: " +
                    "Playerに有効なIAttackHitReceiverの実装がありません。",
                    enemyObject);

                hasWarnedMissingPlayerReceiver = true;
            }
        }

        // 貫通中の接触継続でEffectが毎物理更新生成されないよう、最初の命中時だけ出す。
        if (hasImpactPoint)
        {
            SpawnCollisionEffect(
                playerCollisionEffectPrefab,
                playerCollisionEffectLifetime,
                impactPoint,
                collision.Normal);
        }
    }

    private void CompleteAttack(
        string completionReason,
        EnemyContactInfo blockingWall = default)
    {
        if (isAttackComplete)
        {
            return;
        }

        StopChargeMovement();

        float traveledDistance =
            Mathf.Abs(
                enemyRigidbody.position.x -
                chargeStartPositionX);

        Debug.Log(
            $"[ChargeEnemyReturnDebug] 突進完了。 " +
            $"reason={completionReason}, startX={chargeStartPositionX:F3}, " +
            $"currentX={enemyRigidbody.position.x:F3}, traveled={traveledDistance:F3}",
            enemyObject);

        isAttackActive = false;
        isAttackComplete = true;
        StopChargeEffect();

        if (blockingWall.IsValid)
        {
            enemySound?.PlayCrash();
        }

        if (wallCollisionEffectPrefab != null && blockingWall.IsValid &&
            groundChecker.TryGetImpactPoint(blockingWall, attackDirectionSign, out Vector3 impactPoint))
        {
            SpawnCollisionEffect(
                wallCollisionEffectPrefab,
                wallCollisionEffectLifetime,
                impactPoint,
                blockingWall.Normal);
        }
    }

    /// <summary>
    /// ChargeEnemyの見た目に属するAnimatorを見つけ、再生対象のStateを検証する。
    /// Animatorの設定不備があっても、物理移動と攻撃の進行は妨げない。
    /// </summary>
    private void InitializeAnimations()
    {
        animator = visualRoot.GetComponent<Animator>();
        if (animator == null)
        {
            animator = visualRoot.GetComponentInChildren<Animator>(true);
        }

        if (animator == null || animator.runtimeAnimatorController == null)
        {
            Debug.LogWarning(
                $"{nameof(ChargeEnemyAttackStrategy)}: VisualRoot以下に" +
                "AnimatorとAnimator Controllerを設定してください。" +
                "アニメーションを再生せず、攻撃処理は継続します。",
                enemyObject);
            return;
        }

        preparationAnimationStateHash = GetAnimationStateHash(
            preparationAnimationStateName);
        attackAnimationStateHash = GetAnimationStateHash(
            attackAnimationStateName);
    }

    private int GetAnimationStateHash(string stateName)
    {
        if (string.IsNullOrWhiteSpace(stateName))
        {
            Debug.LogWarning(
                $"{nameof(ChargeEnemyAttackStrategy)}: " +
                "Animator State名が空です。対応するモーションを再生できません。",
                enemyObject);
            return 0;
        }

        int stateHash = Animator.StringToHash(stateName);
        if (animator.HasState(ANIMATION_BASE_LAYER_INDEX, stateHash))
        {
            return stateHash;
        }

        Debug.LogWarning(
            $"{nameof(ChargeEnemyAttackStrategy)}: " +
            $"AnimatorにState '{stateName}' が見つかりません。" +
            "Animator ControllerとState名を確認してください。",
            enemyObject);
        return 0;
    }

    private void PlayAnimation(int stateHash, float blendDuration)
    {
        if (stateHash == 0 || animator == null || !animator.isActiveAndEnabled)
        {
            return;
        }

        // 被弾後など、同じStateへ入り直す場合も先頭から再生する。
        if (blendDuration <= 0f || animator.speed <= 0f ||
            GetAnimationTargetStateInfo().fullPathHash == stateHash)
        {
            animator.Play(stateHash, ANIMATION_BASE_LAYER_INDEX, 0f);
            return;
        }

        // 固定時間の遷移もAnimator.speedで進むため、開始時の速度で秒数を換算する。
        animator.CrossFadeInFixedTime(stateHash, blendDuration * animator.speed, ANIMATION_BASE_LAYER_INDEX, 0f);
    }

    private AnimatorStateInfo GetAnimationTargetStateInfo()
    {
        return animator.IsInTransition(ANIMATION_BASE_LAYER_INDEX)
            ? animator.GetNextAnimatorStateInfo(ANIMATION_BASE_LAYER_INDEX)
            : animator.GetCurrentAnimatorStateInfo(ANIMATION_BASE_LAYER_INDEX);
    }

    /// <summary>
    /// 予備動作Stateの再生が1周分終了したかを調べる。
    /// </summary>
    /// <remarks>
    /// ブレンド中も遷移先の予備動作の再生位置を使う。
    /// </remarks>
    private bool HasPreparationAnimationFinished()
    {
        if (animator == null ||
            !animator.isActiveAndEnabled ||
            preparationAnimationStateHash == 0)
        {
            return false;
        }

        AnimatorStateInfo stateInfo = GetAnimationTargetStateInfo();

        return stateInfo.fullPathHash == preparationAnimationStateHash &&
               stateInfo.normalizedTime >= 1f;
    }

    /// <summary>
    /// 再生が実際にどこまで進んだかを、攻撃開始直前に確認するための診断ログ。
    /// </summary>
    private void LogPreparationAnimationCompletion()
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (animator == null ||
            preparationAnimationStateHash == 0 ||
            !animator.isActiveAndEnabled)
        {
            return;
        }

        AnimatorStateInfo stateInfo = GetAnimationTargetStateInfo();
        bool isPreparationState =
            stateInfo.fullPathHash == preparationAnimationStateHash;

        Debug.Log(
            $"[ChargeEnemyPreparationAnimation] 終了。 " +
            $"elapsed={preparationElapsedTime:F3}s, " +
            $"duration={enemyData.AttackPreparationDuration:F3}s, " +
            $"normalizedTime={stateInfo.normalizedTime:F3}, " +
            $"isPreparationState={isPreparationState}, " +
            $"isTransitioning={animator.IsInTransition(ANIMATION_BASE_LAYER_INDEX)}, " +
            $"stateSpeedMultiplier={stateInfo.speedMultiplier:F3}, " +
            $"animatorSpeed={animator.speed:F3}",
            enemyObject);
#endif
    }

    private void RestoreAnimatorSettings()
    {
        if (animator != null)
        {
            if (hasAdjustedPreparationStateSpeed && animator.isInitialized)
            {
                animator.SetFloat(PreparationSpeedParameterHash, 1f);
            }

            if (hasAdjustedPreparationAnimationSpeed)
            {
                animator.speed = animatorSpeedBeforePreparation;
            }

            if (hasChangedAnimatorUpdateMode)
            {
                animator.updateMode = animatorUpdateModeBeforePreparation;
            }
        }

        hasAdjustedPreparationAnimationSpeed = false;
        hasAdjustedPreparationStateSpeed = false;
        hasChangedAnimatorUpdateMode = false;
    }

    private void FaceAttackDirection()
    {
        AlignVisualWithHorizontalDirection(
            attackDirectionSign);
    }

    private void AlignVisualWithHorizontalDirection(
        float directionSign)
    {
        if (Mathf.Abs(directionSign) <=
            DIRECTION_EPSILON)
        {
            return;
        }

        visualRoot.rotation =
            Quaternion.LookRotation(
                Vector3.right * Mathf.Sign(directionSign),
                Vector3.up);
    }

    private bool TryGetBlockingContact(
        EnemyContactInfo collision,
        float moveDirectionSign,
        out EnemyContactInfo blockingContact)
    {
        Vector3 moveDirection = Vector3.right * NormalizeDirectionSign(moveDirectionSign);
        float blockingThreshold = Mathf.Min(
            BLOCKING_NORMAL_THRESHOLD,
            Mathf.Max(DIRECTION_EPSILON,
                Mathf.Sin(enemyData.MaxGroundSlopeAngle * Mathf.Deg2Rad)));

        if (!EnemyBlockingContactEvaluator.TryGetBlockingContact(
                collision, moveDirection, blockingThreshold, out _))
        {
            blockingContact = default;
            return false;
        }

        // 共通判定が返す最初のContactが坂道でも、同じCollision内の壁を見逃さない。
        blockingContact = default;
        float strongestBlockingScore = blockingThreshold;
        bool hasBlockingContact = false;
        bool isTraversableSlopeEntrance =
            groundChecker.IsTraversableSlopeEntrance(
                collision.OtherCollider,
                moveDirectionSign);
        for (int i = 0; i < collision.ContactCount; i++)
        {
            EnemyContactInfo contact = collision.GetContact(i);
            float blockingScore = -Vector3.Dot(contact.Normal, moveDirection);
            if (blockingScore < blockingThreshold)
            {
                continue;
            }

            // 地面として通行できる傾斜のContactは、進行方向に逆らっても壁ではない。
            if (contact.Normal.y > DIRECTION_EPSILON &&
                Vector3.Angle(contact.Normal, Vector3.up) <= enemyData.MaxGroundSlopeAngle)
            {
                continue;
            }

            // 回転Colliderの通行可能な坂では、入口端面だけが壁相当の法線になる。
            // 同じColliderの斜面上面が直前方へ連続すると確認できた場合だけ除外する。
            if (isTraversableSlopeEntrance)
            {
                continue;
            }

            if (!hasBlockingContact || blockingScore > strongestBlockingScore)
            {
                blockingContact = contact;
                strongestBlockingScore = blockingScore;
                hasBlockingContact = true;
            }
        }

        return hasBlockingContact;
    }

    private bool IsStageCollider(
        Collider targetCollider)
    {
        int targetLayerMask =
            1 << targetCollider.gameObject.layer;

        return (enemyData.StageLayerMask.value &
                targetLayerMask) != 0;
    }

    /// <summary>
    /// 突進用EffectはEnemyごとに1つだけ生成し、再突進時にも使い回す。
    /// VisualRoot以下に追従させ、突進開始のたびに粒子を先頭から再生する。
    /// </summary>
    private void PlayChargeEffect()
    {
        if (chargeEffectPrefab == null)
        {
            return;
        }

        if (chargeEffectInstance == null)
        {
            Transform effectParent = visualRoot;
            if (chargeEffectOrigin != null)
            {
                // Enemy外に生成すると、死亡・破棄時にEffectだけ残る恐れがある。
                if (chargeEffectOrigin == enemyObject.transform ||
                    chargeEffectOrigin.IsChildOf(enemyObject.transform))
                {
                    effectParent = chargeEffectOrigin;
                }
                else
                {
                    Debug.LogWarning(
                        $"{nameof(ChargeEnemyAttackStrategy)}: " +
                        "Charge Effect OriginはEnemy以下のTransformを指定してください。" +
                        "VisualRootを使用します。",
                        enemyObject);
                }
            }

            chargeEffectInstance = UnityEngine.Object.Instantiate(
                chargeEffectPrefab,
                effectParent,
                false);

            // PrefabのScaleは維持し、発生位置と向きだけOriginへ合わせる。
            chargeEffectInstance.transform.localPosition = Vector3.zero;
            chargeEffectInstance.transform.localRotation = Quaternion.identity;

            // Rootが空GameObjectでも、子ParticleSystemを全て取得する。
            chargeEffectParticleSystems =
                chargeEffectInstance.GetComponentsInChildren<ParticleSystem>(true);

            // 再利用時に反転状態が累積しないよう、Prefab由来の値を初回生成時に保存する。
            chargeEffectRenderers =
                chargeEffectInstance.GetComponentsInChildren<ParticleSystemRenderer>(true);
            chargeEffectOriginalFlipX = new float[chargeEffectRenderers.Length];

            for (int i = 0; i < chargeEffectRenderers.Length; i++)
            {
                chargeEffectOriginalFlipX[i] = chargeEffectRenderers[i].flip.x;
            }

            foreach (ParticleSystem particleSystem in chargeEffectParticleSystems)
            {
                ParticleSystem.MainModule main = particleSystem.main;
                main.loop = true;
                // Prefab側のStopActionで再利用インスタンスが消えないようにする。
                main.stopAction = ParticleSystemStopAction.None;
            }
        }

        ApplyChargeEffectFacing();
        chargeEffectInstance.SetActive(true);

        // 毎回先頭から再生。親と子の両方がParticleSystemでも重複再生しない。
        foreach (ParticleSystem particleSystem in chargeEffectParticleSystems)
        {
            if (particleSystem == null || !particleSystem.gameObject.activeInHierarchy)
            {
                continue;
            }

            particleSystem.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            particleSystem.Play(false);
        }
    }

    private void ApplyChargeEffectFacing()
    {
        // 左突進時のPrefabの見た目を基準とする。
        // Billboardは親Transformの回転だけでは描画が反転しないため、右突進時のみ反転する。
        bool flipHorizontally = attackDirectionSign > 0f;

        for (int i = 0; i < chargeEffectRenderers.Length; i++)
        {
            ParticleSystemRenderer particleRenderer = chargeEffectRenderers[i];
            if (particleRenderer == null)
            {
                continue;
            }

            Vector3 flip = particleRenderer.flip;
            float originalFlipX = chargeEffectOriginalFlipX[i];
            flip.x = flipHorizontally ? 1f - originalFlipX : originalFlipX;
            particleRenderer.flip = flip;
        }
    }

    private void StopChargeEffect()
    {
        if (chargeEffectInstance == null || !chargeEffectInstance.activeSelf)
        {
            return;
        }

        if (chargeEffectParticleSystems != null)
        {
            foreach (ParticleSystem particleSystem in chargeEffectParticleSystems)
            {
                if (particleSystem != null && particleSystem.gameObject.activeInHierarchy)
                {
                    particleSystem.Stop(
                        false,
                        ParticleSystemStopBehavior.StopEmittingAndClear);
                }
            }
        }

        chargeEffectInstance.SetActive(false);
    }

    private void SpawnCollisionEffect(
        GameObject prefab,
        float lifetime,
        Vector3 point,
        Vector3 contactNormal)
    {
        EnemyChargeImpactEffect.Spawn(prefab, lifetime, point, contactNormal,
            Vector2.right * attackDirectionSign, attackDirectionSign > 0f);
    }

    /// <summary>
    /// 接地中だけ突進速度を地面接線へ合わせ、地面法線方向の落下速度は保持する。
    /// </summary>
    private void SetChargeVelocity(
        Vector3 movementDirection,
        Vector3 groundNormal,
        float targetSpeed)
    {
        Vector3 currentVelocity = enemyRigidbody.linearVelocity;
        float normalVelocity = Mathf.Min(0f, Vector3.Dot(currentVelocity, groundNormal));
        Vector3 targetVelocity = movementDirection * targetSpeed +
            groundNormal * normalVelocity;
        Vector3 velocityChange = targetVelocity - currentVelocity;
        velocityChange.z = 0f;

        if (velocityChange.sqrMagnitude > DIRECTION_EPSILON * DIRECTION_EPSILON)
        {
            enemyRigidbody.AddForce(velocityChange, ForceMode.VelocityChange);
        }

        AlignVisualWithHorizontalDirection(attackDirectionSign);
    }

    private void SetHorizontalVelocity(
        float targetVelocityX)
    {
        AlignVisualWithHorizontalDirection(
            targetVelocityX);

        float currentVelocityX =
            enemyRigidbody.linearVelocity.x;

        float velocityDifference =
            targetVelocityX -
            currentVelocityX;

        if (Mathf.Abs(velocityDifference) <=
            DIRECTION_EPSILON)
        {
            return;
        }

        enemyRigidbody.AddForce(
            new Vector3(
                velocityDifference,
                0f,
                0f),
            ForceMode.VelocityChange);
    }

    /// <summary>
    /// 突進終了時は坂道を進む接線速度を消し、法線方向の落下速度は維持する。
    /// 予備動作時の従来の水平停止処理とは分ける。
    /// </summary>
    private void StopChargeMovement()
    {
        if (enemyRigidbody == null)
        {
            return;
        }

        if (groundChecker != null &&
            groundChecker.TryGetCurrentGroundNormal(out Vector3 supportingGroundNormal))
        {
            Vector3 groundNormal = new Vector3(
                supportingGroundNormal.x, supportingGroundNormal.y, 0f).normalized;
            Vector3 currentVelocity = enemyRigidbody.linearVelocity;
            float normalVelocity = Mathf.Min(0f, Vector3.Dot(currentVelocity, groundNormal));
            Vector3 stoppedVelocity = groundNormal * normalVelocity;
            stoppedVelocity.z = currentVelocity.z;
            enemyRigidbody.linearVelocity = stoppedVelocity;
            return;
        }

        StopHorizontalMovement();
    }

    private void StopHorizontalMovement()
    {
        if (enemyRigidbody == null)
        {
            return;
        }

        Vector3 currentVelocity =
            enemyRigidbody.linearVelocity;

        if (currentVelocity.x == 0f)
        {
            return;
        }

        // 攻撃完了とState終了の両方から呼ばれても、逆向きの停止力を重複させない。
        // X方向だけを停止し、重力等によるY方向の移動は維持する。
        currentVelocity.x = 0f;
        enemyRigidbody.linearVelocity = currentVelocity;
    }

    private void ResetRuntimeState()
    {
        StopChargeEffect();

        isPreparationActive = false;
        isAttackActive = false;
        isAttackComplete = false;
        hasDamagedPlayerThisAttack = false;
        hasWarnedMissingPlayerReceiver = false;

        preparationElapsedTime = 0f;
        chargeStartPositionX = 0f;
    }

    private static float NormalizeDirectionSign(
        float directionSign)
    {
        return directionSign < 0f
            ? -1f
            : 1f;
    }
}
