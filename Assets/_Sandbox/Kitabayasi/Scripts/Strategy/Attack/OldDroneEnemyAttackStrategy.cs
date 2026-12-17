using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;

/// <summary>
/// 旧型ドローンエネミーのAttack State中に、必要ならA*でPlayerへ直接突進できる地点まで移動し、
/// 攻撃前の待機を完了してから、設定距離のホーミング突進・終端減速・停止・後退を実行する攻撃Strategy。
/// 突進中に障害物へ阻まれた場合や進行不能が続いた場合も、
/// 現在の突進を安全に終了する回復シーケンスへ移行し、その1攻撃を完了する。
/// Search / Attackを通した実移動はDroneEnemyPlanarMotorへ委譲し、
/// 障害物への新しい侵入防止と、既存の重なりからの復帰を共通化する。
/// </summary>
/// <remarks>
/// ゲームプレイ上の移動はXY平面でRigidbodyを使用する。
/// State遷移とPlayerのHP変更は担当しない。
/// ホーミング突進中だけEffectを再生し、ブレーキ移行時と攻撃中断時に停止する。
/// Playerへの接触ダメージはAttack Stateの全フェーズで通知し、連続被弾の制御はPlayer側へ委譲する。
/// </remarks>
[Serializable]
[MovedFrom(false, sourceClassName: "DroneEnemyAttackStrategy")]
public sealed class OldDroneEnemyAttackStrategy : IEnemyAttackStrategy
{
    private const string PLAYER_TARGET_COLLIDER_NAME = "Mid_Collider";
    private const float DIRECTION_EPSILON = 0.001f;
    private const float SPEED_EPSILON = 0.01f;
    private const float CHARGE_ARRIVAL_TOLERANCE = 0.01f;
    private const float BLOCKING_NORMAL_THRESHOLD = 0.5f;
    private const float FULL_CIRCLE_DEGREES = 360f;

    [Header("突進距離")]
    [Tooltip("1回の突進で移動するXY平面上の最大距離。ChargeEnemy個体のCharge Distanceと同じ値に設定する。")]
    [SerializeField, Min(0f)]
    private float chargeDistance = 10f;

    [Tooltip("突進終端の何m手前から減速するか。0の場合は減速なし。")]
    [SerializeField, Min(0f)]
    private float chargeDecelerationDistance = 3f;

    [Header("突進中エフェクト")]
    [Tooltip("突進中だけ再生するEffect Prefab。ParticleSystemは実行時にループ再生する。")]
    [SerializeField]
    private GameObject chargeEffectPrefab;

    [Tooltip("Effectの発生位置と向きの基準。未設定ならVisualRootを使用する。")]
    [SerializeField]
    private Transform chargeEffectOrigin;

    [Header("衝突エフェクト")]
    [Tooltip("突進方向を塞ぐ壁に衝突したときの単発エフェクト。")]
    [SerializeField]
    private GameObject wallCollisionEffectPrefab;

    [Tooltip("壁用エフェクトの生成から破棄までの秒数。")]
    [SerializeField, Min(0.01f)]
    private float wallCollisionEffectLifetime = 2f;

    [Tooltip("突進中にPlayerへ最初に命中したときの単発エフェクト。")]
    [SerializeField]
    private GameObject playerCollisionEffectPrefab;

    [Tooltip("Player用エフェクトの生成から破棄までの秒数。")]
    [SerializeField, Min(0.01f)]
    private float playerCollisionEffectLifetime = 2f;

    private GameObject chargeEffectInstance;
    private ParticleSystem[] chargeEffectParticleSystems;
    private ParticleSystemRenderer[] chargeEffectRenderers;
    private float[] chargeEffectOriginalFlipX;
    private bool isChargeEffectFlippedHorizontally;

    private OldDroneEnemyData enemyData;
    private GameObject enemyObject;
    private EnemySound enemySound;
    private Transform visualRoot;
    private Rigidbody enemyRigidbody;
    private BoxCollider enemyBoxCollider;
    private DroneEnemyPlanarMotor planarMotor;
    private DroneEnemyPathNavigator pathNavigator;

    private EnemyPlayerReference playerReference;
    private Collider playerTargetCollider;
    private List<Collider> playerTargetColliderCandidates;

    // 内部フェーズ用の新しいenumを増やさず、現在フェーズの更新処理を保持する。
    private Action updateCurrentPhase;

    private Vector2 lockedPlayerPosition;
    private Vector2 lastChargeProgressPosition;
    private Vector2 baseAttackDirection;
    private Vector2 currentAttackDirection;
    private Vector2 lastAttackDirection = Vector2.right;
    private Vector2 lastHomingPosition;
    private Vector2 retreatStartPosition;
    private Vector2 retreatDirection;
    private float initialAttackDirectionSign = 1f;
    private float baseAttackAngle;
    private float currentAttackAngle;
    private float activeChargeDistance;
    private float traveledChargeDistance;
    private bool hasContactedPlayerDuringCharge;
    private bool hasPlayedPlayerImpactDuringCharge;
    private float preparationElapsedTime;
    private float brakePauseElapsedTime;
    private float brakingSpeed;
    private float homingStallElapsedTime;
    private float retreatElapsedTime;
    private float expectedRetreatDuration;
    private float effectiveRetreatEaseDuration;
    private bool isPreparationActive;
    private bool isPreparationComplete;
    private bool isAttackActive;
    private bool isAttackCycleComplete;
    private bool isHomingActive;
    private bool isRetreatActive;
    private bool hasWarnedMissingPlayerReceiver;
    private bool hasWarnedMissingPlayer;
    private bool hasWarnedMissingPlayerTargetCollider;
    private bool navigationCompletesWithPreparationDelay;

    /// <summary>
    /// プレイヤーとの接触判定は維持し、移動制限だけ解除するホーミング突進中かどうか。
    /// </summary>
    public bool IsAttackMovementActive => isAttackActive && isHomingActive;

    public void Initialize(
        EnemyData enemyData,
        GameObject enemyObject,
        Transform visualRoot)
    {
        this.enemyData =
            enemyData as OldDroneEnemyData
            ?? throw new InvalidOperationException(
                $"{nameof(OldDroneEnemyAttackStrategy)}には" +
                $"{nameof(OldDroneEnemyData)}が必要です。");

        this.enemyObject = enemyObject
            ? enemyObject
            : throw new ArgumentNullException(nameof(enemyObject));

        enemySound = enemyObject.GetComponent<EnemySound>();

        this.visualRoot = visualRoot
            ? visualRoot
            : throw new InvalidOperationException(
                $"{nameof(OldDroneEnemyAttackStrategy)}を使用するEnemyには" +
                "VisualRootが必要です。");

        enemyRigidbody =
            enemyObject.GetComponent<Rigidbody>();

        if (enemyRigidbody == null)
        {
            throw new InvalidOperationException(
                $"{nameof(OldDroneEnemyAttackStrategy)}を使用するEnemyには" +
                $"{nameof(Rigidbody)}が必要です。");
        }

        if (enemyRigidbody.isKinematic)
        {
            throw new InvalidOperationException(
                $"{nameof(OldDroneEnemyAttackStrategy)}は" +
                "非KinematicのRigidbodyを使用する前提です。");
        }

        enemyBoxCollider =
            enemyObject.GetComponent<BoxCollider>();

        if (enemyBoxCollider == null ||
            !enemyBoxCollider.enabled)
        {
            throw new InvalidOperationException(
                $"{nameof(OldDroneEnemyAttackStrategy)}を使用するEnemy本体には" +
                $"有効な{nameof(BoxCollider)}が必要です。");
        }

        playerReference =
            new EnemyPlayerReference();

        planarMotor =
            new DroneEnemyPlanarMotor(
                enemyRigidbody,
                enemyBoxCollider,
                this.enemyData.NavigationObstacleMask,
                IsBlockingMovementCollider);

        pathNavigator =
            new DroneEnemyPathNavigator(
                enemyRigidbody,
                enemyBoxCollider,
                planarMotor,
                this.enemyData.NavigationObstacleMask,
                this.enemyData.PathSafetyMargin,
                this.enemyData.PathSearchPadding,
                this.enemyData.MaximumExpandedPathNodes,
                this.enemyData.WaypointArrivalTolerance,
                this.enemyData.NavigationMoveSpeed,
                this.enemyData.NavigationStallMinimumMoveSpeed,
                this.enemyData.NavigationStallDetectionDuration);

        playerReference.TryGetPlayerTransform(
            out _);
    }

    public void BeginPreparation(float initialAttackDirectionSign)
    {
        ResetRuntimeState();

        isPreparationActive = true;
        this.initialAttackDirectionSign =
            NormalizeDirectionSign(initialAttackDirectionSign);

        if (!TryBeginPlayerApproach(
                usePreparationDelay: true))
        {
            StopPlanarMovement();
            SetPhase(UpdateWaitingForPreparationPlayerLock);
        }
    }

    public bool UpdatePreparation()
    {
        if (isPreparationComplete)
        {
            return true;
        }

        if (isPreparationActive)
        {
            updateCurrentPhase?.Invoke();
        }

        return isPreparationComplete;
    }

    public void BeginAttack()
    {
        if (!isPreparationComplete)
        {
            return;
        }

        isPreparationActive = false;
        isPreparationComplete = false;
        isAttackActive = true;
        isAttackCycleComplete = false;

        BeginHomingAttackPass();
    }

    public bool UpdateAttack()
    {
        if (isAttackCycleComplete)
        {
            return true;
        }

        if (isAttackActive)
        {
            updateCurrentPhase?.Invoke();
        }

        return isAttackCycleComplete;
    }

    public void HandleCollisionEnter(EnemyContactInfo collision)
    {
        HandleCollision(collision, sendPlayerDamage: false);
    }

    public void HandleCollisionStay(EnemyContactInfo collision)
    {
        // 共通Motorは接触開始時にもStayを通知する。Playerへのダメージは
        // Stay（突進のSweep命中を含む）だけで送り、同一接触の二重通知を避ける。
        HandleCollision(collision, sendPlayerDamage: true);
    }

    public void EndAttack()
    {
        isAttackActive = false;
        isHomingActive = false;
        updateCurrentPhase = null;

        StopPlanarMovement();
        ResetRuntimeState();
    }

    private void UpdateWaitingForPreparationPlayerLock()
    {
        StopPlanarMovement();

        TryBeginPlayerApproach(
            usePreparationDelay: true);
    }

    /// <summary>
    /// 現在Playerへ直接突進できるなら攻撃予備動作を進め、
    /// 壁に阻まれている場合だけA*経路追従を開始する。
    /// </summary>
    private bool TryBeginPlayerApproach(
        bool usePreparationDelay)
    {
        if (!TryGetCurrentPlayerNavigationTarget(
                out Vector3 playerTarget))
        {
            return false;
        }

        if (pathNavigator.IsDirectTraversalAvailable(
                playerTarget))
        {
            if (!TryLockCurrentPlayerPosition())
            {
                return false;
            }

            if (usePreparationDelay)
            {
                BeginAttackPreparationDelay();
            }
            else
            {
                CompleteAttackPreparation();
            }

            return true;
        }

        navigationCompletesWithPreparationDelay =
            usePreparationDelay;

        BeginNavigationToPlayer(
            playerTarget);

        return true;
    }

    private void BeginNavigationToPlayer(
        Vector3 playerTarget)
    {
        StopPlanarMovement();

        isHomingActive = false;

        SetPhase(
            UpdateNavigationToPlayer);

        bool hasPath =
            pathNavigator.TryBeginPathToDirectTraversalTarget(
                playerTarget,
                enemyData.AttackRepathInterval);

        if (hasPath &&
            !pathNavigator.HasPath)
        {
            CompleteNavigationToAttack();
        }
    }

    private void UpdateNavigationToPlayer()
    {
        if (!TryGetCurrentPlayerNavigationTarget(
                out Vector3 playerTarget))
        {
            StopPlanarMovement();
            return;
        }

        bool canBeginDirectAttack =
            pathNavigator.UpdatePathToDirectTraversalTarget(
                playerTarget,
                enemyData.AttackRepathDistance,
                enemyData.AttackRepathInterval);

        AlignVisualWithPlanarDirection(
            pathNavigator.RequestedMoveDirection);

        if (!canBeginDirectAttack)
        {
            return;
        }

        CompleteNavigationToAttack();
    }

    private void CompleteNavigationToAttack()
    {
        StopPlanarMovement();

        pathNavigator.Reset();

        if (!TryLockCurrentPlayerPosition())
        {
            SetPhase(
                navigationCompletesWithPreparationDelay
                    ? UpdateWaitingForPreparationPlayerLock
                    : UpdateWaitingForPlayerRelock);

            return;
        }

        if (navigationCompletesWithPreparationDelay)
        {
            BeginAttackPreparationDelay();
        }
        else
        {
            CompleteAttackPreparation();
        }
    }

    private bool TryGetCurrentPlayerNavigationTarget(
        out Vector3 playerTarget)
    {
        if (!TryGetCurrentPlayerTargetPosition(
                out Vector3 currentTargetPosition))
        {
            playerTarget = default;
            return false;
        }

        playerTarget =
            new Vector3(
                currentTargetPosition.x,
                currentTargetPosition.y,
                enemyRigidbody.position.z);

        return true;
    }

    private void BeginAttackPreparationDelay()
    {
        StopPlanarMovement();

        preparationElapsedTime = 0f;
        SetPhase(UpdateAttackPreparationDelay);
        enemySound?.PlayDiveWindup();

        if (enemyData.AttackPreparationDuration <=
            DIRECTION_EPSILON)
        {
            CompleteAttackPreparationDelay();
        }
    }

    private void UpdateAttackPreparationDelay()
    {
        StopPlanarMovement();

        preparationElapsedTime +=
            Time.fixedDeltaTime;

        if (preparationElapsedTime >=
            enemyData.AttackPreparationDuration)
        {
            CompleteAttackPreparationDelay();
        }
    }

    private void CompleteAttackPreparationDelay()
    {
        // 攻撃前の待機中にもPlayerは移動できるため、
        // 突進開始直前に現在位置への直接経路をもう一度確認する。
        if (!TryBeginPlayerApproach(
                usePreparationDelay: false))
        {
            SetPhase(
                UpdateWaitingForPlayerRelock);
        }
    }

    /// <summary>
    /// A*移動と待機を含む攻撃予備動作を完了し、
    /// EnemyAttackStateが攻撃本体を開始できる状態へする。
    /// </summary>
    private void CompleteAttackPreparation()
    {
        StopPlanarMovement();
        pathNavigator.Reset();

        updateCurrentPhase = null;
        isPreparationActive = false;
        isPreparationComplete = true;
    }

    /// <summary>
    /// このPassで固定したロック位置から基準攻撃方向を一度だけ確定し、
    /// 以降のHomingStrength計算ではこの基準方向を変更しない。
    /// </summary>
    private void BeginHomingAttackPass()
    {
        Vector2 currentPosition =
            GetCurrentPlanarPosition();

        Vector2 toLockedPosition =
            lockedPlayerPosition -
            currentPosition;

        if (toLockedPosition.sqrMagnitude <=
            DIRECTION_EPSILON * DIRECTION_EPSILON)
        {
            toLockedPosition =
                Vector2.right *
                initialAttackDirectionSign;
        }

        lastChargeProgressPosition = currentPosition;
        activeChargeDistance = Mathf.Max(0f, chargeDistance);
        traveledChargeDistance = 0f;
        hasContactedPlayerDuringCharge = false;
        hasPlayedPlayerImpactDuringCharge = false;

        lastHomingPosition =
            currentPosition;

        homingStallElapsedTime = 0f;

        baseAttackDirection =
            toLockedPosition.normalized;

        currentAttackDirection =
            baseAttackDirection;

        lastAttackDirection =
            baseAttackDirection;

        baseAttackAngle =
            DirectionToAngle(
                baseAttackDirection);

        currentAttackAngle =
            baseAttackAngle;

        hasWarnedMissingPlayerReceiver = false;

        enemyRigidbody.WakeUp();

        SetPhase(
            UpdateHoming,
            homingActive: true);

        if (activeChargeDistance <= CHARGE_ARRIVAL_TOLERANCE ||
            enemyData.AttackMoveSpeed <= DIRECTION_EPSILON)
        {
            CompleteChargeAtEnd();
            return;
        }

        enemySound?.PlayDive();
        PlayChargeEffect();
        UpdateHoming();
    }

    private void UpdateHoming()
    {
        // ChargeEnemyはX変位で測るが、DroneはXY平面を旋回するため実移動距離を積算する。
        Vector2 currentPosition = GetCurrentPlanarPosition();
        traveledChargeDistance += Vector2.Distance(currentPosition, lastChargeProgressPosition);
        lastChargeProgressPosition = currentPosition;

        float remainingDistance = activeChargeDistance - traveledChargeDistance;
        if (remainingDistance <= CHARGE_ARRIVAL_TOLERANCE ||
            enemyData.AttackMoveSpeed <= DIRECTION_EPSILON)
        {
            CompleteChargeAtEnd();
            return;
        }

        if (HasHomingAttackStalled())
        {
            BeginFailedAttackRecovery();
            return;
        }

        // 命中後も突進は継続するが、通過したPlayerを追って反転しない。
        Vector2 targetAttackDirection = hasContactedPlayerDuringCharge
            ? currentAttackDirection
            : CalculateHomingTargetDirection();

        float targetAttackAngle =
            DirectionToAngle(
                targetAttackDirection);

        float maximumTurnThisStep =
            enemyData.MaximumTurnSpeed *
            Time.fixedDeltaTime;

        currentAttackAngle =
            Mathf.MoveTowardsAngle(
                currentAttackAngle,
                targetAttackAngle,
                maximumTurnThisStep);

        currentAttackDirection =
            AngleToDirection(
                currentAttackAngle);

        lastAttackDirection =
            currentAttackDirection;

        UpdateChargeEffectFacing();

        float targetSpeed = CalculateChargeSpeed(remainingDistance);
        // 最終物理ステップで設定距離を超えないようにする。
        if (Time.fixedDeltaTime > DIRECTION_EPSILON)
        {
            targetSpeed = Mathf.Min(targetSpeed, remainingDistance / Time.fixedDeltaTime);
        }

        bool canApplyFullAttackMovement =
            TrySetPlanarVelocity(currentAttackDirection * targetSpeed, out EnemyContactInfo blockingContact);

        if (!canApplyFullAttackMovement)
        {
            // Motorが突進先の障害物を事前検知した場合は、
            // Collision発生を待たず今回の突進を失敗として回復へ移る。
            BeginFailedAttackRecovery(blockingContact);
        }
    }

    /// <summary>
    /// ホーミング突進中に実移動がほぼ発生していない状態が
    /// 設定時間続いたかを判定する。
    /// </summary>
    /// <remarks>
    /// Collisionだけでは拾えない引っ掛かりへのフェイルセーフとして使用する。
    /// 急ブレーキ・停止・後退中はisHomingActiveがfalseのため判定対象にならない。
    /// </remarks>
    private bool HasHomingAttackStalled()
    {
        float detectionDuration =
            enemyData.AttackStallDetectionDuration;

        float minimumMoveSpeed =
            enemyData.AttackStallMinimumMoveSpeed;

        Vector2 currentPosition =
            GetCurrentPlanarPosition();

        if (detectionDuration <=
                DIRECTION_EPSILON ||
            minimumMoveSpeed <=
                DIRECTION_EPSILON)
        {
            lastHomingPosition =
                currentPosition;

            homingStallElapsedTime = 0f;
            return false;
        }

        float movedDistance =
            Vector2.Distance(
                currentPosition,
                lastHomingPosition);

        lastHomingPosition =
            currentPosition;

        float minimumMoveDistance =
            minimumMoveSpeed *
            Time.fixedDeltaTime;

        if (movedDistance >
            minimumMoveDistance)
        {
            homingStallElapsedTime = 0f;
            return false;
        }

        homingStallElapsedTime +=
            Time.fixedDeltaTime;

        return homingStallElapsedTime >=
               detectionDuration;
    }

    /// <summary>
    /// HomingStrengthは「どこを目指すか」だけを決める。
    /// 実際にそこへ向きを変える速さはMaximumTurnSpeedで別に制限する。
    /// </summary>
    private Vector2 CalculateHomingTargetDirection()
    {
        if (!TryGetCurrentPlayerTargetPosition(
                out Vector3 playerTargetPosition))
        {
            return baseAttackDirection;
        }

        Vector2 toCurrentPlayer =
            new Vector2(
                playerTargetPosition.x,
                playerTargetPosition.y) -
            GetCurrentPlanarPosition();

        if (toCurrentPlayer.sqrMagnitude <=
            DIRECTION_EPSILON * DIRECTION_EPSILON)
        {
            return baseAttackDirection;
        }

        float playerAngle =
            DirectionToAngle(
                toCurrentPlayer.normalized);

        float homingStrength01 =
            Mathf.Clamp01(
                enemyData.HomingStrength /
                100f);

        float targetAngle =
            baseAttackAngle +
            Mathf.DeltaAngle(
                baseAttackAngle,
                playerAngle) *
            homingStrength01;

        return AngleToDirection(
            targetAngle);
    }

    /// <summary>
    /// ChargeEnemyと同じ残距離の平方根による減速。終点手前から滑らかに速度を落とす。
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

    private void CompleteChargeAtEnd()
    {
        // 正常終了時はすでに終端減速済み。追加のブレーキ移動で距離を超えないようにする。
        StopChargeEffect();
        CompleteBraking();
    }

    private void BeginBraking()
    {
        isHomingActive = false;
        StopChargeEffect();

        if (lastAttackDirection.sqrMagnitude <=
            DIRECTION_EPSILON * DIRECTION_EPSILON)
        {
            lastAttackDirection =
                currentAttackDirection.sqrMagnitude >
                DIRECTION_EPSILON * DIRECTION_EPSILON
                    ? currentAttackDirection.normalized
                    : baseAttackDirection;
        }

        brakingSpeed =
            Mathf.Max(
                0f,
                Vector2.Dot(
                    GetCurrentPlanarVelocity(),
                    lastAttackDirection.normalized));

        SetPhase(
            UpdateBraking);

        if (brakingSpeed <=
                SPEED_EPSILON ||
            enemyData.BrakingDeceleration <=
                DIRECTION_EPSILON)
        {
            CompleteBraking();
        }
    }

    private void UpdateBraking()
    {
        brakingSpeed =
            Mathf.MoveTowards(
                brakingSpeed,
                0f,
                enemyData.BrakingDeceleration *
                Time.fixedDeltaTime);

        if (brakingSpeed <=
            SPEED_EPSILON)
        {
            CompleteBraking();
            return;
        }

        SetPlanarVelocity(
            lastAttackDirection.normalized *
            brakingSpeed);
    }

    private void CompleteBraking()
    {
        brakingSpeed = 0f;

        StopPlanarMovement();

        brakePauseElapsedTime = 0f;

        SetPhase(
            UpdateBrakePause);

        if (enemyData.BrakePauseDuration <=
            DIRECTION_EPSILON)
        {
            BeginRetreatPreparation();
        }
    }

    private void UpdateBrakePause()
    {
        StopPlanarMovement();

        brakePauseElapsedTime +=
            Time.fixedDeltaTime;

        if (brakePauseElapsedTime >=
            enemyData.BrakePauseDuration)
        {
            BeginRetreatPreparation();
        }
    }

    private void BeginRetreatPreparation()
    {
        StopPlanarMovement();

        retreatStartPosition =
            GetCurrentPlanarPosition();

        retreatDirection =
            lastAttackDirection.sqrMagnitude >
            DIRECTION_EPSILON * DIRECTION_EPSILON
                ? -lastAttackDirection.normalized
                : -baseAttackDirection;

        retreatElapsedTime = 0f;
        isRetreatActive = true;

        if (enemyData.RetreatSpeed >
            DIRECTION_EPSILON)
        {
            float constantSpeedDuration =
                enemyData.RetreatDistance /
                enemyData.RetreatSpeed;

            effectiveRetreatEaseDuration =
                Mathf.Clamp(
                    enemyData.RetreatEaseDuration,
                    0f,
                    constantSpeedDuration);

            // EaseIn / EaseOut区間では平均速度が最大速度より低くなるため、
            // 設定距離を維持できるよう、その分だけ理論移動時間を延ばす。
            expectedRetreatDuration =
                constantSpeedDuration +
                effectiveRetreatEaseDuration;
        }
        else
        {
            effectiveRetreatEaseDuration = 0f;
            expectedRetreatDuration = 0f;
        }

        SetPhase(
            UpdateRetreatPreparation);

        if (enemyData.RetreatDistance <=
                DIRECTION_EPSILON ||
            enemyData.RetreatSpeed <=
                DIRECTION_EPSILON)
        {
            CompleteRetreatPreparation();
        }
    }

    private void UpdateRetreatPreparation()
    {
        retreatElapsedTime +=
            Time.fixedDeltaTime;

        float retreatedDistance =
            Vector2.Dot(
                GetCurrentPlanarPosition() -
                retreatStartPosition,
                retreatDirection);

        if (retreatedDistance >=
            enemyData.RetreatDistance)
        {
            CompleteRetreatPreparation();
            return;
        }

        // 壁などで後退量を満たせない場合にAttackが永久停止しないよう、
        // イージング込みの理論移動時間で後退フェーズを打ち切る。
        if (expectedRetreatDuration >
                DIRECTION_EPSILON &&
            retreatElapsedTime >=
                expectedRetreatDuration)
        {
            CompleteRetreatPreparation();
            return;
        }

        float currentRetreatSpeed =
            CalculateCurrentRetreatSpeed();

        bool canApplyFullRetreatMovement =
            TrySetPlanarVelocity(
                retreatDirection *
                currentRetreatSpeed);

        if (!canApplyFullRetreatMovement)
        {
            // 後退先に障害物がある場合はMotorが侵入直前で移動量を制限する。
            // そのまま後退フェーズを続けて壁へ押し付けない。
            CompleteRetreatPreparation();
        }
    }

    /// <summary>
    /// 後退開始と終了だけをSmoothStepで滑らかにし、
    /// 中間区間ではRetreatSpeedを維持する。
    /// </summary>
    private float CalculateCurrentRetreatSpeed()
    {
        float maximumSpeed =
            enemyData.RetreatSpeed;

        if (effectiveRetreatEaseDuration <=
                DIRECTION_EPSILON ||
            expectedRetreatDuration <=
                DIRECTION_EPSILON)
        {
            return maximumSpeed;
        }

        if (retreatElapsedTime <
            effectiveRetreatEaseDuration)
        {
            float easeInTime =
                retreatElapsedTime /
                effectiveRetreatEaseDuration;

            return Mathf.SmoothStep(
                0f,
                maximumSpeed,
                easeInTime);
        }

        float easeOutStartTime =
            expectedRetreatDuration -
            effectiveRetreatEaseDuration;

        if (retreatElapsedTime >
            easeOutStartTime)
        {
            float easeOutTime =
                (retreatElapsedTime -
                 easeOutStartTime) /
                effectiveRetreatEaseDuration;

            return Mathf.SmoothStep(
                maximumSpeed,
                0f,
                easeOutTime);
        }

        return maximumSpeed;
    }

    private void CompleteRetreatPreparation()
    {
        isRetreatActive = false;
        StopPlanarMovement();

        // 後退は次の攻撃開始処理ではなく、現在の1攻撃を安全に終える回復処理として扱う。
        CompleteAttackCycle();
    }

    private void UpdateWaitingForPlayerRelock()
    {
        StopPlanarMovement();

        TryBeginPlayerApproach(
            usePreparationDelay: false);
    }

    private void CompleteAttackCycle()
    {
        if (isAttackCycleComplete)
        {
            return;
        }

        StopPlanarMovement();
        pathNavigator.Reset();
        StopChargeEffect();

        updateCurrentPhase = null;
        isHomingActive = false;
        isRetreatActive = false;
        isAttackActive = false;
        isAttackCycleComplete = true;
    }

    private void HandleCollision(
        EnemyContactInfo collision,
        bool sendPlayerDamage)
    {
        if (!collision.IsValid ||
            collision.OtherCollider == null)
        {
            return;
        }

        // EnemyAttackStateからのみ接触通知を受けるため、予備動作・経路移動・
        // 突進・ブレーキ・停止・後退のどのフェーズでもPlayerへの命中を扱う。
        if (playerReference.IsPlayerCollider(
                collision.OtherCollider))
        {
            if (isHomingActive)
            {
                hasContactedPlayerDuringCharge = true;
                if (!hasPlayedPlayerImpactDuringCharge && playerCollisionEffectPrefab != null &&
                    planarMotor.TryGetImpactContact(collision, currentAttackDirection, out EnemyContactInfo impact))
                {
                    hasPlayedPlayerImpactDuringCharge = true;
                    PlayCollisionEffect(playerCollisionEffectPrefab, playerCollisionEffectLifetime, impact);
                }
            }

            if (sendPlayerDamage)
            {
                SendPlayerContactDamage();
            }

            return;
        }

        // 障害物に対する既存のフェーズ制限は維持する。
        if (!isAttackActive)
        {
            return;
        }

        if (isRetreatActive)
        {
            // 事前Sweepと実接触の両方で、同じNavigationObstacleMaskを
            // 「後退を塞ぐStage障害物」の基準として使用する。
            if (IsNavigationObstacleCollider(
                    collision.OtherCollider) &&
                TryGetBlockingContact(
                    collision,
                    retreatDirection,
                    out _))
            {
                CompleteRetreatPreparation();
            }

            return;
        }

        if (!isHomingActive)
        {
            return;
        }

        if (!TryGetBlockingContact(
                collision,
                out EnemyContactInfo blockingContact))
        {
            return;
        }

        // Player以外のColliderが現在の突進方向を塞いだ場合も、
        // 現在の1攻撃を安全に終了する回復シーケンスへ移る。
        BeginFailedAttackRecovery(blockingContact);
    }

    /// <summary>
    /// 現在の突進方向に対して十分逆向きの接触法線がある場合だけ、
    /// その接触を「進行を塞ぐ障害物」と判定する。
    /// </summary>
    private bool TryGetBlockingContact(
        EnemyContactInfo collision,
        out EnemyContactInfo blockingContact)
    {
        Vector2 planarMoveDirection =
            currentAttackDirection;

        if (planarMoveDirection.sqrMagnitude <=
            DIRECTION_EPSILON * DIRECTION_EPSILON)
        {
            planarMoveDirection =
                lastAttackDirection;
        }

        if (planarMoveDirection.sqrMagnitude <=
            DIRECTION_EPSILON * DIRECTION_EPSILON)
        {
            planarMoveDirection =
                baseAttackDirection;
        }

        return TryGetBlockingContact(
            collision,
            planarMoveDirection,
            out blockingContact);
    }

    /// <summary>
    /// 指定したゲームプレイ平面上の移動方向に対して十分逆向きの接触法線がある場合だけ、
    /// その接触を「進行を塞ぐ障害物」と判定する。
    /// </summary>
    private bool TryGetBlockingContact(
        EnemyContactInfo collision,
        Vector2 planarMoveDirection,
        out EnemyContactInfo blockingContact)
    {
        if (planarMoveDirection.sqrMagnitude <=
            DIRECTION_EPSILON * DIRECTION_EPSILON)
        {
            blockingContact = default;
            return false;
        }

        Vector3 moveDirection =
            new Vector3(
                planarMoveDirection.x,
                planarMoveDirection.y,
                0f);

        return EnemyBlockingContactEvaluator.TryGetBlockingContact(
            collision,
            moveDirection,
            BLOCKING_NORMAL_THRESHOLD,
            out blockingContact);
    }

    /// <summary>
    /// 攻撃失敗時も通常の突進終了と同じブレーキ・停止・後退を経由し、
    /// 後退完了後は現在の1攻撃を完了してStateMachineの再索敵へ返す。
    /// </summary>
    private void BeginFailedAttackRecovery(EnemyContactInfo blockingContact = default)
    {
        EnemyContactInfo impact = default;
        if (wallCollisionEffectPrefab != null && blockingContact.IsValid)
        {
            planarMotor.TryGetImpactContact(blockingContact, currentAttackDirection, out impact);
        }

        homingStallElapsedTime = 0f;
        BeginBraking();

        // ブレーキ開始で突進を終了するため、同じ壁の接触通知からは再生しない。
        if (impact.IsValid)
        {
            PlayCollisionEffect(wallCollisionEffectPrefab, wallCollisionEffectLifetime, impact);
        }
    }

    private void PlayCollisionEffect(GameObject prefab, float lifetime, EnemyContactInfo contact)
    {
        bool facingRight = Mathf.Abs(currentAttackDirection.x) > DIRECTION_EPSILON
            ? currentAttackDirection.x > 0f
            : chargeEffectInstance != null ? isChargeEffectFlippedHorizontally : initialAttackDirectionSign > 0f;
        EnemyChargeImpactEffect.Spawn(prefab, lifetime, contact.Point, contact.Normal,
            currentAttackDirection, facingRight);
    }

    private void SendPlayerContactDamage()
    {
        // 連続被弾はPlayerAttackHitReceiverの無敵時間で制御する。
        float damage = enemyData.AttackPower * (enemyData.AttackContactDamagePercent / 100f);
        if (damage <= 0f)
        {
            return;
        }

        if (playerReference.TryGetAttackHitReceiver(
                requireActiveAndEnabled: true,
                out IAttackHitReceiver playerAttackHitReceiver,
                out _))
        {
            playerAttackHitReceiver.ReceiveAttackHit(
                new EnemyAttackHitData(
                    enemyData,
                    damage));

            return;
        }

        if (!hasWarnedMissingPlayerReceiver)
        {
            Debug.LogWarning(
                $"{nameof(OldDroneEnemyAttackStrategy)}: " +
                "Playerに有効なIAttackHitReceiverの実装がありません。",
                enemyObject);

            hasWarnedMissingPlayerReceiver = true;
        }
    }

    private bool TryLockCurrentPlayerPosition()
    {
        if (!TryGetCurrentPlayerTargetPosition(
                out Vector3 targetWorldPosition))
        {
            return false;
        }

        lockedPlayerPosition =
            new Vector2(
                targetWorldPosition.x,
                targetWorldPosition.y);

        return true;
    }

    private void SetPlanarVelocity(
        Vector2 targetVelocity)
    {
        TrySetPlanarVelocity(
            targetVelocity);
    }

    private bool TrySetPlanarVelocity(
        Vector2 targetVelocity)
    {
        return TrySetPlanarVelocity(targetVelocity, out _);
    }

    private bool TrySetPlanarVelocity(Vector2 targetVelocity, out EnemyContactInfo blockingContact)
    {
        AlignVisualWithPlanarDirection(
            targetVelocity);

        return planarMotor.TrySetPlanarVelocity(
            targetVelocity, out blockingContact);
    }

    private void AlignVisualWithPlanarDirection(
        Vector2 planarDirection)
    {
        if (planarDirection.sqrMagnitude <=
            DIRECTION_EPSILON * DIRECTION_EPSILON)
        {
            return;
        }

        Vector3 worldDirection =
            new Vector3(
                planarDirection.x,
                planarDirection.y,
                0f).normalized;

        visualRoot.rotation =
            Quaternion.LookRotation(
                worldDirection,
                Vector3.up);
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
                        $"{nameof(OldDroneEnemyAttackStrategy)}: " +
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

            // 再利用時に反転状態が累積しないよう、初回生成時の描画設定を保存する。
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

        // ほぼ垂直な突進では、予備動作開始時の左右方向を初期基準にする。
        bool flipHorizontally = Mathf.Abs(currentAttackDirection.x) > DIRECTION_EPSILON
            ? currentAttackDirection.x > 0f
            : initialAttackDirectionSign > 0f;

        ApplyChargeEffectFacing(flipHorizontally);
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

    private void UpdateChargeEffectFacing()
    {
        if (chargeEffectInstance == null || !chargeEffectInstance.activeSelf ||
            Mathf.Abs(currentAttackDirection.x) <= DIRECTION_EPSILON)
        {
            return;
        }

        // ホーミング中に左右方向が変わったときだけ描画を更新する。
        // ほぼ垂直な間は直前の向きを維持し、左右の判定が不安定になるのを防ぐ。
        bool flipHorizontally = currentAttackDirection.x > 0f;
        if (flipHorizontally != isChargeEffectFlippedHorizontally)
        {
            ApplyChargeEffectFacing(flipHorizontally);
        }
    }

    private void ApplyChargeEffectFacing(bool flipHorizontally)
    {
        isChargeEffectFlippedHorizontally = flipHorizontally;

        // ChargeEnemyと同じく左突進時をPrefab本来の描画方向とする。
        // Billboardは親Transformの回転だけでは左右反転しない場合がある。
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

    private void StopPlanarMovement()
    {
        planarMotor?.StopPlanarMovement();
    }

    private Vector2 GetCurrentPlanarPosition()
    {
        Vector3 position =
            enemyRigidbody.position;

        return new Vector2(
            position.x,
            position.y);
    }

    private Vector2 GetCurrentPlanarVelocity()
    {
        Vector3 velocity =
            enemyRigidbody.linearVelocity;

        return new Vector2(
            velocity.x,
            velocity.y);
    }

    private bool IsBlockingMovementCollider(
        Collider targetCollider)
    {
        // 現在のNavigationObstacleMaskにはPlayer Colliderも含まれ得るため、
        // 実移動の侵入防止ではPlayerを障害物として扱わない。
        return !playerReference.IsPlayerCollider(
            targetCollider);
    }

    private bool IsNavigationObstacleCollider(
        Collider targetCollider)
    {
        if (targetCollider == null)
        {
            return false;
        }

        Transform targetTransform =
            targetCollider.transform;

        if (targetTransform == enemyObject.transform ||
            targetTransform.IsChildOf(
                enemyObject.transform))
        {
            return false;
        }

        int targetLayerMask =
            1 << targetCollider.gameObject.layer;

        return (enemyData.NavigationObstacleMask.value &
                targetLayerMask) != 0;
    }

    /// <summary>
    /// Enemyの経路探索・攻撃位置ロック・突進中追尾に使用するPlayer側の基準位置を取得する。
    /// Player RootはCollider所属判定とDamage Receiver探索に必要なため保持し、
    /// 狙う位置だけをPlayer Root直下のMid_ColliderのBounds中心へ統一する。
    /// </summary>
    private bool TryGetCurrentPlayerTargetPosition(
        out Vector3 targetWorldPosition)
    {
        if (!playerReference.TryGetPlayerTransform(
                out Transform playerTransform))
        {
            playerTargetCollider = null;
            targetWorldPosition = default;

            if (!hasWarnedMissingPlayer)
            {
                Debug.LogWarning(
                    $"{nameof(OldDroneEnemyAttackStrategy)}: " +
                    "Playerを取得できないため、攻撃Targetを取得できません。",
                    enemyObject);

                hasWarnedMissingPlayer = true;
            }

            return false;
        }

        hasWarnedMissingPlayer = false;

        if (playerTargetCollider == null ||
            !playerTargetCollider.enabled ||
            !playerTargetCollider.gameObject.activeInHierarchy ||
            playerTargetCollider.transform.parent != playerTransform ||
            playerTargetCollider.transform.name != PLAYER_TARGET_COLLIDER_NAME)
        {
            playerTargetCollider = null;

            Transform targetTransform =
                playerTransform.Find(
                    PLAYER_TARGET_COLLIDER_NAME);

            if (targetTransform != null &&
                targetTransform.gameObject.activeInHierarchy)
            {
                if (playerTargetColliderCandidates == null)
                {
                    playerTargetColliderCandidates =
                        new List<Collider>(2);
                }

                // Colliderが複数ある場合も、無効なものを飛ばして有効なものを採用する。
                targetTransform.GetComponents(playerTargetColliderCandidates);

                for (int i = 0; i < playerTargetColliderCandidates.Count; i++)
                {
                    Collider candidate = playerTargetColliderCandidates[i];

                    if (candidate == null || !candidate.enabled)
                    {
                        continue;
                    }

                    playerTargetCollider = candidate;
                    break;
                }
            }
        }

        if (playerTargetCollider == null)
        {
            targetWorldPosition = default;

            if (!hasWarnedMissingPlayerTargetCollider)
            {
                Debug.LogWarning(
                    $"{nameof(OldDroneEnemyAttackStrategy)}: " +
                    $"Player Root直下の{PLAYER_TARGET_COLLIDER_NAME}に" +
                    $"有効な{nameof(Collider)}がないため、攻撃位置へ移動できません。",
                    enemyObject);

                hasWarnedMissingPlayerTargetCollider = true;
            }

            return false;
        }

        hasWarnedMissingPlayerTargetCollider = false;
        targetWorldPosition =
            playerTargetCollider.bounds.center;
        return true;
    }

    private void ResetRuntimeState()
    {
        StopChargeEffect();

        updateCurrentPhase = null;
        isPreparationActive = false;
        isPreparationComplete = false;
        isAttackActive = false;
        isAttackCycleComplete = false;
        isHomingActive = false;
        isRetreatActive = false;

        lockedPlayerPosition = Vector2.zero;
        lastChargeProgressPosition = Vector2.zero;
        baseAttackDirection = Vector2.zero;
        currentAttackDirection = Vector2.zero;
        lastAttackDirection = Vector2.right;
        lastHomingPosition = Vector2.zero;
        retreatStartPosition = Vector2.zero;
        retreatDirection = Vector2.zero;
        pathNavigator?.Reset();
        navigationCompletesWithPreparationDelay = false;

        baseAttackAngle = 0f;
        currentAttackAngle = 0f;
        activeChargeDistance = 0f;
        traveledChargeDistance = 0f;
        hasContactedPlayerDuringCharge = false;
        hasPlayedPlayerImpactDuringCharge = false;
        preparationElapsedTime = 0f;
        brakePauseElapsedTime = 0f;
        brakingSpeed = 0f;
        homingStallElapsedTime = 0f;
        retreatElapsedTime = 0f;
        expectedRetreatDuration = 0f;
        effectiveRetreatEaseDuration = 0f;

        hasWarnedMissingPlayerReceiver = false;
        hasWarnedMissingPlayer = false;
        hasWarnedMissingPlayerTargetCollider = false;
    }

    private void SetPhase(
        Action phaseUpdate,
        bool homingActive = false)
    {
        updateCurrentPhase =
            phaseUpdate;

        isHomingActive =
            homingActive;
    }

    private static float NormalizeDirectionSign(
        float directionSign)
    {
        return directionSign < 0f
            ? -1f
            : 1f;
    }

    private static float DirectionToAngle(
        Vector2 direction)
    {
        float angle =
            Mathf.Atan2(
                direction.y,
                direction.x) *
            Mathf.Rad2Deg;

        return Mathf.Repeat(
            angle,
            FULL_CIRCLE_DEGREES);
    }

    private static Vector2 AngleToDirection(
        float angleDegrees)
    {
        float angleRadians =
            angleDegrees *
            Mathf.Deg2Rad;

        return new Vector2(
            Mathf.Cos(angleRadians),
            Mathf.Sin(angleRadians));
    }
}
