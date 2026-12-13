using System;
using System.Collections.Generic;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class PlayerHealth : MonoBehaviour
{
    public DamageFloorData DIGGING_FLOOR_SECONDS_TO_ZERO;

    [Tooltip("最大HPと、自動回復の待ち時間・回復量・回復間隔を設定するアセットです。")]
    [SerializeField] private PlayerHealthData healthData;

    [Tooltip("実行中の現在HPです。自動更新される確認用の値です。")]
    [SerializeField] private float currentHealth;

    [Tooltip("自動回復が始まってから画面演出が最大の濃さになるまでの秒数です。0なら即時表示します。")]
    [SerializeField, Min(0f)] private float recoveryScreenFadeIn = 0.25f;

    [Tooltip("自動回復が止まってから画面演出が消えるまでの秒数です。0なら即時に消します。")]
    [SerializeField, Min(0f)] private float recoveryScreenFadeOut = 0.45f;

    private static readonly HashSet<PlayerHealth> activePlayers =
        new HashSet<PlayerHealth>();

    private readonly Dictionary<DamageFloorData, ExposureState> exposures =
        new Dictionary<DamageFloorData, ExposureState>();

    private Rigidbody playerBody;
    private SensorChainsawDigging chainsawDigging;
    private ChainsawAccelerator chainsawAccelerator;
    private DamageFloorData floorAccelerationData;
    private double lastFloorAccelerationContactTime = double.NegativeInfinity;
    private double lastFloorAccelerationFixedTime = double.NegativeInfinity;
    private double lastProtectedFloorFixedTime = double.NegativeInfinity;
    private float floorAccelerationElapsed;
    private float floorAccelerationAppliedLoss;
    private PlayerSoundPlayer playerSound;

    // 敵・床・その他のダメージ経路で、ボーナス食い込み中と終了直後の無敵を共有する。
    internal bool IsBonusDamageProtected =>
        chainsawDigging != null && chainsawDigging.IsBonusDamageProtected;
    private Collider[] bodyColliders;
    private float maxHealth;
    private bool initialized;
    private bool recoveryStarted;
    private double nextRecoveryTime;
    private bool recoveryScreenVisible;
    private float recoveryScreenStartOpacity;
    private double recoveryScreenTransitionStart;

    public float CurrentHealth => currentHealth;
    public float MaxHealth => maxHealth;
    public bool IsDead => currentHealth <= 0f;

    // 最初にHPが回復したフレームから、全快・再被弾・無効化までを回復中とする。
    public bool IsAutoRecovering => initialized && isActiveAndEnabled && recoveryStarted &&
        !IsDead && currentHealth < maxHealth && healthData != null && healthData.RecoveryAmount > 0f;

    // このプレイヤーに割り当てた専用Volumeに反映する濃さを返す。
    internal float RecoveryScreenOpacity => isActiveAndEnabled && !IsDead
        ? EvaluateRecoveryScreenOpacity()
        : 0f;

    // フェード開始時と、回復終了後の余韻が残っている間も回復演出を優先する。
    internal bool HasRecoveryScreenPriority => isActiveAndEnabled && !IsDead &&
        (recoveryScreenVisible || RecoveryScreenOpacity > 0f);

    // ゲーム時間で濃さを補間する。ヒットストップ中は現在の濃さを保つ。
    private float EvaluateRecoveryScreenOpacity()
    {
        float target = recoveryScreenVisible ? 1f : 0f;
        float duration = recoveryScreenVisible ? recoveryScreenFadeIn : recoveryScreenFadeOut;
        if (duration <= 0f || recoveryScreenStartOpacity == target)
            return target;

        float elapsed = (float)(Time.timeAsDouble - recoveryScreenTransitionStart);
        return Mathf.SmoothStep(recoveryScreenStartOpacity, target, Mathf.Clamp01(elapsed / duration));
    }

    // 切り替え時の濃さから補間し、フェード途中で反転しても表示を飛ばさない。
    private void SetRecoveryScreenVisible(bool visible)
    {
        if (recoveryScreenVisible == visible)
            return;

        recoveryScreenStartOpacity = EvaluateRecoveryScreenOpacity();
        recoveryScreenTransitionStart = Time.timeAsDouble;
        recoveryScreenVisible = visible;
    }

    // 死亡・リスポーン・無効化で回復演出を即時に消す。
    private void ClearRecoveryScreen()
    {
        recoveryScreenVisible = false;
        recoveryScreenStartOpacity = 0f;
        recoveryScreenTransitionStart = 0d;
    }

    // 現在HPと最大HP、HPが0になった瞬間を外部へ通知する。
    public event Action<float, float> HealthChanged;
    public event Action Died;
    // リスポーンなどでHPを全回復したとき、被弾演出の解除を通知する。
    public event Action HealthRestored;

    // プレイヤーごと・設定SOごとの接触履歴。共有SOには書き込まない。
    private sealed class ExposureState
    {
        public double ElapsedSeconds;
        public float AppliedLoss;
        public double LastFixedTime = double.NegativeInfinity;
    }

    // 移動用Rigidbody・アクセル・被弾用Colliderを取得し、HPを初期化する。
    private void Awake()
    {
        SensorPlayerController controller =
            GetComponentInParent<SensorPlayerController>();

        if (controller == null)
        {
            Debug.LogError(
                "PlayerHealth：自分または親に"
                + "SensorPlayerControllerが必要です。",
                this);

            enabled = false;
            return;
        }

        // Mid_Colliderではなく、移動ControllerがあるPlayerのRigidbodyを使う。
        playerBody = controller.GetComponent<Rigidbody>();
        // ボーナスの閾値と無敵猶予は食い込み側の判定を参照する。
        chainsawDigging = controller.GetComponent<SensorChainsawDigging>();
        chainsawAccelerator = controller.GetComponentInChildren<ChainsawAccelerator>(true);
        playerSound = controller.GetComponent<PlayerSoundPlayer>();

        if (healthData == null || playerBody == null)
        {
            Debug.LogError(
                "PlayerHealth：Health Dataと、"
                + "SensorPlayerControllerと同じオブジェクトの"
                + "Rigidbodyが必要です。",
                this);

            enabled = false;
            return;
        }

        // ダメージ床の判定対象は、これまでどおりHP側のColliderを使用する。
        bodyColliders = GetComponentsInChildren<Collider>(true);

        maxHealth = healthData.MaxHealth;
        currentHealth = maxHealth;
        initialized = true;
        ResetRecoveryTimer();
    }

    // 被ダメージ後の待ち時間を過ぎたら、指定間隔で最大HPまで回復し変更を通知する。
    private void FixedUpdate()
    {
        if (!initialized || IsDead || healthData == null ||
            currentHealth >= maxHealth || healthData.RecoveryAmount <= 0f)
        {
            return;
        }

        double currentTime = Time.timeAsDouble;
        if (currentTime < nextRecoveryTime)
        {
            return;
        }

        // 無効化中などに過ぎた回復回数を、一度にまとめて適用しない。
        // 通知先でダメージやリスポーンが発生しても、そこで設定する待ち時間を優先する。
        nextRecoveryTime = currentTime + healthData.RecoveryInterval;
        float recoveredHealth = Mathf.Min(
            maxHealth, currentHealth + healthData.RecoveryAmount);

        if (recoveredHealth <= currentHealth)
        {
            return;
        }

        if (!recoveryStarted)
        {
            recoveryStarted = true;
            playerSound?.PlayAutoHealStart();
        }
        currentHealth = recoveredHealth;
        SetRecoveryScreenVisible(IsAutoRecovering);
        HealthChanged?.Invoke(currentHealth, maxHealth);
    }

    // 次の回復を最後の被ダメージからの待ち時間後へ予約する。経過状態はSOへ保存しない。
    private void ResetRecoveryTimer()
    {
        recoveryStarted = false;
        nextRecoveryTime = Time.timeAsDouble + healthData.RecoveryDelay;
    }
    // 有効なプレイヤーを床の照会対象へ登録する。HPはリセットしない。
    private void OnEnable()
    {
        if (initialized) activePlayers.Add(this);
    }

    // 無効化中は床の照会対象から外し、連続接触のアクセル減速をリセットする。
    private void OnDisable()
    {
        activePlayers.Remove(this);
        ClearRecoveryScreen();
        ResetFloorAccelerationContact();
    }

    // イベントで登録状態が変わっても安全に処理できるよう、対象一覧をコピーする。
    public static void CopyActivePlayers(List<PlayerHealth> destination)
    {
        destination.Clear();
        foreach (PlayerHealth player in activePlayers)
        {
            if (player != null && player.isActiveAndEnabled)
                destination.Add(player);
        }
    }

    // 本体Colliderと指定領域の重なりを調べる。武器や食い込み用Triggerは除外する。
    public bool OverlapsDamageZone(Collider zone)
    {
        if (!initialized || !isActiveAndEnabled || IsDead || zone == null)
            return false;

        foreach (Collider bodyCollider in bodyColliders)
        {
            if (bodyCollider == null || !bodyCollider.enabled ||
                !bodyCollider.gameObject.activeInHierarchy || bodyCollider.isTrigger ||
                bodyCollider.attachedRigidbody != playerBody)
            {
                continue;
            }

            if (Physics.ComputePenetration(
                zone, zone.transform.position, zone.transform.rotation,
                bodyCollider, bodyCollider.transform.position, bodyCollider.transform.rotation,
                out _, out _))
            {
                return true;
            }
        }

        return false;
    }

    // 床との接触からダメージを計算し、ボーナス中と猶予中はアクセルだけを減らす。
    public void ApplyFloorContact(DamageFloorData data)
    {
        if (!initialized || !isActiveAndEnabled || IsDead || data == null) return;

        double fixedTime = Time.fixedTimeAsDouble;
        // HPダメージのカーブが平坦な区間でも、同じ床に触れ続けている間は減速の進捗を保つ。
        if (floorAccelerationData == data &&
            fixedTime - lastFloorAccelerationContactTime <= Time.fixedDeltaTime * 1.5d)
            lastFloorAccelerationContactTime = fixedTime;

        // 先に処理した床の減速で閾値を割ったときも、その物理更新はHPを保護する。
        if (IsBonusDamageProtected || lastProtectedFloorFixedTime == fixedTime)
        {
            lastProtectedFloorFixedTime = fixedTime;
            ApplyFloorAccelerationLoss(data, fixedTime);
            return;
        }

        if (!exposures.TryGetValue(data, out ExposureState state))
        {
            state = new ExposureState();
            exposures.Add(data, state);
        }

        // 同じSOを使う複数の床・Colliderが重なっても、1物理更新につき1回にする。
        if (state.LastFixedTime == fixedTime) return;
        state.LastFixedTime = fixedTime;

        double secondsToZero = data.SecondsToZero;

        bool isDigging = chainsawDigging != null &&
            chainsawDigging.isActiveAndEnabled && chainsawDigging.IsDigging;
        double contactSeconds = Math.Max(0d, Time.fixedDeltaTime);
        if (isDigging)
        {
            // 通常秒数を基準に記録し、途中で切り替えてもカーブの現在位置を保つ。
            contactSeconds *= secondsToZero / data.SecondsToZeroDigging;
        }
        double elapsedSeconds = state.ElapsedSeconds + contactSeconds;
        double completedCycles = Math.Floor(elapsedSeconds / secondsToZero);
        double nextElapsedSeconds = elapsedSeconds % secondsToZero;
        float normalizedTime = Mathf.Clamp01((float)(nextElapsedSeconds / secondsToZero));
        float loss = data.EvaluateLoss(normalizedTime);

        // 同じ周期内では、下向きのカーブによる回復・二重ダメージを従来どおり防ぐ。
        if (completedCycles < 1d)
            loss = Mathf.Max(state.AppliedLoss, loss);

        // 設定時間は「最大HP分のダメージを与える周期」として使う。
        // 周期をまたいだ差分も含め、回復後は現在HPが実際に尽きるまで減少を続ける。
        double lossDelta = completedCycles >= 1d
            ? completedCycles - state.AppliedLoss + loss
            : loss - state.AppliedLoss;
        float damage = maxHealth * (float)Math.Max(0d, lossDelta);

        state.ElapsedSeconds = nextElapsedSeconds;
        state.AppliedLoss = loss;

        // 今回の差分でHPが尽きる場合だけ、最大HPの十万分の一以下の丸め誤差を吸収する。
        // 周期の終了だけを理由に、大きく残っているHPを削除することはない。
        if (damage > 0f && currentHealth <= damage + maxHealth * 0.00001f)
            damage = currentHealth;

        ApplyDamage(damage, data);
    }

    // 通常時もボーナス中も、同じ減速カーブから今回の接触分だけをアクセルに渡す。
    private void ApplyFloorAccelerationLoss(DamageFloorData data, double fixedTime)
    {
        if (lastFloorAccelerationFixedTime == fixedTime || chainsawAccelerator == null ||
            !chainsawAccelerator.isActiveAndEnabled || !data.HasAcceleratorLossCurve) return;

        float deltaTime = Time.fixedDeltaTime;
        if (floorAccelerationData != data || fixedTime - lastFloorAccelerationContactTime > deltaTime * 1.5d)
        {
            floorAccelerationData = data;
            floorAccelerationElapsed = 0f;
            floorAccelerationAppliedLoss = 0f;
        }

        // 異なる床が重なっても、アクセルの減少は1物理更新に1回だけ適用する。
        lastFloorAccelerationContactTime = fixedTime;
        lastFloorAccelerationFixedTime = fixedTime;
        floorAccelerationElapsed += deltaTime;
        float loss = Mathf.Max(floorAccelerationAppliedLoss, data.EvaluateAcceleratorLoss(floorAccelerationElapsed));
        chainsawAccelerator.ApplyFloorDeceleration(loss - floorAccelerationAppliedLoss);
        floorAccelerationAppliedLoss = loss;
        // ダメ床の減速でボーナス閾値を割った瞬間に、無敵猶予の時間を記録する。
        chainsawDigging?.RefreshBonusDamageGrace();
    }

    // 復活や無効化に備えて、アクセル減速の連続接触履歴を消す。
    private void ResetFloorAccelerationContact()
    {
        floorAccelerationData = null;
        lastFloorAccelerationContactTime = double.NegativeInfinity;
        lastFloorAccelerationFixedTime = double.NegativeInfinity;
        lastProtectedFloorFixedTime = double.NegativeInfinity;
        floorAccelerationElapsed = 0f;
        floorAccelerationAppliedLoss = 0f;
    }

    // 敵などから受けたHPダメージを適用する。
    public void TakeDamage(float amount)
    {
        ApplyDamage(amount);
    }

    // 無敵中はHPを保護し、床でHPが減った場合だけ通知前にアクセルも減らす。
    private void ApplyDamage(float amount, DamageFloorData floorData = null)
    {
        if (!initialized || IsDead || amount <= 0f || float.IsNaN(amount) ||
            float.IsInfinity(amount) || IsBonusDamageProtected) return;

        float previousHealth = currentHealth;
        currentHealth = Mathf.Max(0f, currentHealth - amount);
        if (currentHealth < previousHealth)
        {
            if (floorData != null)
            {
                ApplyFloorAccelerationLoss(floorData, Time.fixedTimeAsDouble);
                playerSound?.PlayFloorDamage();
            }
            else
            {
                playerSound?.PlayDamage();
            }
            playerSound?.CheckLowHealth(previousHealth, currentHealth, maxHealth);
            if (IsDead) playerSound?.PlayDeath();
        }
        // 敵の攻撃とダメージ床のどちらでも、受けた時点で回復待ち時間を数え直す。
        ResetRecoveryTimer();
        bool died = IsDead;
        if (died) ClearRecoveryScreen();
        else SetRecoveryScreenVisible(false);
        HealthChanged?.Invoke(currentHealth, maxHealth);
        if (died) Died?.Invoke();
    }

    // リスポーン処理から呼び、HPとすべての床の接触履歴を初期化する。
    public void RestoreFullHealth()
    {
        if (!initialized) return;

        exposures.Clear();
        ResetFloorAccelerationContact();
        chainsawDigging?.ResetBonusDamageGrace();
        currentHealth = maxHealth;
        ResetRecoveryTimer();
        ClearRecoveryScreen();
        HealthChanged?.Invoke(currentHealth, maxHealth);
        HealthRestored?.Invoke();
    }
}
