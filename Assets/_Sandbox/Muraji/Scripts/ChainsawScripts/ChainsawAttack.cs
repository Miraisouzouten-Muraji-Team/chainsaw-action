using System.Collections.Generic;
using Project.InGame.Boss;
using UnityEngine;

// 敵の通常更新後に、弱攻撃の進行と接触無視の残り時間を更新する。
[DefaultExecutionOrder(10000)]
public partial class ChainsawAttack : MonoBehaviour
{
    // ダメージが成立した弱攻撃を、そのプレイヤーを追従するカメラへ通知する。
    internal static event System.Action<SensorPlayerController> WeakAttackHit;

    private PlayerAnimator weakAttackAnimator;
    private PlayerSoundPlayer weakAttackSound;
    private bool weakSwingPlayed;
    private bool weakAttackStartedInAir;
    private MonoBehaviour weakDigTarget;
    private Collider weakDigCollider;
    private bool weakDigHolding;
    private bool lastHitDealtDamage;
    // 通常敵はHP減少、専用Receiverは有効な命中送信を成立として扱う。
    public bool LastHitDealtDamage => lastHitDealtDamage;
    private bool weakFinisherAcceleratorGranted;
    private SensorChainsawDigging weakAttackDigging;
    private bool weakAttackContactAccepted;
    private SensorPlayerController weakAttackController;

    [Header("チェーンソー攻撃設定")]
    [Tooltip("敵の震え、接触無視時間、ヒット時の揺れ、アクセル加算を設定したSOを指定してください。")]
    [SerializeField] private ChainsawAttackParameter attackParameter;
    private ChainsawAttackParameter defaultAttackParameter;
    private ChainsawAttackParameter AttackSettings => attackParameter != null ? attackParameter : defaultAttackParameter;
    private bool enemyShakeWarningLogged;

    // モデル表示に加算した位置だけを保持し、アニメーションや物理位置と分離する。
    private sealed class EnemyShakeVisual
    {
        public Transform Root;
        public Vector3 LastOffset;
        public Vector3 LastWrittenPosition;
        public bool OffsetApplied;
    }

    // この武器を使用する攻撃アニメーションの管理元を登録する。
    public void ConfigureWeakAttack(PlayerAnimator owner, bool isAirAttack = false)
    {
        weakAttackAnimator = owner;
        weakAttackSound = owner != null ? owner.GetComponent<PlayerSoundPlayer>() : null;
        weakAttackController = owner != null ? owner.GetComponent<SensorPlayerController>() : null;
        weakAttackStartedInAir = isAirAttack;
        weakAttackDigging = owner != null ? owner.GetComponent<SensorChainsawDigging>() : null;
    }


    [Header("通常攻撃の判定。食い込み検出とは別")]
    [SerializeField] private Collider hitBox;

    [Header("弱攻撃用の追加判定")]
    [Tooltip("刃で命中を取れなかったときだけ使う補助のBoxColliderです。右向きのときの範囲を設定してください。コンポーネントを無効にしても位置とサイズを読み取ります。未設定なら刃の判定だけを使います。")]
    [SerializeField] private BoxCollider weakFinisherHitBox;
    private Collider[] weakAttackOverlaps = new Collider[16];


    // 振り抜いた敵との衝突だけを一時停止する。元から無視していた組は変更しない。
    private sealed class KnockbackCollisionPair
    {
        public Collider PlayerCollider;
        public Collider EnemyCollider;
        public float RemainingTime;
    }

    private readonly List<KnockbackCollisionPair> knockbackCollisionPairs =
        new List<KnockbackCollisionPair>();

    // プレイヤーに吹き飛ばしの力が伝わらないよう、実際の物理Colliderの組を登録する。
    private void ProtectPlayerFromKnockback(Collider enemyCollider)
    {
        if (weakAttackAnimator == null || enemyCollider == null) return;
        Rigidbody playerBody = weakAttackAnimator.GetComponent<Rigidbody>();
        Rigidbody enemyBody = enemyCollider.attachedRigidbody;
        if (playerBody == null || enemyBody == null || playerBody == enemyBody) return;
        Collider[] playerColliders = playerBody.GetComponentsInChildren<Collider>(true);
        Collider[] enemyColliders = enemyBody.GetComponentsInChildren<Collider>(true);
        float remaining = Mathf.Max(Time.fixedDeltaTime, AttackSettings.slashKnockbackPriorityDuration);
        foreach (Collider playerCollider in playerColliders)
        {
            if (playerCollider == null || playerCollider.isTrigger ||
                playerCollider.attachedRigidbody != playerBody) continue;
            foreach (Collider targetCollider in enemyColliders)
            {
                if (targetCollider == null || targetCollider.isTrigger ||
                    targetCollider.attachedRigidbody != enemyBody) continue;
                bool alreadyProtected = false;
                foreach (KnockbackCollisionPair pair in knockbackCollisionPairs)
                {
                    if (pair.PlayerCollider == playerCollider && pair.EnemyCollider == targetCollider)
                    {
                        pair.RemainingTime = Mathf.Max(pair.RemainingTime, remaining);
                        alreadyProtected = true;
                        break;
                    }
                }
                if (alreadyProtected || Physics.GetIgnoreCollision(playerCollider, targetCollider)) continue;
                Physics.IgnoreCollision(playerCollider, targetCollider, true);
                knockbackCollisionPairs.Add(new KnockbackCollisionPair
                {
                    PlayerCollider = playerCollider,
                    EnemyCollider = targetCollider,
                    RemainingTime = remaining
                });
            }
        }
    }

    // 優先時間が終了し、両者の接触も離れた組だけ衝突を戻す。重なったままの復元を防ぐ。
    private void UpdateKnockbackCollisionPairs()
    {
        for (int index = knockbackCollisionPairs.Count - 1; index >= 0; index--)
        {
            KnockbackCollisionPair pair = knockbackCollisionPairs[index];
            pair.RemainingTime -= Time.fixedDeltaTime;
            bool valid = pair.PlayerCollider != null && pair.EnemyCollider != null;
            bool active = valid && pair.PlayerCollider.enabled && pair.EnemyCollider.enabled &&
                pair.PlayerCollider.gameObject.activeInHierarchy && pair.EnemyCollider.gameObject.activeInHierarchy;
            if (active && (pair.RemainingTime > 0f ||
                pair.PlayerCollider.bounds.Intersects(pair.EnemyCollider.bounds))) continue;
            RestoreKnockbackCollisionPair(index);
        }
    }

    // この武器が変更した衝突ペアだけを復元して、管理対象から外す。
    private void RestoreKnockbackCollisionPair(int index)
    {
        KnockbackCollisionPair pair = knockbackCollisionPairs[index];
        if (pair.PlayerCollider != null && pair.EnemyCollider != null)
            Physics.IgnoreCollision(pair.PlayerCollider, pair.EnemyCollider, false);
        knockbackCollisionPairs.RemoveAt(index);
    }

    // 武器の無効化や破棄時に、一時的に無効にした衝突をすべて元に戻す。
    private void RestoreAllKnockbackCollisions()
    {
        for (int index = knockbackCollisionPairs.Count - 1; index >= 0; index--)
            RestoreKnockbackCollisionPair(index);
    }

    // 1～3撃目の見た目の震えだけを管理する。敵の物理制御は変更しない。
    private sealed class HeldEnemyState
    {
        public EnemyAttackHitReceiver Target;
        public EnemyHealth Health;
        public Rigidbody Body;
        public Vector3 ShakeDirection;
        public float ShakeTime;
        public readonly List<EnemyShakeVisual> ShakeVisuals = new List<EnemyShakeVisual>();
    }

    private readonly List<HeldEnemyState> heldEnemies =
        new List<HeldEnemyState>();

    [Header("ダメージ数字")]
    [Tooltip("ダメージ数字を表示するDamagePopupPresenterです。未設定なら起動時にシーン内から取得します。")]
    [SerializeField] private DamagePopupPresenter damagePopupPresenter;

    [Header("ヒット演出")]
    [SerializeField] private GameObject hitParticle;
    [Tooltip("ゲーム画面のカメラを揺らすコンポーネントを指定してください。未設定なら自動取得します。")]
    [SerializeField] private CameraShake_System cameraShake;


    [Tooltip("命中時に時間を停止するコンポーネントを指定してください。未設定なら自動取得します。")]
    [SerializeField] private HitStop_System hitStopSystem;

    // 設定不足の警告を、食い込みの連続命中で繰り返さないための記録。
    private bool shakeWarningLogged;
    private bool hitStopWarningLogged;
    private bool knockbackWarningLogged;

    // 敵受信側はAttackData.damageを直接読むため、共有SOを変更せず
    // ダメージ別のランタイムコピーを保持する。敵のLastPlayerAttackHitDataからも参照される。
    private readonly Dictionary<(AttackData, int, bool), AttackData> scaledDiggingData =
        new Dictionary<(AttackData, int, bool), AttackData>();

    private AttackData currentData;
    private float attackHitStopTime;
    private float attackShakeMagnitude;

    private bool attackPrepared;
    private bool hitWindowOpen;
    private bool diggingActive;
    private int weakDiggingHitsRemaining;

    [Header("アクセルによるダメージボーナス")]
    [Tooltip("ダメージボーナスと弱攻撃の命中加算に使うプレイヤーのアクセル管理です。未指定なら、この武器の最上位の親とその子から取得します。")]
    [SerializeField] private ChainsawAccelerator damageBonusAccelerator;



    // AttackDataのチェック・発動基準・上乗せ割合から、今回のダメージ倍率を求める。
    private float GetAttackDamageMultiplier(AttackData data)
    {
        if (data == null || !data.useAcceleratorDamageMultiplier || !MeetsAcceleratorBonusThreshold(data))
            return 1f;

        return 1f + Mathf.Max(0f, data.acceleratorDamageBonusPercent) / 100f;
    }

    // ダメージ計算と文字色で、同じ攻撃設定の発動しきい値を使う。
    private bool MeetsAcceleratorBonusThreshold(AttackData data)
    {
        if (damageBonusAccelerator == null)
            return false;

        float ratio = Mathf.Clamp01(damageBonusAccelerator.SpeedRatio);
        float threshold = Mathf.Clamp01(data.acceleratorDamageBonusThresholdPercent / 100f);
        return ratio >= threshold;
    }

    // 武器の判定と演出の参照、およびダメージボーナス用アクセル参照を初期化する。
    private void Awake()
    {
        if (attackParameter == null)
            defaultAttackParameter = ScriptableObject.CreateInstance<ChainsawAttackParameter>();

        if (hitBox == null)
        {
            Debug.LogError(
                "ChainsawAttackのHit Boxを設定してください。",
                this
            );

            enabled = false;
            return;
        }

        hitBox.enabled = false;
        if (damageBonusAccelerator == null)
            damageBonusAccelerator = transform.root.GetComponentInChildren<ChainsawAccelerator>(true);
        if (damagePopupPresenter == null)
            damagePopupPresenter = FindAnyObjectByType<DamagePopupPresenter>();

        if (cameraShake == null)
        {
            cameraShake =
                FindAnyObjectByType<CameraShake_System>();
        }

        if (hitStopSystem == null)
        {
            hitStopSystem =
                FindAnyObjectByType<HitStop_System>();
        }
    }

    // 連撃の回数と振り抜きの演出値を、弱攻撃の開始時に確定する。
    public void BeginAttack(AttackData data)
    {
        EndDigging();
        EndAttack();

        if (data == null ||
            hitBox == null ||
            !isActiveAndEnabled)
        {
            return;
        }

        currentData = data;
        weakFinisherAcceleratorGranted = false;

        // 各段の開始時点で演出値を保存する。
        attackHitStopTime = Mathf.Max(0f, data.hitStopTime);
        attackShakeMagnitude = Mathf.Max(0f, data.cameraShack);

        weakDiggingHitsRemaining = Mathf.Max(1, AttackSettings.weakDiggingHitCount);
        weakSwingPlayed = false;
        attackPrepared = true;
    }

    // 追加判定と刃の判定を開き、どちらのイベントでも初回の接触を受け付ける。
    public void EnableHitBox()
    {
        if (!attackPrepared || !isActiveAndEnabled || hitBox == null ||
            weakAttackContactAccepted || weakDigHolding)
            return;

        if (!weakSwingPlayed)
        {
            weakSwingPlayed = true;
            weakAttackSound?.PlayLightAttackSwing();
        }
        hitWindowOpen = true;
        hitBox.enabled = true;
        if (traceData == null) ScanWeakAttackHitBox();
    }

    // 振り抜きイベントでも、まだ命中していなければ同じ弱攻撃の判定を開く。
    public void EnableWeakAttackFinisher()
    {
        EnableHitBox();
    }

    // 刃で成立する命中を先に探し、見つからなければ補助判定を使う。
    private void ScanWeakAttackHitBox()
    {
        if (!isActiveAndEnabled || !attackPrepared || !hitWindowOpen ||
            weakAttackContactAccepted || weakDigHolding || Time.timeScale <= 0f ||
            hitBox == null || !hitBox.enabled || !hitBox.gameObject.activeInHierarchy ||
            weakFinisherHitBox == null || weakFinisherHitBox == hitBox ||
            (weakAttackController != null && weakAttackController.IsImpactFrameFrozen))
            return;

        // このフレームの刃と敵のColliderを同期し、両方の判定に同じ状態を使う。
        Physics.SyncTransforms();
        Bounds bladeBounds = hitBox.bounds;
        ScanWeakAttackOverlaps(bladeBounds.center, bladeBounds.extents,
            Quaternion.identity, bladeOnly: true);
        if (weakAttackContactAccepted) return;

        Transform box = weakFinisherHitBox.transform;
        Vector3 center = box.TransformPoint(weakFinisherHitBox.center);
        Quaternion rotation = box.rotation;
        Vector3 scale = box.lossyScale;
        Vector3 halfSize = Vector3.Scale(weakFinisherHitBox.size * 0.5f,
            new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));

        if (weakAttackController != null && weakAttackController.FacingDirection < 0f)
        {
            Transform root = weakAttackController.transform;
            Vector3 across = root.right;
            center = root.position + Vector3.Reflect(center - root.position, across);
            rotation = Quaternion.LookRotation(Vector3.Reflect(box.forward, across),
                Vector3.Reflect(box.up, across));
        }

        ScanWeakAttackOverlaps(center, halfSize, rotation, bladeOnly: false);
    }

    // 共通の照会で候補を集め、刃のときだけ実際のCollider形状で絞り込む。
    private void ScanWeakAttackOverlaps(
        Vector3 center, Vector3 halfSize, Quaternion rotation, bool bladeOnly)
    {
        int count;
        do
        {
            count = Physics.OverlapBoxNonAlloc(center, halfSize, weakAttackOverlaps,
                rotation, Physics.AllLayers, QueryTriggerInteraction.Collide);
            if (count < weakAttackOverlaps.Length) break;

            System.Array.Resize(ref weakAttackOverlaps, weakAttackOverlaps.Length * 2);
        }
        while (true);

        for (int i = 0; i < count; i++)
        {
            Collider other = weakAttackOverlaps[i];
            weakAttackOverlaps[i] = null;
            if (weakAttackContactAccepted || other == null || other == hitBox ||
                (weakAttackAnimator != null && other.transform.IsChildOf(weakAttackAnimator.transform)))
                continue;

            if (bladeOnly && !OverlapsChainsawBlade(other)) continue;
            TryHitSlash(other, center);
        }
    }

    // 外接箱で拾った候補が刃の物理判定と実際に重なっているか確認する。
    private bool OverlapsChainsawBlade(Collider other)
    {
        if (Physics.GetIgnoreLayerCollision(hitBox.gameObject.layer, other.gameObject.layer) ||
            Physics.GetIgnoreCollision(hitBox, other))
            return false;

        Transform blade = hitBox.transform;
        Transform target = other.transform;
        return Physics.ComputePenetration(
            hitBox, blade.position, blade.rotation,
            other, target.position, target.rotation, out _, out _);
    }

    public void DisableHitBox()
    {
        hitWindowOpen = false;

        if (hitBox != null)
        {
            hitBox.enabled = false;
        }
    }

    public void EndAttack()
    {
        ClearTrace();
        DisableHitBox();
        FinishWeakDigHold();
        ReleaseAllHeldEnemies();

        attackPrepared = false;
        currentData = null;
        attackHitStopTime = 0f;
        attackShakeMagnitude = 0f;

        weakAttackContactAccepted = false;
        weakDiggingHitsRemaining = 0;
    }

    public void BeginDigging()
    {
        EndAttack();

        diggingActive = true;
    }

    public void EndDigging()
    {
        if (!diggingActive)
        {
            return;
        }

        diggingActive = false;
    }

    /// <summary>
    /// 食い込み対象の敵へ命中情報を送り、送信できた場合に専用演出を再生する。
    /// </summary>
    /// <remarks>
    /// 対象をComponentで受け取り、既存の食い込み側からの呼び出しを維持する。
    /// 受信側がAttackData.damageを直接読むため、倍率は共有SOではなく実行時コピーに反映する。
    /// </remarks>
    public bool HitDigging(
        Component enemy,
        AttackData data,
        float multiplier,
        Vector3 point)
    {
        if (!isActiveAndEnabled ||
            (!diggingActive && !weakDigHolding) ||
            enemy == null ||
            data == null)
        {
            return false;
        }

        EnemyAttackHitReceiver receiver =
            enemy.GetComponentInParent<EnemyAttackHitReceiver>();

        if (receiver == null && !(enemy is IAttackHitReceiver))
        {
            return false;
        }

        // 敵側の既存APIは倍率を受け取らないため、送信するSOのランタイムコピーに反映。
        // 共有AttackDataは絶対に変更しない。
        // 接触などの固定倍率に、このAttackDataで許可したボーナスだけを一度加える。
        int scaledDamage = Mathf.Max(0, Mathf.RoundToInt(
            data.damage * Mathf.Max(0f, multiplier) * GetAttackDamageMultiplier(data)));
        if (scaledDamage <= 0)
        {
            return false;
        }

        bool isWeakDiggingHit = weakDigHolding;
        AttackData sendData = GetScaledDiggingData(data, scaledDamage, isWeakDiggingHit || receiver == null);
        // 専用Receiverへの送信は、従来どおり弱攻撃の進行で1撃として扱う。
        if (receiver == null)
        {
            SendSpecialAttackHit(enemy, sendData, point);
            lastHitDealtDamage = true;
        }
        else if (!SendAttackHit(receiver, sendData, point))
        {
            return false;
        }

        if (isWeakDiggingHit && lastHitDealtDamage)
        {
            NotifyWeakAttackHit();
            weakAttackSound?.PlayWeakAttackDiggingHit();
        }

        // 食い込みも、呼び出し元が渡した攻撃SOの演出設定を使用する。
        PlayHitEffects(
            point,
            Mathf.Max(0f, data.hitStopTime),
            true,
            Mathf.Max(0f, data.cameraShack));

        return true;
    }

    // 接触攻撃の実際の送信値を求め、移動食い込みの敵派生判定にも同じ値を返す。
    internal int CalculateMovementContactDamage(AttackData data, float multiplier)
    {
        if (data == null) return 0;

        return Mathf.Max(0, Mathf.RoundToInt(
            data.damage * Mathf.Max(0f, multiplier) * GetAttackDamageMultiplier(data)));
    }

    // 成立済みの移動接触ダメージを送り、通常食い込みの接触だけに専用ノックバックを適用する。
    public bool HitMovementContact(
        Component enemy,
        AttackData data,
        float multiplier,
        Vector3 point,
        AttackData contactKnockbackData = null)
    {
        if (!isActiveAndEnabled ||
            enemy == null ||
            data == null)
        {
            return false;
        }

        EnemyAttackHitReceiver receiver =
            enemy.GetComponentInParent<EnemyAttackHitReceiver>();

        if (receiver == null && !(enemy is IAttackHitReceiver))
        {
            return false;
        }

        // 敵側の既存APIは倍率を受け取らないため、送信するSOのランタイムコピーに反映。
        // 共有AttackDataは絶対に変更しない。
        // 接触などの固定倍率に、このAttackDataで許可したボーナスだけを一度加える。
        int scaledDamage = CalculateMovementContactDamage(data, multiplier);
        if (scaledDamage <= 0)
        {
            return false;
        }

        AttackData sendData = GetScaledDiggingData(data, scaledDamage, receiver == null);
        if (receiver == null)
        {
            SendSpecialAttackHit(enemy, sendData, point);
        }
        else if (!SendAttackHit(receiver, sendData, point))
        {
            return false;
        }
        else if (lastHitDealtDamage)
        {
            ApplyMovementContactKnockback(receiver, data, contactKnockbackData);
        }

        // 食い込みも、呼び出し元が渡した攻撃SOの演出設定を使用する。
        PlayHitEffects(
            point,
            Mathf.Max(0f, data.hitStopTime),
            true,
            Mathf.Max(0f, data.cameraShack));

        return true;
    }

    // 接触ダメージ適用後、既存の被弾状態に専用アセットの初速だけを渡す。
    private static void ApplyMovementContactKnockback(
        EnemyAttackHitReceiver receiver,
        AttackData damageData,
        AttackData knockbackData)
    {
        if (receiver == null || knockbackData == null || knockbackData == damageData ||
            knockbackData.attackVector == Vector2.zero ||
            !receiver.TryGetComponent<EnemyStateMachine>(out var stateMachine))
        {
            return;
        }

        // 被弾処理が確定した左右方向を再利用する。敵が死亡済みならEnemyStateMachineが無視する。
        stateMachine.RequestDamageState(
            receiver.LastHitSourceDirectionSign,
            ResolveSurvivingEnemyKnockback(receiver, knockbackData.attackVector),
            knockbackData);
    }

    // 飛行中のドローンが被弾で落ちないよう、下向きの初速だけを取り除く。
    private static Vector2 ResolveSurvivingEnemyKnockback(
        EnemyAttackHitReceiver receiver,
        Vector2 attackVector)
    {
        if (attackVector.y < 0f &&
            receiver.TryGetComponent(out EnemyDataReference dataReference) &&
            (dataReference.Data is NewDroneEnemyData || dataReference.Data is OldDroneEnemyData))
        {
            attackVector.y = 0f;
        }

        return attackVector;
    }

    /// <summary>
    /// 敵側を変更せず、指定した整数ダメージを送るための実行時AttackDataを取得する。
    /// コピーは武器の生存中保持し、受信側の最後の命中情報から参照可能にする。
    /// </summary>
    private AttackData GetScaledDiggingData(AttackData source, int damage, bool suppressKnockback = false)
    {
        var key = (source, damage, suppressKnockback);
        if (scaledDiggingData.TryGetValue(key, out AttackData cached) && cached != null)
        {
            return cached;
        }

        AttackData runtimeData = Instantiate(source);
        runtimeData.name = source.name + "_RuntimeDamage_" + damage;
        runtimeData.damage = damage;
        // 弱攻撃の最初の3回は共有SOを変更せず、送信するコピーの吹き飛ばしだけを無効にする。
        if (suppressKnockback) runtimeData.attackVector = Vector2.zero;
        scaledDiggingData[key] = runtimeData;
        return runtimeData;
    }

    /// <summary>武器破棄時にのみ、作成したランタイムSOを解放する。</summary>
    private void OnDestroy()
    {
        RestoreAllKnockbackCollisions();
        ReleaseAllHeldEnemies();
        foreach (AttackData data in scaledDiggingData.Values)
        {
            if (data != null) Destroy(data);
        }
        scaledDiggingData.Clear();
        if (defaultAttackParameter != null) Destroy(defaultAttackParameter);
    }

    private void OnTriggerEnter(Collider other)
    {
        if (traceData == null) TryHitSlash(other);
        else RecordBladeContact(other);
    }

    private void OnTriggerStay(Collider other)
    {
        if (traceData == null) TryHitSlash(other);
        else RecordBladeContact(other);
    }

    // 刃と追加判定のどちらで触れても、この攻撃で最初に成立した敵へ食い込みを開始する。
    private void TryHitSlash(Collider other, Vector3? hitCenter = null, float hitTime = -1f)
    {
        if (!isActiveAndEnabled || !attackPrepared || (hitTime < 0f && !hitWindowOpen) ||
            weakAttackContactAccepted || weakDigHolding || hitBox == null || (hitTime < 0f && !hitBox.enabled) ||
            other == null || !ChainsawContactZone.AllowsAttack(other) ||
            (weakAttackController != null && weakAttackController.IsImpactFrameFrozen) ||
            Time.timeScale <= 0f)
            return;

        EnemyAttackHitReceiver regular = other.GetComponentInParent<EnemyAttackHitReceiver>();
        MonoBehaviour receiver = regular;
        if (regular == null && weakAttackDigging != null && weakAttackDigging.IsEnemyHitLayer(other))
            receiver = other.GetComponentInParent<IAttackHitReceiver>() as MonoBehaviour;

        if (!SensorChainsawContactDetector.CanReceiveEnemyHit(receiver) ||
            weakAttackAnimator == null || weakAttackDigging == null ||
            !weakAttackAnimator.HoldWeakAttackPose(hitTime, traceData != null && traceData.correctPose))
            return;

        Vector3 point = other is MeshCollider mesh && !mesh.convex
            ? other.bounds.ClosestPoint(hitCenter ?? hitBox.bounds.center)
            : other.ClosestPoint(hitCenter ?? hitBox.bounds.center);
        weakDigTarget = receiver;
        weakDigCollider = other;
        weakDigHolding = true;
        if (!weakAttackDigging.BeginWeakEnemyAttack(receiver, other, point, weakAttackStartedInAir))
        {
            FinishWeakDigHold();
            return;
        }

        weakAttackContactAccepted = true;
        if (regular != null) HoldEnemy(regular, other);
        DisableHitBox();
    }

    // 規定回数が成立した同じ敵へ、接触判定をやり直さず振り抜きを一度だけ送る。
    public bool TryFinishWeakEnemyAttack(Vector3 point)
    {
        if (!attackPrepared || !weakDigHolding || weakDiggingHitsRemaining > 0)
            return false;

        MonoBehaviour receiver = weakDigTarget;
        Collider targetCollider = weakDigCollider;
        AttackData sourceData = currentData;
        float hitStopTime = attackHitStopTime;
        float shakeMagnitude = attackShakeMagnitude;
        // 停止姿勢を解除し、以後のイベントや接触からは再開できないようにする。
        FinishWeakDigHold();

        if (!attackPrepared || sourceData == null ||
            !SensorChainsawContactDetector.CanReceiveEnemyHit(receiver))
            return true;

        EnemyAttackHitReceiver regular = receiver as EnemyAttackHitReceiver;
        int attackDamage = Mathf.Max(0, Mathf.RoundToInt(
            sourceData.damage * GetAttackDamageMultiplier(sourceData)));
        AttackData attackData = GetScaledDiggingData(sourceData, attackDamage, regular == null);
        bool dealtDamage;
        if (regular == null)
        {
            // 専用Receiverの反動は、従来どおり敵固有の処理に任せる。
            SendSpecialAttackHit(receiver, attackData, point);
            dealtDamage = attackDamage > 0;
        }
        else
        {
            ReleaseHeldEnemy(regular);
            if (TryGetSlashKnockbackVector(regular, sourceData, out _))
                ProtectPlayerFromKnockback(targetCollider);
            if (!SendAttackHit(regular, attackData, point)) return true;
            dealtDamage = lastHitDealtDamage;
        }

        if (dealtDamage)
        {
            NotifyWeakAttackHit();
            GrantWeakFinisherAccelerator();
            weakAttackSound?.PlayWeakAttackFinisher();
        }

        PlayHitEffects(point, hitStopTime, true, shakeMagnitude);
        return true;
    }

    // 弱攻撃の命中が成立したプレイヤーをカメラへ伝える。
    private void NotifyWeakAttackHit()
    {
        System.Action<SensorPlayerController> notify = WeakAttackHit;
        if (weakAttackController != null && notify != null)
            notify(weakAttackController);
    }

    // 命中時のPlayer本体と敵の位置から、SOのXだけを必要に応じて反転する。
    private bool TryGetSlashKnockbackVector(
        EnemyAttackHitReceiver target,
        AttackData attackData,
        out Vector2 knockbackVector)
    {
        knockbackVector = Vector2.zero;

        if (attackData == null || attackData.damage <= 0 ||
            attackData.attackVector == Vector2.zero)
        {
            return false;
        }

        if (!target.TryGetPlayerTransform(out Transform playerTransform))
        {
            WarnKnockbackConfiguration(
                "Player本体を取得できないため、震え方向と接触無視の左右判定を取得できません。" +
                "Player本体にPlayerタグを設定してください。",
                target);
            return false;
        }

        // SOはPlayerが敵の左側にいる場合の初速（m/s）として扱う。
        // 正規化せず大きさを維持し、右側から攻撃した場合だけXを反転する。
        knockbackVector = attackData.attackVector;
        if (playerTransform.position.x > target.transform.position.x)
        {
            knockbackVector.x = -knockbackVector.x;
        }

        return true;
    }

    // 弱攻撃の接続、震え、一時的な接触無視を更新し、初回命中の追加判定を確認する。
    private void FixedUpdate()
    {
        RecordTraceRoot();
        UpdateKnockbackCollisionPairs();
        TickWeakDigHold();
        UpdateHeldEnemies();
        if (traceData == null) ScanWeakAttackHitBox();
    }

    // 接続先の消失やアニメーション中断を監視する。ダメージ間隔は通常食い込み側で管理する。
    private void TickWeakDigHold()
    {
        if (!weakDigHolding || Time.timeScale <= 0f) return;
        if (!attackPrepared || weakAttackAnimator == null || !weakAttackAnimator.IsWeakAttackHeld ||
            weakAttackDigging == null || !weakAttackDigging.IsWeakEnemyAttack)
        {
            FinishWeakDigHold();
            return;
        }

        // 撃破時だけ、相手が先に消えても食い込み側が姿勢の保持を終えるまで待つ。
        if (!weakAttackDigging.IsEnemyDefeatTransitionPending &&
            (weakDigTarget == null || !weakDigTarget.isActiveAndEnabled || weakDigCollider == null))
            FinishWeakDigHold();
    }

    // 食い込みダメージが成立した分だけ、振り抜きまでの残り回数を減らす。
    public bool RegisterWeakEnemyDamage()
    {
        if (!weakDigHolding || weakDiggingHitsRemaining <= 0 || !lastHitDealtDamage) return false;
        weakDiggingHitsRemaining--;
        if (damageBonusAccelerator != null)
            damageBonusAccelerator.AddSpeed(AttackSettings.weakDiggingAcceleratorGain);
        return true;
    }

    // 振り抜きのアクセル加算を、弱攻撃1回につき一度にする。
    private void GrantWeakFinisherAccelerator()
    {
        if (weakFinisherAcceleratorGranted || damageBonusAccelerator == null) return;

        weakFinisherAcceleratorGranted = true;
        damageBonusAccelerator.AddSpeed(AttackSettings.weakFinisherAcceleratorGain);
    }

    // 弱攻撃中の食い込みを閉じて停止姿勢を解除する。
    private void FinishWeakDigHold()
    {
        if (weakDigHolding) DisableHitBox();
        foreach (HeldEnemyState state in heldEnemies) RestoreEnemyShake(state);
        weakDigHolding = false;
        if (weakAttackDigging != null) weakAttackDigging.EndWeakEnemyAttack();
        weakDigTarget = null;
        weakDigCollider = null;
        if (weakAttackAnimator != null) weakAttackAnimator.ResumeWeakAttackPose();
    }

    // 敵死亡や通常食い込み側のキャンセルで、停止姿勢を解除する。
    public void EndWeakEnemyDamage()
    {
        FinishWeakDigHold();
        ReleaseAllHeldEnemies();
    }

    // 最初の3撃で命中した敵を、物理状態を変更せず震えの対象に登録する。
    private void HoldEnemy(EnemyAttackHitReceiver target, Collider targetCollider)
    {
        if (target == null || !target.isActiveAndEnabled)
        {
            return;
        }

        EnemyHealth health = target.GetComponent<EnemyHealth>();
        if (health == null || health.IsDead)
        {
            return;
        }

        Rigidbody body = targetCollider != null ? targetCollider.attachedRigidbody : null;
        if (body == null)
        {
            body = target.GetComponentInParent<Rigidbody>();
        }

        if (body == null || body.isKinematic || !body.gameObject.activeInHierarchy)
        {
            return;
        }

        for (int index = 0; index < heldEnemies.Count; index++)
        {
            if (heldEnemies[index].Body == body)
            {
                return;
            }
        }

        HeldEnemyState state = new HeldEnemyState
        {
            Target = target,
            Health = health,
            Body = body
        };

        if (TryGetSlashKnockbackVector(target, currentData, out Vector2 vector))
            state.ShakeDirection = new Vector3(vector.x, vector.y, 0f).normalized;
        CollectEnemyShakeVisuals(state);
        heldEnemies.Add(state);
    }

    // 物理要素を持たない表示用のTransformだけを、敵モデルから収集する。
    private void CollectEnemyShakeVisuals(HeldEnemyState state)
    {
        Transform boundary = state.Body.transform;
        foreach (Renderer renderer in state.Body.GetComponentsInChildren<Renderer>(true))
        {
            if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer)) continue;
            SkinnedMeshRenderer skin = renderer as SkinnedMeshRenderer;
            Transform candidate = skin != null && skin.rootBone != null ? skin.rootBone : renderer.transform;
            if (candidate == boundary || !candidate.IsChildOf(boundary) || !CanShakeVisual(candidate)) continue;
            // 骨とメッシュをまとめられる場合は、安全な共通の親を選ぶ。
            while (candidate.parent != null && candidate.parent != boundary && CanShakeVisual(candidate.parent))
                candidate = candidate.parent;
            bool covered = false;
            for (int index = state.ShakeVisuals.Count - 1; index >= 0; index--)
            {
                Transform existing = state.ShakeVisuals[index].Root;
                if (candidate == existing || candidate.IsChildOf(existing))
                {
                    covered = true;
                    break;
                }
                if (existing.IsChildOf(candidate)) state.ShakeVisuals.RemoveAt(index);
            }
            if (!covered) state.ShakeVisuals.Add(new EnemyShakeVisual { Root = candidate });
        }
        if (state.ShakeVisuals.Count == 0 && !enemyShakeWarningLogged && AttackSettings.enemyDiggingShakeAmplitude > 0f)
        {
            enemyShakeWarningLogged = true;
            Debug.LogWarning("食い込みの震えに使用できる表示用の子Transformがありません。敵モデルの表示部分をCollider・Rigidbodyと別の子階層に分けてください。", state.Target);
        }
    }

    // 移動すると物理判定へ影響するTransformを、震えの対象から除外する。
    private bool CanShakeVisual(Transform candidate)
    {
        return candidate.GetComponentsInChildren<Collider>(true).Length == 0 &&
               candidate.GetComponentsInChildren<Rigidbody>(true).Length == 0;
    }

    // アニメーション評価後に、振り抜き方向へモデルだけを一定幅で往復させる。
    private void LateUpdate()
    {
        EvaluateWeakTrace();
        foreach (HeldEnemyState state in heldEnemies)
        {
            bool shaking = weakDigHolding && state.Target == weakDigTarget &&
                state.Target != null && state.Target.isActiveAndEnabled &&
                state.Health != null && !state.Health.IsDead;
            if (!shaking)
            {
                RestoreEnemyShake(state);
                continue;
            }
            if (Time.timeScale <= 0f) continue;
            state.ShakeTime += Time.deltaTime;
            float distance = Mathf.Sin(state.ShakeTime * Mathf.Max(0f, AttackSettings.enemyDiggingShakeFrequency) * Mathf.PI * 2f) *
                Mathf.Max(0f, AttackSettings.enemyDiggingShakeAmplitude);
            Vector3 worldOffset = state.ShakeDirection * distance;
            foreach (EnemyShakeVisual visual in state.ShakeVisuals)
            {
                RestoreEnemyShakeVisual(visual);
                if (visual.Root == null || !visual.Root.gameObject.activeInHierarchy) continue;
                Vector3 localOffset = visual.Root.parent != null
                    ? visual.Root.parent.InverseTransformVector(worldOffset) : worldOffset;
                visual.Root.localPosition += localOffset;
                visual.LastOffset = localOffset;
                visual.LastWrittenPosition = visual.Root.localPosition;
                visual.OffsetApplied = true;
            }
        }
    }

    // 食い込み中の敵モデルに加えた震えを解除する。
    private void RestoreEnemyShake(HeldEnemyState state)
    {
        foreach (EnemyShakeVisual visual in state.ShakeVisuals) RestoreEnemyShakeVisual(visual);
    }

    // 追加した位置だけを戻す。アニメーション等が位置を書き直していた場合は差し引かない。
    private void RestoreEnemyShakeVisual(EnemyShakeVisual visual)
    {
        if (visual.Root != null && visual.OffsetApplied &&
            (visual.Root.localPosition - visual.LastWrittenPosition).sqrMagnitude < 0.0000000001f)
            visual.Root.localPosition -= visual.LastOffset;
        visual.OffsetApplied = false;
        visual.LastOffset = Vector3.zero;
    }

    // 震え対象の敵が死亡・無効化した場合に、表示補正と記録だけを解除する。
    private void UpdateHeldEnemies()
    {
        for (int index = heldEnemies.Count - 1; index >= 0; index--)
        {
            HeldEnemyState state = heldEnemies[index];
            if (state.Target == null || !state.Target.isActiveAndEnabled ||
                state.Health == null || state.Health.IsDead ||
                state.Body == null || state.Body.isKinematic || !state.Body.gameObject.activeInHierarchy)
            {
                RestoreHeldEnemy(index);
                continue;
            }

        }
    }

    // 振り抜きが当たった敵の震えを終了する。
    private void ReleaseHeldEnemy(EnemyAttackHitReceiver target)
    {
        for (int index = heldEnemies.Count - 1; index >= 0; index--)
        {
            if (heldEnemies[index].Target == target)
            {
                RestoreHeldEnemy(index);
            }
        }
    }

    // 攻撃終了時に、すべての敵の震えを終了する。
    private void ReleaseAllHeldEnemies()
    {
        for (int index = heldEnemies.Count - 1; index >= 0; index--)
        {
            RestoreHeldEnemy(index);
        }
    }

    // 見た目に加えた震えを戻し、敵の物理設定に触れず管理対象から外す。
    private void RestoreHeldEnemy(int index)
    {
        HeldEnemyState state = heldEnemies[index];
        RestoreEnemyShake(state);

        heldEnemies.RemoveAt(index);
    }

    // ノックバックに必要な設定が不足している場合、このコンポーネントにつき一度だけ知らせる。
    private void WarnKnockbackConfiguration(string message, Object target)
    {
        if (knockbackWarningLogged)
        {
            return;
        }

        knockbackWarningLogged = true;
        Debug.LogWarning("ChainsawAttack：" + message, target);
    }
    // 命中送信が成功したときに、攻撃SOの設定で揺れ・時間停止・命中エフェクトを実行する。
    private void PlayHitEffects(
        Vector3 point,
        float hitStop,
        bool shake,
        float shakeMagnitude)
    {
        if (shake && shakeMagnitude > 0f)
        {
            if (cameraShake != null && cameraShake.isActiveAndEnabled)
            {
                float shakeDuration = AttackSettings.hitShakeDuration > 0f
                    ? AttackSettings.hitShakeDuration
                    : AttackSettings.defaultHitShakeDuration;

                cameraShake.Shake(shakeDuration, shakeMagnitude);
            }
            else if (!shakeWarningLogged)
            {
                shakeWarningLogged = true;
                Debug.LogWarning(
                    "命中しましたがカメラシェイクを実行できません。"
                    + "Camera Shakeにゲーム画面の有効なCameraShake_Systemを指定してください。",
                    this);
            }
        }

        if (hitStop > 0f)
        {
            if (hitStopSystem != null && hitStopSystem.isActiveAndEnabled)
            {
                hitStopSystem.StopTime(hitStop);
            }
            else if (!hitStopWarningLogged)
            {
                hitStopWarningLogged = true;
                Debug.LogWarning(
                    "命中しましたがヒットストップを実行できません。"
                    + "Hit Stop Systemに有効なHitStop_Systemを指定してください。",
                    this);
            }
        }

        if (hitParticle == null)
        {
            return;
        }

        GameObject particle = Instantiate(
            hitParticle,
            point,
            Quaternion.identity
        );

        LastEnemyImpactArea.NotifyEffect(particle);
        ParticleSystem particleSystem =
            particle.GetComponent<ParticleSystem>();

        float lifetime =
            particleSystem == null
                ? 2f
                : particleSystem.main.duration +
                  particleSystem.main.startLifetime.constantMax;

        Destroy(particle, lifetime);
    }

    /// <summary>
    /// 生存中の敵へ、攻撃データをIAttackHitReceiver経由で送信する。
    /// </summary>
    /// <returns>
    /// 命中情報を送信した場合はtrue。実際のHP変更は受信側が担当する。
    /// </returns>
    // 敵へ今回の命中情報を送り、成立したダメージを集計して数字を表示する。
    private bool SendAttackHit(
        EnemyAttackHitReceiver target,
        AttackData attackData,
        Vector3 point)
    {
        lastHitDealtDamage = false;
        if (target == null ||
            !target.isActiveAndEnabled ||
            attackData == null)
        {
            return false;
        }

        EnemyHealth enemyHealth =
            target.GetComponent<EnemyHealth>();

        if (enemyHealth == null || enemyHealth.IsDead)
        {
            return false;
        }

        // 撃破時も攻撃のダメージを表示するため、倍率反映済みの値を送信前に保存する。
        int popupDamage = attackData.damage;
        // 撃破時の切断片には従来の初速を渡し、生存する敵のノックバックだけを補正する。
        Vector2 originalVector = attackData.attackVector;
        Vector2 hitVector = enemyHealth.CurrentHealth > popupDamage
            ? ResolveSurvivingEnemyKnockback(target, originalVector)
            : originalVector;
        // 受信側の命中処理や撃破通知で状態が変わる前に、今回の表示色を確定する。
        bool useBonusColor = MeetsAcceleratorBonusThreshold(attackData);
        // HP変更通知を受信中だけ読み、無効な命中や0ダメージでは数字を出さない。
        int actualDamage = 0;
        // 敵HPの減少だけを集計し、回復通知をダメージへ加算しない。
        void RecordDamage(int previousHealth, int currentHealth)
        {
            actualDamage += Mathf.Max(0, previousHealth - currentHealth);
            // 初回の物理通知より先に生成・撃破された敵も、死亡演出前の姿勢で通知する。
            if (previousHealth > 0 && currentHealth == 0)
                LastEnemyImpactArea.NotifyLethalHit(enemyHealth);
        }

        enemyHealth.HealthChanged += RecordDamage;
        try
        {
            // 敵の受信実装を、既存の共通インターフェース経由で呼び出す。
            IAttackHitReceiver receiver = target;
            PlayerAttackHitData hitData = hitVector.Equals(originalVector)
                ? new PlayerAttackHitData(attackData)
                : new PlayerAttackHitData(attackData, popupDamage, hitVector);
            receiver.ReceiveAttackHit(hitData);
        }
        finally
        {
            enemyHealth.HealthChanged -= RecordDamage;
        }

        lastHitDealtDamage = actualDamage > 0;
        // 表示の有無で攻撃の成功や消費量を変えない。
        if (actualDamage > 0 && damagePopupPresenter != null)
            damagePopupPresenter.Show(point, popupDamage, attackData, useBonusColor);
        return true;
    }
    // 専用Receiverに命中を送り、ボス本体のHPが減った命中だけダメージ数字を表示する。
    private void SendSpecialAttackHit(Component target, AttackData attackData, Vector3 point)
    {
        BossHealth bossHealth = target.GetComponentInParent<BossHealth>();
        float previousHealth = bossHealth != null ? bossHealth.CurrentHealth : 0f;
        int popupDamage = attackData.damage;
        bool useBonusColor = bossHealth != null && MeetsAcceleratorBonusThreshold(attackData);

        ((IAttackHitReceiver)target).ReceiveAttackHit(new PlayerAttackHitData(attackData));

        // 撃破時も、通常敵と同じく倍率適用済みの攻撃値を表示する。
        if (bossHealth != null && bossHealth.CurrentHealth < previousHealth)
            damagePopupPresenter?.Show(point, popupDamage, attackData, useBonusColor);
    }

    // 武器が無効になった場合は攻撃と震えを終了し、一時的な接触無視を解除する。
    private void OnDisable()
    {
        rootHistory.Clear();
        RestoreAllKnockbackCollisions();
        EndDigging();
        EndAttack();

    }

#if UNITY_EDITOR
    // 既存のPrefab・シーンの値をSOへ移すために、元のシリアライズ名を保持する。
    [SerializeField, HideInInspector] private string numericSettingsMigrationAssetGuid;
    [SerializeField, HideInInspector] private float enemyDiggingShakeAmplitude = 0.025f;
    [SerializeField, HideInInspector] private float enemyDiggingShakeFrequency = 20f;
    [SerializeField, HideInInspector] private float slashKnockbackPriorityDuration = 0.15f;
    [SerializeField, HideInInspector] private float duration = 0.15f;
    [SerializeField, HideInInspector] private float weakDiggingAcceleratorGain = 1f;
    [SerializeField, HideInInspector] private float weakFinisherAcceleratorGain = 5f;
#endif
}
