using System.Collections.Generic;
using UnityEngine;

public class SensorChainsawDigging : MonoBehaviour
{
    private const string CHAINSAW_TIP_NAME = "Tip";
    private const string ENEMY_TIP_TARGET_NAME = "TipTarget";
    private const int ENEMY_DEFEAT_TRANSITION_DELAY_FRAMES = 2;

    public enum InputMode { Toggle, Hold }

    [Header("食い込みパラメータ")]
    [Tooltip("食い込みの操作方法、速度、消費量などを設定したScriptableObject")]
    [SerializeField] private DiggingParameter diggingParameter;

    [Header("参照（Player上の参照は未設定なら自動取得）")]
    [Tooltip("接触先の判定")]
    [SerializeField] private SensorChainsawContactDetector detector;

    [Tooltip("回転速度の管理")]
    [SerializeField] private ChainsawAccelerator accelerator;

    [Tooltip("アニメーション制御")]
    [SerializeField] private PlayerAnimator playerAnimator;

    [Tooltip("攻撃処理")]
    [SerializeField] private ChainsawAttack chainsawAttack;

    [Tooltip("敵への食い込み攻撃データ")]
    [SerializeField] private AttackData diggingAttackData;

    [Tooltip("敵食い込みから跳ね返された瞬間に、敵を飛ばす方向と強さを設定します。")]
    [SerializeField] private AttackData enemyReboundAttackData;

    [Tooltip("敵・壁・天井の刺し位置に合わせるチェーンソーの先端です。空欄ならプレイヤー配下で有効な Tip が一つだけある場合に自動で使用します。")]
    [SerializeField] private Transform chainsawTip;

    // 通常の敵食い込みの開始時に決めた刺し位置を、目印または当たった部位の座標系で保持する。
    private Transform enemyHitSpace;
    private Vector3 enemyHitSpacePoint;
    private bool enemyContactSnapPending;
    // 進入側から敵の内側へ向かう方向と、姿勢固定後の刺入の進行度。
    private Vector3 enemyTipInsetDirection;
    private float enemyTipInsetProgress;

    public float EnemyReboundUpwardSpeed => Mathf.Max(0f, diggingParameter.enemyReboundUpwardSpeed);
    public float EnemyReboundKnockbackSpeed => Mathf.Max(0f, diggingParameter.enemyReboundKnockbackSpeed);
    public float EnemyReboundStunSeconds => Mathf.Max(0f, diggingParameter.enemyReboundStunSeconds);
    private int lowSpeedHitCount;
    private float pendingEnemyReboundDirection;
    private bool enemyDefeatJumpPending;
    private int enemyDefeatTransitionFrame = -1;
    private EnemyHealth attachedEnemyHealth;

    // 撃破後の停止姿勢から移るまで、相手が消えても待機状態を保持する。
    internal bool IsEnemyDefeatTransitionPending => enemyDefeatTransitionFrame >= 0;

    // 倒した敵からの離脱ジャンプを、プレイヤーの物理更新で一度だけ受け取る。
    public bool TryTakeEnemyDefeatJump()
    {
        bool pending = enemyDefeatJumpPending;
        enemyDefeatJumpPending = false;
        return pending;
    }

    // 撃破時の姿勢を描画2フレーム残してから、それぞれの食い込みを既存の手順で解除する。
    private bool TryEndDefeatedEnemyDigging()
    {
        if (!IsEnemyDefeatTransitionPending)
        {
            if (attachedEnemyHealth == null || !attachedEnemyHealth.IsDead) return false;
            // 1フレーム内で物理更新が複数回走っても、待機を短縮しない。
            enemyDefeatTransitionFrame = Time.frameCount + ENEMY_DEFEAT_TRANSITION_DELAY_FRAMES;
        }

        if (Time.frameCount < enemyDefeatTransitionFrame) return true;

        if (IsWeakEnemyAttack)
        {
            EndWeakEnemyAttack();
            chainsawAttack.EndWeakEnemyDamage();
        }
        else
        {
            Cancel(false);
            enemyDefeatJumpPending = true;
        }
        return true;
    }

    // 今回の物理更新で成立した跳ね返りの向きを一度だけ渡す。
    public bool TryTakeEnemyRebound(out float direction)
    {
        direction = pendingEnemyReboundDirection;
        pendingEnemyReboundDirection = 0f;
        return direction != 0f;
    }

    [Header("弱攻撃の食い込み専用データ")]
    [Tooltip("弱攻撃の最初の3回に使用する専用AttackDataです。通常の敵食い込み用とは別のアセットを指定してください。攻撃ベクトルは0にして、吹き飛ばしは振り抜き専用データで設定してください。")]
    [SerializeField] private AttackData weakAttackDiggingData;

    [Tooltip("空中で開始した弱攻撃の最初の3回に使用する専用AttackDataです。未設定なら地上用のWeak Attack Digging Dataを使います。攻撃間隔・アクセル消費・倍率は通常の敵食い込みと共通です。")]
    [SerializeField] private AttackData airWeakAttackDiggingData;
    // 開始時に選んだ攻撃データを保持し、途中着地で攻撃内容が変わることを防ぐ。
    private AttackData activeWeakAttackDiggingData;

    private MonoBehaviour weakTarget;
    private Rigidbody weakTargetBody;

    // 通常敵以外の受信先を、敵用レイヤーの当たり判定に限定する。
    public bool IsEnemyHitLayer(Collider other)
    {
        return detector != null && (detector.EnemyLayerMask & (1 << other.gameObject.layer)) != 0;
    }

    public bool IsWeakEnemyAttack { get; private set; }

    // 弱攻撃で連続ダメージを入れる相手と、敵基準の命中位置を記録する。
    public bool BeginWeakEnemyAttack(MonoBehaviour enemy, Collider enemyCollider, Vector3 point, bool isAirAttack = false)
    {
        // 敵に当たった時点の接地ではなく、攻撃を開始した時点の空中判定を使う。
        AttackData data = isAirAttack && airWeakAttackDiggingData != null
            ? airWeakAttackDiggingData
            : weakAttackDiggingData;
        if (!isActiveAndEnabled || diggingParameter == null || data == null ||
            accelerator == null || enemy == null || !enemy.isActiveAndEnabled ||
            !(enemy is IAttackHitReceiver) ||
            (enemy is EnemyAttackHitReceiver regular && !SensorChainsawContactDetector.CanReceiveEnemyHit(regular))) return false;
        enemyHitSpace = null;
        enemyContactSnapPending = false;
        ResetMovementEnemyDiggingWindow();
        weakTarget = enemy;
        attachedEnemyHealth = enemy.GetComponentInParent<EnemyHealth>();
        activeWeakAttackDiggingData = data;
        IsWeakEnemyAttack = true;
        IsRequested = true;
        Surface = ChainsawSurface.Enemy;
        contact = new SensorChainsawContact
        {
            Enemy = enemy,
            Collider = enemyCollider,
            Point = point,
            Surface = ChainsawSurface.Enemy,
            Normal = Vector3.up
        };
        enemyLocalHitPoint = enemy.transform.InverseTransformPoint(point);
        // 地上・空中とも、命中時の本体同士の位置差を追従の基準にする。
        weakTargetBody = enemyCollider != null ? enemyCollider.attachedRigidbody : null;
        if (movementBody != null)
            enemyFollowOffset = movementBody.position - GetWeakTargetPosition();
        enemyPushApplied = true; // 吹き飛ばしは振り抜きまで待つ。
        timer = 0f;
        UpdateBonusWindow();
        particleFrameSurface = ChainsawSurface.Enemy;
        DiggingParticleFrameChanged?.Invoke();
        return true;
    }

    // 弱攻撃による敵接続を解除する。攻撃アニメーションの再開は攻撃側へ任せる。
    public void EndWeakEnemyAttack()
    {
        if (!IsWeakEnemyAttack) return;
        enemyDefeatTransitionFrame = -1;
        attachedEnemyHealth = null;
        bonusProtectionUntil = double.NegativeInfinity;
        if (isActiveAndEnabled) playerSound?.PlayBiteRelease();
        IsWeakEnemyAttack = false;
        weakTarget = null;
        weakTargetBody = null;
        activeWeakAttackDiggingData = null;
        IsRequested = false;
        Surface = ChainsawSurface.None;
        // 次に接続した食い込みで、新しくボーナスを発動できるようにする。
        bonusThresholdUsed = false;
        contact = default;
        enemyFollowOffset = Vector3.zero;
        enemyLocalHitPoint = Vector3.zero;
        enemyPushApplied = false;
        particleFrameSurface = ChainsawSurface.None;
        timer = 0f;
        DiggingParticleFrameChanged?.Invoke();
    }

    // 通常・弱攻撃の敵食い込みで、固定ダメージ、アクセル消費、命中演出を共用する。
    private bool TrySendEnemyDiggingDamage()
    {
        AttackData data = IsWeakEnemyAttack ? activeWeakAttackDiggingData : diggingAttackData;
        float consumeAmount = HasBonus ? diggingParameter.bonusEnemyConsumeAmount
            : diggingParameter.enemyConsumeAmount;
        if (!accelerator.TryConsume(consumeAmount))
        {
            // 消費できるまで接続を保持し、未実行の間隔は持ち越さない。
            timer = 0f;
            return false;
        }
        // 消費で閾値を下回った場合は、次の加速より先に再発動できる状態へ戻す。
        UpdateBonusWindow();
        // 攻撃間隔と消費は維持し、ダメージは選択中のSOに設定した値をそのまま使う。
        return chainsawAttack.HitDigging(IsWeakEnemyAttack ? weakTarget : contact.Enemy, data,
            1f,
            contact.Point);
    }

    // 移動中の接触攻撃は、アクセル値とボーナスに関係なく設定済みの固定倍率を返す。
    private float GetMovementContactDamageMultiplier()
    {
        return Mathf.Clamp01(diggingParameter.movementContactDamageMultiplier);
    }

    // 武器が現在のアクセル値で送る接触ダメージを、敵派生のHP判定に使う。
    private int GetMovementContactDamage()
    {
        return chainsawAttack != null
            ? chainsawAttack.CalculateMovementContactDamage(diggingAttackData, GetMovementContactDamageMultiplier())
            : 0;
    }

    // 継続中の弱攻撃は専用Receiver、通常食い込みは既存の敵HPで有効性を確認する。
    private bool HasActiveEnemyTarget()
    {
        if (IsEnemyDefeatTransitionPending) return false;
        if (IsWeakEnemyAttack)
        {
            if (weakTarget == null || !weakTarget.isActiveAndEnabled) return false;
            if (!(weakTarget is EnemyAttackHitReceiver)) return true;
        }
        return SensorChainsawContactDetector.CanReceiveEnemyHit(contact.Enemy);
    }

    // 通常敵食い込みと同じ間隔で連撃を進め、必要な回数が成立したら次の間隔で振り抜く。
    private void TickWeakEnemyAttack(float deltaTime)
    {
        if (TryEndDefeatedEnemyDigging()) return;
        if (!HasActiveEnemyTarget())
        {
            EndWeakEnemyAttack();
            chainsawAttack.EndWeakEnemyDamage();
            return;
        }
        contact.Point = weakTarget.transform.TransformPoint(enemyLocalHitPoint);
        timer += deltaTime;
        float interval = Mathf.Max(0.01f, diggingParameter.enemyAttackInterval);
        // ヒットストップをまたいだ連続送信を防ぐため、1回の物理更新につき1命中とする。
        if (timer < interval) return;
        timer = 0f;
        // 設定回数の食い込みが済んでいれば、次の攻撃間隔は振り抜きに使う。
        if (chainsawAttack.TryFinishWeakEnemyAttack(contact.Point)) return;
        if (!TrySendEnemyDiggingDamage()) return;

        // 命中直後に死亡を記録し、次の物理更新までに対象が消えても姿勢を維持する。
        if (IsWeakEnemyAttack) TryEndDefeatedEnemyDigging();
        chainsawAttack.RegisterWeakEnemyDamage();
    }

    // Hold操作の予約押下を、最低1回の物理更新で処理するまで保持する。
    private bool bufferedRequestAwaitingTick;


    private Vector3 releasedWallJumpNormal;
    private float wallJumpReleaseBufferUntil = float.NegativeInfinity;

    public bool HasBufferedWallJump =>
        isActiveAndEnabled && Surface == ChainsawSurface.None && !IsRequested &&
        !IsWeakEnemyAttack && Time.time < wallJumpReleaseBufferUntil;

    private float wallContactLostTime;
    private float ceilingBonusRamp;

    public bool IsRequested { get; private set; }

    public bool IsDigging =>
        Surface != ChainsawSurface.None;

    public ChainsawSurface Surface { get; private set; }

    // 通常上限に対する現在のアクセルで判定する。最大50なら40以上で成立する。
    private bool MeetsBonusAcceleratorThreshold =>
        accelerator != null && IsBonusThresholdReached(accelerator.SpeedRatio);

    // 食い込みのボーナス判定と、単発SEの閾値判定で同じ基準を使う。
    private bool IsBonusThresholdReached(float speedRatio) =>
        diggingParameter != null && speedRatio >= Mathf.Clamp01(diggingParameter.bonusThreshold);

    // 閾値未満から閾値以上に増えたときだけ単発SEを鳴らす。
    private void OnAcceleratorRatioChanged(float previous, float current)
    {
        if (!isActiveAndEnabled || diggingParameter == null || diggingParameter.bonusActiveSeconds <= 0f) return;
        if (!IsBonusThresholdReached(previous) && IsBonusThresholdReached(current))
            playerSound?.PlayBiteBonusStart();
    }

    private bool bonusThresholdUsed;
    private double bonusActiveUntil = double.NegativeInfinity;
    private double evadeUntil = double.NegativeInfinity;
    private double bonusProtectionUntil = double.NegativeInfinity;

    // 食い込み開始後に確定した期限と、現在のアクセル値の両方を確認する。
    private bool IsTimedBonusActive =>
        Time.timeAsDouble < bonusActiveUntil && MeetsBonusAcceleratorThreshold &&
        diggingParameter.bonusActiveSeconds > 0f;

    // 食い込み中のボーナスは発動時間内だけ有効にする。
    public bool HasBonus =>
        isActiveAndEnabled && IsDigging && IsTimedBonusActive;

    // 食い込み中のHP保護とバリア表示に、無敵と終了猶予の同じ期限を使う。
    internal bool IsBonusDamageProtected =>
        isActiveAndEnabled && IsDigging && Time.timeAsDouble < bonusProtectionUntil;

    // 無効化・リスポーン時に、発動済みの無敵とその猶予を解除する。
    internal void ResetBonusDamageProtection()
    {
        evadeUntil = double.NegativeInfinity;
        bonusProtectionUntil = double.NegativeInfinity;
    }

    /// <summary>壁食い込みへ新しく入るたびに増える識別番号。移動制御側の壁進入検出に使用する。</summary>
    public uint WallEntryVersion { get; private set; }

    /// <summary>床・壁・天井に新しく食い込んだときに増える番号。接触音を一度だけ鳴らすために使う。</summary>
    public uint TerrainDiggingEntryVersion { get; private set; }

    // 通常の敵食い込みに入るたびに更新し、SEの開始と継続を区別する。
    internal uint EnemyDiggingEntryVersion { get; private set; }

    /// <summary>ボーナスの残像と敵本体のすり抜けに使う状態を返す。</summary>
    public bool IsEvading =>
        isActiveAndEnabled && IsTimedBonusActive && (IsDigging || Time.timeAsDouble < evadeUntil);

    /// <summary>床・壁・天井を移動する食い込み中か。</summary>
    public bool IsMovementDigging => isActiveAndEnabled && IsDigging &&
        (Surface == ChainsawSurface.Floor || Surface == ChainsawSurface.Wall ||
         Surface == ChainsawSurface.Ceiling);

    public bool SuppressGravity =>
        IsDigging &&
        (
            Surface == ChainsawSurface.Floor ||
            Surface == ChainsawSurface.Wall ||
            Surface == ChainsawSurface.Ceiling ||
            Surface == ChainsawSurface.Enemy
        );

    public Vector3 SurfaceNormal =>
        contact.Normal;

    // 削り跡専用：現在確定している地形と、壁・天井の実際の刺し込み設定を読み取り専用で渡す。
    // 壁の接触猶予中や再接続待ちは移動が継続していても実際の切削とはみなさない。
    internal bool TryGetTerrainScarSupport(out SensorChainsawContact support, out float tipInset)
    {
        support = default;
        tipInset = 0f;
        if (diggingParameter == null || !IsMovementDigging || !IsParticleFrameActive ||
            IsWaitingForTerrainReattach || contact.Surface != Surface || contact.Collider == null ||
            !contact.Collider.enabled || !contact.Collider.gameObject.activeInHierarchy ||
            contact.Collider.isTrigger ||
            (TerrainLayerMask & (1 << contact.Collider.gameObject.layer)) == 0 ||
            (Surface == ChainsawSurface.Wall && wallContactLostTime > 0f))
            return false;

        support = contact;
        if (Surface == ChainsawSurface.Wall || Surface == ChainsawSurface.Ceiling)
            tipInset = Mathf.Max(0f, diggingParameter.wallAndCeilingTipInset);
        return true;
    }

    private PlayerSoundPlayer playerSound;
    private bool normalEnemyBiteConnected;
    private ChainsawSurface particleFrameSurface = ChainsawSurface.None;

    // 面別の停止キーフレームへ到達した食い込みだけ、パーティクルの継続放出を許可する。
    public bool IsParticleFrameActive =>
        isActiveAndEnabled && IsRequested && IsDigging &&
        particleFrameSurface != ChainsawSurface.None && Surface == particleFrameSurface &&
        playerAnimator != null && (playerAnimator.IsDiggingAnimationActive ||
            (IsWeakEnemyAttack && playerAnimator.IsWeakAttackHeld));

    // 床・壁・天井の食い込み解除時に、解除直前の面法線を移動制御へ渡す。
    public event System.Action<Vector3> MovementDiggingReleased;

    // 固定フレームへの到達・解除を通知し、同じタイミングでパーティクルの放出を切り替える。
    public event System.Action DiggingParticleFrameChanged;

    // 凸の角で法線が真下になった場合も、本体幅による天井支持が確定しているかを返す。
    public bool HasCeilingBodySupport => isActiveAndEnabled && IsRequested &&
        Surface == ChainsawSurface.Ceiling && contact.HasCeilingBodyTarget;

    // 壁・天井の停止イベントを通過した姿勢だけを、先端位置の補正に使う。
    private Transform GetHeldTerrainTip()
    {
        return (Surface == ChainsawSurface.Wall || Surface == ChainsawSurface.Ceiling) &&
            particleFrameSurface == Surface && chainsawTip != null && chainsawTip.gameObject.activeInHierarchy
            ? chainsawTip : null;
    }

    // 壁に沿う移動を保ちながら、刃先が壁面に乗る横速度を返す。
    public bool TryGetWallTipFollowVelocity(Vector3 tangentVelocity, float deltaTime, out Vector3 velocity)
    {
        velocity = default;
        Transform tip = GetHeldTerrainTip();
        return Surface == ChainsawSurface.Wall && tip != null && detector != null &&
            detector.TryGetWallTipFollowVelocity(contact, tip.position, tangentVelocity, deltaTime,
                out velocity, diggingParameter.wallAndCeilingTipInset);
    }

    // 天井継続中だけ、次の本体位置と安全な高さから求めた移動速度をControllerへ渡す。
    public bool TryGetCeilingFollowVelocity(float moveSpeed, float stickSpeed,
        float deltaTime, out Vector3 velocity)
    {
        velocity = default;
        Transform tip = GetHeldTerrainTip();
        if (!isActiveAndEnabled || !IsRequested || Surface != ChainsawSurface.Ceiling ||
            detector == null || !detector.TryGetCeilingBodySupport(
                moveSpeed, deltaTime, contact.Normal, out SensorChainsawContact support, tip, contact))
            return false;
        // Controllerが今回確定した速度でも照会し、刃先まで接続できた支持面だけを保存する。
        if (!detector.TryGetCeilingFollowVelocity(support, moveSpeed, stickSpeed, deltaTime,
                out velocity, tip, diggingParameter.wallAndCeilingTipInset, diggingParameter.ceilingTipContactTolerance))
            return false;

        contact = support;
        return true;
    }

    // 床継続中だけ、今回の速度で支持高さを調べ直してControllerへ追従速度を渡す。
    public bool TryGetFloorFollowVelocity(float moveSpeed, float deltaTime, out Vector3 velocity)
    {
        velocity = default;
        if (!isActiveAndEnabled || !IsRequested || Surface != ChainsawSurface.Floor ||
            detector == null || !detector.TryGetFloorBodySupport(
                moveSpeed, deltaTime, contact.Normal, out SensorChainsawContact support))
            return false;
        contact = support;
        return detector.TryGetFloorFollowVelocity(contact, deltaTime, out velocity);
    }

    public float MoveSpeedBonus =>
        !IsDigging || accelerator == null
            ? 0f
            : Surface == ChainsawSurface.Floor
                ? accelerator.CurrentSpeed /
                  Mathf.Max(0.01f, diggingParameter.floorSpeedDivisor)
                : Surface == ChainsawSurface.Ceiling
                    ? accelerator.CurrentSpeed /
                      Mathf.Max(0.01f, diggingParameter.floorSpeedDivisor)
                    : 0f;

    [Header("移動食い込み中の接触攻撃")]

    [Tooltip("ボーナス外の床・壁・天井食い込みで敵に触れたときのノックバック専用AttackDataです。攻撃ベクトルだけを使います。通常食い込みに使うAttackDataとは別のアセットを指定してください。未設定なら接触ダメージだけを適用します。")]
    [SerializeField] private AttackData movementContactKnockbackData;

    // 物理衝突を無視するボーナス中も検出できるよう、Overlapで接触を調べる。
    // 一度触れた敵は離れるまで再攻撃しない。
    private readonly HashSet<MonoBehaviour> touchingEnemies = new HashSet<MonoBehaviour>();
    private readonly HashSet<MonoBehaviour> detectedEnemies = new HashSet<MonoBehaviour>();
    private readonly List<Collider> movementBodyColliders = new List<Collider>();
    private Collider[] movementOverlapBuffer = new Collider[32];
    private Rigidbody movementBody;
    private readonly List<SensorChainsawContact> movementSweepContacts =
        new List<SensorChainsawContact>();
    private readonly List<SensorChainsawContact> movementEnemyDiggingContacts =
        new List<SensorChainsawContact>();
    private SensorChainsawContact bufferedMovementEnemy;
    // 一連の移動食い込みで敵へ派生できる期限。地形の切り替えや再検出では更新しない。
    private double movementEnemyDiggingDeadline = double.NegativeInfinity;

    private bool IsMovementEnemyDiggingWindowOpen =>
        Time.timeAsDouble < movementEnemyDiggingDeadline;

    private readonly HashSet<MonoBehaviour> normalMovementHitEnemies =
        new HashSet<MonoBehaviour>();
    private readonly List<(MonoBehaviour Enemy, Vector3 Point)> pendingMovementCollisions =
        new List<(MonoBehaviour Enemy, Vector3 Point)>();
    private readonly HashSet<MonoBehaviour> queuedMovementCollisionEnemies =
        new HashSet<MonoBehaviour>();
    private bool movementCollisionWindow;
    private bool flushingMovementCollisions;

    private SensorChainsawContact contact;
    // 食い込み開始時の敵との位置差。敵の回転ではプレイヤーを振り回さない。
    private Vector3 enemyFollowOffset;
    // 敵が移動しても命中位置を更新できるよう、敵基準の座標を保存する。
    private Vector3 enemyLocalHitPoint;
    // 同じ食い込み中に押し出しを繰り返し、敵と追従中のプレイヤーを加速させない。
    private bool enemyPushApplied;

    // 刺入姿勢の刃先を刺し位置へ合わせ、追従用に位置差を記録する。
    private void SnapToEnemyOnContact()
    {
        if (enemyHitSpace == null || movementBody == null || movementBody.isKinematic)
            return;

        Vector3 hitPoint = GetEnemyHitPoint();
        Vector3 tipOffset = chainsawTip.position - transform.position;
        Vector3 start = movementBody.position;
        Vector3 delta = hitPoint - tipOffset - start;
        delta.z = 0f;

        // 開始時の位置合わせは、地形を越えない範囲で一度だけ行う。
        if (delta.sqrMagnitude > 0f)
            movementBody.position = start + LimitEnemyDiggingDisplacement(delta, stopAtEnemyBody: false);

        movementBody.linearVelocity = Vector3.zero;
        enemyFollowOffset = movementBody.position - contact.Enemy.transform.position;
    }

    // 地形に当たる手前まで移動量を制限し、追加の刺入では敵本体への物理衝突も尊重する。
    internal Vector3 LimitEnemyDiggingDisplacement(Vector3 displacement, bool stopAtEnemyBody,
        int additionalTerrainLayers = 0)
    {
        float distance = displacement.magnitude;
        if (distance <= 0f) return Vector3.zero;

        Vector3 direction = displacement / distance;
        float allowed = distance;
        int terrainLayers = TerrainLayerMask | additionalTerrainLayers;
        foreach (RaycastHit hit in movementBody.SweepTestAll(direction, distance, QueryTriggerInteraction.Ignore))
        {
            Collider obstacle = hit.collider;
            if (obstacle == null || Vector3.Dot(direction, hit.normal) >= 0f) continue;

            bool isTerrain = (terrainLayers & (1 << obstacle.gameObject.layer)) != 0;
            bool isEnemyBody = stopAtEnemyBody &&
                SensorChainsawContactDetector.FindAttackReceiver(obstacle) == contact.Enemy;
            if (isTerrain || isEnemyBody)
                allowed = Mathf.Min(allowed, Mathf.Max(0f, hit.distance - Physics.defaultContactOffset));
        }
        return direction * allowed;
    }

    // 刺さった姿勢が決まってから、物理更新に合わせて刃先を奥へ進める。
    private void AdvanceEnemyTipInset(float deltaTime)
    {
        if (particleFrameSurface != ChainsawSurface.Enemy || enemyContactSnapPending ||
            enemyTipInsetDirection == Vector3.zero || enemyTipInsetProgress >= 1f ||
            diggingParameter.enemyTipInsetDistance <= 0f || deltaTime <= 0f)
            return;

        float duration = diggingParameter.enemyTipInsetSeconds;
        enemyTipInsetProgress = duration > 0f
            ? Mathf.Min(1f, enemyTipInsetProgress + deltaTime / duration)
            : 1f;
    }

    // 刺入姿勢をその場で適用し、実際の刃先を使って本体を一度だけ合わせる。
    private void ApplyEnemyContactSnap()
    {
        enemyContactSnapPending = false;
        bool poseHeld = playerAnimator.TryApplyEnemyDiggingHoldPose();
        if (chainsawTip != null && chainsawTip.gameObject.activeInHierarchy)
            SnapToEnemyOnContact();

        // Animatorを直接進めた場合も、停止イベントと同じタイミングで放出を開始する。
        if (poseHeld)
        {
            particleFrameSurface = ChainsawSurface.Enemy;
            DiggingParticleFrameChanged?.Invoke();
        }
    }

    // 弱攻撃で実際に当たった敵の判定と、横方向に空ける距離を返す。
    public bool TryGetWeakAttackSeparationTarget(out Bounds targetBounds, out float gap)
    {
        targetBounds = default;
        gap = 0f;

        Collider target = contact.Collider;
        if (!IsWeakEnemyAttack || target == null || !target.enabled ||
            !target.gameObject.activeInHierarchy)
            return false;

        targetBounds = target.bounds;
        gap = Mathf.Max(0f, diggingParameter.weakAttackSeparationGap);
        return true;
    }

    // Rigidbodyを持つ敵は表示の補間を除いた物理座標で追従する。
    private Vector3 GetWeakTargetPosition() =>
        weakTargetBody != null ? weakTargetBody.position : weakTarget.transform.position;

    // 弱攻撃が食い込んでいる間、命中時の位置差を保つ追従先を返す。
    internal bool TryGetWeakEnemyFollowPosition(out Vector3 position)
    {
        position = default;
        if (!isActiveAndEnabled || !IsWeakEnemyAttack || movementBody == null || !HasActiveEnemyTarget())
            return false;

        position = GetWeakTargetPosition() + enemyFollowOffset;
        return true;
    }

    // 初回の本体同士の押し出しを追従先にも反映する。
    internal void OffsetWeakEnemyFollow(Vector3 separation)
    {
        if (IsWeakEnemyAttack && movementBody != null) enemyFollowOffset += separation;
    }

    // 通常の敵食い込みでは、開始時の位置差と刺入の深さを使って追従する。
    public bool TryGetEnemyFollowPosition(out Vector3 position)
    {
        position = default;

        if (!isActiveAndEnabled ||
            !IsRequested ||
            IsWeakEnemyAttack ||
            Surface != ChainsawSurface.Enemy ||
            !HasActiveEnemyTarget())
        {
            return false;
        }

        position = contact.Enemy.transform.position + enemyFollowOffset;
        if (enemyTipInsetProgress > 0f &&
            movementBody != null && !movementBody.isKinematic)
        {
            float depth = Mathf.Max(0f, diggingParameter.enemyTipInsetDistance) *
                Mathf.SmoothStep(0f, 1f, enemyTipInsetProgress);
            Vector3 current = movementBody.position;
            Vector3 displacement = position + enemyTipInsetDirection * depth - current;
            displacement.z = 0f;
            position = current + LimitEnemyDiggingDisplacement(displacement, stopAtEnemyBody: true);
        }
        return true;
    }
    private float timer;
    private float pendingDash;

    // 次に通常の食い込み準備を許可する時刻と、長押し中の地形再接続を保持する。
    private double preparationReadyAt = double.NegativeInfinity;
    private bool resumeAfterTerrainLoss;

    private float lastPressTime = float.NegativeInfinity;

    private bool hasPendingBounce;
    private float pendingBounceDirection;
    // 空中で食い込みを入力し、最初の接触を待っている状態。
    private bool isWaitingForContact;
    public bool IsWaitingForTerrainReattach { get; private set; }
    private const float WALL_CONSUME_TOLERANCE = 0.0001f;
    private float attackResumeContactWaitUntil;

    // Floor → Wallの切り替え直後に一時的に保持するWall候補。
    private Collider pendingWallCollider;
    private float pendingWallTime;
    public int TerrainLayerMask =>
    detector != null ? detector.TerrainLayerMask : 0;

    // 天井の接触情報を検出器から取得する。
    public bool TryGetCeilingContact(
        out SensorChainsawContact ceilingContact)
    {
        ceilingContact = default;

        return isActiveAndEnabled &&
            detector != null &&
            detector.TryGetCeilingContact(out ceilingContact);
    }

    // 必要な参照を自動取得し、設定アセットが未登録なら処理を止める。
    private void Awake()
    {
        playerSound = GetComponent<PlayerSoundPlayer>();
        if (diggingParameter == null)
        {
            Debug.LogError("Digging Parameterを設定してください。", this);
            enabled = false;
            return;
        }

        if (detector == null)
        {
            detector = GetComponent<SensorChainsawContactDetector>();
        }

        if (accelerator == null)
        {
            accelerator = GetComponentInChildren<ChainsawAccelerator>();
        }

        if (accelerator != null)
            accelerator.SpeedRatioChanged += OnAcceleratorRatioChanged;

        if (playerAnimator == null)
        {
            playerAnimator = GetComponent<PlayerAnimator>();
        }

        if (chainsawAttack == null)
        {
            chainsawAttack = GetComponentInChildren<ChainsawAttack>();
        }

        movementBody = GetComponent<Rigidbody>();
        if (chainsawTip == null)
            chainsawTip = FindUniqueChainsawTip();
        if (chainsawTip == null)
            Debug.LogWarning("食い込みで先端位置を補正するには Chainsaw Tip に刃先を指定してください。", this);

        if (detector == null ||
            accelerator == null ||
            playerAnimator == null ||
            chainsawAttack == null)
        {
            Debug.LogError(
                "ChainsawDiggingのDetector / Accelerator / " +
                "PlayerAnimator / ChainsawAttackを設定してください。",
                this
            );

            enabled = false;
        }
    }

    // 設定が有効なら、弱攻撃から食い込みへの直接遷移を待機経由にする。
    public bool IsPreparationCooldownEnabled =>
        diggingParameter != null && diggingParameter.preparationCooldownSeconds > 0f;

    // ゲーム内時刻で、新しい準備を開始できるか判定する。
    private bool IsPreparationCoolingDown =>
        IsPreparationCooldownEnabled && Time.timeAsDouble < preparationReadyAt;

    // 通常食い込みの解除または弱攻撃の終了を起点に、次の開始を遅らせる。
    public void BeginPreparationCooldown()
    {
        if (!IsPreparationCooldownEnabled) return;
        preparationReadyAt = Time.timeAsDouble + diggingParameter.preparationCooldownSeconds;
    }

    // 操作モードと接地状態に応じて、食い込み要求を更新する。
    public void HandleInput(
        bool pressed,
        bool held,
        bool attacking,
        float facingDirection = 1f,
        bool isGrounded = true,
        bool fromImpactBuffer = false,
        bool allowHeldPreparation = true)
    {
        if (!isActiveAndEnabled)
        {
            return;
        }

        // 弱攻撃の接続中と撃破の姿勢保持中は、食い込みボタンによる解除を待つ。
        if (IsWeakEnemyAttack || IsEnemyDefeatTransitionPending) return;

        // 長押しを離したら、地形の再接続待ちを次の入力へ持ち越さない。
        if (!held)
        {
            resumeAfterTerrainLoss = false;
            if (diggingParameter.inputMode == InputMode.Hold && !fromImpactBuffer && !bufferedRequestAwaitingTick)
                ResetMovementEnemyDiggingWindow();
        }

        // 予約中にボタンを離していても、押下を1回実行してから通常のHold解除へ戻す。
        if (fromImpactBuffer)
        {
            // クールタイム中の押下予約は、接触判定に引き継がない。
            if (!IsRequested && IsPreparationCoolingDown) return;
            bufferedRequestAwaitingTick = true;
        }
        else if (bufferedRequestAwaitingTick && !pressed && !attacking)
        {
            return;
        }

        if (pressed)
        {
            lastPressTime = Time.time;
        }

        // 攻撃中は食い込みを開始しない。
        if (attacking)
        {
            ResetMovementEnemyDiggingWindow();
            if (IsRequested || IsDigging)
            {
                Cancel(true);
            }

            return;
        }

        if (diggingParameter.inputMode == InputMode.Toggle)
        {
            if (!pressed)
            {
                return;
            }

            if (IsRequested)
            {
                Cancel(false);
            }
            else
            {
                BeginRequest(facingDirection, !isGrounded);
            }
        }
        else
        {
            if (!held && IsRequested)
            {
                // ホールドを離した時だけ、解除後の壁ジャンプに使う壁の法線を保存する。
                Vector3 releasedNormal = Surface == ChainsawSurface.Wall
                    ? SurfaceNormal : Vector3.zero;
                Cancel(false);
                if (diggingParameter.wallJumpReleaseBufferSeconds > 0f && Mathf.Abs(releasedNormal.x) > 0.01f)
                {
                    releasedWallJumpNormal = releasedNormal;
                    wallJumpReleaseBufferUntil = Time.time + diggingParameter.wallJumpReleaseBufferSeconds;
                }
            }

            // 硬直や離脱で開始できなかった場合も、長押し中なら操作可能になった時点で構える。
            if (held && !IsRequested && (allowHeldPreparation || fromImpactBuffer))
            {
                BeginRequest(facingDirection, waitForContact: true,
                    reattachAfterTerrainLoss: resumeAfterTerrainLoss);
            }
        }
    }

    // ホールド操作から通常の食い込みを開始できる状態かを返す。
    public bool CanResumeHeldDigging =>
        isActiveAndEnabled && !IsWeakEnemyAttack && !IsRequested && !IsDigging &&
        diggingParameter != null && diggingParameter.inputMode == InputMode.Hold &&
        !IsPreparationCoolingDown;

    // 弱攻撃が正常に終わったときだけ、継続中のホールド入力で通常の食い込みを始める。
    public bool ResumeHeldDiggingAfterAttack(float facingDirection, bool isGrounded)
    {
        return ResumeHeldDiggingAfterAttack(facingDirection, isGrounded, false);
    }

    // 長押しから食い込みを始め、Animatorが選択済みならその遷移を引き継ぐ。
    public bool ResumeHeldDiggingAfterAttack(
        float facingDirection, bool isGrounded, bool adoptAnimatorTransition, bool bufferedPress = false)
    {
        if (!CanResumeHeldDigging) return false;

        // 攻撃姿勢から切り替わる瞬間に接触がなければ、ホールド中だけ次の接触を待つ。
        lastPressTime = Time.time;
        BeginRequest(facingDirection, true, waitBrieflyOnGround: isGrounded, blendFromAttack: true,
            adoptAnimatorTransition: adoptAnimatorTransition);

        // 予約したボタンをすでに離していても、食い込み判定を物理更新で一度処理する。
        if (bufferedPress && IsRequested)
            bufferedRequestAwaitingTick = true;
        return IsRequested;
    }

    // 食い込み判定に使用するプレイヤーの向きを更新する。
    public void SetFacingDirection(float direction)
    {
        if (detector != null) detector.SetFacingDirection(direction);
    }

    // 地形から自然に外れたときだけ、押し続けているボタンで空中の接触待ちへ移る。
    public void HandleTerrainContactLost(float facingDirection, bool held)
    {
        bool keepWaiting = held && IsMovementDigging && diggingParameter != null &&
            diggingParameter.inputMode == InputMode.Hold;
        Cancel(false, keepAnimationPose: false, preserveMovementEnemyWindow: keepWaiting);
        resumeAfterTerrainLoss = keepWaiting;
        if (!resumeAfterTerrainLoss || !CanResumeHeldDigging) return;

        // 元の面を離れた物理ステップでは再接続せず、離脱慣性を適用してから判定する。
        BeginRequest(facingDirection, waitForContact: true, reattachAfterTerrainLoss: true);
    }

    // その場で接触を確認し、未接触からの開始や地形離脱では接触待機を開始する。
    private void BeginRequest(float facingDirection, bool waitForContact, bool waitBrieflyOnGround = false,
        bool blendFromAttack = false, bool adoptAnimatorTransition = false, bool reattachAfterTerrainLoss = false)
    {
        // 入力経路を問わず、接触判定や準備モーションの開始前に待機時間を確認する。
        if (IsPreparationCoolingDown) return;

        if (!reattachAfterTerrainLoss)
            ResetMovementEnemyDiggingWindow();

        resumeAfterTerrainLoss = false;
        particleFrameSurface = ChainsawSurface.None;
        DiggingParticleFrameChanged?.Invoke();
        detector.SetFacingDirection(facingDirection);
        ClearWallJumpReleaseBuffer();
        // 再接続待ちは次の物理更新に任せ、通常の開始では全候補を同じ照会で比較する。
        SensorChainsawContact initialContact = default;
        bool hasContact = !reattachAfterTerrainLoss && detector.TryGetContact(null, out initialContact,
            ChainsawSurface.None, facingDirection);
        if (hasContact && diggingParameter.inputMode == InputMode.Hold && !CanStartHeldContact(initialContact))
        {
            initialContact = default;
            hasContact = false;
        }

        contact = initialContact;
        Surface = ChainsawSurface.None;
        timer = 0f;
        wallContactLostTime = 0f;
        IsRequested = hasContact || waitForContact;
        isWaitingForContact = !hasContact && waitForContact;
        IsWaitingForTerrainReattach = reattachAfterTerrainLoss && isWaitingForContact;
        attackResumeContactWaitUntil = isWaitingForContact && waitBrieflyOnGround
            ? Time.time + diggingParameter.groundContactWaitAfterAttackSeconds
            : 0f;

        if (hasContact)
        {
            BeginDigging(facingDirection, blendFromAttack, adoptAnimatorTransition);
            return;
        }

        if (!playerAnimator.StartDiggingAnimation(ChainsawSurface.Floor, blendFromAttack, adoptAnimatorTransition))
        {
            Cancel(true);
            return;
        }

        if (waitForContact)
        {
            // 空中用イベントの姿勢まで再生する。接触検出は直ちに開始する。
            playerAnimator.ResumeDiggingAnimation();
        }
        else
        {
            // 地上で対象がなければ空振りモーションを最後まで再生する。
            playerAnimator.ReleaseDiggingAnimation();
        }
    }

    // 面ごとの振り始めのフレームで、地形食い込みの振り音を有効にする。
    public void OnFloorDiggingSwingStart(AnimationEvent animationEvent) =>
        BeginTerrainDiggingSwing(ChainsawSurface.Floor, animationEvent);

    public void OnWallDiggingSwingStart(AnimationEvent animationEvent) =>
        BeginTerrainDiggingSwing(ChainsawSurface.Wall, animationEvent);

    public void OnCeilingDiggingSwingStart(AnimationEvent animationEvent) =>
        BeginTerrainDiggingSwing(ChainsawSurface.Ceiling, animationEvent);

    private void BeginTerrainDiggingSwing(ChainsawSurface surface, AnimationEvent animationEvent)
    {
        if (playerAnimator == null) return;
        playerAnimator.SynchronizeAnimatorWeakAttackExit();
        if (IsMovementDigging && IsRequested && Surface == surface)
            playerAnimator.BeginTerrainDiggingSwing(animationEvent);
    }

    // 床に食い込んでいる場合だけ、床用の姿勢でアニメーションを止める。
    public void OnFloorDiggingFrame(AnimationEvent animationEvent = null) =>
        HoldSurfaceAnimation(ChainsawSurface.Floor, animationEvent);

    // 壁に食い込んでいる場合だけ、壁用の姿勢でアニメーションを止める。
    public void OnWallDiggingFrame(AnimationEvent animationEvent = null) =>
        HoldSurfaceAnimation(ChainsawSurface.Wall, animationEvent);

    // 天井に食い込んでいる場合だけ、天井用の姿勢でアニメーションを止める。
    public void OnCeilingDiggingFrame(AnimationEvent animationEvent = null) =>
        HoldSurfaceAnimation(ChainsawSurface.Ceiling, animationEvent);

    // 敵に食い込んでいる場合だけ、敵用の姿勢でアニメーションを止める。
    public void OnEnemyDiggingFrame(AnimationEvent animationEvent = null) =>
        HoldSurfaceAnimation(ChainsawSurface.Enemy, animationEvent);

    // 未接触の空中待機中だけ、空中用の姿勢でアニメーションを止める。
    public void OnAirDiggingFrame(AnimationEvent animationEvent = null)
    {
        if (playerAnimator != null) playerAnimator.SynchronizeAnimatorWeakAttackExit();
        if (isActiveAndEnabled && IsRequested && isWaitingForContact && !IsDigging &&
            playerAnimator != null)
        {
            playerAnimator.TryHoldDiggingAnimationAtEvent(animationEvent);
        }
    }

    // 旧イベント名は床の姿勢停止として受け付ける。
    public void OnDiggingContactFrame(AnimationEvent animationEvent = null) => OnFloorDiggingFrame(animationEvent);

    // 現在食い込んでいる面と一致するイベントだけで姿勢を止める。
    private void HoldSurfaceAnimation(ChainsawSurface surface, AnimationEvent animationEvent)
    {
        if (playerAnimator != null) playerAnimator.SynchronizeAnimatorWeakAttackExit();
        if (CanHoldSurfaceAnimation(surface) && playerAnimator.TryHoldDiggingAnimationAtEvent(animationEvent))
            SetDiggingParticleFrame(surface);
    }

    // 低FPSやブレンドでイベント通知を拾えない場合、現在の面の停止マーカーを確認する。
    internal void TryHoldDiggingFromPlayback()
    {
        if (!isActiveAndEnabled || !IsRequested || IsWeakEnemyAttack || playerAnimator == null) return;
        if (Surface == ChainsawSurface.None && isWaitingForContact)
        {
            playerAnimator.TryHoldDiggingAnimationFromPlayback(nameof(OnAirDiggingFrame));
            return;
        }

        if (!CanHoldSurfaceAnimation(Surface)) return;

        string eventName = Surface switch
        {
            ChainsawSurface.Floor => nameof(OnFloorDiggingFrame),
            ChainsawSurface.Wall => nameof(OnWallDiggingFrame),
            ChainsawSurface.Ceiling => nameof(OnCeilingDiggingFrame),
            ChainsawSurface.Enemy => nameof(OnEnemyDiggingFrame),
            _ => null
        };
        string legacyEvent = Surface == ChainsawSurface.Floor ? nameof(OnDiggingContactFrame) : null;
        if (eventName != null && playerAnimator.TryHoldDiggingAnimationFromPlayback(eventName, legacyEvent))
            SetDiggingParticleFrame(Surface);
    }

    private bool CanHoldSurfaceAnimation(ChainsawSurface surface)
    {
        return isActiveAndEnabled && IsRequested && Surface == surface && playerAnimator != null &&
            (surface != ChainsawSurface.Enemy || (!enemyContactSnapPending && particleFrameSurface != ChainsawSurface.Enemy));
    }

    private void SetDiggingParticleFrame(ChainsawSurface surface)
    {
        particleFrameSurface = surface;
        DiggingParticleFrameChanged?.Invoke();
    }

    // 再接続時や閾値を下回った後に発動を受け付け、接続が続く間は期限を延長しない。
    private void UpdateBonusWindow()
    {
        if (!isActiveAndEnabled) return;

        if (!MeetsBonusAcceleratorThreshold)
        {
            bonusThresholdUsed = false;
            bonusActiveUntil = double.NegativeInfinity;
        }
        else if (!bonusThresholdUsed && IsDigging && diggingParameter.bonusActiveSeconds > 0f)
        {
            bonusThresholdUsed = true;
            bonusActiveUntil = Time.timeAsDouble + diggingParameter.bonusActiveSeconds;
            StartBonusDamageProtection(Surface switch
            {
                ChainsawSurface.Floor => diggingParameter.floorEvadeTime,
                ChainsawSurface.Wall => diggingParameter.wallEvadeTime,
                ChainsawSurface.Ceiling => diggingParameter.ceilingEvadeTime,
                ChainsawSurface.Enemy => diggingParameter.enemyEvadeTime,
                _ => 0f
            });
        }

        // ボーナスの失効時は未実行のダッシュを解除する。食い込み中の無敵は専用の期限で管理する。
        if (!IsTimedBonusActive)
            pendingDash = 0f;
    }

    // PlayerControllerのFixedUpdateから呼び、接触成立・継続・消費を処理する。
    public void Tick(
    float deltaTime,
    float facingDirection = 0f,
    float wallImpactMinimumSpeed = float.PositiveInfinity,
    float floorMoveSpeed = 0f,
    int wallImpactLayers = 0,
    bool heldDiggingReady = false)
    {
        // 予約押下はここから通常の食い込み更新へ引き渡す。
        bool bufferedRequest = bufferedRequestAwaitingTick;
        bufferedRequestAwaitingTick = false;
        UpdateBonusWindow();
        if (IsWeakEnemyAttack)
        {
            if (isActiveAndEnabled && deltaTime > 0f && Time.timeScale > 0f) TickWeakEnemyAttack(deltaTime);
            return;
        }

        if (!isActiveAndEnabled || !IsRequested)
        {
            return;
        }

        // 実際の長押しが途切れていたら、接触成立より先に構えを終える。予約した押下は一度だけ判定する。
        if (isWaitingForContact && diggingParameter.inputMode == InputMode.Hold &&
            !heldDiggingReady && !bufferedRequest)
        {
            Cancel(false);
            return;
        }

        bool foundContact;
        SensorChainsawContact next;

        if (Surface == ChainsawSurface.Enemy)
        {
            if (TryEndDefeatedEnemyDigging())
                return;

            // 一度開始した敵は再検出しない。範囲外や他の敵への切り替えで解除しない。
            if (!SensorChainsawContactDetector.CanReceiveEnemyHit(contact.Enemy))
            {
                Cancel(false);
                return;
            }

            AdvanceEnemyTipInset(deltaTime);
            next = contact;
            next.Point = GetEnemyHitPoint();
            foundContact = true;
        }
        else
        {
            // 構え始めは直接接触も許可し、移動食い込み開始後は期限内だけ敵を候補にする。
            bool movementWindowOpen = IsMovementEnemyDiggingWindowOpen;
            bool allowEnemy = double.IsNegativeInfinity(movementEnemyDiggingDeadline) ||
                movementWindowOpen;
            int movementContactDamage = movementWindowOpen ? GetMovementContactDamage() : 0;
            foundContact = detector.TryGetContact(
                contact.Collider,
                out next,
                Surface,
                facingDirection,
                floorMoveSpeed,
                deltaTime,
                contact.Normal,
                allowEnemyDigging: allowEnemy, heldTerrainTip: GetHeldTerrainTip(),
                terrainTipInset: diggingParameter.wallAndCeilingTipInset,
                movementContactDamage: movementContactDamage,
                previousCeiling: contact);

            // 現在接触中の敵を最優先し、途切れていれば地形より予約済みの敵を先に見る。
            if ((!foundContact || next.Surface != ChainsawSurface.Enemy) &&
                TryGetBufferedMovementEnemy(movementContactDamage, out SensorChainsawContact bufferedEnemy))
            {
                next = bufferedEnemy;
                foundContact = true;
            }
        }

        // 前方の敵を検出した場合は、
        // 壁の接触猶予より敵への遷移を優先する。
        bool foundEnemy =
            foundContact &&
            next.Surface == ChainsawSurface.Enemy;

        // 壁の接触猶予で、より優先度の高い天井への切り替えを打ち消さない。
        bool foundCeiling = foundContact && next.Surface == ChainsawSurface.Ceiling;
        if (Surface == ChainsawSurface.Wall && !foundEnemy && !foundCeiling)
        {
            bool foundWall =
                foundContact &&
                next.Surface == ChainsawSurface.Wall;

            if (foundWall)
            {
                wallContactLostTime = 0f;
            }
            else
            {
                wallContactLostTime += deltaTime;

                if (wallContactLostTime >= diggingParameter.wallContactGraceTime)
                {
                    Debug.Log(
                        "[壁登り終了] 壁を見失って猶予時間が経過",
                        this);

                    HandleTerrainContactLost(facingDirection, heldDiggingReady);
                    return;
                }

                // 接触が切れても、直前の壁情報で上昇を続ける。
                next = contact;
            }
        }
        else
        {
            wallContactLostTime = 0f;

            if (!foundContact)
            {
                // 長押し中は接触を待ち続け、地上の攻撃明けに予約した押下だけは猶予で区切る。
                if (!isWaitingForContact ||
                    (!heldDiggingReady && attackResumeContactWaitUntil > 0f && Time.time >= attackResumeContactWaitUntil))
                {
                    if (IsMovementDigging)
                        HandleTerrainContactLost(facingDirection, heldDiggingReady);
                    else
                        Cancel(false);
                }

                return;
            }
        }

        if (!IsDigging && diggingParameter.inputMode == InputMode.Hold && !CanStartHeldContact(next)) return;

        // 床・天井は刃先だけが端に残っていても、本体を支えられる位置まで再接続しない。
        if (IsWaitingForTerrainReattach && !HasTerrainReattachSupport(next, floorMoveSpeed, deltaTime)) return;

        if (IsDigging &&
            (
                next.Surface != Surface ||
                (
                    Surface == ChainsawSurface.Enemy &&
                    next.Enemy != contact.Enemy
                )
            ))
        {
            bool isFloorToWall =
                Surface == ChainsawSurface.Floor &&
                next.Surface == ChainsawSurface.Wall;

            if (isFloorToWall)
            {
                bool isFrontWall =
                    facingDirection * next.Normal.x < -0.1f;

                bool timedPress =
                    Time.time - lastPressTime <= diggingParameter.wallClimbInputWindow;

                if (isFrontWall && !timedPress)
                {
                    // 高速時はRayだけでのけぞらず、本体の衝突まで待つ。
                    Vector3 floorNormal = contact.Normal;

                    Vector3 floorTangent = new Vector3(
                        floorNormal.y,
                        -floorNormal.x,
                        0f
                    ).normalized;

                    if (floorTangent.x < 0f)
                    {
                        floorTangent = -floorTangent;
                    }

                    float approachSpeed = -Vector3.Dot(
                        floorTangent * floorMoveSpeed,
                        next.Normal
                    );

                    bool impactLayer =
                        (wallImpactLayers &
                         (1 << next.Collider.gameObject.layer)) != 0;

                    if (impactLayer && approachSpeed >= wallImpactMinimumSpeed)
                    {
                        pendingWallCollider = null;
                        pendingWallTime = 0f;
                        return;
                    }
                }

                // 壁登り条件を満たしていれば、
                // 食い込み要求を維持したまま壁へ切り替える。
                contact = next;
                Surface = ChainsawSurface.None;

                timer = 0f;

                // 床用の未使用ダッシュを持ち越さない。
                pendingDash = 0f;

                pendingWallCollider = null;
                pendingWallTime = 0f;

                if (!BeginDigging(facingDirection))
                {
                    return;
                }

                Debug.Log(
                    $"[チェーンソー食い込み] " +
                    $"地面 → 壁へ切り替え：" +
                    $"{contact.Collider.name}",
                    contact.Collider);
            }
            else if ((next.Surface == ChainsawSurface.Enemy &&
                      Surface != ChainsawSurface.Enemy) ||
                     (next.Surface == ChainsawSurface.Ceiling &&
                      (Surface == ChainsawSurface.Floor || Surface == ChainsawSurface.Wall)))
            {
                // 敵、または床・壁より優先する天井へ、要求を維持したまま切り替える。
                contact = next;
                Surface = ChainsawSurface.None;

                timer = 0f;
                pendingDash = 0f;

                pendingWallCollider = null;
                pendingWallTime = 0f;
                wallContactLostTime = 0f;

                if (!BeginDigging(facingDirection))
                {
                    return;
                }
                // この後の共通代入で、開始時に決定した命中点を上書きしない。
                next = contact;
            }
            else if (Surface == ChainsawSurface.Ceiling)
            {
                // 天井を見失って壁や床が見えた場合も、長押し中は通常の食い込み準備へ戻す。
                HandleTerrainContactLost(facingDirection, heldDiggingReady);
                return;
            }
            else
            {
                // 上記以外の切り替えは、既存の解除処理を使う。
                pendingWallCollider = null;
                pendingWallTime = 0f;

                Cancel(false);
                return;
            }
        }
        else
        {
            // 壁候補がなくなった場合は待機状態をリセットする。
            if (next.Surface != ChainsawSurface.Wall)
            {
                pendingWallCollider = null;
                pendingWallTime = 0f;
            }
        }

        // 同じ種類の地形の継ぎ目は状態を維持して更新する。
        contact = next;

        if (!IsDigging && !BeginDigging(facingDirection))
        {
            return;
        }

        timer += deltaTime;
        // 敵への食い込み中、指定間隔ごとにリソースを消費して攻撃する。
        if (Surface == ChainsawSurface.Enemy)
        {
            if (enemyContactSnapPending)
                ApplyEnemyContactSnap();

            float interval =
                Mathf.Max(0.01f, diggingParameter.enemyAttackInterval);

            if (accelerator.CurrentSpeed > diggingParameter.enemyReboundThreshold)
                lowSpeedHitCount = 0;

            while (timer >= interval)
            {
                timer -= interval;

                // 検出時と同じ条件で、敵が食い込みを受けられる状態か確認する。
                if (!SensorChainsawContactDetector.CanReceiveEnemyHit(contact.Enemy))
                {
                    Cancel(false);
                    return;
                }

                bool lowSpeed = accelerator.CurrentSpeed <= diggingParameter.enemyReboundThreshold;
                var target = contact.Enemy;
                float offsetX = transform.position.x - target.transform.position.x;
                float away = Mathf.Abs(offsetX) > 0.001f ? Mathf.Sign(offsetX) : -Mathf.Sign(facingDirection);
                bool hit = TrySendEnemyDiggingDamage();

                if (!hit)
                {
                    // 一時的な送信失敗で接続を解除せず、次の攻撃間隔で再試行する。
                    timer = 0f;
                    return;
                }

                // 被弾通知中にプレイヤーが無効化・解除された場合は新しい反動を予約しない。
                if (!isActiveAndEnabled || Surface != ChainsawSurface.Enemy || contact.Enemy != target)
                    return;

                if (chainsawAttack.LastHitDealtDamage)
                    playerSound?.BeginEnemyDamageLoop(EnemyDiggingEntryVersion);

                // 倒したときは低アクセルの跳ね返りより撃破ジャンプを優先する。
                if (TryEndDefeatedEnemyDigging())
                    return;

                if (lowSpeed && chainsawAttack.LastHitDealtDamage &&
                    ++lowSpeedHitCount >= Mathf.Max(1, diggingParameter.enemyReboundHits))
                {
                    Cancel(true);
                    pendingEnemyReboundDirection = away;

                    // 命中済みの敵に、既存の被弾ステート経由でノックバックをかける。
                    if (enemyReboundAttackData != null &&
                        enemyReboundAttackData.attackVector != Vector2.zero &&
                        target is EnemyAttackHitReceiver receiver &&
                        receiver != null &&
                        receiver.TryGetComponent<EnemyStateMachine>(out var enemyStateMachine))
                    {
                        enemyStateMachine.RequestDamageState(
                            away,
                            enemyReboundAttackData.attackVector,
                            enemyReboundAttackData);
                    }

                    return;
                }

                // 今回の攻撃で死亡・削除された場合、押し出し前に接続を終了する。
                if (!SensorChainsawContactDetector.CanReceiveEnemyHit(contact.Enemy))
                {
                    Cancel(false);
                    return;
                }

                // 押し出し済みなら、以降はダメージだけを継続する。
                if (enemyPushApplied || !(contact.Enemy is EnemyAttackHitReceiver))
                {
                    continue;
                }

                // 最初の命中時だけ、敵のRigidbodyへ押し出しを加える。
                Rigidbody enemyRigidbody =
                    contact.Enemy.GetComponent<Rigidbody>();

                if (enemyRigidbody == null)
                {
                    enemyRigidbody =
                        contact.Enemy.GetComponentInParent<Rigidbody>();
                }

                if (enemyRigidbody == null)
                {
                    enemyRigidbody =
                        contact.Enemy.GetComponentInChildren<Rigidbody>();
                }

                float direction =
                    Mathf.Abs(facingDirection) > 0.01f
                        ? Mathf.Sign(facingDirection)
                        : 1f;

                if (enemyRigidbody != null &&
                    !enemyRigidbody.isKinematic &&
                    diggingParameter.enemyPushPower > 0f)
                {
                    enemyPushApplied = true;
                    enemyRigidbody.AddForce(
                        Vector3.right *
                            direction *
                            diggingParameter.enemyPushPower,
                        ForceMode.Impulse
                    );
                }
            }

            return;
        }

        if (Surface == ChainsawSurface.Wall)
        {
            float interval =
                Mathf.Max(0.01f, diggingParameter.wallConsumeInterval);

            while (timer >= interval)
            {
                timer -= interval;

                if (!accelerator.TryConsume(diggingParameter.wallConsumeAmount))
                {
                    Cancel(false);
                    return;
                }

                UpdateBonusWindow();
            }
        }
    }
    // 保留していた壁反発の向きを取得して消費する。
    public bool TryTakeWallBounce(
        out float direction)
    {
        direction =
            pendingBounceDirection;

        bool result =
            hasPendingBounce;

        hasPendingBounce = false;
        pendingBounceDirection = 0f;

        return result;
    }

    // 食い込み対象と接触情報をログに出力する。
    private void LogDiggingContact()
    {
        string surfaceName;

        switch (Surface)
        {
            case ChainsawSurface.Floor:
                surfaceName = "地面";
                break;

            case ChainsawSurface.Wall:
                surfaceName = "壁";
                break;

            case ChainsawSurface.Ceiling:
                surfaceName = "天井";
                break;

            case ChainsawSurface.Enemy:
                surfaceName = "敵";
                break;

            default:
                return;
        }

        string targetName =
            contact.Collider != null
                ? contact.Collider.gameObject.name
                : "不明";

        Debug.Log(
            $"[チェーンソー食い込み] " +
            $"種類：{surfaceName} | " +
            $"対象：{targetName} | " +
            $"接触位置：{contact.Point.ToString("F2")} | " +
            $"面の向き：{contact.Normal.ToString("F2")} | " +
            $"ボーナス：{HasBonus}",
            contact.Collider != null
                ? (Object)contact.Collider
                : this);
    }

    // 壁の消費量を下回っている間は構えを続け、接続と即解除の繰り返しを防ぐ。
    private bool CanStartHeldContact(SensorChainsawContact candidate)
    {
        return candidate.Surface != ChainsawSurface.Wall ||
            accelerator.CurrentSpeed + WALL_CONSUME_TOLERANCE >= Mathf.Max(0f, diggingParameter.wallConsumeAmount);
    }

    // 再接続候補の床・天井に、本体の次の移動を支える面があるか確認する。
    private bool HasTerrainReattachSupport(SensorChainsawContact candidate, float horizontalSpeed, float deltaTime)
    {
        switch (candidate.Surface)
        {
            case ChainsawSurface.Floor:
                return detector.TryGetFloorBodySupport(horizontalSpeed, deltaTime, candidate.Normal, out _);
            case ChainsawSurface.Ceiling:
                return detector.TryGetCeilingBodySupport(horizontalSpeed, deltaTime, candidate.Normal, out _);
            default:
                return true;
        }
    }

    // プレイヤーに有効な同名の先端が一つだけあれば、自動で参照する。
    private Transform FindUniqueChainsawTip()
    {
        Transform tip = null;
        foreach (Transform child in GetComponentsInChildren<Transform>())
        {
            if (child.name != CHAINSAW_TIP_NAME)
                continue;
            if (tip != null)
                return null;
            tip = child;
        }
        return tip;
    }

    // 敵の当たり判定の中心から見て、差が大きい軸で左右・上下を決める。
    private static Vector2 GetEntrySide(Vector2 offset)
    {
        if (Mathf.Abs(offset.x) >= Mathf.Abs(offset.y))
            return offset.x < 0f ? Vector2.left : Vector2.right;
        return offset.y < 0f ? Vector2.down : Vector2.up;
    }

    // 敵の同じ側にある有効な目印の中から、進入時のプレイヤーに最も近いものを選ぶ。
    private Transform FindEnemyTipTarget(Vector2 center, Vector2 origin, Vector2 side)
    {
        Transform best = null;
        float bestDistance = float.PositiveInfinity;
        foreach (Transform child in contact.Enemy.GetComponentsInChildren<Transform>())
        {
            if (child.name != ENEMY_TIP_TARGET_NAME ||
                (child.GetComponentInParent<IAttackHitReceiver>() as MonoBehaviour) != contact.Enemy)
                continue;

            Vector2 marker = child.position;
            Vector2 offset = marker - center;
            if (offset == Vector2.zero || GetEntrySide(offset) != side)
                continue;

            float distance = (marker - origin).sqrMagnitude;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = child;
            }
        }
        return best;
    }

    // 通常の敵食い込みの開始時だけ、進入側の目印か、命中したColliderの表面を記録する。
    private void InitializeEnemyHitPoint(float facingDirection)
    {
        enemyHitSpace = null;
        enemyTipInsetDirection = Vector3.zero;
        enemyTipInsetProgress = 0f;
        Collider target = contact.Collider;
        if (chainsawTip != null && chainsawTip.gameObject.activeInHierarchy && target != null)
        {
            Bounds bounds = target.bounds;
            Vector2 origin = movementBody != null ? movementBody.worldCenterOfMass : transform.position;
            Vector2 offset = origin - (Vector2)bounds.center;
            Vector2 side = offset != Vector2.zero ? GetEntrySide(offset)
                : (facingDirection < 0f ? Vector2.right : Vector2.left);
            enemyTipInsetDirection = -(Vector3)side;

            enemyHitSpace = FindEnemyTipTarget(bounds.center, origin, side);
            if (enemyHitSpace != null)
            {
                enemyHitSpacePoint = Vector3.zero;
                contact.Point = enemyHitSpace.position;
            }
            else
            {
                // 表面を横切らない形状では、検出器が返した元の命中点を使う。
                Vector3 outward = side;
                float reach = bounds.extents.magnitude + Physics.defaultContactOffset;
                Ray ray = new Ray(bounds.center + outward * reach, -outward);
                if (target.Raycast(ray, out RaycastHit hit, reach * 2f))
                    contact.Point = hit.point;

                enemyHitSpace = target.transform;
                enemyHitSpacePoint = enemyHitSpace.InverseTransformPoint(contact.Point);
            }
        }
        enemyLocalHitPoint = contact.Enemy.transform.InverseTransformPoint(contact.Point);
    }

    // 刃先の追従と通常食い込みの命中演出が参照する、現在のワールド座標を返す。
    private Vector3 GetEnemyHitPoint()
    {
        return enemyHitSpace != null ? enemyHitSpace.TransformPoint(enemyHitSpacePoint)
            : contact.Enemy.transform.TransformPoint(enemyLocalHitPoint);
    }

    // 接触面に応じて食い込みを開始し、アクセル条件を満たしていればボーナスを発動する。
    private bool BeginDigging(float facingDirection, bool blendFromAttack = false, bool adoptAnimatorTransition = false)
    {
        if (contact.Surface ==
            ChainsawSurface.Enemy &&
            diggingAttackData == null)
        {
            Debug.LogError(
                "敵用のDigging Attack Dataを設定してください。",
                this
            );

            Cancel(false);
            return false;
        }

        Surface =
            contact.Surface;

        // 面が切り替わった場合も、新しい面の停止キーフレームに到達するまでは放出しない。
        particleFrameSurface = ChainsawSurface.None;
        DiggingParticleFrameChanged?.Invoke();

        // 地面→壁の切り替え時は呼び出し元が一旦Noneにするため、
        // 壁へ食い込み成立した時点で必ず進入バージョンを更新する。
        if (Surface == ChainsawSurface.Wall)
        {
            unchecked { WallEntryVersion++; }
        }

        timer = 0f;
        ceilingBonusRamp = 0f;

        // 成立した面のモーションを開始し、面ごとのAnimation Event位置まで再生する。
        if (!playerAnimator.StartDiggingAnimation(Surface, blendFromAttack, adoptAnimatorTransition))
        {
            Cancel(true);
            return false;
        }
        // 再生後は各On～DiggingFrameだけで止め、成立時点で早期固定しない。
        playerAnimator.ResumeDiggingAnimation();

        // 初めて地形に成立した時点から数え、壁や天井への移行でも同じ期限を使う。
        if (IsMovementDigging && double.IsNegativeInfinity(movementEnemyDiggingDeadline))
        {
            movementEnemyDiggingDeadline = Time.timeAsDouble +
                Mathf.Max(0f, diggingParameter.movementEnemyDiggingBufferSeconds);
        }

        // 通常の地形壁では何も変更せず、専用Triggerに設定された開始位置だけを適用する。
        if (Surface == ChainsawSurface.Wall && detector != null)
            detector.ApplyWallEntryPosition(contact.Collider);

        if (Surface ==
            ChainsawSurface.Enemy)
        {
            // 開始した敵と位置差を保持し、被弾による移動にも追従する。
            if (!SensorChainsawContactDetector.CanReceiveEnemyHit(contact.Enemy))
            {
                Cancel(false);
                return false;
            }

            playerSound?.PlayEnemyBiteSwing();
            ResetMovementEnemyDiggingWindow();
            lowSpeedHitCount = 0;
            attachedEnemyHealth = contact.Enemy.GetComponentInParent<EnemyHealth>();
            enemyFollowOffset = transform.position - contact.Enemy.transform.position;
            InitializeEnemyHitPoint(facingDirection);
            enemyPushApplied = false;

            // 弱攻撃の終了通知がAnimator評価中に来た場合だけ、次の物理更新で姿勢を適用する。
            enemyContactSnapPending = adoptAnimatorTransition && enemyHitSpace != null;
            if (!adoptAnimatorTransition && enemyHitSpace != null)
                ApplyEnemyContactSnap();
        }

        // 面の切り替えでは発動済みの期限を引き継ぐ。
        UpdateBonusWindow();

        // 敵以外の移動食い込みでも接触攻撃を送信できるようにする。
        chainsawAttack.BeginDigging();

        if (Surface ==
            ChainsawSurface.Floor)
        {
            Debug.Log(
                $"[食い込み] 地面への食い込み開始！ " +
                $"回転速度：" +
                $"{accelerator.CurrentSpeed:F1} " +
                $"ボーナス：{HasBonus}",
                this
            );

            if (HasBonus)
            {
                pendingDash =
                    diggingParameter.floorDashPower;
            }
        }

        if (HasBonus &&
            Surface ==
            ChainsawSurface.Ceiling)
        {
            pendingDash =
                diggingParameter.ceilingDashPower;
        }

        // 接触後は面別イベントで姿勢を止める。固定後に毎フレーム再開しない。
        isWaitingForContact = false;
        IsWaitingForTerrainReattach = false;
        attackResumeContactWaitUntil = 0f;

        // 同じ面の継続では更新せず、新しく地形に接続したときだけ接触音を解禁する。
        if (IsMovementDigging)
        {
            unchecked { TerrainDiggingEntryVersion++; }
        }
        else if (Surface == ChainsawSurface.Enemy)
        {
            unchecked { EnemyDiggingEntryVersion++; }
            normalEnemyBiteConnected = true;
            playerSound?.OnEnemyBiteConnected();
        }

        LogDiggingContact();

        return true;
    }

    // 保留しているダッシュ加算値を取得して消費する。
    public bool TryTakeDash(out float power)
    {
        power = HasBonus ? pendingDash : 0f;
        pendingDash = 0f;

        hasPendingBounce = false;
        pendingBounceDirection = 0f;

        // 壁判定の待機状態はTick / Cancelで管理する。
        // 毎FixedUpdate呼ばれるここでは、
        // pendingWallColliderとpendingWallTimeをリセットしない。

        return power > 0f;
    }

    // 壁食い込み中の壁ジャンプの強さを取得する。
    public bool TryGetWallJump(
        out float power)
    {
        power = 0f;

        if (Surface !=
            ChainsawSurface.Wall)
        {
            return false;
        }

        power =
            HasBonus
                ? diggingParameter.bonusWallJumpPower
                : diggingParameter.wallJumpPower;

        return true;
    }

    // ホールド解除後の壁の法線を壁ジャンプに一度だけ使う。
    public bool TryTakeBufferedWallJump(out Vector3 wallNormal)
    {
        wallNormal = default;
        if (!HasBufferedWallJump) return false;

        wallNormal = releasedWallJumpNormal;
        ClearWallJumpReleaseBuffer();
        return true;
    }

    // 着地や別の食い込みに移ったとき、以前の壁を使えないようにする。
    public void ClearWallJumpReleaseBuffer()
    {
        wallJumpReleaseBufferUntil = float.NegativeInfinity;
        releasedWallJumpNormal = Vector3.zero;
    }

    // 食い込み中のボーナス発動を起点に、無敵と終了猶予の期限を決める。
    private void StartBonusDamageProtection(float duration)
    {
        if (duration <= 0f) return;

        // 残像に使う期限を、新しい食い込みのHP保護に持ち越さない。
        double invulnerabilityEnd = Time.timeAsDouble + duration;
        evadeUntil = System.Math.Max(evadeUntil, invulnerabilityEnd);
        bonusProtectionUntil = System.Math.Max(bonusProtectionUntil,
            invulnerabilityEnd + Mathf.Max(0f, diggingParameter.bonusDamageGraceSeconds));
    }

    /// <summary>
    /// 移動食い込み中、プレイヤー本体と重なる敵に一度だけ30%接触攻撃を送る。
    /// Physics.IgnoreCollision中もOverlapBoxで検出可能なため、ボーナス貫通に対応。
    /// 敵からプレイヤーへのダメージは既存の敵攻撃とPlayerAttackHitReceiverに委ねる。
    /// </summary>
    private void ProcessMovementEnemyContacts(Vector3 displacement, bool queueNormalHits = false)
    {
        if (!IsMovementDigging || movementBody == null || detector == null ||
            chainsawAttack == null || diggingAttackData == null)
        {
            touchingEnemies.Clear();
            detectedEnemies.Clear();
            return;
        }

        detectedEnemies.Clear();
        movementBody.GetComponentsInChildren<Collider>(true, movementBodyColliders);
        int enemyMask = detector.EnemyLayerMask;
        if (enemyMask == 0) return;

        foreach (Collider bodyCollider in movementBodyColliders)
        {
            if (bodyCollider == null || !bodyCollider.enabled || bodyCollider.isTrigger ||
                !bodyCollider.gameObject.activeInHierarchy ||
                bodyCollider.attachedRigidbody != movementBody)
            {
                continue;
            }

            Bounds bounds = bodyCollider.bounds;
            int count;
            while (true)
            {
                count = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents,
                    movementOverlapBuffer, Quaternion.identity, enemyMask,
                    QueryTriggerInteraction.Collide);
                if (count < movementOverlapBuffer.Length) break;
                System.Array.Resize(ref movementOverlapBuffer, movementOverlapBuffer.Length * 2);
            }

            for (int i = 0; i < count; i++)
            {
                Collider enemyCollider = movementOverlapBuffer[i];
                if (enemyCollider == null || enemyCollider.attachedRigidbody == movementBody ||
                    !ChainsawContactZone.AllowsAttack(enemyCollider) ||
                    (queueNormalHits && !ShouldQueryNormalMovementContact(enemyCollider, bodyCollider)))
                    continue;

                MonoBehaviour enemy = SensorChainsawContactDetector.FindAttackReceiver(enemyCollider);
                if (!SensorChainsawContactDetector.CanReceiveEnemyHit(enemy)) continue;
                if (!Physics.ComputePenetration(bodyCollider,
                        bodyCollider.transform.position, bodyCollider.transform.rotation,
                        enemyCollider, enemyCollider.transform.position, enemyCollider.transform.rotation,
                        out _, out _))
                    continue;

                detectedEnemies.Add(enemy);
                if (touchingEnemies.Contains(enemy)) continue;

                // 同一物理ステップで複数Colliderに接触しても二重命中しない。
                touchingEnemies.Add(enemy);
                Vector3 point = enemyCollider.ClosestPoint(bounds.center);
                if (queueNormalHits)
                {
                    QueueNormalMovementHit(enemy, point);
                    continue;
                }
                chainsawAttack.HitMovementContact(enemy, diggingAttackData,
                    GetMovementContactDamageMultiplier(), point);
            }
        }

        // 高速の貫通で、物理更新時点の重なりを飛び越す敵も今回の移動経路から検出する。
        bool bufferEnabled = IsMovementEnemyDiggingWindowOpen;
        detector.CollectMovementEnemyContacts(movementSweepContacts, displacement, contact.Normal,
            bufferEnabled ? movementEnemyDiggingContacts : null);
        if (bufferEnabled && IsMovementDigging && IsRequested)
            RememberMovementEnemyContact();
        for (int i = 0; i < movementSweepContacts.Count; i++)
        {
            if (!IsMovementDigging || !IsRequested) break;
            SensorChainsawContact candidate = movementSweepContacts[i];
            if (queueNormalHits && !ShouldQueryNormalMovementContact(candidate.Collider)) continue;
            if (!SensorChainsawContactDetector.CanReceiveEnemyHit(candidate.Enemy)) continue;
            detectedEnemies.Add(candidate.Enemy);
            if (!touchingEnemies.Add(candidate.Enemy)) continue;
            if (queueNormalHits)
            {
                QueueNormalMovementHit(candidate.Enemy, candidate.Point);
                continue;
            }
            chainsawAttack.HitMovementContact(candidate.Enemy, diggingAttackData,
                GetMovementContactDamageMultiplier(), candidate.Point);
        }
        touchingEnemies.RemoveWhere(enemy => enemy == null || !detectedEnemies.Contains(enemy));
    }

    // この物理ステップで食い込める敵のうち、最も近い接触をCollider基準の座標で保存する。
    private void RememberMovementEnemyContact()
    {
        if (movementEnemyDiggingContacts.Count == 0) return;

        Vector3 origin = movementBody.position;
        SensorChainsawContact closest = default;
        float bestDistance = float.PositiveInfinity;
        int movementContactDamage = GetMovementContactDamage();
        foreach (SensorChainsawContact candidate in movementEnemyDiggingContacts)
        {
            if (!SensorChainsawContactDetector.CanSelectEnemyDiggingContact(candidate.Enemy, movementContactDamage))
                continue;

            float distance = (candidate.Point - origin).sqrMagnitude;
            if (distance >= bestDistance) continue;
            bestDistance = distance;
            closest = candidate;
        }

        if (closest.Collider == null) return;
        bufferedMovementEnemy = closest;
        bufferedMovementEnemy.Point = closest.Collider.transform.InverseTransformPoint(closest.Point);
    }

    // 予約した敵の残りHPと現在位置を再確認し、今も食い込める場合だけ候補として返す。
    private bool TryGetBufferedMovementEnemy(int movementContactDamage, out SensorChainsawContact candidate)
    {
        candidate = default;
        if (!IsMovementEnemyDiggingWindowOpen ||
            bufferedMovementEnemy.Collider == null ||
            !SensorChainsawContactDetector.CanSelectEnemyDiggingContact(
                bufferedMovementEnemy.Enemy, movementContactDamage))
        {
            bufferedMovementEnemy = default;
            return false;
        }

        candidate = bufferedMovementEnemy;
        candidate.Point = candidate.Collider.transform.TransformPoint(candidate.Point);
        return detector.CanUseBufferedEnemyDiggingContact(candidate, diggingParameter.movementEnemyDiggingBufferExtraReach);
    }

    // 一連の食い込みが終わったときだけ、次の入力用に期限と予約を初期化する。
    private void ResetMovementEnemyDiggingWindow()
    {
        bufferedMovementEnemy = default;
        movementEnemyDiggingDeadline = double.NegativeInfinity;
    }

    // 通常時は攻撃を受け付けるTriggerと、被弾後の無敵で衝突を除外した本体を照会で拾う。
    private bool ShouldQueryNormalMovementContact(Collider enemyCollider, Collider bodyCollider = null)
    {
        if (enemyCollider == null) return false;
        if (enemyCollider.isTrigger) return true;
        if (bodyCollider != null) return Physics.GetIgnoreCollision(bodyCollider, enemyCollider);

        foreach (Collider candidate in movementBodyColliders)
        {
            if (candidate != null && candidate.enabled && !candidate.isTrigger &&
                candidate.gameObject.activeInHierarchy && candidate.attachedRigidbody == movementBody &&
                Physics.GetIgnoreCollision(candidate, enemyCollider))
            {
                return true;
            }
        }
        return false;
    }

    // Controllerの移動決定後に、通常時の本体衝突受付とボーナス時の貫通攻撃を切り替える。
    public void HitMovementEnemies(Vector3 displacement)
    {
        movementCollisionWindow = false;
        if (!IsMovementDigging || !IsRequested || Time.timeScale <= 0f ||
            chainsawAttack == null || diggingAttackData == null) return;
        if (!HasBonus)
        {
            // この物理ステップの状態を保存し、被弾で解除された後の衝突通知も受け付ける。
            movementCollisionWindow = true;
            // 敵本体のTriggerも、物理衝突と同じ次回更新で送る。
            ProcessMovementEnemyContacts(displacement, true);
            return;
        }
        ProcessMovementEnemyContacts(displacement);
    }

    // 複数のColliderや照会と衝突通知が重なっても、一体分だけ送信を予約する。
    private void QueueNormalMovementHit(MonoBehaviour enemy, Vector3 point)
    {
        if (!SensorChainsawContactDetector.CanReceiveEnemyHit(enemy) ||
            normalMovementHitEnemies.Contains(enemy) || !queuedMovementCollisionEnemies.Add(enemy))
            return;

        pendingMovementCollisions.Add((enemy, point));
    }

    // 通常食い込み中の実際の本体衝突を記録し、敵の接触攻撃より先にやられ状態へ変えない。
    public void QueueMovementEnemyCollision(Collision collision)
    {
        if (!movementCollisionWindow || collision == null || collision.collider == null ||
            !ChainsawContactZone.AllowsAttack(collision.collider)) return;
        MonoBehaviour enemy =
            SensorChainsawContactDetector.FindAttackReceiver(collision.collider);
        if (enemy == null) return;
        Vector3 point = collision.contactCount > 0
            ? collision.GetContact(0).point
            : collision.collider.ClosestPoint(transform.position);
        QueueNormalMovementHit(enemy, point);
    }

    // 衝突通知が終わった次の物理更新で、成立済みの接触攻撃を送信する。
    public void FlushMovementCollisionHits()
    {
        movementCollisionWindow = false;
        if (flushingMovementCollisions) return;
        flushingMovementCollisions = true;
        try
        {
            if (chainsawAttack == null || diggingAttackData == null) return;
            for (int i = 0; i < pendingMovementCollisions.Count; i++)
            {
                var hit = pendingMovementCollisions[i];
                if (!SensorChainsawContactDetector.CanReceiveEnemyHit(hit.Enemy)) continue;
                if (chainsawAttack.HitMovementContact(hit.Enemy, diggingAttackData,
                        GetMovementContactDamageMultiplier(), hit.Point,
                        movementContactKnockbackData) && IsMovementDigging)
                {
                    normalMovementHitEnemies.Add(hit.Enemy);
                }
            }
        }
        finally
        {
            pendingMovementCollisions.Clear();
            queuedMovementCollisionEnemies.Clear();
            flushingMovementCollisions = false;
        }
    }

    // 食い込みの状態を解除し、アニメーションと攻撃状態を終了する。
    public void Cancel(bool immediate)
    {
        Cancel(immediate, keepAnimationPose: false);
    }

    // 弱攻撃へ移るときだけ、解除した食い込みの姿勢をブレンド元に残す。
    public void Cancel(bool immediate, bool keepAnimationPose)
    {
        Cancel(immediate, keepAnimationPose, preserveMovementEnemyWindow: false);
    }

    // 自然に地形から外れて操作を継続する経路では、敵の接触予約を期限まで保持する。
    private void Cancel(bool immediate, bool keepAnimationPose, bool preserveMovementEnemyWindow)
    {
        // ジャンプや地形離脱で食い込みを解除したら、無敵とその猶予を即座に打ち切る。
        bonusProtectionUntil = double.NegativeInfinity;
        if (!preserveMovementEnemyWindow)
            ResetMovementEnemyDiggingWindow();

        // 準備中・実行中の通常食い込みを解除したときだけ、待機時間を開始する。
        if (!IsWeakEnemyAttack && (IsRequested || IsDigging))
            BeginPreparationCooldown();

        resumeAfterTerrainLoss = false;
        lowSpeedHitCount = 0;
        pendingEnemyReboundDirection = 0f;
        enemyDefeatJumpPending = false;
        enemyDefeatTransitionFrame = -1;
        attachedEnemyHealth = null;
        enemyHitSpace = null;
        enemyContactSnapPending = false;
        enemyTipInsetDirection = Vector3.zero;
        enemyTipInsetProgress = 0f;
        ClearWallJumpReleaseBuffer();
        bufferedRequestAwaitingTick = false;
        attackResumeContactWaitUntil = 0f;
        IsWaitingForTerrainReattach = false;
        if (IsWeakEnemyAttack)
        {
            EndWeakEnemyAttack();
            if (chainsawAttack != null) chainsawAttack.EndWeakEnemyDamage();
            return;
        }
        if (isActiveAndEnabled && (IsParticleFrameActive || normalEnemyBiteConnected))
            playerSound?.PlayBiteRelease();
        normalEnemyBiteConnected = false;
        bool releasedMovementDigging = Surface == ChainsawSurface.Floor ||
            Surface == ChainsawSurface.Wall || Surface == ChainsawSurface.Ceiling;
        Vector3 releasedNormal = contact.Normal;
        particleFrameSurface = ChainsawSurface.None;
        DiggingParticleFrameChanged?.Invoke();
        // 被弾で解除されても、直前の物理衝突で成立した命中は次の物理更新まで残す。
        normalMovementHitEnemies.Clear();
        // 攻撃・ジャンプ・無効化でも、接触待ちを残さない。
        isWaitingForContact = false;
        IsRequested = false;
        Surface =
            ChainsawSurface.None;
        // 次に食い込みが成立したときは、再びボーナスを発動できるようにする。
        bonusThresholdUsed = false;

        touchingEnemies.Clear();
        detectedEnemies.Clear();
        contact = default;

        // 次の食い込みへ、前の敵との位置情報を持ち越さない。
        enemyFollowOffset = Vector3.zero;
        enemyLocalHitPoint = Vector3.zero;
        enemyPushApplied = false;

        timer = 0f;
        ceilingBonusRamp = 0f;
        pendingDash = 0f;
        if (releasedMovementDigging) MovementDiggingReleased?.Invoke(releasedNormal);

        // 保留中のFloor → Wall判定をリセット。
        pendingWallCollider = null;
        pendingWallTime = 0f;

        if (chainsawAttack != null)
        {
            chainsawAttack.EndDigging();
        }

        if (playerAnimator == null || keepAnimationPose)
        {
            return;
        }

        if (immediate)
        {
            playerAnimator
                .ExitDiggingImmediately();
        }
        else if (playerAnimator
            .IsDiggingAnimationActive)
        {
            // 未接触の構え中でも、
            // 解除時は続きを再生する。
            playerAnimator
                .ReleaseDiggingAnimation();
        }
    }

    // アクセルに登録した単発SE用の通知を破棄時に解除する。
    private void OnDestroy()
    {
        if (accelerator != null)
            accelerator.SpeedRatioChanged -= OnAcceleratorRatioChanged;
    }

    // コンポーネント停止時に食い込みと回避状態を解除する。
    private void OnDisable()
    {
        Cancel(true);
        // 無効化前の待機時刻は、次回の有効化に引き継がない。
        preparationReadyAt = double.NegativeInfinity;
        bonusThresholdUsed = false;
        bonusActiveUntil = double.NegativeInfinity;
        ResetBonusDamageProtection();
        movementCollisionWindow = false;
        pendingMovementCollisions.Clear();
        queuedMovementCollisionEnemies.Clear();
    }

#if UNITY_EDITOR
    // 既存のPrefab・シーンの値をSOへ移すために、元のシリアライズ名を保持する。
    [SerializeField, HideInInspector] private string numericSettingsMigrationAssetGuid;
    [SerializeField, HideInInspector] private float wallJumpReleaseBufferSeconds = 0.15f;
    [SerializeField, HideInInspector] private float movementContactDamageMultiplier = 0.3f;
#endif
}

