using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.InGame.Boss
{
    /// <summary>
    /// ボスの行動管理と各システムの連携を行う。
    /// </summary>
    [RequireComponent(typeof(BossHealth), typeof(BossShieldController))]
    public sealed class BossController : MonoBehaviour
    {
        private const float FINAL_FACING_DEAD_ZONE = 0.001f;

        private readonly List<Collider> playerColliders = new();

        [Header("参照")]
        [SerializeField] private Transform player;
        [SerializeField] private Transform visualRoot;
        [SerializeField] private Shader facingSettleShader;
        [SerializeField] private Animator animator;
        [SerializeField] private BossAttackHitboxController attackHitboxes;
        [SerializeField] private BossAttackVisualController attackVisuals;
        [SerializeField] private BossPhysicsMotor physicsMotor;
        [SerializeField] private BossShieldMotionController shieldMotion;
        [SerializeField] private BossLaserController laserController;
        [SerializeField] private Canvas healthBarPrefab;
        [SerializeField] private EnemyHealthBar worldHealthBarPrefab;
        [SerializeField] private EnemyHealth healthBarDisplayHealth;
        [SerializeField, Min(0f)] private float healthBarShieldPadding = 0.25f;

        [Header("撃破演出")]
        [SerializeField] private GameObject defeatEffectPrefab;
        [SerializeField, HideInInspector] private float defeatHideDelay = 0.18f;

        [Header("共通パラメータ")]
        [SerializeField] private BossParameters parameters;

        // 設定アセット未割り当ての既存Prefabの値を引き継ぐ。
        [SerializeField, HideInInspector] private float idleDuration = 2f;
        [SerializeField, HideInInspector] private float moveSpeed = 4f;
        [SerializeField, HideInInspector] private float noShieldIdleDuration = 1.5f;
        [SerializeField, HideInInspector] private float noShieldMoveSpeed = 6f;
        [SerializeField, HideInInspector] private float blockedMoveTime = 0.5f;
        [SerializeField, HideInInspector] private float maxDistanceAdjustmentTime = 12f;

        [Header("向きの設定")]
        [SerializeField] private float rightFacingAngle = 0f;
        [SerializeField] private float leftFacingAngle = -180f;

        [SerializeField, HideInInspector]
        private BossFacingController facing = new();

        [SerializeField, HideInInspector]
        private List<BossAttackDefinition> attackDefinitions = new();

        [Header("アニメーション")]
        [SerializeField]
        private BossAnimationController animationController;

        [SerializeField]
        private BossAttackTelegraph attackTelegraph;

        [SerializeField, HideInInspector] private float attackPower = 50f;

        [Header("デバッグ")]
        [Tooltip("エディターと開発ビルドで、指定した攻撃だけを選択する。")]
        [SerializeField] private bool debugAttackSelection;
        [SerializeField] private BossAttackType debugAttackType;

        private float lastPlayerDirection = 1f;
        private float previousDistance = float.NaN;

        private bool started;
        private Vector3 authoredVisualScale;
        private BossHealthBar healthBar;
        private BossWorldHealthBar worldHealthBar;
        private Coroutine defeatSequence;
        private GameObject defeatEffect;
        private BossTurnState turnState;
        private BossFacingSettle facingSettle;
        private BossDamageFlash[] damageFlashes;

        private EnemyPlayerReference playerReference;
        private Transform boundPlayer;
        private SensorPlayerController playerController;
        private PlayerHealth playerHealth;
        private bool waitingForPlayer;
        private Collider outerCollider;

        public BossAttackHitboxController AttackHitboxes => attackHitboxes;
        public BossAttackVisualController AttackVisuals => attackVisuals;
        public BossPhysicsMotor PhysicsMotor => physicsMotor;
        public BossShieldMotionController ShieldMotion => shieldMotion;
        public BossLaserController LaserController => laserController;
        internal BossSoundPlayer Sound { get; private set; }
        public BossAnimationController Animation => animationController;

        public BossAttackTelegraph Telegraph => attackTelegraph;
        public Transform Player => player;
        public Animator Animator => animator;

        internal BossParameters Parameters => parameters;
        public float AttackPower => parameters != null ? parameters.AttackPower : attackPower;

        public BossHealth Health { get; private set; }
        public BossShieldController Shield { get; private set; }
        public bool IsDefeatComplete { get; private set; }
        public BossStateMachine StateMachine { get; private set; }
        public BossAttackSelector AttackSelector { get; private set; }

        public IBossAttackStrategy SelectedAttack { get; private set; }

        public float TargetAttackDistance { get; private set; }

        public bool HasReachedTargetDistance { get; private set; }
        public bool DistanceAdjustmentFinished { get; private set; }

        public IReadOnlyList<BossAttackDefinition> AttackDefinitions =>
            parameters != null ? parameters.AttackDefinitions : attackDefinitions;

        public BossFacingController Facing => facing;

        public int FacingDirection => facing.Direction;

        internal bool CanRotateFacing =>
            visualRoot != null;

        public float BlockedMoveTime =>
            parameters != null ? parameters.BlockedMoveTime : Mathf.Max(0.1f, blockedMoveTime);

        public float MaxDistanceAdjustmentTime =>
            parameters != null ? parameters.MaxDistanceAdjustmentTime : Mathf.Max(0.1f, maxDistanceAdjustmentTime);

        public float IdleDuration =>
            Shield != null && Shield.IsActive
                ? (parameters != null ? parameters.IdleDuration : idleDuration)
                : (parameters != null ? parameters.NoShieldIdleDuration : noShieldIdleDuration);

        public float DistanceToPlayer =>
            CalculateHorizontalSurfaceDistance();

        public event Action<BossAttackType> AttackWindowOpened;
        public event Action<BossAttackType> AttackWindowClosed;

        public float CalculateAttackDamage(
            BossAttackDefinition definition)
        {
            return CalculateAttackDamage(
                definition,
                Shield != null && Shield.IsActive);
        }

        public float CalculateAttackDamage(
            BossAttackDefinition definition,
            bool hasShield)
        {
            if (definition == null || !definition.IsConfigured)
            {
                return 0f;
            }

            return AttackPower *
                definition.GetDamageMultiplier(hasShield);
        }

        /// <summary>
        /// Playerの非Trigger Colliderを統合した中心座標を返す。
        /// </summary>
        public Vector3 GetPlayerAimPosition()
        {
            if (TryGetPlayerBounds(out Bounds playerBounds))
            {
                return playerBounds.center;
            }

            return player != null
                ? player.position
                : transform.position;
        }

        private void Awake()
        {
            playerReference = new EnemyPlayerReference();
            outerCollider = GetComponent<Collider>();

            facing ??= new BossFacingController();
            facing.SetParameters(parameters);
            if (visualRoot != null)
                authoredVisualScale = visualRoot.localScale;

            Health = GetComponent<BossHealth>();
            Shield = GetComponent<BossShieldController>();
            Sound = GetComponent<BossSoundPlayer>();
            damageFlashes = GetComponentsInChildren<BossDamageFlash>(true);

            attackHitboxes ??= GetComponent<BossAttackHitboxController>();
            attackVisuals ??= GetComponent<BossAttackVisualController>();
            physicsMotor ??= GetComponent<BossPhysicsMotor>();
            shieldMotion ??= GetComponent<BossShieldMotionController>();
            laserController ??= GetComponent<BossLaserController>();

            animationController ??= GetComponent<BossAnimationController>();
            animationController?.Initialize(animator);

            var context = new BossContext(this);
            var strategies = CreateAttackStrategies();

            AttackSelector = new BossAttackSelector(strategies);
            StateMachine = new BossStateMachine();

            StateMachine.Register(new BossIdleState(context));
            StateMachine.Register(new BossMoveState(context));
            turnState = new BossTurnState(context);
            StateMachine.Register(turnState);
            StateMachine.Register(new BossAttackReadyState(context));
            StateMachine.Register(new BossAttackState(context));
            StateMachine.Register(new BossDeadState(context));

            Health.Died += HandleDeath;
            Shield.ShieldBroken += HandleShieldBroken;
            Shield.ShieldRestored += ShowShieldHealthBar;
        }

        private void Start()
        {
            if (animationController?.UsesAnimator == true)
            {
                attackVisuals?.AttachSwordToLeftHand(animator);
                shieldMotion?.AttachSocketToRightHand(animator);
            }

            started = true;

            BeginBoss();
        }

#if UNITY_EDITOR
        // Animation Editorの複製ではAwake/Startを実行せず、表示に必要な参照と装備だけを初期化する。
        public void PrepareAnimationPreview()
        {
            if (visualRoot != null)
                authoredVisualScale = visualRoot.localScale;

            attackHitboxes ??= GetComponent<BossAttackHitboxController>();
            attackVisuals ??= GetComponent<BossAttackVisualController>();
            shieldMotion ??= GetComponent<BossShieldMotionController>();
            laserController ??= GetComponent<BossLaserController>();

            attackVisuals?.AttachSwordToLeftHand(animator);
            shieldMotion?.AttachSocketToRightHand(animator);
            attackTelegraph?.Hide();
        }

        public void SetAnimationPreviewFacing(bool facingLeft) => ApplyFacing(facingLeft ? -1 : 1);
#endif

        private void OnEnable()
        {
            if (started)
            {
                BeginBoss();
            }
        }

        private void OnDisable()
        {
            if (healthBar != null)
                healthBar.Remove();
            healthBar = null;
            RemoveWorldHealthBar();
            if (defeatSequence != null)
            {
                StopCoroutine(defeatSequence);
                defeatSequence = null;
            }
            if (defeatEffect != null)
            {
                Destroy(defeatEffect);
                defeatEffect = null;
            }
            StateMachine?.Stop();

            attackTelegraph?.Hide();

            StopAllRuntimeActions();
            ClearSelectedAttack();
        }

        private void OnDestroy()
        {
            if (Health != null)
            {
                Health.Died -= HandleDeath;
            }

            if (Shield != null)
            {
                Shield.ShieldBroken -= HandleShieldBroken;
                Shield.ShieldRestored -= ShowShieldHealthBar;
            }

            StateMachine?.Dispose();
        }

        private void HandleShieldBroken()
        {
            RemoveWorldHealthBar();
            if (StateMachine == null ||
                Health == null ||
                Health.IsDead)
            {
                return;
            }

            if (StateMachine.CurrentType != BossStateType.Attack)
            {
                return;
            }

            if (SelectedAttack?.Definition.RequiresShield != true)
            {
                return;
            }

            StateMachine.ChangeState(BossStateType.Idle);
        }

        private void BeginBoss()
        {
            if (AttackSelector.AttackCount == 0)
            {
                Debug.LogError(
                    "BossController: 攻撃設定がありません。",
                    this);

                enabled = false;
                return;
            }

            if (attackHitboxes == null ||
                attackVisuals == null ||
                physicsMotor == null ||
                shieldMotion == null ||
                laserController == null)
            {
                Debug.LogError(
                    "BossController: 攻撃制御コンポーネントが不足しています。",
                    this);

                enabled = false;
                return;
            }

            if (healthBar == null && healthBarPrefab != null && !Health.IsDead)
                healthBar = BossHealthBar.Create(healthBarPrefab, Health);
            ShowShieldHealthBar();

            waitingForPlayer = false;
            if (Health.IsDead)
            {
                StateMachine.ChangeState(BossStateType.Dead);
                BeginDefeatSequence();
            }
            else if (HasLivingPlayer())
            {
                ResumeCombat();
            }
            else
            {
                WaitForPlayer();
            }
        }

        private bool TryResolvePlayer()
        {
            if (player != null && player == boundPlayer && player.gameObject.activeInHierarchy)
                return true;

            playerReference.Clear();
            SensorPlayerController controller = player != null
                ? player.GetComponentInParent<SensorPlayerController>() : null;
            if (controller != null && controller.gameObject.activeInHierarchy)
                player = controller.transform;
            else if (playerReference.TryGetPlayerTransform(out Transform resolvedPlayer))
                player = resolvedPlayer;

            if (player == null || !player.gameObject.activeInHierarchy)
            {
                boundPlayer = null;
                playerController = null;
                playerHealth = null;
                laserController?.SetPlayer(null);
                return false;
            }

            boundPlayer = player;
            playerController = player.GetComponent<SensorPlayerController>();
            playerHealth = player.GetComponentInChildren<PlayerHealth>(true);
            IgnoreOuterCollisionWithPlayer();
            laserController?.SetPlayer(player);
            return true;
        }

        private bool HasLivingPlayer() =>
            TryResolvePlayer() &&
            (playerHealth == null || !playerHealth.IsDead) &&
            (playerController == null || playerController.isActiveAndEnabled);

        private void WaitForPlayer()
        {
            if (waitingForPlayer)
                return;

            waitingForPlayer = true;
            StateMachine.Stop();
            StopAllRuntimeActions();
            ClearSelectedAttack();
            attackTelegraph?.Hide();
            animationController?.PlayIdle(Shield.IsActive);
        }

        private void ResumeCombat()
        {
            waitingForPlayer = false;
            IgnoreOuterCollisionWithPlayer();
            InitializeFacing();
            StateMachine.ChangeState(BossStateType.Idle);
        }

        private void Update()
        {
            if (Health.IsDead)
            {
                return;
            }

            if (!HasLivingPlayer())
            {
                WaitForPlayer();
                return;
            }

            if (waitingForPlayer)
                ResumeCombat();

            float deltaTime = Time.deltaTime;

            Shield.Tick(deltaTime);

            UpdateFacing(deltaTime);

            // Moveだけでなく着地中や振り向き中も
            // 目標距離への到達を検出する。
            UpdateDistanceArrival();

            StateMachine.Tick(deltaTime);
        }

        private void LateUpdate()
        {
            if (StateMachine?.CurrentType == BossStateType.Turn)
                turnState.UpdatePose(Time.deltaTime);
        }

        private List<IBossAttackStrategy> CreateAttackStrategies()
        {
            var strategies = new List<IBossAttackStrategy>();
            var registeredTypes = new HashSet<BossAttackType>();

            foreach (BossAttackDefinition definition in AttackDefinitions)
            {
                if (definition == null)
                {
                    continue;
                }

                if (!definition.IsConfigured)
                {
                    Debug.LogError(
                        $"BossController: {definition.name}の攻撃設定が未完成です。",
                        definition);

                    continue;
                }

                if (!registeredTypes.Add(definition.Type))
                {
                    Debug.LogWarning(
                        $"攻撃が重複しています: {definition.Type}",
                        this);

                    continue;
                }

                IBossAttackStrategy strategy = definition.Type switch
                {
                    BossAttackType.ShieldBash => new ShieldBashAttack(definition),
                    BossAttackType.ShieldThrow => new ShieldThrowAttack(definition),
                    BossAttackType.Thrust => new ThrustAttack(definition),
                    BossAttackType.VerticalSlash => new VerticalSlashAttack(definition),
                    BossAttackType.Laser => new LaserAttack(definition),
                    _ => throw new ArgumentOutOfRangeException()
                };

                strategies.Add(strategy);
            }

            return strategies;
        }

        #region Attack Selection

        /// <summary>
        /// 次の攻撃と目標距離を抽選する。
        /// </summary>
        public void SelectNextAttack()
        {
            bool hasShield = Shield.IsActive;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            SelectedAttack = debugAttackSelection
                ? AttackSelector.GetAttack(debugAttackType, hasShield)
                : AttackSelector.DrawNext(hasShield);
#else
            SelectedAttack = AttackSelector.DrawNext(hasShield);
#endif

            TargetAttackDistance =
                SelectedAttack?.Definition.DrawPreferredDistance()
                ?? 0f;

            ResetDistanceAdjustment();

            // 抽選時点で目標距離に到達している場合も記録する。
            UpdateDistanceArrival();
        }

        public void ClearSelectedAttack()
        {
            SelectedAttack = null;
            TargetAttackDistance = 0f;

            ResetDistanceAdjustment();
        }

        public bool HasValidSelectedAttack()
        {
            var definition = SelectedAttack?.Definition;

            return player != null &&
                   definition != null &&
                   (!definition.RequiresShield || Shield.IsActive);
        }

        /// <summary>
        /// 攻撃可能な最大射程内にいるか。
        /// 適正射程への到達状態とは分離する。
        /// </summary>
        public bool IsSelectedAttackInRange()
        {
            if (!HasValidSelectedAttack())
            {
                return false;
            }

            return SelectedAttack.Definition.IsInAttackRange(
                DistanceToPlayer);
        }

        /// <summary>
        /// 現在の攻撃に対して距離調整が必要か。
        /// 一度完了した距離調整は再開しない。
        /// </summary>
        public bool NeedsAttackDistanceAdjustment(float distance)
        {
            var definition = SelectedAttack?.Definition;

            return definition != null &&
                   !DistanceAdjustmentFinished &&
                   !definition.IsPreferredDistance(
                       distance,
                       TargetAttackDistance);
        }

        #endregion

        #region Distance Adjustment

        /// <summary>
        /// 目標距離への到達を一度だけ記録する。
        /// </summary>
        private void UpdateDistanceArrival()
        {
            if (DistanceAdjustmentFinished ||
                !HasValidSelectedAttack())
            {
                return;
            }

            var definition = SelectedAttack.Definition;

            float distance = DistanceToPlayer;

            if (float.IsNaN(distance) ||
                float.IsInfinity(distance))
            {
                previousDistance = float.NaN;
                return;
            }

            bool reached = definition.IsPreferredDistance(
                distance,
                TargetAttackDistance);

            bool crossed = false;

            if (definition.UsePreferredDistance &&
                !float.IsNaN(previousDistance) &&
                !float.IsInfinity(previousDistance))
            {
                float targetDistance = TargetAttackDistance;

                // 前フレームと現在フレームの間で
                // 抽選された目標距離を通過したか判定する。
                crossed =
                    (previousDistance > targetDistance &&
                     distance <= targetDistance) ||
                    (previousDistance < targetDistance &&
                     distance >= targetDistance);
            }

            previousDistance = distance;

            if (!reached && !crossed)
            {
                return;
            }

            HasReachedTargetDistance = true;
            DistanceAdjustmentFinished = true;
        }

        /// <summary>
        /// 移動不能や時間切れによって距離調整を打ち切る。
        /// 到達済みフラグとは区別する。
        /// </summary>
        internal void FinishDistanceAdjustment()
        {
            DistanceAdjustmentFinished = true;
        }

        private void ResetDistanceAdjustment()
        {
            HasReachedTargetDistance = false;
            DistanceAdjustmentFinished = false;

            previousDistance = float.NaN;
        }

        #endregion

        #region Facing

        private void InitializeFacing()
        {
            Quaternion currentRotation = visualRoot != null ? visualRoot.rotation : transform.rotation;

            float rightDistance = Quaternion.Angle(
                currentRotation,
                GetFacingRotation(1));

            float leftDistance = Quaternion.Angle(
                currentRotation,
                GetFacingRotation(-1));

            bool mirrored = visualRoot != null && visualRoot.localScale.x * authoredVisualScale.x < 0f;
            int initialDirection = mirrored || rightDistance <= leftDistance ? 1 : -1;

            facing.Initialize(initialDirection);

            lastPlayerDirection = initialDirection;

            ApplyFacing(initialDirection);
        }

        private void UpdateFacing(float deltaTime)
        {
            BossStateType? currentState =
                StateMachine.CurrentType;

            bool canTrackPlayer =
                player != null &&
                CanRotateFacing &&
                ((currentState == BossStateType.Idle &&
                  !Shield.IsRestoring) ||
                 currentState == BossStateType.Move);

            float playerDeltaX = player != null
                ? player.position.x - transform.position.x
                : 0f;

            facing.Tick(
                playerDeltaX,
                deltaTime,
                canTrackPlayer);
        }

        /// <summary>
        /// 通常の振り向きが可能か確認する。
        /// </summary>
        internal bool CanStartFacingTurn()
        {
            if (!CanRotateFacing || player == null)
            {
                return false;
            }

            BossStateType? currentState =
                StateMachine.CurrentType;

            return (currentState == BossStateType.Idle ||
                    currentState == BossStateType.Move) &&
                   facing.CanTurn;
        }

        /// <summary>
        /// 通常の振り向きを開始する。
        /// </summary>
        internal bool TryStartFacingTurn()
        {
            if (!CanStartFacingTurn())
            {
                return false;
            }

            BossStateType? sourceState =
                StateMachine.CurrentType;

            if (!sourceState.HasValue ||
                !facing.TryBeginNormalTurn(sourceState.Value))
            {
                return false;
            }

            StateMachine.ChangeState(BossStateType.Turn);

            return true;
        }

        /// <summary>
        /// 攻撃直前の追加振り向きを開始する。
        /// </summary>
        internal bool TryStartFinalFacingTurn(int desiredDirection)
        {
            if (!CanRotateFacing ||
                player == null ||
                StateMachine.CurrentType != BossStateType.AttackReady)
            {
                return false;
            }

            if (!facing.TryBeginFinalTurn(desiredDirection))
            {
                return false;
            }

            StateMachine.ChangeState(BossStateType.Turn);

            return true;
        }

        internal bool TryStartFinalFacingCorrection(int desiredDirection)
        {
            if (!facing.TryBeginFinalCorrection(desiredDirection))
                return false;

            StateMachine.ChangeState(BossStateType.Turn);
            return true;
        }

        /// <summary>
        /// 攻撃直前のプレイヤー方向を取得する。
        /// 通常の振り向き用デッドゾーンは使用しない。
        /// </summary>
        internal int GetAttackFacingDirection()
        {
            if (player == null)
            {
                return facing.Direction;
            }

            float deltaX =
                player.position.x - transform.position.x;

            // ほぼ同じX座標の場合は現在の向きを維持する。
            if (Mathf.Abs(deltaX) <= FINAL_FACING_DEAD_ZONE)
            {
                return facing.Direction;
            }

            return deltaX > 0f ? 1 : -1;
        }

        private Quaternion GetFacingRotation(int direction)
        {
            float angle = direction > 0
                ? rightFacingAngle
                : leftFacingAngle;

            return Quaternion.Euler(0f, angle, 0f);
        }

        private void ApplyFacing(int direction, float yaw = 0f)
        {
            if (visualRoot != null)
            {
                // モデル全体を左右反転し、UVの模様と手に付いた武器も同じ面のまま反転させる。
                Vector3 scale = authoredVisualScale;
                if (direction > 0)
                    scale.x = -scale.x;
                visualRoot.localScale = scale;
                visualRoot.rotation = GetFacingRotation(-1) * Quaternion.Euler(0f, yaw, 0f);
            }
        }

        internal void PresentFacingTurn(float progress)
        {
            float angle = Mathf.SmoothStep(0f, 180f, progress);
            ApplyFacing(facing.Direction, -facing.TargetDirection * angle);
        }

        internal void BeginFacingSettle()
        {
            if (visualRoot != null && facingSettleShader != null && facingSettleShader.isSupported)
            {
                // 点滅を一旦戻してから、振り向き用の一時マテリアルを適用する。
                SetDamageFlashesSuspended(true);
                facingSettle = new BossFacingSettle(visualRoot, facingSettleShader);
            }

            ApplyFacing(facing.TargetDirection);
        }

        internal void PresentFacingSettle(float progress)
        {
            facingSettle?.Present(progress);
        }

        /// <summary>
        /// 振り向きを完了して元の行動へ復帰する。
        /// </summary>
        internal void CompleteFacingTurn()
        {
            BossStateType returnState =
                facing.ReturnState;

            ApplyFacing(facing.TargetDirection);
            EndFacingSettle();

            bool requiresAttack =
                returnState == BossStateType.Move ||
                returnState == BossStateType.AttackReady;

            if (requiresAttack && !HasValidSelectedAttack())
            {
                facing.CompleteTurn(false);

                ClearSelectedAttack();

                StateMachine.ChangeState(
                    BossStateType.Idle);

                return;
            }

            facing.CompleteTurn();

            StateMachine.ChangeState(returnState);
        }

        /// <summary>
        /// 確定済みの攻撃方向を維持する。
        /// </summary>
        public void LockAttackFacing()
        {
            ApplyFacing(facing.Direction);
            EndFacingSettle();
        }

        private void EndFacingSettle()
        {
            if (facingSettle == null)
                return;

            facingSettle.Release();
            facingSettle = null;
            SetDamageFlashesSuspended(false);
        }

        private void SetDamageFlashesSuspended(bool suspended)
        {
            foreach (BossDamageFlash flash in damageFlashes)
            {
                if (flash != null)
                    flash.SetSuspended(suspended);
            }
        }

        /// <summary>
        /// 既存の呼び出しとの互換用。
        /// 攻撃中に方向を再取得することはしない。
        /// </summary>
        public void FacePlayerImmediately()
        {
            LockAttackFacing();
        }

        #endregion

        #region Movement

        /// <summary>
        /// 指定された表面間距離になるボスのX座標を取得する。
        /// </summary>
        internal float GetTargetPositionX(float targetDistance)
        {
            if (player == null)
            {
                return transform.position.x;
            }

            Vector3 currentPosition = transform.position;

            float distanceX =
                player.position.x - currentPosition.x;

            if (Mathf.Abs(distanceX) > 0.001f)
            {
                lastPlayerDirection = Mathf.Sign(distanceX);
            }

            float safeTargetDistance =
                Mathf.Max(0f, targetDistance);

            if (outerCollider != null &&
                TryGetPlayerBounds(out Bounds playerBounds))
            {
                Bounds bossBounds = outerCollider.bounds;

                if (lastPlayerDirection > 0f)
                {
                    float rootToRight =
                        bossBounds.max.x - currentPosition.x;

                    return playerBounds.min.x -
                           safeTargetDistance -
                           rootToRight;
                }

                float rootToLeft =
                    currentPosition.x - bossBounds.min.x;

                return playerBounds.max.x +
                       safeTargetDistance +
                       rootToLeft;
            }

            return player.position.x -
                   lastPlayerDirection * safeTargetDistance;
        }

        /// <summary>
        /// モデルの向きに対して後退する移動か判定する。
        /// </summary>
        internal bool IsBackwardMovement(float targetX)
        {
            float movementX =
                targetX - transform.position.x;

            return movementX * FacingDirection < 0f;
        }

        internal void MoveToTargetX(float targetX)
        {
            if (player == null ||
                DistanceAdjustmentFinished)
            {
                physicsMotor?.StopHorizontal();
                return;
            }

            float currentMoveSpeed =
                Shield != null && Shield.IsActive
                    ? (parameters != null ? parameters.MoveSpeed : moveSpeed)
                    : (parameters != null ? parameters.NoShieldMoveSpeed : noShieldMoveSpeed);

            physicsMotor?.SetHorizontalTarget(
                targetX,
                currentMoveSpeed);
        }

        public void MoveToTargetDistance(
            float targetDistance,
            float deltaTime)
        {
            MoveToTargetX(
                GetTargetPositionX(targetDistance));
        }

        #endregion

        private float CalculateHorizontalSurfaceDistance()
        {
            if (player == null)
            {
                return float.PositiveInfinity;
            }

            if (outerCollider == null ||
                !TryGetPlayerBounds(out Bounds playerBounds))
            {
                return Mathf.Abs(
                    player.position.x - transform.position.x);
            }

            Bounds bossBounds = outerCollider.bounds;

            if (bossBounds.max.x < playerBounds.min.x)
            {
                return playerBounds.min.x - bossBounds.max.x;
            }

            if (playerBounds.max.x < bossBounds.min.x)
            {
                return bossBounds.min.x - playerBounds.max.x;
            }

            return 0f;
        }

        private bool TryGetPlayerBounds(out Bounds bounds)
        {
            bounds = default;

            if (player == null)
            {
                return false;
            }

            playerColliders.Clear();

            player.GetComponentsInChildren(
                true,
                playerColliders);

            bool found = false;

            foreach (Collider playerCollider in playerColliders)
            {
                if (playerCollider == null ||
                    playerCollider.isTrigger ||
                    !playerCollider.enabled ||
                    !playerCollider.gameObject.activeInHierarchy)
                {
                    continue;
                }

                if (!found)
                {
                    bounds = playerCollider.bounds;
                    found = true;
                    continue;
                }

                bounds.Encapsulate(playerCollider.bounds);
            }

            return found;
        }

        private void IgnoreOuterCollisionWithPlayer()
        {
            if (outerCollider == null || player == null)
            {
                return;
            }

            playerColliders.Clear();

            player.GetComponentsInChildren(
                true,
                playerColliders);

            foreach (Collider playerCollider in playerColliders)
            {
                if (playerCollider != null)
                {
                    Physics.IgnoreCollision(
                        outerCollider,
                        playerCollider,
                        true);
                }
            }
        }

        public void StopAllRuntimeActions()
        {
            facing?.CancelTurn();

            animationController?.CancelAttack();

            attackHitboxes?.CloseAll();
            attackVisuals?.ResetPose();
            shieldMotion?.CancelMotion();
            laserController?.CancelAll();

            Shield?.CancelRestoration();
            physicsMotor?.EndScriptedMotion();
        }

        public void NotifyAttackWindowOpened(
            BossAttackType attackType)
        {
            AttackWindowOpened?.Invoke(attackType);
        }

        public void NotifyAttackWindowClosed(
            BossAttackType attackType)
        {
            AttackWindowClosed?.Invoke(attackType);
        }

        public void PlayDeathAnimation()
        {
            animationController?.PlayDeath();
        }

        private void HandleDeath()
        {
            RemoveWorldHealthBar();
            Shield.DisableForDefeat();
            StateMachine.ChangeState(BossStateType.Dead);
            BeginDefeatSequence();
        }

        private void BeginDefeatSequence()
        {
            if (isActiveAndEnabled && !IsDefeatComplete && defeatSequence == null)
                defeatSequence = StartCoroutine(PlayDefeatSequence());
        }

        private IEnumerator PlayDefeatSequence()
        {
            Sound?.PlayDefeat();
            Vector3 position = physicsMotor != null
                ? physicsMotor.ResolveDefeatGroundPoint() : transform.position;
            if (TryGetComponent(out Rigidbody body))
                body.constraints |= RigidbodyConstraints.FreezePosition;
            foreach (BossWallDiggingDirection wall in GetComponentsInChildren<BossWallDiggingDirection>())
                wall.SetAvailable(false);
            foreach (Collider collider in GetComponentsInChildren<Collider>())
                collider.enabled = false;

            if (defeatEffectPrefab != null)
            {
                defeatEffect = Instantiate(defeatEffectPrefab, position, Quaternion.identity);
                SceneManager.MoveGameObjectToScene(defeatEffect, gameObject.scene);
                yield return new WaitForSeconds(parameters != null && parameters.HasMigratedTuning ? parameters.DefeatHideDelay : defeatHideDelay);
            }
            else
            {
                yield return null;
            }

            if (visualRoot != null)
                visualRoot.gameObject.SetActive(false);

            if (defeatEffect != null)
            {
                ParticleSystem[] particles = defeatEffect.GetComponentsInChildren<ParticleSystem>();
                while (defeatEffect != null &&
                    Array.Exists(particles, static particle => particle != null && particle.IsAlive(false)))
                    yield return null;

                if (defeatEffect != null)
                    Destroy(defeatEffect);
                defeatEffect = null;
                yield return null;
            }

            IsDefeatComplete = true;
            defeatSequence = null;
            gameObject.SetActive(false);
        }

        private void ShowShieldHealthBar()
        {
            if (worldHealthBar == null && worldHealthBarPrefab != null && healthBarDisplayHealth != null &&
                shieldMotion != null && Shield.IsActive && !Health.IsDead)
            {
                worldHealthBar = BossWorldHealthBar.Create(
                    worldHealthBarPrefab, Shield, healthBarDisplayHealth, shieldMotion, healthBarShieldPadding);
            }
        }

        private void RemoveWorldHealthBar()
        {
            if (worldHealthBar != null)
                worldHealthBar.Remove();
            worldHealthBar = null;
        }
    }
}
