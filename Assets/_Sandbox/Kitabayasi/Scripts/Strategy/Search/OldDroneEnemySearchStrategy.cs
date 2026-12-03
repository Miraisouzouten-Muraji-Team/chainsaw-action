using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Scripting.APIUpdating;


[Serializable]
[MovedFrom(false, sourceClassName: "DroneEnemySearchStrategy")]
public sealed class OldDroneEnemySearchStrategy :
    IEnemySearchStrategy,
    IEnemyDebugRayProvider
{
    private const string PLAYER_TARGET_COLLIDER_NAME = "Mid_Collider";

    private const float DIRECTION_EPSILON = 0.001f;

    [Header("個体設定")]
    [Tooltip("このOldDroneEnemyがPlayerを検知する半径。OldDroneEnemyDataのDetectionRadiusは使用しない。")]
    [SerializeField]
    [Min(0f)]
    private float detectionRadius = 2f;

    // 既存PrefabのSerializeReference内に保存されたPatrolPoint参照を維持するため、
    // Inspector入力だけはStrategy側に残し、巡回処理本体へ初期化時に渡す。
    [Header("巡回地点")]
    [Tooltip("巡回地点A。A/Bとも未設定なら巡回せず待機・索敵する。巡回時はEnemy基準のXYオフセットで保存する。")]
    [SerializeField]
    private Transform patrolPointA;

    [Tooltip("巡回地点B。巡回する場合はA/B両方設定する。Enemy基準のXYオフセットで保存する。")]
    [SerializeField]
    private Transform patrolPointB;

    private OldDroneEnemyData enemyData;

    private GameObject enemyObject;
    private Transform enemyTransform;
    private Transform visualRoot;
    private Rigidbody enemyRigidbody;
    private BoxCollider enemyBoxCollider;
    private DroneEnemyPlanarMotor planarMotor;
    private DroneEnemyPathNavigator pathNavigator;
    private DroneEnemyTwoPointPatrol twoPointPatrol;

    private EnemyPlayerReference playerReference;
    private EnemyPlayerDetectionSensor playerDetectionSensor;
    private Collider playerTargetCollider;
    private List<Collider> playerTargetColliderCandidates;

    private Vector3 patrolOriginPosition;
    private Quaternion initialVisualRootRotation;

    private bool isSearchActive;
    private bool isReturningToPatrolOrigin;
    private bool canPatrolInCurrentSearch;

    /// <summary>
    /// このOldDroneEnemy個体に設定された索敵半径。
    /// </summary>
    public float DetectionRadius => detectionRadius;

    /// <summary>
    /// 最後にPlayerを検知した瞬間の、EnemyからPlayer代表位置へのXY方向。
    /// 検知に失敗した場合はVector2.zero。
    /// </summary>
    public Vector2 DetectedPlayerPlanarDirection { get; private set; }

    public void Initialize(
        EnemyData enemyData,
        GameObject enemyObject,
        Transform visualRoot)
    {
        this.enemyData =
            enemyData as OldDroneEnemyData
            ?? throw new InvalidOperationException(
                $"{nameof(OldDroneEnemySearchStrategy)}には" +
                $"{nameof(OldDroneEnemyData)}が必要です。");

        this.enemyObject =
            enemyObject
            ?? throw new ArgumentNullException(
                nameof(enemyObject));

        enemyTransform =
            enemyObject.transform;

        this.visualRoot =
            visualRoot
            ? visualRoot
            : throw new InvalidOperationException(
                $"{nameof(OldDroneEnemySearchStrategy)}を使用するEnemyには" +
                "VisualRootが必要です。");


        enemyRigidbody =
            enemyObject.GetComponent<Rigidbody>();

        if (enemyRigidbody == null)
        {
            throw new InvalidOperationException(
                $"{nameof(OldDroneEnemySearchStrategy)}を使用するEnemyには" +
                $"{nameof(Rigidbody)}が必要です。");
        }

        if (enemyRigidbody.isKinematic)
        {
            throw new InvalidOperationException(
                $"{nameof(OldDroneEnemySearchStrategy)}は" +
                "非KinematicのRigidbodyを使用する前提です。");
        }

        // 巡回安全判定は実際のDrone本体形状を基準にするため、
        // 子階層や別形状Colliderへの暗黙フォールバックは行わない。
        enemyBoxCollider =
            enemyObject.GetComponent<BoxCollider>();

        if (enemyBoxCollider == null)
        {
            throw new InvalidOperationException(
                $"{nameof(OldDroneEnemySearchStrategy)}を使用するEnemy本体には" +
                $"{nameof(BoxCollider)}が必要です。");
        }

        if (!enemyBoxCollider.enabled)
        {
            throw new InvalidOperationException(
                $"{nameof(OldDroneEnemySearchStrategy)}を使用するEnemy本体の" +
                $"{nameof(BoxCollider)}を有効にしてください。");
        }

        playerReference =
            new EnemyPlayerReference();

        playerDetectionSensor =
            new EnemyPlayerDetectionSensor(
                enemyTransform,
                playerReference);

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

        // 巡回の有無にかかわらず、索敵・攻撃後の帰還位置と初期の向きを保持する。
        patrolOriginPosition = enemyRigidbody.position;
        initialVisualRootRotation = this.visualRoot.rotation;

        if (DroneEnemyTwoPointPatrol.TryValidatePatrolPoints(
                patrolPointA,
                patrolPointB,
                out string failureReason))
        {
            twoPointPatrol = new DroneEnemyTwoPointPatrol(
                patrolPointA,
                patrolPointB,
                enemyTransform,
                this.visualRoot,
                enemyRigidbody,
                enemyBoxCollider,
                planarMotor,
                playerReference,
                this.enemyData.NavigationObstacleMask);
        }
        else
        {
            // 巡回地点の指定がない個体は定位置で索敵する。
            // 片方だけ指定されていても不完全な巡回を開始しない。
            twoPointPatrol = null;

            if (patrolPointA != null || patrolPointB != null)
            {
                Debug.LogWarning(
                    $"{nameof(OldDroneEnemySearchStrategy)}: " +
                    $"{failureReason} 巡回を無効にし、索敵・攻撃を継続します。",
                    enemyObject);
            }
        }

        playerReference.TryGetPlayerTransform(
            out _);
    }

    internal void ResetDetectionForActivity()
    {
        DetectedPlayerPlanarDirection = Vector2.zero;
        playerTargetCollider = null;
        playerReference.Clear();
    }

    public void BeginSearch()
    {
        playerDetectionSensor.ClearDebugRay();

        isSearchActive = true;
        isReturningToPatrolOrigin = false;
        canPatrolInCurrentSearch = false;

        pathNavigator.Reset();

        playerReference.TryGetPlayerTransform(
            out _);

        if (twoPointPatrol != null)
        {
            // 帰還完了後の巡回順は固定原点→A→B→A...で開始する。
            twoPointPatrol.ResetToPointA();

            if (twoPointPatrol.TryPrepareRoute(
                    out string failureReason))
            {
                canPatrolInCurrentSearch = true;
            }
            else
            {
                StopPlanarMovement();

                Debug.LogWarning(
                    $"{nameof(OldDroneEnemySearchStrategy)}: " +
                    "安全な巡回経路を確定できないため、" +
                    $"このSearch中の巡回だけ停止します。{failureReason}",
                    enemyObject);
            }
        }

        // 巡回地点がなくても、攻撃や被弾で移動した場合は初期位置へ帰還する。
        BeginReturnToPatrolOrigin();
    }

    public bool UpdateSearch(
        out float detectedPlayerDirectionSign)
    {
        detectedPlayerDirectionSign = 0f;

        if (!isSearchActive)
        {
            return false;
        }

        if (canPatrolInCurrentSearch)
        {
            twoPointPatrol.SyncPointTransforms();
        }

        // 帰還はSearch中の移動方法の1つとして扱い、
        // 帰還中でも通常と同じ条件でPlayerを索敵し続ける。
        if (TryDetectPlayer(
                out detectedPlayerDirectionSign))
        {
            StopPlanarMovement();

            // State遷移要求後にSearchが一時的に残っても、
            // 帰還・巡回・接触攻撃を続けない。
            isSearchActive = false;

            return true;
        }

        if (isReturningToPatrolOrigin)
        {
            UpdateReturnToPatrolOrigin();
            return false;
        }

        if (canPatrolInCurrentSearch)
        {
            twoPointPatrol.Update(
                enemyData.PatrolMoveSpeed,
                enemyData.PatrolTurnDuration);
        }
        else
        {
            // 巡回なしの個体は初期位置で待機し、索敵だけ継続する。
            StopPlanarMovement();
        }

        return false;
    }

    public bool TryDetectPlayer(
        out float detectedPlayerDirectionSign)
    {
        detectedPlayerDirectionSign = 0f;
        DetectedPlayerPlanarDirection = Vector2.zero;

        if (!CanDetectPlayer(
                out Vector3 detectedPlayerPosition))
        {
            return false;
        }

        // 索敵に使用したMid_Colliderの中心をそのまま採用する。
        // StateMachine側でPlayer階層を再探索すると、異なる位置を向く恐れがある。
        Vector3 planarDelta =
            detectedPlayerPosition - enemyRigidbody.position;

        DetectedPlayerPlanarDirection =
            new Vector2(planarDelta.x, planarDelta.y);

        detectedPlayerDirectionSign =
            GetDetectedPlayerDirectionSign(
                detectedPlayerPosition);

        return true;
    }

    public void HandleCollisionEnter(
        EnemyContactInfo collision)
    {
        if (!isSearchActive ||
            !collision.IsValid)
        {
            return;
        }

        if (!playerReference.IsPlayerCollider(
                collision.OtherCollider) ||
            enemyData.PatrolContactDamagePercent <= 0f)
        {
            // 0%は接触攻撃自体を無効にする。Playerへの通知もしない。
            return;
        }

        if (!playerReference.TryGetAttackHitReceiver(
                requireActiveAndEnabled: false,
                out IAttackHitReceiver playerAttackHitReceiver,
                out _))
        {
            Debug.LogWarning(
                $"{nameof(OldDroneEnemySearchStrategy)}: " +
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
    }

    public void EndSearch()
    {
        playerDetectionSensor.ClearDebugRay();

        isSearchActive = false;
        isReturningToPatrolOrigin = false;
        canPatrolInCurrentSearch = false;

        twoPointPatrol?.End();

        pathNavigator.Reset();
        StopPlanarMovement();
    }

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
    }

    /// <summary>
    /// Sceneビューの索敵範囲表示が実処理と同じ位置へ追従するため、
    /// 現在のDrone本体Collider中心をEditor描画側へ提供する。
    /// </summary>
    public bool TryGetSearchCenter(
        out Vector3 currentSearchCenter)
    {
        if (enemyBoxCollider == null ||
            !enemyBoxCollider.enabled ||
            enemyObject == null ||
            !enemyObject.activeInHierarchy)
        {
            currentSearchCenter = default;
            return false;
        }

        currentSearchCenter =
            GetCurrentDetectionCenter();

        return true;
    }

    /// <summary>
    /// Search開始時に、現在位置からUnity配置時の固定巡回原点へ戻る必要があるか判定する。
    /// </summary>
    private void BeginReturnToPatrolOrigin()
    {
        pathNavigator.Reset();

        if (pathNavigator.IsWithinArrivalTolerance(
                patrolOriginPosition))
        {
            CompleteReturnToPatrolOrigin();
            return;
        }

        isReturningToPatrolOrigin = true;

        if (pathNavigator.TryBeginPathToPosition(
                patrolOriginPosition))
        {
            return;
        }

        StopPlanarMovement();

        Debug.LogWarning(
            $"{nameof(OldDroneEnemySearchStrategy)}: " +
            "初期巡回位置までのA*経路を取得できませんでした。" +
            "帰還状態を維持し、一定間隔で再探索します。",
            enemyObject);
    }

    private void UpdateReturnToPatrolOrigin()
    {
        bool hasReachedPatrolOrigin =
            pathNavigator.UpdatePathToPosition(
                patrolOriginPosition);

        AlignVisualWithPlanarDirection(
            pathNavigator.RequestedMoveDirection);

        if (!hasReachedPatrolOrigin)
        {
            return;
        }

        CompleteReturnToPatrolOrigin();
    }

    private void CompleteReturnToPatrolOrigin()
    {
        StopPlanarMovement();
        pathNavigator.Reset();
        isReturningToPatrolOrigin = false;

        if (canPatrolInCurrentSearch)
        {
            // 巡回可能な個体だけPoint Aから通常巡回を再開する。
            twoPointPatrol.ResetToPointA();
        }
        else
        {
            // 巡回なしの個体は攻撃時の向きを残さず、配置時の向きで待機する。
            visualRoot.rotation = initialVisualRootRotation;
        }
    }

    private void StopPlanarMovement()
    {
        planarMotor?.StopPlanarMovement();
    }

    private bool IsBlockingMovementCollider(
        Collider targetCollider)
    {
        // NavigationObstacleMaskにPlayer Colliderが含まれる場合でも、
        // Droneの実移動ではPlayerを通行障害物として扱わない。
        return !playerReference.IsPlayerCollider(
            targetCollider);
    }

    private bool CanDetectPlayer(
        out Vector3 detectedPlayerPosition)
    {
        detectedPlayerPosition = default;

        if (!TryGetCurrentPlayerTargetPosition(
                out Vector3 playerPosition))
        {
            playerDetectionSensor.ClearDebugRay();
            return false;
        }

        Vector3 detectionCenter =
            GetCurrentDetectionCenter();

        // 距離判定はPlayer Colliderの最近接点を使う。
        // XY平面の索敵でZ方向の位置差を距離に含めないため、
        // 最近接点の検索位置はPlayer Colliderの中心Zへ揃える。
        Vector3 playerDistancePosition =
            playerTargetCollider.ClosestPoint(
                new Vector3(
                    detectionCenter.x,
                    detectionCenter.y,
                    playerPosition.z));

        // LOSは従来どおりMid_Colliderの中心へ向ける。
        if (!playerDetectionSensor.CanDetectPlayer(
                detectionCenter,
                playerDistancePosition,
                detectionRadius,
                playerPosition,
                playerColliderEndsLineOfSight: true))
        {
            return false;
        }

        detectedPlayerPosition =
            playerPosition;

        return true;
    }

    private Vector3 GetCurrentDetectionCenter()
    {
        return enemyBoxCollider.bounds.center;
    }

    /// <summary>
    /// LOSの終点と検知後の向きに使用するPlayer側の代表位置を取得する。
    /// 距離判定には別途Mid_Collider上の最近接点を使用する。
    /// Player Rootは所属判定とDamage Receiver探索に使用する。
    /// </summary>
    private bool TryGetCurrentPlayerTargetPosition(
        out Vector3 targetWorldPosition)
    {
        if (!playerReference.TryGetPlayerTransform(
                out Transform playerTransform))
        {
            playerTargetCollider = null;
            targetWorldPosition = default;
            return false;
        }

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
            return false;
        }

        targetWorldPosition =
            playerTargetCollider.bounds.center;

        return true;
    }

    private float GetDetectedPlayerDirectionSign(
        Vector3 detectedPlayerPosition)
    {
        float deltaX =
            detectedPlayerPosition.x -
            enemyRigidbody.position.x;

        if (Mathf.Abs(deltaX) >
            DIRECTION_EPSILON)
        {
            return Mathf.Sign(
                deltaX);
        }

        float navigationDirectionX =
            pathNavigator.RequestedMoveDirection.x;

        if (Mathf.Abs(navigationDirectionX) >
            DIRECTION_EPSILON)
        {
            return Mathf.Sign(
                navigationDirectionX);
        }

        if (canPatrolInCurrentSearch)
        {
            float targetDeltaX =
                twoPointPatrol.CurrentTargetPosition.x -
                enemyRigidbody.position.x;

            if (Mathf.Abs(targetDeltaX) > DIRECTION_EPSILON)
            {
                return Mathf.Sign(targetDeltaX);
            }
        }
        else
        {
            float initialFacingX =
                (initialVisualRootRotation * Vector3.forward).x;

            if (Mathf.Abs(initialFacingX) > DIRECTION_EPSILON)
            {
                return Mathf.Sign(initialFacingX);
            }
        }

        return 1f;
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
}
