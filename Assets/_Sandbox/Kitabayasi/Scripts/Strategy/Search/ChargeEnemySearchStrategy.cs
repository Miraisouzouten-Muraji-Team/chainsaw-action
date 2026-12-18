using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

/// 責務:
/// ・配置時の位置を巡回基準として保持し、物理的に帰還できないと確認した場合だけ地面上で更新する。
/// ・着地イベントや単発のRay判定に依存せず、実際の帰還移動の進捗を確認する。
/// ・左右の移動可能距離を比較し、PatrolOffsetを上限とする巡回区間を決める。
/// ・巡回端または通行可能な地面の終端で停止し、VisualRootだけを指定時間かけて180度反転する。
/// ・巡回中に進行方向を塞ぐ壁面へ衝突した場合は反転する。
/// ・通行可能な斜面に沿って移動し、穴・大きな段差・許容角を超える坂へは進入しない。
/// ・XY平面上でプレイヤーとの距離を判定する。
/// ・EnemyとPlayerのX位置まで水平Rayを飛ばし、区間内の障害物を判定する。
/// ・初期位置への帰還中も索敵を継続し、Player発見時は通常のAlert遷移へ通知する。
/// ・帰還中を含む索敵中にPlayerへ接触した際の攻撃情報を送信する。

[Serializable]
public sealed class ChargeEnemySearchStrategy :
    IEnemySearchStrategy,
    IEnemyDebugRayProvider,
    IEnemyCollisionStayReceiver
{
    private const float ARRIVAL_TOLERANCE = 0.05f;
    private const float DIRECTION_EPSILON = 0.001f;
    // 診断ログで地面法線の変化を記録するための閾値。移動可否の判定には使用しない。
    private const float GROUND_NORMAL_TRANSITION_ANGLE = 2f;
    private const float TEMPORARY_GROUND_LOSS_MAX_SECONDS = 0.3f;
    private const float TEMPORARY_GROUND_LOSS_MAX_HEIGHT_CHANGE = 0.2f;
    private const int ANIMATION_BASE_LAYER_INDEX = 0;
    private const float ANIMATION_SPEED_EPSILON = 0.0001f;
    private const float WALK_STALL_WARNING_SECONDS = 0.75f;
    private const float WALK_PROGRESS_EPSILON = 0.0001f;
    private const float WALK_REPLAY_WINDOW_SECONDS = 1f;
    private const int WALK_REPLAY_WARNING_COUNT = 12;
    private const float RETURN_STALL_CONFIRM_SECONDS = 0.8f;
    private const float RETURN_PROGRESS_SAMPLE_DISTANCE = 0.06f;
    private const float MOVEMENT_DIAGNOSTIC_STALL_SECONDS = 0.25f;
    private const float MOVEMENT_DIAGNOSTIC_LOG_INTERVAL = 1f;
    private const float MOVEMENT_COMMAND_LOG_INTERVAL = 0.5f;
    private const float MOVEMENT_DIAGNOSTIC_MINIMUM_SPEED = 0.1f;
    private const float MOVEMENT_DIAGNOSTIC_PROGRESS_RATIO = 0.1f;
    private const float CONTACT_DIAGNOSTIC_MAX_AGE = 0.25f;
    // 経路の一時的なRay不発で1物理フレームだけ失敗しても巡回方向を即反転させない。
    private const float PATROL_REJECTION_CONFIRM_SECONDS = 0.1f;

    [Header("個体設定")]
    [Tooltip("このChargeEnemyがPlayerを検知する半径。ChargeEnemyDataのDetectionRadiusは使用しない。")]
    [SerializeField]
    [Min(0f)]
    private float detectionRadius;

    [Tooltip("巡回距離の上限と、左右の移動可能距離が同じ場合の優先方向。正数は+X、負数は-X。実行中は安全な方向・距離に自動調整する。")]
    [FormerlySerializedAs("patrolDistance")]
    [SerializeField]
    private float patrolOffset;

    [Header("巡回アニメーション")]
    [Tooltip("帰還・巡回中に再生するAnimator Stateのフルパス（例: Base Layer.Walk）。")]
    [SerializeField]
    private string walkAnimationStateName = "Base Layer.Walk";

    [SerializeField, Min(0f)]
    [Tooltip("突進からWalkへ切り替えるブレンド時間（秒）。")]
    private float attackToWalkBlendDuration = 0.20f;

    [SerializeField, Min(0f)]
    [Tooltip("予備動作が中断され、Walkへ切り替わるときのブレンド時間（秒）。")]
    private float preparationToWalkBlendDuration = 0.20f;

    private ChargeEnemyData enemyData;

    private GameObject enemyObject;
    private Transform enemyTransform;
    private Transform visualRoot;
    private Rigidbody enemyRigidbody;
    private Collider enemyCollider;
    private Animator animator;
    private int walkAnimationStateHash;
    private int lastWalkRequestFrame = -1;

    // Walkの再生位置が止まった場合、Animator側の状態を1度だけ記録する。
    private bool hasWalkProgressSample;
    private bool hasReportedWalkStall;
    private float lastWalkNormalizedTime;
    private float lastWalkProgressTime;
    private float walkReplayWindowStartTime;
    private int walkReplayCount;
    private bool hasReportedRepeatedWalkReplay;
    private bool hasRestoredStoppedAnimatorSpeed;
    private bool hasPausedWalkAnimation;
    private bool isPhysicalMovementStalled;

    private ChargeEnemyGroundChecker groundChecker;

    // 巡回移動が失敗した理由を、直後の折り返しログに渡すために保持する。
    private string lastMovementFailureReason = string.Empty;
    private float patrolMovementRejectionElapsedTime;

    private EnemyPlayerReference playerReference;
    private EnemyPlayerDetectionSensor playerDetectionSensor;

    private Vector3 patrolStartPosition;
    private float activePatrolOffset;

    private float currentMoveDirectionSign;

    private bool isMovingToPatrolEnd;
    private bool isTurning;
    private bool isSearchActive;
    private bool isReturningToPatrolStart;
    private bool isAwaitingGroundForPatrol;
    // 巡回中の一時離地から復帰する場合だけ、巡回方向と終点を再計算せず保持する。
    // Search開始・帰還中の離地からの復帰は引き続き原点への帰還可否を判断する。
    private bool shouldResumePatrolAfterGroundWait;
    private float patrolGroundLossStartedAtFixedTime;
    private float patrolGroundLossStartY;

    // 停滞だけでは帰還不能にせず、下段との高低差・壁接触・通行不可の地形で裏付ける。
    private float returnProgressSampleX;
    private float returnStallElapsedTime;
    private float blockedGroundPathElapsedTime;

    private float turnElapsedTime;

    // 移動指示が物理結果に変換されない停滞だけを診断する。
    // 移動判定や速度制御には使用しない。
    private bool hasPendingMovementDiagnostic;
    private Vector3 diagnosticCommandPosition;
    private Vector3 diagnosticPreCommandVelocity;
    private Vector3 diagnosticTargetVelocity;
    private Vector3 diagnosticMovementDirection;
    private Vector3 diagnosticSupportNormal;
    private float diagnosticStallElapsedTime;
    private float lastMovementStallLogTime = float.NegativeInfinity;
    private bool hasLoggedMovementNormal;
    private Vector3 lastLoggedMovementNormal;
    private float lastMovementCommandLogTime = float.NegativeInfinity;

    private bool hasRecentContactDiagnostic;
    private int diagnosticContactFixedFrame;
    private float diagnosticContactTime;
    private string diagnosticContactColliderName = string.Empty;
    private string diagnosticContactMaterialName = string.Empty;
    private Vector3 diagnosticContactPoint;
    private Vector3 diagnosticContactNormal;
    private Vector3 diagnosticRelativeVelocity;
    private Vector3 diagnosticCollisionImpulse;
    private int diagnosticContactCount;
    private float diagnosticContactBlockingDot = float.PositiveInfinity;

    private Quaternion turnStartRotation;
    private Quaternion turnTargetRotation;

    /// <summary>
    /// このChargeEnemy個体に設定された索敵半径。
    /// </summary>
    public float DetectionRadius => detectionRadius;

    /// <summary>
    /// このChargeEnemy個体に設定された巡回開始地点から折り返し地点までの符号付きオフセット。
    /// </summary>
    public float PatrolOffset => patrolOffset;

    /// <summary>Play中に採用している巡回区間の符号付きX距離。</summary>
    public float ActivePatrolOffset => activePatrolOffset;

    internal bool IsPatrolling => isSearchActive && !isReturningToPatrolStart &&
        !isAwaitingGroundForPatrol && !isTurning &&
        Mathf.Abs(enemyRigidbody.linearVelocity.x) > DIRECTION_EPSILON;

    /// <summary>Play中に使用している巡回基準位置。</summary>
    public Vector3 PatrolStartPosition => patrolStartPosition;

    /// ゲーム開始時の配置位置を初期巡回基準として記録する。
    public void Initialize(
        EnemyData enemyData,
        GameObject enemyObject,
        Transform visualRoot)
    {
        this.enemyData = enemyData as ChargeEnemyData
            ?? throw new InvalidOperationException(
                $"{nameof(ChargeEnemySearchStrategy)}には" +
                $"{nameof(ChargeEnemyData)}が必要です。");

        this.enemyObject = enemyObject
            ?? throw new ArgumentNullException(nameof(enemyObject));

        enemyTransform = enemyObject.transform;

        this.visualRoot = visualRoot
            ? visualRoot
            : throw new InvalidOperationException(
                $"{nameof(ChargeEnemySearchStrategy)}を使用するEnemyには" +
                "VisualRootの設定が必要です。");


        enemyRigidbody =
            enemyObject.GetComponent<Rigidbody>();

        if (enemyRigidbody == null)
        {
            throw new InvalidOperationException(
                $"{nameof(ChargeEnemySearchStrategy)}を使用するEnemyには" +
                $"{nameof(Rigidbody)}が必要です。");
        }

        if (enemyRigidbody.isKinematic)
        {
            throw new InvalidOperationException(
                $"{nameof(ChargeEnemySearchStrategy)}は" +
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
                $"{nameof(ChargeEnemySearchStrategy)}を使用するEnemyには" +
                $"有効なTriggerの{nameof(CapsuleCollider)}が必要です。");
        }

        playerReference =
            new EnemyPlayerReference();

        playerDetectionSensor =
            new EnemyPlayerDetectionSensor(
                enemyTransform,
                playerReference);

        groundChecker = enemyObject.GetComponent<EnemyStateMachine>().ChargeGroundChecker;

        InitializeWalkAnimation();
        ResetWalkProgressSample();

        // 巡回開始位置はSearchStateへ入るたびではなく、
        // ゲーム開始時の位置として固定する。
        patrolStartPosition = enemyRigidbody.position;
        activePatrolOffset = patrolOffset;

        playerReference.TryGetPlayerTransform(
            out _);
    }

    public void BeginSearch()
    {
        playerDetectionSensor.ClearDebugRay();
        groundChecker?.ClearDebugRays();

        isSearchActive = true;
        isTurning = false;
        isMovingToPatrolEnd = true;
        isReturningToPatrolStart = false;
        isAwaitingGroundForPatrol = false;
        shouldResumePatrolAfterGroundWait = false;
        patrolMovementRejectionElapsedTime = 0f;
        turnElapsedTime = 0f;
        ResetReturnProgressTracking();
        ResetMovementDiagnostics();


        // 着地瞬間の通知ではなく、地面上での帰還移動の進捗を確認する。
        DecideReturnOrPatrol();

        Debug.Log(
            $"[ChargeEnemyReturnDebug] Search開始。 " +
            $"patrolStartX={patrolStartPosition.x:F3}, " +
            $"currentX={enemyRigidbody.position.x:F3}, " +
            $"isReturning={isReturningToPatrolStart}, " +
            $"awaitingGround={isAwaitingGroundForPatrol}, " +
            $"patrolOffset={activePatrolOffset:F3}",
            enemyObject);

        if (enemyData.PatrolMoveSpeed > DIRECTION_EPSILON &&
            (isReturningToPatrolStart || Mathf.Abs(activePatrolOffset) > DIRECTION_EPSILON))
        {
            EnsureWalkAnimation();
        }

        playerReference.TryGetPlayerTransform(out _);
    }

    private void DecideReturnOrPatrol()
    {
        if (!groundChecker.IsStandingOnStageGround())
        {
            // 空中を新しい巡回基準にしない。接地を待った後に帰還可否を判定する。
            isAwaitingGroundForPatrol = true;
            isReturningToPatrolStart = false;
            currentMoveDirectionSign = 0f;
            LogSlopeDiagnostic("GroundWaitStarted",
                $"開始時に非接地: {groundChecker.LastSupportFailureReason}", true);
            StopHorizontalMovement();
            return;
        }

        isAwaitingGroundForPatrol = false;
        shouldResumePatrolAfterGroundWait = false;

        float deltaX = patrolStartPosition.x - enemyRigidbody.position.x;

        // Xがほぼ同じなのに別の高さにいるなら、水平移動では旧原点に到達できない。
        // 離れた位置ではRayが一度失敗しても原点を変更せず、実際の帰還を試す。
        if (Mathf.Abs(deltaX) <= ARRIVAL_TOLERANCE &&
            !groundChecker.IsAtGroundHeight(patrolStartPosition.y))
        {
            SetCurrentPositionAsPatrolOrigin();
            return;
        }

        isReturningToPatrolStart = Mathf.Abs(deltaX) > ARRIVAL_TOLERANCE;
        if (isReturningToPatrolStart)
        {
            ResetReturnProgressTracking();
            currentMoveDirectionSign = Mathf.Sign(deltaX);
            AlignVisualWithCurrentMoveDirection();
            return;
        }

        SelectAvailablePatrolDirection();
        AlignVisualWithCurrentMoveDirection();
    }

    private void SetCurrentPositionAsPatrolOrigin()
    {
        // 物理的に接地した位置だけを原点にする。旧原点への帰還要求はここで解除する。
        ResetReturnProgressTracking();
        patrolStartPosition = enemyRigidbody.position;
        isReturningToPatrolStart = false;
        isAwaitingGroundForPatrol = false;
        shouldResumePatrolAfterGroundWait = false;
        isMovingToPatrolEnd = true;
        isTurning = false;
        SelectAvailablePatrolDirection();
        AlignVisualWithCurrentMoveDirection();

        Debug.Log(
            $"[ChargeEnemyReturnDebug] 帰還不能のため巡回基準を更新。 " +
            $"newStart={patrolStartPosition}, patrolOffset={activePatrolOffset:F3}",
            enemyObject);
    }

    private void SelectAvailablePatrolDirection()
    {
        float maximumDistance = Mathf.Abs(patrolOffset);
        if (maximumDistance <= ARRIVAL_TOLERANCE)
        {
            activePatrolOffset = 0f;
            currentMoveDirectionSign = 0f;
            LogSlopeDiagnostic("PatrolDistanceSelection",
                $"巡回距離が閾値以下: patrolOffset={patrolOffset:F3}");
            return;
        }

        float rightDistance = groundChecker.MeasureSafeHorizontalDistance(1f, maximumDistance);
        string rightStopReason = groundChecker.LastPathScanFailureReason;
        float leftDistance = groundChecker.MeasureSafeHorizontalDistance(-1f, maximumDistance);
        string leftStopReason = groundChecker.LastPathScanFailureReason;
        float preferredDirection = Mathf.Sign(patrolOffset);
        float directionSign = rightDistance > leftDistance + DIRECTION_EPSILON
            ? 1f
            : leftDistance > rightDistance + DIRECTION_EPSILON
                ? -1f
                : preferredDirection;
        float selectedDistance = directionSign > 0f ? rightDistance : leftDistance;

        // 壁際の数cmだけを往復してその場で回転し続けるのを防ぐ。
        float minimumPatrolDistance = Mathf.Max(
            ARRIVAL_TOLERANCE,
            enemyCollider.bounds.size.x * 0.5f);
        activePatrolOffset = selectedDistance > minimumPatrolDistance
            ? directionSign * selectedDistance
            : 0f;
        currentMoveDirectionSign = GetPatrolEndDirectionSign();
        LogSlopeDiagnostic("PatrolDistanceSelection",
            $"requested={patrolOffset:F3}, right={rightDistance:F3}, " +
            $"rightStop=({rightStopReason}), left={leftDistance:F3}, " +
            $"leftStop=({leftStopReason}), selected={activePatrolOffset:F3}, " +
            $"minDistance={minimumPatrolDistance:F3}");
    }

    public bool UpdateSearch(
        out float detectedPlayerDirectionSign)
    {
        detectedPlayerDirectionSign = 0f;

        if (!isSearchActive)
        {
            return false;
        }

        UpdateMovementDiagnostics();

        // 帰還はSearch中の移動方法の1つとして扱い、
        // 帰還中でも通常と同じ条件でPlayerを索敵し続ける。
        if (TryDetectPlayer(
                out detectedPlayerDirectionSign))
        {
            StopHorizontalMovement();

            // State遷移要求後にSearchStateが一時的に残っても、
            // 帰還・巡回・接触攻撃を継続しないよう停止する。
            isSearchActive = false;

            return true;
        }

        if (isAwaitingGroundForPatrol)
        {
            StopHorizontalMovement();
            if (groundChecker.IsStandingOnStageGround())
            {
                // 短時間・小さい高低差の離地だけ巡回の継続として扱う。
                // 崖から別の高さへ落下した場合は従来の帰還可否判定へ戻す。
                float waitDuration = Time.fixedTime - patrolGroundLossStartedAtFixedTime;
                float heightChange = Mathf.Abs(enemyRigidbody.position.y - patrolGroundLossStartY);
                if (shouldResumePatrolAfterGroundWait &&
                    waitDuration <= TEMPORARY_GROUND_LOSS_MAX_SECONDS &&
                    heightChange <= TEMPORARY_GROUND_LOSS_MAX_HEIGHT_CHANGE)
                {
                    isAwaitingGroundForPatrol = false;
                    shouldResumePatrolAfterGroundWait = false;
                    patrolMovementRejectionElapsedTime = 0f;
                    LogSlopeDiagnostic("PatrolResumedAfterGroundWait",
                        $"waitSeconds={waitDuration:F3}, heightChange={heightChange:F3}");
                }
                else
                {
                    shouldResumePatrolAfterGroundWait = false;
                    DecideReturnOrPatrol();
                }
            }
            return false;
        }

        if (isReturningToPatrolStart)
        {
            UpdateReturnToPatrolStart();
            return false;
        }

        UpdatePatrol();

        return false;
    }

    public bool TryDetectPlayer(
        out float detectedPlayerDirectionSign)
    {
        detectedPlayerDirectionSign = 0f;

        if (!CanDetectPlayer())
        {
            return false;
        }

        if (!playerReference.TryGetPlayerTransform(
                out Transform playerTransform))
        {
            return false;
        }

        Vector3 searchOrigin =
            GetSearchOrigin();

        float deltaX =
            playerTransform.position.x -
            searchOrigin.x;

        if (Mathf.Abs(deltaX) >
            DIRECTION_EPSILON)
        {
            detectedPlayerDirectionSign =
                Mathf.Sign(deltaX);
        }
        else if (Mathf.Abs(currentMoveDirectionSign) >
                 DIRECTION_EPSILON)
        {
            detectedPlayerDirectionSign =
                currentMoveDirectionSign;
        }
        else
        {
            float patrolDirectionSign =
                GetPatrolEndDirectionSign();

            detectedPlayerDirectionSign =
                Mathf.Abs(patrolDirectionSign) > DIRECTION_EPSILON
                    ? patrolDirectionSign
                    : 1f;
        }

        return true;
    }

    /// <summary>
    /// SearchState中のCollisionを処理する。
    /// Player接触時は攻撃情報を送り、
    /// 進行方向を塞ぐ壁との接触時は巡回方向を反転する。
    /// </summary>
    public void HandleCollisionEnter(
        EnemyContactInfo collision)
    {
        if (!isSearchActive ||
            !collision.IsValid)
        {
            return;
        }

        Collider collidedCollider =
            collision.OtherCollider;

        CaptureCollisionDiagnostic(collision);


        // 帰還中もSearch中であることに変わりはないため、
        // Player接触時は通常巡回中と同じ接触ダメージを与える。
        if (playerReference.IsPlayerCollider(
                collidedCollider))
        {
            // 0%は接触攻撃なし。0ダメージ通知もPlayer側の被弾演出を起動し得る。
            if (enemyData.PatrolContactDamagePercent <= 0f)
            {
                return;
            }

            if (!playerReference.TryGetAttackHitReceiver(
                    requireActiveAndEnabled: false,
                    out IAttackHitReceiver playerAttackHitReceiver,
                    out _))
            {
                Debug.LogWarning(
                    $"{nameof(ChargeEnemySearchStrategy)}: " +
                    "PlayerにIAttackHitReceiverの実装が見つかりません。",
                    enemyObject);

                return;
            }

            float damage =
                enemyData.AttackPower *
                (enemyData.PatrolContactDamagePercent / 100f);

            EnemyAttackHitData attackHitData =
                new EnemyAttackHitData(
                    enemyData,
                    damage);

            playerAttackHitReceiver.ReceiveAttackHit(
                attackHitData);

            return;
        }

    }

    /// <summary>
    /// 移動指示中の物理停止を切り分けるため、
    /// 継続接触のColliderと最も進行を塞ぐ法線を保存する。
    /// この情報は診断ログにのみ使用する。
    /// </summary>
    public void HandleCollisionStay(EnemyContactInfo collision)
    {
        if (isSearchActive)
        {
            CaptureCollisionDiagnostic(collision);

        }
    }

    public void EndSearch()
    {
        playerDetectionSensor.ClearDebugRay();
        groundChecker?.ClearDebugRays();

        isSearchActive = false;
        lastWalkRequestFrame = -1;
        isTurning = false;
        patrolMovementRejectionElapsedTime = 0f;
        isReturningToPatrolStart = false;
        isAwaitingGroundForPatrol = false;
        shouldResumePatrolAfterGroundWait = false;
        ResetReturnProgressTracking();
        ResetMovementDiagnostics();

        StopHorizontalMovement();
        ResumeWalkAnimationIfPaused();
    }

    /// <summary>
    /// 索敵処理で実際に使用した障害物判定Rayと地面判定Rayを提供する。
    /// </summary>
    public void CollectDebugRays(
        List<EnemyDebugRay> debugRays)
    {
        if (debugRays == null)
        {
            throw new ArgumentNullException(
                nameof(debugRays));
        }

        if (playerDetectionSensor.TryGetDebugRay(
                out EnemyDebugRay detectionDebugRay))
        {
            debugRays.Add(
                detectionDebugRay);
        }

        groundChecker?.CollectDebugRays(
            debugRays);
    }

    /// <summary>
    /// 帰還中は通行可能な地面上を物理移動し、停滞に加えて下段への落下・Stage壁接触・
    /// 通行不可の地形が確認されたときだけ原点を変更する。地面を離れたら再接地を待つ。
    /// </summary>
    private void UpdateReturnToPatrolStart()
    {
        if (!groundChecker.IsStandingOnStageGround())
        {
            LogSlopeDiagnostic("GroundLostDuringReturn",
                groundChecker.LastSupportFailureReason, true);
            isReturningToPatrolStart = false;
            isAwaitingGroundForPatrol = true;
            ResetReturnProgressTracking();
            StopHorizontalMovement();
            return;
        }

        float deltaX = patrolStartPosition.x - enemyRigidbody.position.x;
        if (Mathf.Abs(deltaX) <= ARRIVAL_TOLERANCE)
        {
            if (groundChecker.IsAtGroundHeight(patrolStartPosition.y))
            {
                CompleteReturnToPatrolStart();
            }
            else
            {
                HandleUnreachablePatrolOrigin("帰還地点の高さが一致しない");
            }
            return;
        }

        float moveSpeed = enemyData.PatrolMoveSpeed;
        if (moveSpeed <= DIRECTION_EPSILON)
        {
            StopHorizontalMovement();
            return;
        }

        float fixedDeltaTime = Time.fixedDeltaTime;
        if (fixedDeltaTime <= DIRECTION_EPSILON)
        {
            StopHorizontalMovement();
            return;
        }

        currentMoveDirectionSign = Mathf.Sign(deltaX);

        if (HasConfirmedUnreachableReturn(moveSpeed, fixedDeltaTime))
        {
            HandleUnreachablePatrolOrigin("Stage壁・通行不可の地形・下段からの帰還中に進捗がない");
            return;
        }

        // 帰還可能な進行先だけを使用する。通行不可なら停止して既存の進捗監視を継続する。
        if (!TryApplyGroundMovement(
                currentMoveDirectionSign,
                moveSpeed,
                Mathf.Abs(deltaX), out _))
        {
            // 一時的なRayの不発では帰還不能とせず、通行不可が継続した時間を測る。
            if (blockedGroundPathElapsedTime <= 0f)
            {
                LogSlopeDiagnostic("ReturnMovementBlocked", lastMovementFailureReason, true);
            }
            blockedGroundPathElapsedTime += fixedDeltaTime;
            StopHorizontalMovement();
            return;
        }

        blockedGroundPathElapsedTime = 0f;
        EnsureWalkAnimation();
    }

    private void ResetReturnProgressTracking()
    {
        returnProgressSampleX = enemyRigidbody != null ? enemyRigidbody.position.x : 0f;
        returnStallElapsedTime = 0f;
        blockedGroundPathElapsedTime = 0f;
    }

    /// <summary>
    /// 物理ステップをまたいでも帰還方向へ進めず、地形による障害が確認されたときだけ
    /// 帰還不能を確定する。Playerなどによる一時的な停滞では旧原点を保持する。
    /// </summary>
    private bool HasConfirmedUnreachableReturn(float moveSpeed, float fixedDeltaTime)
    {
        float currentX = enemyRigidbody.position.x;
        float progress = (currentX - returnProgressSampleX) * currentMoveDirectionSign;
        float requiredProgress = Mathf.Min(
            RETURN_PROGRESS_SAMPLE_DISTANCE,
            moveSpeed * RETURN_STALL_CONFIRM_SECONDS * 0.25f);

        if (progress >= requiredProgress)
        {
            returnProgressSampleX = currentX;
            returnStallElapsedTime = 0f;

            return false;
        }

        returnStallElapsedTime += fixedDeltaTime;
        if (returnStallElapsedTime < RETURN_STALL_CONFIRM_SECONDS)
        {
            return false;
        }

        float originHeightDifference = patrolStartPosition.y - enemyRigidbody.position.y;
        bool isBelowOriginalPlatform = originHeightDifference >
            Mathf.Max(enemyData.MaxGroundHeightDifference, ARRIVAL_TOLERANCE);

        // 一時的なPlayerによる停滞だけでは原点更新しない。
        // 通行不能な地形が0.8秒続く場合は、衝突前でも帰還不能を確定する。
        return isBelowOriginalPlatform ||
               blockedGroundPathElapsedTime >= RETURN_STALL_CONFIRM_SECONDS;
    }

    private void HandleUnreachablePatrolOrigin(string reason)
    {
        StopHorizontalMovement();
        if (!groundChecker.IsStandingOnStageGround())
        {
            isReturningToPatrolStart = false;
            isAwaitingGroundForPatrol = true;
            return;
        }

        Debug.Log(
            $"[ChargeEnemyReturnDebug] 帰還不可: {reason}。 " +
            $"currentX={enemyRigidbody.position.x:F3}, patrolStartX={patrolStartPosition.x:F3}, " +
            $"currentY={enemyRigidbody.position.y:F3}, patrolStartY={patrolStartPosition.y:F3}, " +
            $"noProgressSeconds={returnStallElapsedTime:F2}",
            enemyObject);
        SetCurrentPositionAsPatrolOrigin();
    }

    private void CompleteReturnToPatrolStart()
    {
        ResetReturnProgressTracking();
        StopHorizontalMovement();
        isReturningToPatrolStart = false;
        isMovingToPatrolEnd = true;
        isTurning = false;
        SelectAvailablePatrolDirection();
        AlignVisualWithCurrentMoveDirection();

        Debug.Log(
            $"[ChargeEnemyReturnDebug] 巡回基準への帰還完了。 " +
            $"currentX={enemyRigidbody.position.x:F3}, patrolStartX={patrolStartPosition.x:F3}, " +
            $"patrolOffset={activePatrolOffset:F3}",
            enemyObject);

        LogWalkAnimationSnapshot("帰還完了・巡回へ切り替え");
        if (enemyData.PatrolMoveSpeed > DIRECTION_EPSILON &&
            Mathf.Abs(activePatrolOffset) > DIRECTION_EPSILON)
        {
            PlayWalkAnimationFromStart();
        }
    }

    /// <summary>
    /// 巡回移動または反転処理を更新する。
    /// </summary>
    private void UpdatePatrol()
    {
        if (Mathf.Abs(activePatrolOffset) <=
            DIRECTION_EPSILON)
        {
            StopHorizontalMovement();
            return;
        }

        if (isTurning)
        {
            UpdateTurn();
            return;
        }

        float targetPositionX =
            GetCurrentPatrolTargetPositionX();

        if (HasReachedPatrolTarget(
                targetPositionX))
        {
            // ゲーム開始時の長距離一括検査が坂入口で早めに止まっても、
            // 実際にそこまで歩いた位置から再検査できれば巡回端を延長する。
            // 配置時のPatrolOffset上限と地面・壁検査の安全条件は維持する。
            if (!TryExtendPatrolEnd())
            {
                LogSlopeDiagnostic("PatrolTurnReachedTarget",
                    $"targetX={targetPositionX:F3}, remainingX={targetPositionX - enemyRigidbody.position.x:F3}");
                BeginTurn();
                return;
            }
        }

        // 空中では地面に沿うY速度を与えず、再接地まで既存の待機処理へ戻す。
        if (!groundChecker.IsStandingOnStageGround())
        {
            LogSlopeDiagnostic("GroundLostDuringPatrol",
                groundChecker.LastSupportFailureReason, true);
            // 巡回中の一時的な接地喪失からの復帰を、原点への帰還と区別する。
            shouldResumePatrolAfterGroundWait = true;
            patrolGroundLossStartedAtFixedTime = Time.fixedTime;
            patrolGroundLossStartY = enemyRigidbody.position.y;
            isAwaitingGroundForPatrol = true;
            StopHorizontalMovement();
            return;
        }

        if (!TryApplyGroundMovement(
                currentMoveDirectionSign,
                enemyData.PatrolMoveSpeed,
                float.PositiveInfinity, out EnemyContactInfo obstacle))
        {
            // 危険と判定したステップには進まず停止する。一時的なRayの不発だけで
            // 向きを変えないよう、短時間継続した失敗のみ反転の根拠にする。
            StopHorizontalMovement();
            patrolMovementRejectionElapsedTime += Time.fixedDeltaTime;
            if (obstacle.IsValid || patrolMovementRejectionElapsedTime >= PATROL_REJECTION_CONFIRM_SECONDS)
            {
                LogSlopeDiagnostic("PatrolTurnMovementRejected", lastMovementFailureReason, true);
                BeginTurn();
            }
            return;
        }

        patrolMovementRejectionElapsedTime = 0f;
        if (enemyData.PatrolMoveSpeed > DIRECTION_EPSILON)
        {
            EnsureWalkAnimation();
        }
    }

    /// <summary>
    /// 巡回開始時の事前検査で短縮した終点を、現在位置から再検査して延長する。
    /// 最大巡回距離と移動方向は変えず、先の地面が再検査で通行可能なときだけ延長する。
    /// </summary>
    private bool TryExtendPatrolEnd()
    {
        float maximumDistance = Mathf.Abs(patrolOffset);
        float previousTargetDistance = Mathf.Abs(activePatrolOffset);
        if (!isMovingToPatrolEnd ||
            Mathf.Abs(currentMoveDirectionSign) <= DIRECTION_EPSILON ||
            previousTargetDistance >= maximumDistance - ARRIVAL_TOLERANCE ||
            !groundChecker.IsStandingOnStageGround())
        {
            return false;
        }

        float traveledDistance = Mathf.Max(0f,
            (enemyRigidbody.position.x - patrolStartPosition.x) * currentMoveDirectionSign);
        float remainingAllowance = maximumDistance - traveledDistance;
        if (remainingAllowance <= ARRIVAL_TOLERANCE)
        {
            return false;
        }

        float additionalSafeDistance = groundChecker.MeasureSafeHorizontalDistance(
            currentMoveDirectionSign, remainingAllowance);
        float extendedTargetDistance = Mathf.Min(
            maximumDistance, traveledDistance + additionalSafeDistance);
        if (extendedTargetDistance <= previousTargetDistance + ARRIVAL_TOLERANCE)
        {
            return false;
        }

        activePatrolOffset = currentMoveDirectionSign * extendedTargetDistance;
        patrolMovementRejectionElapsedTime = 0f;
        LogSlopeDiagnostic("PatrolDistanceExtended",
            $"previous={previousTargetDistance:F3}, extended={extendedTargetDistance:F3}, " +
            $"safeAhead={additionalSafeDistance:F3}, stopReason={groundChecker.LastPathScanFailureReason}");
        return true;
    }

    /// <summary>
    /// 現在向かっている巡回地点のX座標を取得する。
    /// </summary>
    private float GetCurrentPatrolTargetPositionX()
    {
        if (!isMovingToPatrolEnd)
        {
            return patrolStartPosition.x;
        }

        return patrolStartPosition.x +
               activePatrolOffset;
    }

    /// <summary>
    /// ワールドX方向の符号付きPatrolOffsetから、
    /// 巡回端へ向かうX方向の符号を取得する。
    /// </summary>
    private float GetPatrolEndDirectionSign()
    {
        if (Mathf.Abs(activePatrolOffset) <=
            DIRECTION_EPSILON)
        {
            return 0f;
        }

        return Mathf.Sign(activePatrolOffset);
    }

    /// <summary>
    /// VisualRootのローカル+Zを、現在要求している左右移動方向へ合わせる。
    /// </summary>
    private void AlignVisualWithCurrentMoveDirection()
    {
        AlignVisualWithHorizontalDirection(
            currentMoveDirectionSign);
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

    /// <summary>
    /// 現在向かっている巡回地点へ到達したか判定する。
    /// </summary>
    private bool HasReachedPatrolTarget(
        float targetPositionX)
    {
        float remainingDistance =
            (targetPositionX -
             enemyRigidbody.position.x) *
            currentMoveDirectionSign;

        return remainingDistance <=
               ARRIVAL_TOLERANCE;
    }

    /// <summary>
    /// 巡回端での180度反転を開始する。
    /// </summary>
    private void BeginTurn()
    {
        patrolMovementRejectionElapsedTime = 0f;
        StopHorizontalMovement();

        turnElapsedTime = 0f;

        turnStartRotation =
            visualRoot.rotation;

        // Rigidbody / Colliderは固定したまま、
        // 既存仕様と同じワールドY軸周りでVisualRootだけを左右反転する。
        turnTargetRotation =
            Quaternion.AngleAxis(
                180f,
                Vector3.up) *
            turnStartRotation;

        isTurning = true;

        if (enemyData.PatrolTurnDuration <= 0f)
        {
            CompleteTurnImmediately();
        }
    }

    /// <summary>
    /// 反転処理を更新する。
    /// </summary>
    private void UpdateTurn()
    {
        StopHorizontalMovement();

        float turnDuration =
            enemyData.PatrolTurnDuration;

        if (turnDuration <= 0f)
        {
            CompleteTurnImmediately();
            return;
        }

        turnElapsedTime +=
            Time.fixedDeltaTime;

        float progress =
            Mathf.Clamp01(
                turnElapsedTime /
                turnDuration);

        Quaternion nextRotation =
            Quaternion.Slerp(
                turnStartRotation,
                turnTargetRotation,
                progress);

        visualRoot.rotation =
            nextRotation;

        if (progress < 1f)
        {
            return;
        }

        CompleteTurn();
    }

    /// <summary>
    /// 反転時間が0の場合に即座に反転を完了する。
    /// </summary>
    private void CompleteTurnImmediately()
    {
        visualRoot.rotation =
            turnTargetRotation;

        CompleteTurn();
    }

    /// <summary>
    /// 反転完了後、次の巡回地点へ向かう状態へ切り替える。
    /// </summary>
    private void CompleteTurn()
    {
        isTurning = false;

        isMovingToPatrolEnd =
            !isMovingToPatrolEnd;

        currentMoveDirectionSign *= -1f;
    }

    /// <summary>
    /// 既存のAnimator Controllerから帰還・巡回用のWalk Stateを取得する。
    /// </summary>
    private void InitializeWalkAnimation()
    {
        animator = visualRoot.GetComponent<Animator>();
        if (animator == null)
        {
            animator = visualRoot.GetComponentInChildren<Animator>(true);
        }

        if (animator == null || animator.runtimeAnimatorController == null)
        {
            Debug.LogWarning(
                $"{nameof(ChargeEnemySearchStrategy)}: VisualRoot以下に" +
                "AnimatorとAnimator Controllerを設定してください。" +
                "Walkモーションを再生せず、巡回処理は継続します。",
                enemyObject);
            return;
        }

        if (string.IsNullOrWhiteSpace(walkAnimationStateName))
        {
            Debug.LogWarning(
                $"{nameof(ChargeEnemySearchStrategy)}: " +
                "Walk用Animator State名が空です。",
                enemyObject);
            return;
        }

        int stateHash = Animator.StringToHash(walkAnimationStateName);
        if (!animator.HasState(ANIMATION_BASE_LAYER_INDEX, stateHash))
        {
            Debug.LogWarning(
                $"{nameof(ChargeEnemySearchStrategy)}: " +
                $"AnimatorにState '{walkAnimationStateName}' が見つかりません。" +
                "Animator ControllerとState名を確認してください。",
                enemyObject);
            return;
        }

        walkAnimationStateHash = stateHash;
    }

    /// <summary>
    /// 巡回移動中にWalkを維持する。再生が停止した原因を隠さないよう、
    /// State遷移や再生位置の停滞はログで確認できるようにする。
    /// </summary>
    private void EnsureWalkAnimation()
    {
        if (!CanPlayWalkAnimation())
        {
            return;
        }

        if (isPhysicalMovementStalled)
        {
            PauseWalkAnimationWhenStopped();
            return;
        }

        ResumeWalkAnimationIfPaused();

        // 準備モーションではAnimator全体の速度を変更する。
        // Searchでは停止速度を引き継がず、移動中のWalkを再開させる。
        if (Mathf.Abs(animator.speed) <= ANIMATION_SPEED_EPSILON)
        {
            if (!hasRestoredStoppedAnimatorSpeed)
            {
                LogWalkAnimationSnapshot(
                    "Animator.speedが0付近のため、移動中のWalk再生速度を1に復旧");
                hasRestoredStoppedAnimatorSpeed = true;
            }

            animator.speed = 1f;
            ResetWalkProgressSample();
        }

        // Animatorが評価される前に複数回FixedUpdateが走っても同じ指示を出さない。
        if (lastWalkRequestFrame == Time.frameCount)
        {
            return;
        }

        if (animator.IsInTransition(ANIMATION_BASE_LAYER_INDEX))
        {
            AnimatorStateInfo nextState =
                animator.GetNextAnimatorStateInfo(ANIMATION_BASE_LAYER_INDEX);

            if (nextState.fullPathHash == walkAnimationStateHash)
            {
                // 遷移中の再生時刻は進まない場合があるため、ここでは停滞を判定しない。
                ResetWalkProgressSample();
                return;
            }
        }
        else
        {
            AnimatorStateInfo currentState =
                animator.GetCurrentAnimatorStateInfo(ANIMATION_BASE_LAYER_INDEX);

            if (currentState.fullPathHash == walkAnimationStateHash &&
                (currentState.loop || currentState.normalizedTime < 1f))
            {
                MonitorWalkProgress(currentState);
                return;
            }
        }

        // 遷移先がWalk以外、または非ループWalkが終了した場合だけ再生を指示する。
        PlayWalkAnimationFromStart();
    }

    /// <summary>
    /// 帰還完了・Walk以外への遷移など、再生開始を指示する必要がある場合だけ使用する。
    /// </summary>
    private void PlayWalkAnimationFromStart()
    {
        if (!CanPlayWalkAnimation())
        {
            return;
        }

        TrackWalkReplayCount();
        ResetWalkProgressSample();

        AnimatorStateInfo sourceState = animator.IsInTransition(ANIMATION_BASE_LAYER_INDEX)
            ? animator.GetNextAnimatorStateInfo(ANIMATION_BASE_LAYER_INDEX)
            : animator.GetCurrentAnimatorStateInfo(ANIMATION_BASE_LAYER_INDEX);
        float blendDuration = sourceState.IsTag(ChargeEnemyAttackStrategy.PREPARATION_ANIMATION_TAG)
            ? preparationToWalkBlendDuration
            : attackToWalkBlendDuration;

        // 帰還完了や非ループのWalk終了による明示的な再始動は従来どおり行う。
        if (lastWalkRequestFrame == Time.frameCount ||
            sourceState.fullPathHash == walkAnimationStateHash ||
            blendDuration <= 0f || animator.speed <= 0f)
        {
            animator.Play(walkAnimationStateHash, ANIMATION_BASE_LAYER_INDEX, 0f);
        }
        else
        {
            animator.CrossFadeInFixedTime(
                walkAnimationStateHash, blendDuration * animator.speed, ANIMATION_BASE_LAYER_INDEX, 0f);
        }

        lastWalkRequestFrame = Time.frameCount;
    }

    private bool CanPlayWalkAnimation()
    {
        return walkAnimationStateHash != 0 &&
               animator != null &&
               animator.isActiveAndEnabled;
    }

    /// <summary>
    /// WalkのStateに留まったままnormalizedTimeが進まないケースを検出する。
    /// ループStateにいるだけでは正常再生中とは判断できないための診断処理。
    /// </summary>
    private void MonitorWalkProgress(AnimatorStateInfo stateInfo)
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        float currentTime = Time.realtimeSinceStartup;

        if (!hasWalkProgressSample)
        {
            lastWalkNormalizedTime = stateInfo.normalizedTime;
            lastWalkProgressTime = currentTime;
            hasWalkProgressSample = true;
            return;
        }

        if (Mathf.Abs(stateInfo.normalizedTime - lastWalkNormalizedTime) >
            WALK_PROGRESS_EPSILON)
        {
            lastWalkNormalizedTime = stateInfo.normalizedTime;
            lastWalkProgressTime = currentTime;
            hasReportedWalkStall = false;
            return;
        }

        if (!hasReportedWalkStall &&
            currentTime - lastWalkProgressTime >= WALK_STALL_WARNING_SECONDS)
        {
            hasReportedWalkStall = true;
            LogWalkAnimationSnapshot(
                "Walk State中なのにnormalizedTimeが0.75秒以上進んでいない");
        }
#endif
    }

    private void ResetWalkProgressSample()
    {
        hasWalkProgressSample = false;
        hasReportedWalkStall = false;
    }

    /// <summary>
    /// Walkを繰り返し指定しなければ維持できない場合、
    /// Animator Controllerの意図しない遷移を疑えるようにする。
    /// </summary>
    private void TrackWalkReplayCount()
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        float currentTime = Time.realtimeSinceStartup;
        if (currentTime - walkReplayWindowStartTime > WALK_REPLAY_WINDOW_SECONDS)
        {
            walkReplayWindowStartTime = currentTime;
            walkReplayCount = 0;
            hasReportedRepeatedWalkReplay = false;
        }

        walkReplayCount++;
        if (!hasReportedRepeatedWalkReplay &&
            walkReplayCount >= WALK_REPLAY_WARNING_COUNT)
        {
            hasReportedRepeatedWalkReplay = true;
            LogWalkAnimationSnapshot(
                "Walkを1秒間に12回以上再指示している。Controller遷移の上書きを疑う");
        }
#endif
    }

    /// <summary>
    /// 停止原因を絞るため、State・速度・再生Clip・カリング状態をまとめて記録する。
    /// </summary>
    private void LogWalkAnimationSnapshot(string reason)
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (animator == null)
        {
            Debug.LogWarning($"[ChargeEnemyWalkDebug] {reason}: Animatorが見つかりません。", enemyObject);
            return;
        }

        if (!animator.isActiveAndEnabled)
        {
            Debug.LogWarning($"[ChargeEnemyWalkDebug] {reason}: Animatorが無効です。", enemyObject);
            return;
        }

        AnimatorStateInfo currentState =
            animator.GetCurrentAnimatorStateInfo(ANIMATION_BASE_LAYER_INDEX);
        bool isTransitioning =
            animator.IsInTransition(ANIMATION_BASE_LAYER_INDEX);
        int nextStateHash = isTransitioning
            ? animator.GetNextAnimatorStateInfo(ANIMATION_BASE_LAYER_INDEX).fullPathHash
            : 0;

        AnimatorClipInfo[] clips =
            animator.GetCurrentAnimatorClipInfo(ANIMATION_BASE_LAYER_INDEX);
        string clipName = clips.Length > 0 && clips[0].clip != null
            ? clips[0].clip.name
            : "(なし)";

        Debug.LogWarning(
            $"[ChargeEnemyWalkDebug] {reason}. " +
            $"Animator={animator.name}, Controller={animator.runtimeAnimatorController?.name ?? "null"}, " +
            $"WalkState={walkAnimationStateName}, " +
            $"CurrentStateHash={currentState.fullPathHash}, " +
            $"WalkHash={walkAnimationStateHash}, NextStateHash={nextStateHash}, " +
            $"normalizedTime={currentState.normalizedTime:F3}, " +
            $"loop={currentState.loop}, stateSpeed={currentState.speed:F3}, " +
            $"animatorSpeed={animator.speed:F3}, " +
            $"transition={isTransitioning}, clip={clipName}, " +
            $"updateMode={animator.updateMode}, cullingMode={animator.cullingMode}",
            enemyObject);
#endif
    }

    /// <summary>
    /// 接地している間だけ、通行可能な地面の接線方向へ巡回・帰還速度を与える。
    /// 戻り先が近い場合はX座標を超えないよう、接線上の速度を制限する。
    /// </summary>
    private bool TryApplyGroundMovement(
        float directionSign,
        float moveSpeed,
        float remainingHorizontalDistance,
        out EnemyContactInfo obstacle)
    {
        Vector3 currentVelocity = enemyRigidbody.linearVelocity;
        if (!groundChecker.TryMoveOnGround(directionSign, moveSpeed, remainingHorizontalDistance,
                out Vector3 movement, out Vector3 supportNormal, out obstacle))
        {
            lastMovementFailureReason = groundChecker.LastFailureReason;
            return false;
        }

        lastMovementFailureReason = string.Empty;
        Vector3 targetVelocity = movement / Time.fixedDeltaTime;
        RecordMovementCommandDiagnostic(currentVelocity, targetVelocity, movement.normalized,
            supportNormal, moveSpeed);
        AlignVisualWithHorizontalDirection(directionSign);
        return true;
    }

    private void PauseWalkAnimationWhenStopped()
    {
        if (!isSearchActive || hasPausedWalkAnimation || !CanPlayWalkAnimation() ||
            animator.IsInTransition(ANIMATION_BASE_LAYER_INDEX))
        {
            return;
        }

        AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(ANIMATION_BASE_LAYER_INDEX);
        if (state.fullPathHash != walkAnimationStateHash)
        {
            return;
        }

        // 姿勢が動かないのにWalkだけ動く状態を避ける。Search終了時には復帰させる。
        animator.speed = 0f;
        hasPausedWalkAnimation = true;
        ResetWalkProgressSample();
    }

    private void ResumeWalkAnimationIfPaused()
    {
        if (hasPausedWalkAnimation && animator != null)
        {
            animator.speed = 1f;
            hasPausedWalkAnimation = false;
            ResetWalkProgressSample();
        }
    }

    // 診断ログはEditor/Development Buildのみ。移動・折り返し判定には影響させない。
    [System.Diagnostics.Conditional("UNITY_EDITOR")]
    [System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
    private void LogSlopeDiagnostic(string eventName, string details, bool isWarning = false)
    {
        string message =
            $"[ChargeEnemySlopeDebug] event={eventName}, enemy={enemyObject.name}, " +
            $"position={enemyRigidbody.position}, velocity={enemyRigidbody.linearVelocity}, " +
            $"direction={currentMoveDirectionSign:F0}, startX={patrolStartPosition.x:F3}, " +
            $"activeOffset={activePatrolOffset:F3}, " +
            $"toEnd={isMovingToPatrolEnd}, returning={isReturningToPatrolStart}. {details}";

        if (isWarning)
        {
            Debug.LogWarning(message, enemyObject);
        }
        else
        {
            Debug.Log(message, enemyObject);
        }
    }

    /// <summary>
    /// Motorが作った接地移動を解除し、空中ではX速度だけを止める。
    /// </summary>
    private void StopHorizontalMovement()
    {
        if (enemyRigidbody == null)
        {
            return;
        }

        hasPendingMovementDiagnostic = false;
        diagnosticStallElapsedTime = 0f;
        isPhysicalMovementStalled = false;
        PauseWalkAnimationWhenStopped();

        groundChecker?.StopMovement();
    }

    private void RecordMovementCommandDiagnostic(
        Vector3 preCommandVelocity,
        Vector3 targetVelocity,
        Vector3 movementDirection,
        Vector3 supportNormal,
        float targetSpeed)
    {
        diagnosticCommandPosition = enemyRigidbody.position;
        diagnosticPreCommandVelocity = preCommandVelocity;
        diagnosticTargetVelocity = targetVelocity;
        diagnosticMovementDirection = movementDirection;
        diagnosticSupportNormal = supportNormal;
        hasPendingMovementDiagnostic = targetSpeed > MOVEMENT_DIAGNOSTIC_MINIMUM_SPEED;

        bool hasMeaningfulNormalChange = !hasLoggedMovementNormal ||
            Vector3.Angle(lastLoggedMovementNormal, supportNormal) >
            GROUND_NORMAL_TRANSITION_ANGLE;
        if (hasMeaningfulNormalChange &&
            Time.fixedTime - lastMovementCommandLogTime >=
            MOVEMENT_COMMAND_LOG_INTERVAL)
        {
            hasLoggedMovementNormal = true;
            lastLoggedMovementNormal = supportNormal;
            lastMovementCommandLogTime = Time.fixedTime;
            LogSlopeDiagnostic(
                "MovementCommandIssued",
                $"targetVelocity={targetVelocity}, preVelocity={preCommandVelocity}, " +
                $"movementDirection={movementDirection}, supportNormal={supportNormal}");
        }
    }

    private void UpdateMovementDiagnostics()
    {
        if (!hasPendingMovementDiagnostic || enemyRigidbody == null)
        {
            return;
        }

        Vector3 positionDelta =
            enemyRigidbody.position - diagnosticCommandPosition;
        float commandedForwardSpeed = Mathf.Max(
            0f,
            Vector3.Dot(diagnosticTargetVelocity, diagnosticMovementDirection));
        float actualForwardDistance = Mathf.Max(
            0f,
            Vector3.Dot(positionDelta, diagnosticMovementDirection));
        float minimumExpectedDistance = commandedForwardSpeed *
            Time.fixedDeltaTime * MOVEMENT_DIAGNOSTIC_PROGRESS_RATIO;

        if (commandedForwardSpeed <= MOVEMENT_DIAGNOSTIC_MINIMUM_SPEED ||
            actualForwardDistance >= minimumExpectedDistance)
        {
            diagnosticStallElapsedTime = 0f;
            isPhysicalMovementStalled = false;
            return;
        }

        diagnosticStallElapsedTime += Time.fixedDeltaTime;
        if (diagnosticStallElapsedTime >= MOVEMENT_DIAGNOSTIC_STALL_SECONDS)
        {
            isPhysicalMovementStalled = true;
            PauseWalkAnimationWhenStopped();
        }
        if (diagnosticStallElapsedTime < MOVEMENT_DIAGNOSTIC_STALL_SECONDS ||
            Time.fixedTime - lastMovementStallLogTime <
            MOVEMENT_DIAGNOSTIC_LOG_INTERVAL)
        {
            return;
        }

        lastMovementStallLogTime = Time.fixedTime;
        string contactDetails = HasFreshContactDiagnostic()
            ? $"contactCollider={diagnosticContactColliderName}, " +
              $"contactMaterial={diagnosticContactMaterialName}, " +
              $"contactPoint={diagnosticContactPoint}, " +
              $"contactNormal={diagnosticContactNormal}, " +
              $"contactCount={diagnosticContactCount}, " +
              $"relativeVelocity={diagnosticRelativeVelocity}, " +
              $"collisionImpulse={diagnosticCollisionImpulse}, " +
              $"contactFixedFrame={diagnosticContactFixedFrame}"
            : "contact=none-or-callback-not-forwarded";

        LogSlopeDiagnostic(
            "MovementCommandStalled",
            $"commandIssued=true, commandPosition={diagnosticCommandPosition}, " +
            $"currentPosition={enemyRigidbody.position}, positionDelta={positionDelta}, " +
            $"targetVelocity={diagnosticTargetVelocity}, " +
            $"preCommandVelocity={diagnosticPreCommandVelocity}, " +
            $"actualVelocity={enemyRigidbody.linearVelocity}, " +
            $"movementDirection={diagnosticMovementDirection}, " +
            $"actualForwardDistance={actualForwardDistance:F4}, " +
            $"minimumExpectedDistance={minimumExpectedDistance:F4}, " +
            $"stallSeconds={diagnosticStallElapsedTime:F2}, " +
            $"supportNormal={diagnosticSupportNormal}, " +
            $"{contactDetails}, " +
            $"constraints={enemyRigidbody.constraints}, " +
            $"collisionDetection={enemyRigidbody.collisionDetectionMode}, " +
            $"interpolation={enemyRigidbody.interpolation}",
            true);
    }

    private void CaptureCollisionDiagnostic(EnemyContactInfo collision)
    {
        if (!collision.IsValid ||
            collision.OtherCollider == null ||
            collision.ContactCount <= 0 ||
            Mathf.Abs(currentMoveDirectionSign) <= DIRECTION_EPSILON)
        {
            return;
        }

        Vector3 moveDirection =
            Vector3.right * currentMoveDirectionSign;
        EnemyContactInfo selectedContact = collision.GetContact(0);
        float selectedBlockingDot =
            Vector3.Dot(selectedContact.Normal, moveDirection);

        for (int i = 1; i < collision.ContactCount; i++)
        {
            EnemyContactInfo contact = collision.GetContact(i);
            float blockingDot =
                Vector3.Dot(contact.Normal, moveDirection);
            if (blockingDot < selectedBlockingDot)
            {
                selectedContact = contact;
                selectedBlockingDot = blockingDot;
            }
        }

        // 同じ物理ステップで床と坂の両方から通知された場合は、
        // 最も進行方向に逆らう法線を残す。
        if (hasRecentContactDiagnostic &&
            Mathf.Approximately(diagnosticContactTime, Time.fixedTime) &&
            selectedBlockingDot >= diagnosticContactBlockingDot)
        {
            return;
        }

        hasRecentContactDiagnostic = true;
        diagnosticContactFixedFrame = Time.frameCount;
        diagnosticContactTime = Time.fixedTime;
        diagnosticContactColliderName = collision.OtherCollider.name;
        diagnosticContactMaterialName = collision.OtherCollider.sharedMaterial != null
            ? collision.OtherCollider.sharedMaterial.name
            : "none";
        diagnosticContactPoint = selectedContact.Point;
        diagnosticContactNormal = selectedContact.Normal;
        // Triggerには物理ソルバーの相対速度・Impulseが存在しない。
        diagnosticRelativeVelocity = collision.RelativeVelocity;
        diagnosticCollisionImpulse = collision.Impulse;
        diagnosticContactCount = collision.ContactCount;
        diagnosticContactBlockingDot = selectedBlockingDot;
    }

    private bool HasFreshContactDiagnostic()
    {
        return hasRecentContactDiagnostic &&
               Time.fixedTime - diagnosticContactTime <=
               CONTACT_DIAGNOSTIC_MAX_AGE;
    }

    private void ResetMovementDiagnostics()
    {
        hasPendingMovementDiagnostic = false;
        diagnosticStallElapsedTime = 0f;
        isPhysicalMovementStalled = false;
        lastMovementStallLogTime = float.NegativeInfinity;
        hasLoggedMovementNormal = false;
        lastMovementCommandLogTime = float.NegativeInfinity;
        hasRecentContactDiagnostic = false;
        diagnosticContactFixedFrame = 0;
        diagnosticContactTime = 0f;
        diagnosticContactColliderName = string.Empty;
        diagnosticContactMaterialName = string.Empty;
        diagnosticContactBlockingDot = float.PositiveInfinity;
    }

    /// <summary>
    /// Playerが検知範囲内に存在し、Playerまでの視線が通るか判定する。
    /// </summary>
    private bool CanDetectPlayer()
    {
        if (!playerReference.TryGetPlayerTransform(
                out Transform playerTransform))
        {
            playerDetectionSensor.ClearDebugRay();
            return false;
        }

        Vector3 searchOrigin =
            GetSearchOrigin();

        Vector3 playerPosition =
            playerTransform.position;

        Vector3 lineOfSightEndPosition =
            new Vector3(
                playerPosition.x,
                searchOrigin.y,
                searchOrigin.z);

        if (playerDetectionSensor.CanDetectPlayer(
            searchOrigin,
            playerPosition,
            detectionRadius,
            lineOfSightEndPosition,
            playerColliderEndsLineOfSight: false))
        {
            return true;
        }

        Vector2 distanceToPlayer = playerPosition - searchOrigin;
        if (detectionRadius <= DIRECTION_EPSILON ||
            distanceToPlayer.sqrMagnitude > detectionRadius * detectionRadius ||
            !groundChecker.TryGetGroundHeightChange(playerPosition.x, out float heightChange))
        {
            return false;
        }

        // 水平な視線が坂に遮られたときは、地面の高低差に合わせて視線を引き直す。
        lineOfSightEndPosition.y += heightChange;
        return playerDetectionSensor.CanDetectPlayer(searchOrigin, playerPosition, detectionRadius,
            lineOfSightEndPosition, playerColliderEndsLineOfSight: false);
    }

    /// <summary>
    /// 索敵距離判定と障害物判定Rayで共通使用するEnemy側の基準位置を取得する。
    /// </summary>
    private Vector3 GetSearchOrigin()
    {
        return enemyCollider.bounds.center;
    }
}
