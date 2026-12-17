using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

/// <summary>
/// EnemyのStateを保持し、遷移・実行とStrategyの初期構成を管理する。
/// </summary>
/// <remarks>
/// 各State固有の行動・演出・HP処理は担当しない。
///
/// UnityからStateに関係するイベントを受信した場合は、
/// 具体的なStateやStrategyを判定せず、
/// 対応する受信interfaceを実装しているCurrentStateへ通知する。
///
/// SearchでPlayerを発見した瞬間の方向をAttack Stateへ引き継ぎ、
/// Alert中はPlayerの現在位置へ見た目を徐々に向ける。Alert完了後にAttack Stateへ遷移する。
/// HPが0になった場合はDeath Stateへ遷移し、
/// 死亡処理完了後にEnemy本体を破棄する。
/// </remarks>
[RequireComponent(typeof(EnemyHealth))]
[RequireComponent(typeof(EnemyDataReference))]
[RequireComponent(typeof(EnemyDamageFlash))]
[RequireComponent(typeof(Rigidbody))]
public class EnemyStateMachine : MonoBehaviour
{
    [Header("索敵")]
    [Tooltip("このEnemyが索敵Stateで使用するStrategy。")]
    [SerializeReference]
    private IEnemySearchStrategy searchStrategy;

    [Header("発見")]
    [Tooltip("このEnemyがAlert Stateで使用するStrategy。")]
    [SerializeReference]
    private IEnemyAlertStrategy alertStrategy;

    [Header("攻撃")]
    [Tooltip("このEnemyがAttack Stateで使用するStrategy。")]
    [SerializeReference]
    private IEnemyAttackStrategy attackStrategy;

    [Header("見た目")]
    [Tooltip(
        "Enemyの見た目だけを回転・傾斜させるTransform。" +
        "RigidbodyやColliderを持つEnemy本体ではなく、" +
        "VisualRoot等の子Transformを設定する。" +
        "このTransformのローカル+Zをゲーム上の正面とする。" +
        "子モデルの見た目の角度は独立して補正できる。")]
    [FormerlySerializedAs("damageTiltTarget")]
    [SerializeField]
    private Transform visualRoot;

    [Tooltip("プレイヤー発見後、Alert中にVisualRootを回転させる角速度（度/秒）。")]
    [SerializeField, Min(0f)]
    private float discoveryFacingRotationSpeed = 360f;

    [Header("死亡")]
    [Tooltip("このEnemyがDeath Stateで使用するStrategy。")]
    [SerializeReference]
    private IEnemyDeathStrategy deathStrategy =
        new StandardEnemyDeathStrategy();

    [Header("デバッグ")]
    [Tooltip("Sceneビューに巡回範囲と編集ハンドルを表示する。")]
    [FormerlySerializedAs("showSearchDebugVisualization")]
    [SerializeField]
    private bool showPatrolDebugVisualization;

    private EnemyHealth enemyHealth;
    private EnemyDataReference enemyDataReference;
    private EnemyDamageFlash enemyDamageFlash;
    private Rigidbody enemyRigidbody;
    private EnemyKnockbackMotor enemyKnockbackMotor;
    private EnemyTriggerMovementMotor enemyTriggerMovementMotor;
    private TurretEnemyAttackStrategy turretAttackStrategy;
    private bool droneStageCollisionMaskIsValid;

    private const float MINIMUM_FACING_DIRECTION_SQR_MAGNITUDE = 0.000001f;
    private const string PLAYER_FACING_COLLIDER_NAME = "Mid_Collider";

    private EnemyPlayerReference facingPlayerReference;
    private Collider facingPlayerCollider;
    private List<Collider> facingPlayerColliderCandidates;
    private Quaternion lastDetectedFacingRotation;
    private float lastDetectedFacingDirectionSign = 1f;
    private bool hasAlertFacingTarget;

    private EnemySound enemySound;
    private EnemySearchState searchState;
    private EnemyAlertState alertState;
    private EnemyAttackState attackState;
    private EnemyDamageState damageState;
    private EnemyDeathState deathState;

    private IEnemyState suspendedState;

    private bool isInitialized;
    private bool isAppearing;
    private bool isActivitySuspended;
    private bool needsActivitySearch;
    private bool activityOriginalKinematic;
    private RigidbodyInterpolation activityOriginalInterpolation;
    private CollisionDetectionMode activityOriginalCollisionMode;
    private EnemyProjectileShooter[] activityShooters;
    private bool[] activityShooterEnabled;
    private Animator[] activityAnimators;
    private bool[] activityAnimatorEnabled;
    private bool[] activityAnimatorKeepState;
    private EnemyModelFacingOffset[] activityFacingOffsets;
    private bool[] activityFacingEnabled;
    private ChargeEnemyShieldClearanceAdjuster[] activityShieldAdjusters;
    private bool[] activityShieldEnabled;

    public bool IsActivitySuspended => isActivitySuspended;
    internal float ProjectileDetectionRadius => searchStrategy switch
    {
        NewDroneEnemySearchStrategy drone => drone.DetectionRadius,
        TurretEnemySearchStrategy turret => turret.DetectionRadius,
        _ => 0f
    };

    internal bool CanPlaySound => isActiveAndEnabled && isInitialized && !isAppearing &&
        !isActivitySuspended && !enemyHealth.IsDead;

    internal bool CanPlayPatrolFootstep => CanPlaySound && ReferenceEquals(CurrentState, searchState) &&
        searchStrategy is ChargeEnemySearchStrategy chargeSearch && chargeSearch.IsPatrolling;

    public bool SupportsActivityGate =>
        searchStrategy is ChargeEnemySearchStrategy ||
        searchStrategy is OldDroneEnemySearchStrategy ||
        searchStrategy is NewDroneEnemySearchStrategy ||
        searchStrategy is TurretEnemySearchStrategy ||
        (searchStrategy == null && attackStrategy == null);

    internal bool CanSuspendActivity => isActiveAndEnabled && isInitialized && !isAppearing &&
        SupportsActivityGate && !isActivitySuspended && !enemyHealth.IsDead &&
        !needsActivitySearch && !ReferenceEquals(CurrentState, damageState) &&
        !enemyKnockbackMotor.IsKnockbackActive && !enemyDamageFlash.IsFlashing;

    internal bool IsActivityDead => !isInitialized || enemyHealth.IsDead;
    internal Vector3 ActivityPosition => enemyRigidbody.position;

    public IEnemyState CurrentState { get; private set; }

    internal bool UsesExistingModelsForNormalDeath =>
        deathStrategy is StandardEnemyDeathStrategy standardDeathStrategy &&
        standardDeathStrategy.UsesExistingModelsForNormalDeath;

    internal bool IsWaitingForDeathImpact =>
        deathStrategy is StandardEnemyDeathStrategy standardDeathStrategy &&
        standardDeathStrategy.IsWaitingForImpact;

    private void Awake()
    {
        enemyHealth =
            GetComponent<EnemyHealth>();

        enemyDataReference =
            GetComponent<EnemyDataReference>();

        enemyDamageFlash =
            GetComponent<EnemyDamageFlash>();

        enemyRigidbody =
            GetComponent<Rigidbody>();

        enemySound = GetComponent<EnemySound>();

        try
        {
            InitializeStates();
            isInitialized = true;
        }
        catch (Exception exception)
        {
            Debug.LogException(
                exception,
                this);

            enabled = false;
        }
    }

    private void OnEnable()
    {
        if (!isInitialized)
        {
            return;
        }

        enemyHealth.Died += HandleDied;
        enemyHealth.HealthChanged += HandleActivityHealthChanged;

        if (enemyHealth.IsDead)
        {
            HandleDied();
            return;
        }

        if (!isAppearing && suspendedState != null)
        {
            IEnemyState stateToResume =
                suspendedState;

            suspendedState = null;

            ChangeState(stateToResume);
        }
    }

    private void Start()
    {
        if (isInitialized && SupportsActivityGate && !enemyHealth.IsDead)
        {
            InitializeActivityComponents();
            // 既存Prefabに未追加でも動く。Prefabに設定済みならその設定を優先する。
            EnemyActivityGate gate = GetComponent<EnemyActivityGate>();
            if (gate == null)
            {
                gate = gameObject.AddComponent<EnemyActivityGate>();
            }
            gate.Initialize(this);
        }

        if (isInitialized &&
            !isAppearing &&
            !enemyHealth.IsDead &&
            CurrentState == null &&
            searchState != null)
        {
            ChangeState(searchState);
        }
    }

    internal void SetAppearanceInProgress(bool inProgress)
    {
        if (!isInitialized || enemyHealth.IsDead || isAppearing == inProgress)
        {
            return;
        }

        isAppearing = inProgress;
        RestoreActivityComponents();
        if (inProgress)
        {
            ExitCurrentState();
            suspendedState = null;
            enemyKnockbackMotor.StopKnockback();
            enemyTriggerMovementMotor.ResetMovementHistory();
        }

        // 演出終了後の物理更新で、現在の接地状態からSearchを開始する。
        needsActivitySearch = !inProgress;
        if (inProgress)
        {
            enemySound?.StopPlayback();
        }
    }

    /// <summary>
    /// 既存の物理更新周期で現在のStateを実行する。
    /// </summary>
    private void FixedUpdate()
    {
        if (isActivitySuspended)
        {
            return;
        }

        if (isAppearing && !enemyHealth.IsDead)
        {
            if (turretAttackStrategy == null)
            {
                enemyTriggerMovementMotor.StepStageOnly();
            }
            return;
        }

        if (needsActivitySearch && !enemyHealth.IsDead)
        {
            needsActivitySearch = false;
            if (CurrentState == null && searchState != null)
            {
                ChangeState(searchState);
            }
        }

        // モデルの追従はタレット固有の見た目処理。Alert/Attack中だけ更新する。
        // Stateの更新より先に向きを決め、同じフレームの照準表示へ反映する。
        if (turretAttackStrategy != null &&
            (ReferenceEquals(CurrentState, alertState) ||
             ReferenceEquals(CurrentState, attackState)))
        {
            turretAttackStrategy.UpdateTurretRotation();
        }

        // Alert中は同じ物理更新周期で追従回転する。Stateの残り時間は変更しない。
        if (ReferenceEquals(CurrentState, alertState))
        {
            UpdateAlertFacing();
        }

        CurrentState?.Update();

        if (isActiveAndEnabled && isInitialized && !enemyHealth.IsDead)
        {
            // DroneのSearch/AttackではPlanarMotorがStage移動を既に制限する。
            // 共通Motorは通常Playerへの侵入を止め、Stageの二重補正を避ける。
            // Charge/OldDroneの攻撃中に限りPlayerへの移動制限も解除する。
            // Alert/Damage中はPlanarMotorによる移動制限がないのでStageも保護する。
            IEnemyState movementState = CurrentState;
            bool isDroneMovement =
                (ReferenceEquals(movementState, searchState) &&
                 (searchStrategy is OldDroneEnemySearchStrategy ||
                  searchStrategy is NewDroneEnemySearchStrategy)) ||
                (ReferenceEquals(movementState, attackState) &&
                 (attackStrategy is OldDroneEnemyAttackStrategy ||
                  attackStrategy is NewDroneEnemyAttackStrategy));

            // 対象2種の攻撃中はPlayerを移動障害物にせず、命中判定だけを残す。
            // Preparation中や他のEnemyは従来どおりPlayerへの侵入を防ぐ。
            bool allowPlayerPassThrough =
                ReferenceEquals(CurrentState, attackState) &&
                ((attackStrategy is ChargeEnemyAttackStrategy chargeAttack &&
                  chargeAttack.IsAttackMovementActive) ||
                 (attackStrategy is OldDroneEnemyAttackStrategy oldDroneAttack &&
                  oldDroneAttack.IsAttackMovementActive));

            enemyTriggerMovementMotor?.Step(
                HandleMotorContact,
                HandleContactExit,
                HandleAttackSweepHit,
                droneStageCollisionMaskIsValid && isDroneMovement,
                allowPlayerPassThrough,
                isStationary: turretAttackStrategy != null,
                isChargeGroundMovement: (ReferenceEquals(movementState, searchState) &&
                    searchStrategy is ChargeEnemySearchStrategy) ||
                    (allowPlayerPassThrough && attackStrategy is ChargeEnemyAttackStrategy));

            if (isDroneMovement && ReferenceEquals(CurrentState, movementState) &&
                !enemyKnockbackMotor.IsKnockbackActive)
            {
                enemySound?.ObserveDroneMovement(enemyRigidbody.linearVelocity);
            }
        }
    }

    private void InitializeActivityComponents()
    {
        activityAnimators = GetComponentsInChildren<Animator>(true);
        activityAnimatorEnabled = new bool[activityAnimators.Length];
        activityAnimatorKeepState = new bool[activityAnimators.Length];
        activityFacingOffsets = GetComponentsInChildren<EnemyModelFacingOffset>(true);
        activityFacingEnabled = new bool[activityFacingOffsets.Length];
        activityShieldAdjusters = GetComponentsInChildren<ChargeEnemyShieldClearanceAdjuster>(true);
        activityShieldEnabled = new bool[activityShieldAdjusters.Length];
        activityShooters = GetComponentsInChildren<EnemyProjectileShooter>(true);
        activityShooterEnabled = new bool[activityShooters.Length];
    }

    internal bool TrySuspendActivity()
    {
        if (!CanSuspendActivity || activityAnimators == null)
        {
            return false;
        }

        // 物理更新の接地記録と現在の足元を確認し、崖を離れた直後や落下中は着地を待つ。
        if (enemyRigidbody.useGravity &&
            (!enemyKnockbackMotor.IsGrounded || !enemyTriggerMovementMotor.HasGroundSupport()))
        {
            return false;
        }

        // 各Stateの既存の終了処理で索敵、経路探索、攻撃、演出を片付ける。
        Vector3 positionBeforeExit = enemyRigidbody.position;
        ExitCurrentState();
        // Droneの移動停止はめり込み補正を伴うことがあるため、休止時は元の位置に留める。
        if (enemyRigidbody.position != positionBeforeExit)
        {
            enemyRigidbody.position = positionBeforeExit;
        }
        enemyKnockbackMotor.StopKnockback();
        enemyKnockbackMotor.ClearGroundContactTracking();
        enemyTriggerMovementMotor.ResetMovementHistory();
        hasAlertFacingTarget = false;
        facingPlayerCollider = null;
        facingPlayerReference?.Clear();

        activityOriginalKinematic = enemyRigidbody.isKinematic;
        activityOriginalInterpolation = enemyRigidbody.interpolation;
        activityOriginalCollisionMode = enemyRigidbody.collisionDetectionMode;
        if (!enemyRigidbody.isKinematic)
        {
            enemyRigidbody.linearVelocity = Vector3.zero;
            enemyRigidbody.angularVelocity = Vector3.zero;
        }
        // 本体ColliderはTriggerなので、Sleepだけでは重力や外力に対する保証がない。
        // Collider/HPは維持し、休止中だけ物理による移動を止める。
        enemyRigidbody.collisionDetectionMode = CollisionDetectionMode.Discrete;
        enemyRigidbody.isKinematic = true;
        enemyRigidbody.interpolation = RigidbodyInterpolation.None;

        for (int i = 0; i < activityAnimators.Length; i++)
        {
            Animator animator = activityAnimators[i];
            if (animator == null) continue;
            activityAnimatorEnabled[i] = animator.enabled;
            activityAnimatorKeepState[i] = animator.keepAnimatorStateOnDisable;
            if (animator.enabled)
            {
                animator.keepAnimatorStateOnDisable = true;
                animator.enabled = false;
            }
        }
        for (int i = 0; i < activityFacingOffsets.Length; i++)
        {
            EnemyModelFacingOffset offset = activityFacingOffsets[i];
            if (offset == null) continue;
            activityFacingEnabled[i] = offset.enabled;
            offset.enabled = false;
        }
        for (int i = 0; i < activityShieldAdjusters.Length; i++)
        {
            ChargeEnemyShieldClearanceAdjuster adjuster = activityShieldAdjusters[i];
            if (adjuster == null) continue;
            activityShieldEnabled[i] = adjuster.enabled;
            adjuster.enabled = false;
        }
        for (int i = 0; i < activityShooters.Length; i++)
        {
            EnemyProjectileShooter shooter = activityShooters[i];
            if (shooter == null) continue;
            activityShooterEnabled[i] = shooter.enabled;
            shooter.enabled = false; // OnDisableは既存の射撃・照準終了処理のみ。
        }
        isActivitySuspended = true;
        enemySound?.StopPlayback();
        return true;
    }

    internal void ResumeActivity()
    {
        RestoreActivityComponents();
        // Search.Enterは次のFixedUpdateで実行し、被弾要求が先に来た場合は省略する。
        // これによりLateUpdateのカメラ判定から同期A*を直接実行しない。
    }

    private void HandleActivityHealthChanged(int previousHealth, int currentHealth)
    {
        if (currentHealth < previousHealth)
        {
            RestoreActivityComponents();
        }
    }

    private void RestoreActivityComponents()
    {
        if (!isActivitySuspended) return;
        isActivitySuspended = false;
        needsActivitySearch = true;
        enemyRigidbody.isKinematic = activityOriginalKinematic;
        enemyRigidbody.interpolation = activityOriginalInterpolation;
        enemyRigidbody.collisionDetectionMode = activityOriginalCollisionMode;
        if (!enemyRigidbody.isKinematic)
        {
            enemyRigidbody.linearVelocity = Vector3.zero;
            enemyRigidbody.angularVelocity = Vector3.zero;
            enemyRigidbody.WakeUp();
        }
        for (int i = 0; i < activityAnimators.Length; i++)
        {
            Animator animator = activityAnimators[i];
            if (animator == null) continue;
            animator.enabled = activityAnimatorEnabled[i];
            animator.keepAnimatorStateOnDisable = activityAnimatorKeepState[i];
        }
        for (int i = 0; i < activityFacingOffsets.Length; i++)
        {
            if (activityFacingOffsets[i] != null)
                activityFacingOffsets[i].enabled = activityFacingEnabled[i];
        }
        for (int i = 0; i < activityShieldAdjusters.Length; i++)
        {
            if (activityShieldAdjusters[i] != null)
                activityShieldAdjusters[i].enabled = activityShieldEnabled[i];
        }
        for (int i = 0; i < activityShooters.Length; i++)
        {
            if (activityShooters[i] != null)
                activityShooters[i].enabled = activityShooterEnabled[i];
        }
    }

    /// <summary>
    /// Stageの移動制限と、Player本体への現在の接触をStateへ配信する。
    /// </summary>
    private void HandleMotorContact(EnemyContactInfo contact, bool isNewContact)
    {
        if (isNewContact)
        {
            IEnemyState contactState = CurrentState;
            HandleContactEnter(contact);
            if (!ReferenceEquals(CurrentState, contactState))
            {
                return;
            }
        }

        HandleContactStay(contact);
    }

    private void HandleAttackSweepHit(EnemyContactInfo contact)
    {
        if (isActiveAndEnabled && !enemyHealth.IsDead && ReferenceEquals(CurrentState, attackState))
        {
            attackState.HandleCollisionStay(contact);
        }
    }

    private void HandleContactEnter(EnemyContactInfo contact)
    {
        if (!isActiveAndEnabled || !isInitialized || enemyHealth.IsDead ||
            !contact.IsValid)
        {
            return;
        }

        enemyKnockbackMotor?.HandleCollisionEnter(contact);
        if (CurrentState is IEnemyCollisionEnterReceiver receiver)
        {
            receiver.HandleCollisionEnter(contact);
        }
    }

    private void HandleContactStay(EnemyContactInfo contact)
    {
        if (!isActiveAndEnabled || !isInitialized || enemyHealth.IsDead ||
            !contact.IsValid)
        {
            return;
        }

        enemyKnockbackMotor?.HandleCollisionStay(contact);
        if (CurrentState is IEnemyCollisionStayReceiver receiver)
        {
            receiver.HandleCollisionStay(contact);
        }
    }

    private void HandleContactExit(EnemyContactInfo contact)
    {
        if (!isActiveAndEnabled || !isInitialized || enemyHealth.IsDead ||
            !contact.IsValid)
        {
            return;
        }

        enemyKnockbackMotor?.HandleCollisionExit(contact);
    }

    private void OnDisable()
    {
        enemySound?.StopPlayback();

        if (enemyHealth != null)
        {
            enemyHealth.Died -= HandleDied;
            enemyHealth.HealthChanged -= HandleActivityHealthChanged;
        }

        bool wasActivitySuspended = isActivitySuspended || needsActivitySearch;
        RestoreActivityComponents();
        needsActivitySearch = false;

        // 再有効化時は中断したStateへ入り直す。
        // State固有の経過時間等はEnter時に初期化される。
        suspendedState =
            enemyHealth != null &&
            !enemyHealth.IsDead
                ? (wasActivitySuspended ? searchState : CurrentState)
                : null;

        ExitCurrentState();

        // Disable中はCollision Exitを受け取れない場合があるため、
        // 再有効化時へ古い接地参照を持ち越さない。
        enemyKnockbackMotor?.ClearGroundContactTracking();
        enemyTriggerMovementMotor?.ResetMovementHistory();
        facingPlayerReference?.Clear();
        facingPlayerCollider = null;
    }

    /// <summary>
    /// 攻撃命中を受けたEnemyをDamage Stateへ遷移させる。
    /// </summary>
    /// <remarks>
    /// 既にDamage State中の場合はStateを切り替えず、
    /// やられ方向・ノックバック可否・やられ時間・点滅演出を今回の命中で更新する。
    /// </remarks>
    /// <param name="hitSourceDirectionSign">
    /// X/Yゲームプレイ平面上で見た攻撃元の左右方向。
    /// -1はEnemyの左側、+1は右側。
    /// </param>
    /// <param name="attackVector">
    /// 今回命中したAttackDataのAttackVector。
    /// </param>
    /// <param name="hitAttackData">
    /// 今回命中したAttackData。食い込み攻撃判別に使う。
    /// 旧呼び出し元との互換用にnullも許可し、その場合は通常攻撃として扱う。
    /// </param>
    public void RequestDamageState(
        float hitSourceDirectionSign,
        Vector2 attackVector,
        AttackData hitAttackData = null)
    {
        RequestDamageState(hitSourceDirectionSign, attackVector, hitAttackData, false);
    }

    /// <summary>
    /// 攻撃の識別と物理ノックバック抑制を独立させてDamage Stateへ渡す。
    /// </summary>
    /// <param name="suppressPhysicalKnockback">
    /// 通常攻撃として扱いつつ、食い込み中のEnemy本体の位置ノックバックだけ止める場合に指定する。
    /// </param>
    public void RequestDamageState(
        float hitSourceDirectionSign,
        Vector2 attackVector,
        AttackData hitAttackData,
        bool suppressPhysicalKnockback)
    {
        if (!isActiveAndEnabled ||
            !isInitialized ||
            isAppearing ||
            enemyHealth.IsDead ||
            damageState == null)
        {
            return;
        }

        // HP経由以外の被弾要求も、物理とAnimatorを復元してから処理する。
        RestoreActivityComponents();
        needsActivitySearch = false;

        bool applyPhysicalKnockback =
            !suppressPhysicalKnockback && ShouldApplyPhysicalKnockback(hitAttackData);

        damageState.SetHitData(
            hitSourceDirectionSign,
            attackVector,
            applyPhysicalKnockback);

        if (ReferenceEquals(
                CurrentState,
                damageState))
        {
            damageState.Restart();
            return;
        }

        ChangeState(damageState);
    }

    /// <summary>
    /// 既存の食い込み攻撃設定と固定タレットの仕様から、今回の位置ノックバック可否を決める。
    /// 攻撃による死亡時の分割片飛散には影響させない。
    /// </summary>
    private bool ShouldApplyPhysicalKnockback(
        AttackData hitAttackData)
    {
        if (turretAttackStrategy != null)
        {
            return false;
        }

        if (deathStrategy is StandardEnemyDeathStrategy standardDeathStrategy &&
            standardDeathStrategy.IsDiggingAttackData(hitAttackData))
        {
            return false;
        }

        return true;
    }

    private void InitializeStates()
    {
        EnemyData enemyData =
            enemyDataReference.Data;

        if (enemyData == null)
        {
            throw new InvalidOperationException(
                $"{nameof(EnemyDataReference)}に" +
                $"{nameof(EnemyData)}が設定されていません。");
        }

        if (visualRoot == null)
        {
            Debug.LogWarning(
                $"{nameof(EnemyStateMachine)}: " +
                "Visual Rootが設定されていません。 " +
                "見た目の傾斜・向き変更を必要とする処理は実行できません。",
                this);
        }


        // Drone側の障害物MaskにStageColliderが入っていない場合、専用Motorだけに
        // Stage衝突を任せると通り抜けるため、共通Motorの保護を残す。
        int stageLayer = LayerMask.NameToLayer("StageCollider");
        int stageLayerMask = stageLayer >= 0 ? 1 << stageLayer : 0;
        int droneObstacleMask = enemyData is OldDroneEnemyData oldDroneData
            ? oldDroneData.NavigationObstacleMask.value
            : enemyData is NewDroneEnemyData newDroneData
                ? newDroneData.NavigationObstacleMask.value
                : 0;
        droneStageCollisionMaskIsValid = stageLayerMask != 0 &&
            (droneObstacleMask & stageLayerMask) != 0;
        if ((enemyData is OldDroneEnemyData || enemyData is NewDroneEnemyData) &&
            !droneStageCollisionMaskIsValid)
        {
            Debug.LogWarning(
                "DroneのNavigation Obstacle MaskにStageColliderがありません。" +
                "共通MotorによるStage保護を継続します。",
                this);
        }

        // Stateの初期化より先に、本体Colliderを1つだけTrigger化する。
        // ChargeのStrategyも同じColliderを地形Queryの形状として参照する。
        enemyTriggerMovementMotor =
            new EnemyTriggerMovementMotor(enemyRigidbody, enemyData as ChargeEnemyData);

        enemyKnockbackMotor =
            new EnemyKnockbackMotor(
                enemyRigidbody);

        turretAttackStrategy = attackStrategy as TurretEnemyAttackStrategy;

        // 事前にVisualRoot配下のAnimatorをすべて取得する。
        // 非アクティブな子も含め、Damage中に表示された場合も再生させない。
        Animator[] damageAnimators = visualRoot != null
            ? visualRoot.GetComponentsInChildren<Animator>(true)
            : Array.Empty<Animator>();

        damageState =
            new EnemyDamageState(
                enemyDamageFlash,
                enemyKnockbackMotor,
                damageAnimators,
                // 土台まで傾くのを防ぐため、固定タレットは被弾時の見た目の傾斜を行わない。
                // ダメージ点滅・HP処理は変更せず、物理ノックバックは別途禁止する。
                turretAttackStrategy != null ? null : visualRoot,
                enemyData.HitTiltDuration,
                enemyData.HitTiltRecoveryDuration,
                enemyData.HitTiltRecoveryGroundDistance,
                enemyData.HitTiltAngle,
                RequestDamageRecovery);

        if (deathStrategy == null)
        {
            throw new InvalidOperationException(
                $"{nameof(EnemyStateMachine)}の" +
                "Death Strategyを設定してください。");
        }

        deathStrategy.Initialize(
            enemyData,
            gameObject);

        deathState =
            new EnemyDeathState(
                deathStrategy,
                RequestDeathCompletion);

        // Searchを使わないEnemyの構成は従来通り許可する。
        // サンドバッグのようにDeath / Damageだけ必要なEnemyでも
        // StateMachineを使用できる。
        if (searchStrategy == null)
        {
            return;
        }

        if (alertStrategy == null)
        {
            throw new InvalidOperationException(
                $"{nameof(EnemyStateMachine)}の" +
                "Alert Strategyを設定してください。");
        }

        if (attackStrategy == null)
        {
            throw new InvalidOperationException(
                $"{nameof(EnemyStateMachine)}の" +
                "Attack Strategyを設定してください。");
        }

        searchStrategy.Initialize(
            enemyData,
            gameObject,
            visualRoot);

        alertStrategy.Initialize(
            enemyData,
            gameObject);

        attackStrategy.Initialize(
            enemyData,
            gameObject,
            visualRoot);

        // 発見後の見た目追従用。索敵判定そのものはSearch Strategyに任せる。
        facingPlayerReference = new EnemyPlayerReference();

        // 攻撃Strategyと同じVisualRoot配下のAnimatorだけを待機中に停止する。
        Animator visualAnimator = null;
        if (visualRoot != null)
        {
            visualAnimator = visualRoot.GetComponent<Animator>();
            if (visualAnimator == null)
            {
                visualAnimator = visualRoot.GetComponentInChildren<Animator>(true);
            }
        }

        searchState =
            new EnemySearchState(
                searchStrategy,
                RequestAlertState,
                enemyData.PostAttackSearchFailureWaitDuration,
                visualAnimator);

        alertState =
            new EnemyAlertState(
                alertStrategy,
                RequestAttackState);

        attackState =
            new EnemyAttackState(
                attackStrategy,
                RequestAttackCycleCompletion);
    }

    /// <summary>
    /// SearchでPlayerを発見した瞬間の方向を保持し、
    /// Alert Stateへ遷移する。
    /// </summary>
    private void RequestAlertState(
        float initialAttackDirectionSign)
    {
        if (!isActiveAndEnabled ||
            enemyHealth.IsDead ||
            !ReferenceEquals(
                CurrentState,
                searchState))
        {
            return;
        }

        attackState.SetInitialAttackDirection(
            initialAttackDirectionSign);

        enemySound?.PlayAlert();

        // Alertへの遷移時は向きを即時確定せず、既存の予告時間内で回転する。
        FacePlayerAndChangeState(
            alertState,
            initialAttackDirectionSign);
    }

    /// <summary>
    /// Alert完了後、Attack Stateへ遷移する。
    /// </summary>
    private void RequestAttackState()
    {
        if (!isActiveAndEnabled ||
            enemyHealth.IsDead ||
            !ReferenceEquals(
                CurrentState,
                alertState))
        {
            return;
        }

        ChangeState(attackState);
    }

    /// <summary>
    /// 1攻撃サイクル完了後、通常Searchと同じ条件でPlayerを再検知する。
    /// 検知中ならAttack Stateを入り直し、未検知なら所定時間待機してSearchを開始する。
    /// </summary>
    private void RequestAttackCycleCompletion()
    {
        bool isChargeEnemy =
            attackStrategy is ChargeEnemyAttackStrategy;

        if (isChargeEnemy)
        {
            Debug.Log(
                $"[ChargeEnemyReturnDebug] AttackCycleCompletion要求を受信。 " +
                $"active={isActiveAndEnabled}, dead={enemyHealth.IsDead}, " +
                $"currentState={CurrentState?.GetType().Name ?? "null"}",
                gameObject);
        }

        if (!isActiveAndEnabled ||
            enemyHealth.IsDead ||
            !ReferenceEquals(
                CurrentState,
                attackState))
        {
            if (isChargeEnemy)
            {
                Debug.LogWarning(
                    "[ChargeEnemyReturnDebug] AttackCycleCompletion要求はState条件不一致のため破棄されました。",
                    gameObject);
            }

            return;
        }

        // 新型Droneの射撃位置探索が時間切れになった場合は、
        // 検知範囲内でもAttackを繰り返さず通常の帰還へ進む。
        if (attackStrategy is NewDroneEnemyAttackStrategy newDroneAttack &&
            newDroneAttack.HasAbandonedAttack)
        {
            if (searchStrategy is NewDroneEnemySearchStrategy newDroneSearch)
            {
                newDroneSearch.SuppressDetectionUntilReturnAndRangeExit();
            }

            ChangeState(searchState);
            return;
        }

        bool hasDetectedPlayer =
            searchStrategy.TryDetectPlayer(
                out float detectedPlayerDirectionSign);

        if (isChargeEnemy)
        {
            Debug.Log(
                $"[ChargeEnemyReturnDebug] 攻撃後の再索敵結果。 " +
                $"detected={hasDetectedPlayer}, direction={detectedPlayerDirectionSign:F0}",
                gameObject);
        }

        if (hasDetectedPlayer)
        {
            attackState.SetInitialAttackDirection(
                detectedPlayerDirectionSign);

            if (isChargeEnemy)
            {
                Debug.Log(
                    "[ChargeEnemyReturnDebug] Playerを再検知したためAttack Stateへ入り直します。",
                    gameObject);
            }

            // 攻撃後はAlertを挟まない既存仕様を維持し、
            // 前回のAttackを終了して即時に向き直してから再攻撃する。
            FacePlayerAndChangeState(
                attackState,
                detectedPlayerDirectionSign);
            return;
        }

        if (isChargeEnemy)
        {
            Debug.Log(
                "[ChargeEnemyReturnDebug] Player未検知のため待機後にSearchを開始します。",
                gameObject);
        }

        // 攻撃後の再索敵が失敗した経路にだけ待機時間を適用する。
        // Search StrategyのBeginSearchは、待機終了まで呼ばない。
        searchState.WaitBeforeReturningAfterFailedAttackSearch();
        ChangeState(searchState);
    }

    /// <summary>
    /// Damage State終了後、その場で通常と同じ条件の索敵を1回行い、
    /// Playerを検知した場合はAlertを挟まずAttack Stateへ遷移する。
    /// 未検知の場合は通常のSearch Stateへ戻す。
    /// </summary>
    private void RequestDamageRecovery()
    {
        if (!isActiveAndEnabled ||
            enemyHealth.IsDead ||
            !ReferenceEquals(
                CurrentState,
                damageState))
        {
            return;
        }

        // Searchを持たないEnemyでは、
        // Damage Stateのみ終了してStateなしへ戻す。
        if (searchState == null ||
            searchStrategy == null)
        {
            ExitCurrentState();
            return;
        }

        // Damage直後は「すでにPlayerから攻撃を受けている」ため、
        // 再発見のAlert演出だけを省略する。
        // Attack Strategy固有の攻撃予備動作は通常どおり実行する。
        if (searchStrategy.TryDetectPlayer(
                out float detectedPlayerDirectionSign))
        {
            attackState.SetInitialAttackDirection(
                detectedPlayerDirectionSign);

            FacePlayerAndChangeState(
                attackState,
                detectedPlayerDirectionSign);
            return;
        }

        // 未検知なら通常Searchへ戻す。
        // Search Strategy側で初期配置位置への帰還を開始し、
        // 帰還中も通常の索敵を継続する。
        ChangeState(searchState);
    }

    /// <summary>
    /// 発見方向を次のStateへ引き継ぐ。Alert開始時だけ瞬間回転を行わず、
    /// 他の遷移（攻撃後の直接再攻撃・被弾復帰）は従来の向き制御を維持する。
    /// </summary>
    private void FacePlayerAndChangeState(
        IEnemyState nextState,
        float detectedPlayerDirectionSign)
    {
        // Damage StateのExitでVisualRootの被弾傾斜が元に戻るため、
        // 向きの処理は必ず終了処理後に行う。
        ExitCurrentState();

        hasAlertFacingTarget = false;
        if (TryGetDetectedPlayerFacingRotation(
                detectedPlayerDirectionSign,
                out Quaternion targetRotation))
        {
            if (ReferenceEquals(nextState, alertState))
            {
                hasAlertFacingTarget = true;
                lastDetectedFacingRotation = targetRotation;
                lastDetectedFacingDirectionSign =
                    detectedPlayerDirectionSign < 0f ? -1f : 1f;
                facingPlayerCollider = null;
            }
            else
            {
                // Alertを挟まない再攻撃・被弾復帰では、既存挙動を変更しない。
                visualRoot.rotation = targetRotation;
            }
        }

        // TurretEnemyなどの対象外Strategyは向きを変えずに遷移する。
        ChangeState(nextState);
    }

    /// <summary>
    /// 発見したPlayerの現在位置を追い、Alertの間だけ一定角速度でVisualRootを回転する。
    /// Playerが一時的に取得できない場合は最後の目標回転を維持する。
    /// </summary>
    private void UpdateAlertFacing()
    {
        if (!hasAlertFacingTarget ||
            visualRoot == null ||
            facingPlayerReference == null)
        {
            return;
        }

        if (TryGetCurrentPlayerFacingRotation(
                out Quaternion currentTargetRotation))
        {
            lastDetectedFacingRotation = currentTargetRotation;
        }

        visualRoot.rotation = Quaternion.RotateTowards(
            visualRoot.rotation,
            lastDetectedFacingRotation,
            discoveryFacingRotationSpeed * Time.fixedDeltaTime);
    }

    private bool TryGetCurrentPlayerFacingRotation(
        out Quaternion targetRotation)
    {
        targetRotation = Quaternion.identity;

        if (!facingPlayerReference.TryGetPlayerTransform(
                out Transform playerTransform) ||
            !playerTransform.gameObject.activeInHierarchy)
        {
            facingPlayerCollider = null;
            return false;
        }

        Vector3 facingDirection;

        if (searchStrategy is ChargeEnemySearchStrategy)
        {
            // ChargeEnemyは左右だけを向く。ジャンプによる上下方向へは傾けない。
            float horizontalDelta =
                playerTransform.position.x - enemyRigidbody.position.x;

            if (horizontalDelta * horizontalDelta >
                MINIMUM_FACING_DIRECTION_SQR_MAGNITUDE)
            {
                lastDetectedFacingDirectionSign = Mathf.Sign(horizontalDelta);
            }

            facingDirection =
                Vector3.right * lastDetectedFacingDirectionSign;
        }
        else if (searchStrategy is OldDroneEnemySearchStrategy ||
                 searchStrategy is NewDroneEnemySearchStrategy)
        {
            // 初回検知時と同じ代表Colliderを参照し、Player Rootの座標へ
            // 突然目標が切り替わるのを防ぐ。
            if (facingPlayerCollider == null ||
                !facingPlayerCollider.enabled ||
                !facingPlayerCollider.gameObject.activeInHierarchy ||
                facingPlayerCollider.transform.parent != playerTransform ||
                facingPlayerCollider.transform.name != PLAYER_FACING_COLLIDER_NAME)
            {
                facingPlayerCollider = null;

                Transform targetTransform =
                    playerTransform.Find(PLAYER_FACING_COLLIDER_NAME);

                if (targetTransform != null &&
                    targetTransform.gameObject.activeInHierarchy)
                {
                    if (facingPlayerColliderCandidates == null)
                    {
                        facingPlayerColliderCandidates = new List<Collider>(2);
                    }

                    // 無効なBoxColliderより有効なCapsuleCollider等を優先する。
                    targetTransform.GetComponents(facingPlayerColliderCandidates);

                    for (int i = 0; i < facingPlayerColliderCandidates.Count; i++)
                    {
                        Collider candidate = facingPlayerColliderCandidates[i];

                        if (candidate == null || !candidate.enabled)
                        {
                            continue;
                        }

                        facingPlayerCollider = candidate;
                        break;
                    }
                }
            }

            if (facingPlayerCollider == null)
            {
                return false;
            }

            facingDirection =
                facingPlayerCollider.bounds.center - enemyRigidbody.position;
            facingDirection.z = 0f;

            if (facingDirection.sqrMagnitude <=
                MINIMUM_FACING_DIRECTION_SQR_MAGNITUDE)
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        targetRotation = Quaternion.LookRotation(facingDirection, Vector3.up);
        return true;
    }

    private bool TryGetDetectedPlayerFacingRotation(
        float detectedPlayerDirectionSign,
        out Quaternion targetRotation)
    {
        targetRotation = Quaternion.identity;

        if (visualRoot == null)
        {
            return false;
        }

        Vector3 facingDirection;

        if (searchStrategy is ChargeEnemySearchStrategy)
        {
            // ChargeEnemyの移動・攻撃は水平方向に限定される。
            facingDirection =
                Vector3.right * (detectedPlayerDirectionSign < 0f ? -1f : 1f);
        }
        else if (searchStrategy is OldDroneEnemySearchStrategy ||
                 searchStrategy is NewDroneEnemySearchStrategy)
        {
            // Droneは索敵時に確定したPlayer代表位置へのXY方向を利用する。
            // 新旧Droneで同じ向き制御を維持し、Rigidbody本体は回転させない。
            Vector2 planarDirection = searchStrategy is OldDroneEnemySearchStrategy oldDrone
                ? oldDrone.DetectedPlayerPlanarDirection
                : ((NewDroneEnemySearchStrategy)searchStrategy).DetectedPlayerPlanarDirection;

            if (planarDirection.sqrMagnitude <=
                MINIMUM_FACING_DIRECTION_SQR_MAGNITUDE)
            {
                planarDirection =
                    Vector2.right *
                    (detectedPlayerDirectionSign < 0f ? -1f : 1f);
            }

            facingDirection =
                new Vector3(planarDirection.x, planarDirection.y, 0f);
        }
        else
        {
            // TurretEnemyや未対応Strategyの向きは変更しない。
            return false;
        }

        targetRotation =
            Quaternion.LookRotation(facingDirection, Vector3.up);

        return true;
    }

    /// <summary>
    /// EnemyHealthから死亡通知を受け、
    /// 現在Stateに関係なくDeath Stateへ遷移する。
    /// </summary>
    private void HandleDied()
    {
        try
        {
            enemySound?.StopPlayback();
            RestoreActivityComponents();
            needsActivitySearch = false;

            // 死亡メッシュに被弾時の白黒Materialを引き継がない。
            if (enemyDamageFlash != null)
                enemyDamageFlash.StopDamageFlash();

            suspendedState = null;

            if (!isActiveAndEnabled || !isInitialized || deathState == null)
            {
                CompleteDeath();
                return;
            }

            (deathStrategy as StandardEnemyDeathStrategy)?.CaptureImpactPose();
            ChangeState(deathState);
        }
        catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
        {
            // 旧Stateの終了など、Death Stateへ入る前に失敗しても生存Stateを残さない。
            Debug.LogException(exception, this);
            (deathStrategy as StandardEnemyDeathStrategy)?.CancelImpactHold();
            CompleteDeath();
        }
    }

    /// <summary>
    /// Death Strategyの共通死亡処理が完了した後、
    /// Enemy本体を破棄する。
    /// </summary>
    private void RequestDeathCompletion()
    {
        if (!isActiveAndEnabled ||
            !enemyHealth.IsDead ||
            !ReferenceEquals(
                CurrentState,
                deathState))
        {
            return;
        }

        CompleteDeath();
    }

    private void CompleteDeath()
    {
        try
        {
            ExitCurrentState();
        }
        catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
        {
            Debug.LogException(exception, this);
        }
        finally
        {
            try
            {
                if (TryGetComponent<EnemyCutPieceBurst>(out var burst))
                    burst.StopBurst();
                if (TryGetComponent<EnemyMeshCutter>(out var cutter))
                    cutter.ReturnDeathPieces();
                if (TryGetComponent<EnemyDiggingMeshDeathEffect>(out var digging))
                    digging.ReturnDeathPieces();
            }
            finally
            {
                Destroy(gameObject);
            }
        }
    }

    /// <summary>
    /// 現在Stateを終了し、
    /// CurrentStateを空にする。
    /// </summary>
    private void ExitCurrentState()
    {
        IEnemyState previousState =
            CurrentState;

        CurrentState = null;

        previousState?.Exit();
    }

    /// <summary>
    /// 現在Stateを終了して、
    /// 指定されたStateへ遷移する。
    /// </summary>
    private void ChangeState(
        IEnemyState nextState)
    {
        if (nextState == null)
        {
            throw new ArgumentNullException(
                nameof(nextState));
        }

        if (ReferenceEquals(
                CurrentState,
                nextState))
        {
            return;
        }

        IEnemyState previousState =
            CurrentState;

        ExitCurrentState();

        CurrentState = nextState;

        if (searchStrategy is ChargeEnemySearchStrategy ||
            attackStrategy is ChargeEnemyAttackStrategy)
        {
            Debug.Log(
                $"[ChargeEnemyReturnDebug] State遷移: " +
                $"{previousState?.GetType().Name ?? "null"} -> {CurrentState.GetType().Name}",
                gameObject);
        }

        CurrentState.Enter();
    }
}
