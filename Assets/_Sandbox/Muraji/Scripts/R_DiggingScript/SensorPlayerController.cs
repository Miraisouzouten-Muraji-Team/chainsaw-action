using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

public class SensorPlayerController : MonoBehaviour
{
    private LastEnemyImpactDisplay impactFrameOwner;
    private Vector3 impactFramePosition;
    private Quaternion impactFrameRotation;
    private Vector3 impactFrameVelocity;
    private Vector3 impactFrameAngularVelocity;
    private RigidbodyConstraints impactFrameConstraints;
    private RigidbodyInterpolation impactFrameInterpolation;
    private readonly List<(Animator animator, float speed)> impactFrameAnimators = new();
    private float impactFramePendingHurt;
    private float impactFramePendingKnockbackX;

    public bool IsImpactFrameFrozen => impactFrameOwner != null;

    // 撃破時に見えている位置と姿勢を保持し、移動・物理・Animatorを一時停止する。
    public bool FreezeForImpactFrame(LastEnemyImpactDisplay display)
    {
        if (!isActiveAndEnabled || playerRigidbody == null || display == null) return false;
        if (IsImpactFrameFrozen) return impactFrameOwner == display;

        Rigidbody body = playerRigidbody;
        impactFrameOwner = display;
        impactFramePosition = body.transform.position;
        impactFrameRotation = body.transform.rotation;
        impactFrameConstraints = body.constraints;
        impactFrameInterpolation = body.interpolation;
        impactFrameVelocity = weakFollowVelocityApplied ? Vector3.zero : body.linearVelocity;
        weakFollowVelocityApplied = false;
        impactFrameAngularVelocity = body.angularVelocity;
        impactFramePendingHurt = 0f;
        impactFramePendingKnockbackX = 0f;
        body.interpolation = RigidbodyInterpolation.None;

        foreach (Animator animator in GetComponentsInChildren<Animator>())
            impactFrameAnimators.Add((animator, animator.speed));

        HoldImpactFramePose();
        RefreshAttackTrailPause();
        return true;
    }

    // 直前の命中処理に続く位置更新も打ち消し、保存した姿勢を表示と物理で共有する。
    private void HoldImpactFramePose()
    {
        Rigidbody body = playerRigidbody;
        if (body == null) return;
        if (!body.isKinematic)
        {
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            if (body.constraints != RigidbodyConstraints.FreezeAll) body.constraints = RigidbodyConstraints.FreezeAll;
        }
        if (body.position != impactFramePosition) body.position = impactFramePosition;
        if (body.rotation != impactFrameRotation) body.rotation = impactFrameRotation;
        if (body.transform.position != impactFramePosition || body.transform.rotation != impactFrameRotation)
            body.transform.SetPositionAndRotation(impactFramePosition, impactFrameRotation);
        for (int i = 0; i < impactFrameAnimators.Count; i++)
        {
            var entry = impactFrameAnimators[i];
            if (entry.animator == null || entry.animator.speed == 0f) continue;
            // 命中処理の側で再生速度が更新された場合は、その速度を演出終了後に使う。
            impactFrameAnimators[i] = (entry.animator, entry.animator.speed);
            entry.animator.speed = 0f;
        }
    }

    // 演出が終わったら、固定した位置から元の速度とアニメーションを再開する。
    public void ReleaseImpactFrameFreeze(LastEnemyImpactDisplay display)
    {
        if (impactFrameOwner != display || display == null) return;
        if (isActiveAndEnabled) HoldImpactFramePose();
        impactFrameOwner = null;
        Rigidbody body = playerRigidbody;
        if (body != null)
        {
            if (body.constraints == RigidbodyConstraints.FreezeAll) body.constraints = impactFrameConstraints;
            body.interpolation = impactFrameInterpolation;
            if (isActiveAndEnabled && !body.isKinematic)
            {
                body.linearVelocity = impactFrameVelocity;
                body.angularVelocity = impactFrameAngularVelocity;
            }
        }
        foreach (var entry in impactFrameAnimators)
            if (entry.animator != null && entry.animator.speed == 0f) entry.animator.speed = entry.speed;
        impactFrameAnimators.Clear();
        RefreshAttackTrailPause();
        float pendingHurt = impactFramePendingHurt;
        float pendingKnockbackX = impactFramePendingKnockbackX;
        impactFramePendingHurt = 0f;
        impactFramePendingKnockbackX = 0f;
        if (isActiveAndEnabled && pendingHurt > 0f)
            BeginDamageStunInternal(pendingHurt, pendingKnockbackX);
    }

    [System.Serializable]
    private sealed class MovementEffectSetting
    {
        [Tooltip("生成するエフェクトのPrefabです。未設定ならこの種類のエフェクトを出しません。")]
        public GameObject Prefab;
        [Tooltip("プレイヤーの子に配置した、エフェクトの出現位置と向きを決める空オブジェクトです。")]
        public Transform SpawnPoint;
#if UNITY_EDITOR
        [HideInInspector] public float Lifetime = 2f;
#endif
    }

    [Header("移動エフェクト：Prefabと出現位置")]
    [SerializeField] private MovementEffectSetting walkEffect = new MovementEffectSetting();
    [SerializeField] private MovementEffectSetting jumpEffect = new MovementEffectSetting();
    [SerializeField] private MovementEffectSetting doubleJumpEffect = new MovementEffectSetting();
    [SerializeField] private MovementEffectSetting landingEffect = new MovementEffectSetting();
    [Header("攻撃開始エフェクト")]
    [Tooltip("地上攻撃アニメーションイベントで生成し、武器に追従するエフェクトです。Spawn Pointには刃先に配置した武器の子オブジェクトを指定してください。寿命はPlayer Parameterで設定します。")]
    [SerializeField] private MovementEffectSetting groundAttackEffect = new MovementEffectSetting();
    [Tooltip("空中攻撃アニメーションイベントで生成し、武器に追従するエフェクトです。Spawn Pointには刃先に配置した武器の子オブジェクトを指定してください。寿命はPlayer Parameterで設定します。")]
    [SerializeField] private MovementEffectSetting airAttackEffect = new MovementEffectSetting();
    [Tooltip("地上の弱攻撃で振り抜く瞬間に刃先から出すエフェクトです。")]
    [SerializeField] private MovementEffectSetting groundSwingEffect = new MovementEffectSetting();
    [Tooltip("空中の弱攻撃で振り抜く瞬間に刃先から出すエフェクトです。")]
    [SerializeField] private MovementEffectSetting airSwingEffect = new MovementEffectSetting();
    private MovementEffectSetting pendingStartEffect;
    private MovementEffectSetting pendingSwingEffect;


    [Header("移動エフェクト：歩行と着地の判定")]
    [Tooltip("歩行中に再生されるAnimationClipを登録してください。ステート名ではなく実際のクリップで確認します。未登録なら歩行エフェクトを出しません。")]
    [SerializeField] private AnimationClip[] walkEffectClips = new AnimationClip[0];
    private Animator movementEffectAnimator;
    private readonly List<AnimatorClipInfo> movementEffectClipInfos = new List<AnimatorClipInfo>();
    private float walkEffectRemaining;
    private bool effectGroundStateInitialized;
    private bool effectWasSupported;
    private float effectAirStartedAt;

    [Header("ジャンプの跳び出し・長押し")]
    [Tooltip("既存のジャンプと同じボタンに割り当てたButton型InputActionを指定します。未設定では長押し調整を行いません。")]
    [SerializeField] private InputActionReference jumpHoldAction;
    private bool variableJumpActive;
    private bool jumpReleased;
    private float jumpHoldElapsed;
    private bool enabledJumpHoldAction;

    // 天井猶予の設定はPlayerParameterから読み、接触状態や経過時間は本体ごとに管理する。
    private bool ceilingFallGraceActive;
    private bool ceilingFallGraceConsumed;
    private bool jumpCeilingGraceEligible;
    private float ceilingGraceApproachSpeed;
    private float ceilingFallGraceUpwardSpeed;
    private float ceilingFallGraceElapsed;
    private float ceilingFallGraceContactTime = float.NegativeInfinity;
    private Collider ceilingGraceTerrain;
    private Collider ceilingGraceBody;
    private Vector3 ceilingGraceContactOffset;
    private float ceilingGraceRecoveryOffsetY;

    [Header("ジャンプの原因調査")]
    [Tooltip("ジャンプ入力時の接地・支持・回数と、実行時の上下速度をConsoleへ出力します。調査後はオフにしてください。")]
    [SerializeField] private bool logJumpDiagnostics = true;
    private bool traceJumpLaunch;

    [Header("プレイヤーの共通設定")]
    [Tooltip("移動・ジャンプ・食い込み・角補正の設定を読み取るPlayerParameterアセットを指定してください。実行中の速度や残り時間はこのアセットへ書き込みません。")]
    [SerializeField] private PlayerParameter playerParameter;

    PlayerInputHandler input;
    PlayerAnimator playerAnimator;
    private PlayerAttackHitReceiver attackHitReceiver;

    private float lastUphillDiggingSlopeGradient;
    private double lastUphillDiggingSlopeTime;
    private bool diggingReleaseMomentumActive;
    private bool diggingReleaseUphillBoostActive;
    private bool diggingReleaseFromFlatFloor;
    private Vector3 diggingReleaseVelocity;
    private float diggingReleaseElapsed;
    private float diggingReleasePreviousY;
    private float diggingReleaseSlopeGradient;

    // 食い込みの実際の移動速度から、地形への押し付け速度を除いて保存する。
    private void BeginDiggingReleaseMomentum(Vector3 surfaceNormal)
    {
        diggingContactSlowStart = float.NegativeInfinity;
        ClearDiggingReleaseMomentum();
        if (!isActiveAndEnabled || playerRigidbody == null || playerRigidbody.isKinematic ||
            IsDamageStunned || IsImpactStunned || playerParameter.diggingReleaseMomentumCurve == null ||
            playerParameter.diggingReleaseMomentumCurve.length == 0 ||
            playerParameter.diggingReleaseMomentumCurve[playerParameter.diggingReleaseMomentumCurve.length - 1].time <= 0f) return;
        Vector3 releasedVelocity = playerRigidbody.linearVelocity;
        surfaceNormal.z = 0f;
        bool hasSurfaceNormal = surfaceNormal.sqrMagnitude > 0.0001f;
        if (hasSurfaceNormal) surfaceNormal.Normalize();
        bool releasedFromFloor = lastDiggingPhysicsSurface == ChainsawSurface.Floor && hasSurfaceNormal;
        diggingReleaseFromFlatFloor = releasedFromFloor && surfaceNormal.y >= playerParameter.flatGroundNormalY;
        if (releasedFromFloor && surfaceNormal.y >= GroundNormalThreshold &&
            surfaceNormal.y < playerParameter.flatGroundNormalY)
        {
            // 床追従の縦速度には高さ補正も含まれるため、実際の横速度と坂の法線から接線速度を作る。
            diggingReleaseSlopeGradient = -surfaceNormal.x / surfaceNormal.y;
            diggingReleaseVelocity = new Vector3(releasedVelocity.x,
                releasedVelocity.x * diggingReleaseSlopeGradient, 0f);
        }
        else
        {
            diggingReleaseVelocity = hasSurfaceNormal
                ? Vector3.ProjectOnPlane(releasedVelocity, surfaceNormal) : releasedVelocity;
            diggingReleaseVelocity.z = 0f;
        }
        if (diggingReleaseVelocity.sqrMagnitude <= 0.0001f) return;
        diggingReleasePreviousY = releasedVelocity.y;
        diggingReleaseElapsed = 0f;
        diggingReleaseMomentumActive = true;
        // 通常移動と残留速度を二重に保持せず、通常操作は0から独立して計算する。
        currentSpeed = 0f;
    }

    // 床を追従できたときに上り坂の傾きを記録し、先端付近の平らな法線では上書きしない。
    private void RememberUphillDiggingSlope(Vector3 surfaceNormal, float horizontalSpeed)
    {
        surfaceNormal.z = 0f;
        surfaceNormal.Normalize();
        if (surfaceNormal.y >= playerParameter.flatGroundNormalY) return;

        float gradient = surfaceNormal.y >= GroundNormalThreshold
            ? -surfaceNormal.x / surfaceNormal.y : 0f;
        lastUphillDiggingSlopeGradient = horizontalSpeed * gradient > 0f ? gradient : 0f;
        lastUphillDiggingSlopeTime = Time.fixedTimeAsDouble;
    }

    // 解除時の慣性を合成し、今回の物理更新で坂に沿う離脱初速を適用したかを返す。
    private bool ApplyDiggingReleaseMomentum(ref Vector3 velocity, float deltaTime, bool isKnockbackActive,
        bool lostFloorDiggingSupport)
    {
        if (!diggingReleaseMomentumActive) return false;
        if (chainsawDigging.IsDigging || isKnockbackActive || IsDamageStunned || IsImpactStunned ||
            wallJumpLaunchPending || wallJumpStunRemaining > 0f || wallJumpDirectionHoldRemaining > 0f)
        {
            ClearDiggingReleaseMomentum();
            return false;
        }
        if (playerParameter.diggingReleaseMomentumCurve == null || playerParameter.diggingReleaseMomentumCurve.length == 0)
        {
            ClearDiggingReleaseMomentum();
            return false;
        }
        float endTime = playerParameter.diggingReleaseMomentumCurve[playerParameter.diggingReleaseMomentumCurve.length - 1].time;
        float weight = endTime > 0f && diggingReleaseElapsed < endTime
            ? Mathf.Clamp01(playerParameter.diggingReleaseMomentumCurve.Evaluate(diggingReleaseElapsed)) : 0f;

        // 先端で平地扱いになってから床を離れた場合だけ、直前に登った坂の角度を使う。
        if (diggingReleaseFromFlatFloor && diggingReleaseElapsed == 0f && weight > 0f &&
            !jumpPending && !IsAttacking &&
            diggingReleaseVelocity.x * lastUphillDiggingSlopeGradient > 0f &&
            Time.fixedTimeAsDouble - lastUphillDiggingSlopeTime <= playerParameter.uphillDiggingSlopeMemorySeconds &&
            (lostFloorDiggingSupport || !HasJumpGroundSupport()))
        {
            diggingReleaseSlopeGradient = lastUphillDiggingSlopeGradient;
            diggingReleaseVelocity.y = diggingReleaseVelocity.x * diggingReleaseSlopeGradient;
        }

        bool fromSlope = diggingReleaseSlopeGradient != 0f;
        // 横が壁で止まった場合、坂の慣性だけで上下へ移動し続けない。
        if (playerMidCollider != null && playerMidCollider.IsBlocked(diggingReleaseVelocity.x))
        {
            if (fromSlope)
            {
                ClearDiggingReleaseMomentum();
                return false;
            }

            diggingReleaseVelocity.x = 0f;
        }
        bool startsAlongSlope = fromSlope && diggingReleaseElapsed == 0f && weight > 0f &&
            !jumpPending && !ceilingCornerJumpPending && !ceilingJumpLaunchPending &&
            ceilingJumpReleaseRemaining <= 0f;
        bool hasGroundSupport = Time.time >= ignoreGroundUntil &&
            (fromSlope ? HasJumpGroundSupport() : isGroundedByRay);

        // 上り坂からの飛び出しだけを増速し、次のジャンプや着地には追加分を持ち越さない。
        if (startsAlongSlope)
            diggingReleaseUphillBoostActive = diggingReleaseVelocity.y > 0f && !IsAttacking;
        else if (jumpPending || hasGroundSupport)
            diggingReleaseUphillBoostActive = false;

        float speedMultiplier = diggingReleaseUphillBoostActive
            ? Mathf.Max(1f, playerParameter.uphillDiggingReleaseSpeedMultiplier) : 1f;
        velocity.x = Mathf.Lerp(velocity.x, diggingReleaseVelocity.x * speedMultiplier, weight);
        if (startsAlongSlope)
        {
            // 離れた直後は接地判定が残っていても、合成後の横速度に坂と同じ角度を付ける。
            velocity.y = velocity.x * diggingReleaseSlopeGradient;
            diggingReleasePreviousY = velocity.y;
        }
        else if (jumpPending || hasGroundSupport)
        {
            // ジャンプと実際の着地を優先し、解除時の縦速度を持ち越さない。
            diggingReleaseVelocity.y = 0f;
            diggingReleasePreviousY = 0f;
        }
        else
        {
            // 慣性が変化した分だけを足し、前回までの重力を残す。
            float nextY = diggingReleaseVelocity.y * speedMultiplier * weight;
            velocity.y += nextY - diggingReleasePreviousY;
            diggingReleasePreviousY = nextY;
        }
        diggingReleaseElapsed += Mathf.Max(0f, deltaTime);
        if (weight <= 0f && diggingReleaseElapsed >= endTime) ClearDiggingReleaseMomentum();
        return startsAlongSlope;
    }

    // 再食い込み・硬直・リスポーンへ以前の慣性を持ち越さない。
    private void ClearDiggingReleaseMomentum()
    {
        diggingReleaseMomentumActive = false;
        diggingReleaseUphillBoostActive = false;
        diggingReleaseFromFlatFloor = false;
        diggingReleaseVelocity = Vector3.zero;
        diggingReleaseElapsed = 0f;
        diggingReleasePreviousY = 0f;
        diggingReleaseSlopeGradient = 0f;
    }

    [Header("食い込み")]
    [SerializeField] private SensorChainsawDigging chainsawDigging;
    [SerializeField] private ChainsawAccelerator chainsawAccelerator;
    [Tooltip("チェーンソーのループSEを再生するAudioSourceを指定してください。")]
    [SerializeField] private AudioSource chainsawAudioSource;




    private Collider[] wallTopBodyColliders;
    private Collider wallTopLandingSurface;
    private Vector3 wallTopDestination;
    private float wallTopTimeRemaining;
    private float wallTopUpwardMomentum;

    // 食い込みによる敵攻撃の防止には、専用の無敵期限を使う。
    public bool CanTakeDamage =>
        chainsawDigging == null || !chainsawDigging.IsBonusDamageProtected;

    // ボーナスのすり抜けはHPの無敵時間が切れても維持する。
    internal bool IsEnemyBodyPassThroughActive =>
        chainsawDigging != null && chainsawDigging.IsEvading;

    public bool IsNormalDigging =>
        chainsawDigging != null && chainsawDigging.isActiveAndEnabled &&
        chainsawDigging.IsDigging && !chainsawDigging.IsWeakEnemyAttack && !chainsawDigging.HasBonus;

    public bool IsNormalMovementDigging =>
        chainsawDigging != null && chainsawDigging.IsMovementDigging && !chainsawDigging.HasBonus;

    [Header("被弾時のやられと食い込み減速")]
    [Tooltip("接地中にやられを許可する基本レイヤーの待機・歩行ステートです。Animatorのフルパスで指定します。")]
    [SerializeField] private string[] groundHurtStates = { "Base Layer.Idle", "Base Layer.Run", "Base Layer.Walk" };
    private float diggingContactSlowStart = float.NegativeInfinity;

    public void SlowAfterDiggingContact()
    {
        if (IsNormalMovementDigging)
            diggingContactSlowStart = Time.fixedTime;
    }

    private float DiggingContactSpeedScale
    {
        get
        {
            if (!IsNormalMovementDigging || playerParameter.diggingContactRecoverySeconds <= 0f)
                return 1f;
            float elapsed = Time.fixedTime - diggingContactSlowStart;
            return Mathf.Lerp(Mathf.Clamp01(playerParameter.diggingContactSpeedMultiplier), 1f,
                elapsed / playerParameter.diggingContactRecoverySeconds);
        }
    }

    private float damageStunRemaining;
    // ボス被弾用。壁衝突時の反発と通常移動の速度は兼用しない。
    private float damageKnockbackVelocityX;
    public bool IsDamageStunned => damageStunRemaining > 0f;

    private float facingDirection = 1f;
    public float FacingDirection => facingDirection;

    private bool jumpPending;
    private float pendingJumpPower;

    private bool ceilingJumpLaunchPending;
    private float ceilingJumpReleaseRemaining;
    private Vector3 ceilingJumpReleaseVelocity;

    // 天井の下面から、上向きジャンプではなく下向きの離脱を予約する。
    private void BeginCeilingJumpRelease()
    {
        Vector3 releaseVelocity = playerRigidbody.linearVelocity;
        chainsawDigging.Cancel(true);
        // 食い込み解除の慣性に含まれる上昇速度や、天井接触猶予を持ち越さない。
        ClearDiggingReleaseMomentum();
        ResetCeilingTravelImpact();
        ResetCeilingFallGrace(false);
        ceilingCornerJumpPending = false;
        pendingCornerCorrection = Vector3.zero;
        jumpPending = false;
        pendingJumpPower = 0f;
        pendingJumpCount = MaxJumpCount;
        jumpsUsed = MaxJumpCount;
        variableJumpActive = false;
        knockbackVelocity = 0f;
        knockbackHopPending = false;
        ascentStartSpeed = 0f;
        fallElapsedTime = 0f;
        lastGroundedTime = float.NegativeInfinity;
        ceilingJumpReleaseVelocity = new Vector3(releaseVelocity.x,
            -Mathf.Max(0.01f, playerParameter.ceilingJumpReleaseSpeed), 0f);
        ceilingJumpLaunchPending = true;
        ceilingJumpReleaseRemaining = Mathf.Max(Time.fixedDeltaTime, playerParameter.ceilingJumpReleaseDuration);
        currentSpeed = releaseVelocity.x;
        ignoreGroundUntil = Time.time + Mathf.Max(0.1f, playerParameter.ceilingJumpReleaseDuration);
        playerAnimator.PlayDoubleJump();
        SpawnMovementEffect(doubleJumpEffect);
    }

    // 斜め天井や三角形の継ぎ目へ再度上向きに押し込まず、短時間だけ下向き離脱を維持する。
    private void ApplyCeilingJumpRelease(ref Vector3 velocity, float deltaTime)
    {
        if (ceilingJumpLaunchPending)
        {
            velocity = ceilingJumpReleaseVelocity;
            ceilingJumpLaunchPending = false;
            playerSound?.PlayJump(inAir: true);
        }
        if (ceilingJumpReleaseRemaining <= 0f) return;
        velocity.y = Mathf.Min(velocity.y, -Mathf.Max(0.01f, playerParameter.ceilingJumpReleaseSpeed));
        ceilingJumpReleaseRemaining = Mathf.Max(0f, ceilingJumpReleaseRemaining - deltaTime);
    }

    // 被弾・衝突硬直・死亡などへ、離脱速度の上書きを持ち越さない。
    private void ClearCeilingJumpRelease()
    {
        ceilingJumpLaunchPending = false;
        ceilingJumpReleaseRemaining = 0f;
        ceilingJumpReleaseVelocity = Vector3.zero;
    }

    private float wallJumpStunRemaining;
    private float wallJumpDirectionHoldRemaining;
    [Header("敵食い込みジャンプの地形判定")]
    [Tooltip("プレイヤー本体を覆う判定専用BoxColliderを指定します。Is Triggerをオンにしてください。未設定・無効の場合は本体の物理Colliderを使います。")]
    [SerializeField] private BoxCollider enemyDiggingJumpProbe;

    private bool enemyReleaseFlightActive;
    private bool enemyReleaseAirControlActive;
    private Vector2 enemyReleaseFlightSegmentSpeed;
    private Vector3 enemyReleaseFlightLastVelocity;
    private float enemyReleaseFlightSegmentStart;
    private float enemyReleaseFlightElapsed;
    private Vector3 pendingWallJumpVelocity;
    private float wallJumpHorizontalVelocity;
    private bool wallJumpLaunchPending;
    private float ignoreGroundUntil;
    private bool originalUseGravity;

    float currentSpeed = 0.0f;

    // 空中から開始した場合に猶予を与えないため、未接地で初期化する。
    private float lastGroundedTime = float.NegativeInfinity;


    [Header("3本Rayによる接地判定")]
    [Tooltip("足元中央に配置した空のGameObjectのTransform。ここを基準に中央・前・後ろへRayを飛ばします。")]
    [SerializeField] private Transform groundCheckTransform;

    // 接地判定は実行時に更新する。SOには状態を書き込まない。
    [Tooltip("接触面と補助判定から求めた接地状態です。実行中に自動更新します。")]
    [SerializeField] private bool isGroundedByRay;
    private int MaxJumpCount => Mathf.Max(2, playerParameter.maxJumpCount);

    private Rigidbody playerRigidbody;
    private PlayerSoundPlayer playerSound;


    [Header("見た目の向き")]
    [Tooltip("モデルとチェーンソーを含む見た目の親です。右向きはXスケール1、左向きは-1にします。右向きの姿勢で設定してください。X以外のスケールは維持します。ピボットは左右反転の中心に置いてください。")]
    [SerializeField] private Transform visualRoot;

    private Quaternion rightFacingRotation;

    [Tooltip("床に食い込んでいる間、表示用モデルの姿勢を地面の傾きに合わせます。")]
    [SerializeField] private bool alignFloorDiggingVisual = true;

    [Tooltip("坂に合わせて傾けるモデルの親です。空欄なら、見た目の親やスキンメッシュから探します。プレイヤー本体や接地用オブジェクトとは分けてください。")]
    [SerializeField] private Transform floorDiggingModelRoot;

    private Transform floorDiggingTiltTarget;
    private bool floorDiggingVisualApplied;
    private Quaternion floorDiggingRotationBeforeTilt;
    private Quaternion floorDiggingAppliedRotation;

    // 空中で開始した攻撃は重力変動
    private bool isAirAttackCombo;

    private int jumpsUsed;
    private int pendingJumpCount;
    private float ascentStartSpeed;
    private float fallElapsedTime;

    [Header("食い込み動作確認（実行中に自動更新）")]
    [SerializeField] private float debugRotationSpeed;
    [SerializeField] private float debugSpeedBonus;
    [SerializeField] private float debugTargetSpeed;
    [SerializeField] private float debugCurrentSpeed;

    [Tooltip("現在の壁登り速度です。実行中に自動更新します。")]
    [SerializeField] private float wallTravelSpeed;
    // 床からの速度引き継ぎと、直接開始時の回転速度連動を区別する。
    private bool useDirectWallSpeed;
    // 最後に上昇速度を初期化した壁食い込みの開始番号。
    private uint handledWallEntryVersion;

    private const float WALL_SPEED_EPSILON = 0.001f;

    [Header("壁登り停止の原因調査")]
    [Tooltip("壁登り中に上昇が止まった場合、指示速度・実際の移動速度・位置の固定設定をConsoleに一度出します。原因確認後はオフにしてください。")]
    [SerializeField] private bool logWallStallDiagnostics = true;
    private bool wallMotionSamplePending;
    private uint wallMotionSampleVersion;
    private Vector3 wallMotionSamplePosition;
    private Vector3 wallMotionRequestedVelocity;
    private float wallStallElapsed;
    private bool wallStallReported;

    private float knockbackVelocity;
    private float enemyReboundUnlockTime;
    private bool enemyReboundInputPending;
    private float enemyReboundBufferedMove;
    private bool enemyReboundActive;

    private bool knockbackHopPending;

    // ほぼ水平な床では、従来の通常移動を維持する。

    // 接触面と補助判定で採用した地面の法線。
    [Tooltip("移動に使用する地面の法線です。平地は (0, 1, 0)、斜面はXも変化します。")]
    [SerializeField] private Vector3 groundNormal = Vector3.up;

    private PlayerGroundProbe groundProbe;

    [Header("接地診断（実行中に自動更新）")]
    [Tooltip("現在の移動に使用している地面のColliderです。")]
    [SerializeField] private Collider debugGroundCollider;
    [Tooltip("地面を選んだ根拠です。物理接触・足元Ray・前方の斜面・下り追従を表示します。")]
    [SerializeField] private string debugGroundSource;
    [Tooltip("最終的な壁停止判定を適用する前の速度です。")]
    [SerializeField] private Vector3 debugVelocityBeforeWall;
    [Tooltip("最終的な壁停止判定の後にRigidbodyへ渡した速度です。")]
    [SerializeField] private Vector3 debugVelocityAfterWall;
    [Tooltip("直近の物理更新で壁停止判定が働いたかを表示します。")]
    [SerializeField] private bool debugWallBlocked;

    // 食い込みと壁判定も、Controllerと同じSOの斜面角度を使用する。
    public float GroundNormalThreshold => playerParameter != null
        ? Mathf.Clamp(playerParameter.groundRayNormalThreshold, 0.1f, 1f)
        : 0.7f;

    // 移動に採用した接地面を公開する。ジャンプ予約中や離地直後は渡さない。
    public bool TryGetGroundSupport(out SensorChainsawContact contact)
    {
        contact = default;
        return groundProbe != null && !jumpPending && !wallJumpLaunchPending &&
            wallJumpStunRemaining <= 0f && !IsImpactStunned &&
            Time.time >= ignoreGroundUntil && groundProbe.TryGetSupport(out contact);
    }

    // 描画用の歩行速度だけに短い坂の接地猶予を許可する。
    internal bool HasUphillSupportForAnimation =>
        groundProbe != null && !jumpPending && !wallJumpLaunchPending &&
        wallJumpStunRemaining <= 0f && !IsImpactStunned && !IsDamageStunned &&
        Time.time >= ignoreGroundUntil && groundProbe.HasRecentUphillSupport;

    // 各段の地上攻撃の踏み込み。
    private float attackMoveTimeRemaining;
    private float attackMoveSpeed;
    private float attackMoveDirection;

    [Header("食い込み付き弱攻撃専用データ")]
    [Tooltip("食い込み付き弱攻撃の振り抜き専用AttackDataです。攻撃力、吹き飛ばす初速、踏み込み、空中重力、命中演出に使用します。既存の通常攻撃用とは別のアセットを指定してください。")]
    [SerializeField] private AttackData weakAttackFinisherData;

    [Tooltip("空中で開始した弱攻撃の振り抜き専用AttackDataです。攻撃力、吹き飛ばす初速、踏み込み、空中重力、命中演出に使用します。未設定なら地上用のWeak Attack Finisher Dataを使います。")]
    [SerializeField] private AttackData airWeakAttackFinisherData;

    [Header("攻撃データ")]
    [SerializeField] AttackData slash1;
    [SerializeField] AttackData slash2;
    [SerializeField] AttackData slash3;

    public AttackData CurrentAttackData { get; private set; }

    // コンボの次段へ移る再生位置はPlayerParameterから取得する。
    private float ComboAdvanceTime => playerParameter.comboAdvanceTime;

    // カメラが既存の接地判定を参照する。新しい接地判定は行わない。
    public bool IsGroundedForCamera => IsGrounded();

    [Header("食い込み中の強衝突：硬直とカメラシェイク")]
    [SerializeField]
    private bool enableDiggingImpact = true;


    [SerializeField]
    private CameraShake_System impactCameraShake;

    [SerializeField]
    private bool logDiggingImpact = true;

    public bool IsImpactStunned => impactStunRemaining > 0f;

    private int ResolvedImpactTerrainLayers =>
        playerParameter.impactTerrainLayers.value != 0
            ? playerParameter.impactTerrainLayers.value
            : chainsawDigging != null
                ? chainsawDigging.TerrainLayerMask
                : 0;

    private bool CanUseDiggingImpact =>
        playerParameter != null &&
        enableDiggingImpact &&
        ResolvedImpactTerrainLayers != 0 &&
        playerParameter.diggingImpactStunDuration > 0f;

    // センサーが先に天井食い込みを解除しても、直後の物理接触で衝突前の速度を使う。
    private Vector3 ceilingTravelImpactVelocity;
    private float ceilingTravelImpactUntil = float.NegativeInfinity;
    private bool HasRecentCeilingTravelImpact => Time.fixedTime <= ceilingTravelImpactUntil;

    // 天井食い込みで実際に指示した横移動速度を、次の接触通知まで保持する。
    private void RecordCeilingTravelImpact(Vector3 velocity)
    {
        if (chainsawDigging == null || chainsawDigging.Surface != ChainsawSurface.Ceiling ||
            Mathf.Abs(velocity.x) <= 0.01f) return;
        ceilingTravelImpactVelocity = velocity;
        ceilingTravelImpactUntil = Time.fixedTime + Time.fixedDeltaTime * playerParameter.ceilingImpactVelocityMemorySteps;
    }

    // 硬直・被弾・無効化後に、過去の天井移動を衝突判定へ持ち越さない。
    private void ResetCeilingTravelImpact()
    {
        ceilingTravelImpactVelocity = Vector3.zero;
        ceilingTravelImpactUntil = float.NegativeInfinity;
    }

    private bool wallAscentImpactArmed;
    private bool floorTravelImpactArmed;
    private float floorTravelImpactDirection;
    private bool impactSettingsChecked;

    private float impactStunRemaining;
    private Vector3 lastDiggingPhysicsVelocity;
    private ChainsawSurface lastDiggingPhysicsSurface;
    private PlayeMidCollider playerMidCollider;
    [Header("角の補正")]
    [Tooltip("足元の坂の継ぎ目と、頭が天井の端に軽く当たったときの補正を有効にします。")]
    [SerializeField]
    private bool enableCornerCorrection = true;

    // 次の物理更新で適用する補正量。x＝天井の角の横ずらし、y＝床の角の持ち上げ。
    private Vector3 pendingCornerCorrection;

    private const float STAGE_TIP_MIN_FACE_COMPONENT = 0.2f;
    private const float STAGE_TIP_SAMPLE_HEIGHT = 0.15f;
    private RaycastHit[] stageTipRayHits = new RaycastHit[16];

    // 衝突通知の有無とは別に、各物理ステップで実形状から照会した横壁。
    private const int STAGE_SIDE_RAY_STEPS = 12;
    private const float STAGE_SIDE_MIN_SKIN = 0.035f;
    // 押し出しによる数cmの接触抜けは、実面がまだ横にある場合だけ吸収する。
    private const float STAGE_SIDE_RELEASE_SKIN = 0.075f;
    private struct StageSideWall
    {
        public Collider terrain;
        public Collider secondTerrain;
        public Collider body;
        public Vector3 point;
        public float normalX;
        public float gap;
    }
    private StageSideWall leftStageSideWall;
    private StageSideWall rightStageSideWall;

    private const float WALKABLE_CREST_SAMPLE_OFFSET = 0.075f;
    private const float WALKABLE_CREST_HEIGHT_TOLERANCE = 0.035f;
    private const float WALKABLE_CREST_MAX_LIFT = 0.14f;
    private (Collider terrain, float direction, float height, double time) pendingWalkableCrest;

    [Tooltip("頭部の物理Colliderを指定。ここが天井角に接触したときだけ横補正します。")]
    [SerializeField] private Collider headCollider;

    // 補正直後に天井の強衝突が発火するのを防ぐ短い猶予。
    private float ceilingCornerGraceUntil;

    // 衝突イベントから次のFixedUpdateにジャンプを予約する。
    private bool ceilingCornerJumpPending;

    // 接触の微小な誤差を無視し、補正先には壁との余白を残す。
    private const float WALL_RECOVERY_CLEARANCE = 0.005f;
    private const float WALL_RECOVERY_DEEP_OVERLAP = 0.02f;
    private const int WALL_RECOVERY_MAX_PUSHES = 4;
    private const int STAGE_RECOVERY_MAX_PUSHES = 8;
    private const float STAGE_RECOVERY_CLEARANCE = 0.001f;

    private int strictStageLayers;
    private Collider[] wallRecoveryOverlaps = new Collider[32];
    private Vector3? wallRecoverySafePosition;
    private float wallRecoveryStepDistance;

    private RigidbodyConstraints constraintsBeforeImpact;
    private bool impactConstraintsHeld;
    private float impactBounceDirection;
    public bool IsAttacking { get; private set; }

    int slashStep = 0;
    bool nextSlashReserved;
    int attackStartFrame;
    bool attackStateObserved;
    float stateWaitTime;

    // 必要なコンポーネントと設定アセットを確認し、物理移動を初期化する。
    void Awake()
    {
        input = GetComponent<PlayerInputHandler>();
        playerAnimator = GetComponent<PlayerAnimator>();
        attackHitReceiver = GetComponentInChildren<PlayerAttackHitReceiver>(true);
        movementEffectAnimator = GetComponent<Animator>();
        playerRigidbody = GetComponent<Rigidbody>();
        playerSound = GetComponent<PlayerSoundPlayer>();

        // Rayの発射位置は専用Transformのみで決める。物理Colliderは参照しない。
        if (groundCheckTransform == null)
        {
            Debug.LogError("3本Ray接地判定用のGround Check Transform（足元中央）を設定してください。", this);
            enabled = false;
            return;
        }

        // 壁の接触記録用コンポーネントを取得する。
        // 未配置なら同じGameObjectへ追加する。物理Colliderは追加しない。
        playerMidCollider = GetComponent<PlayeMidCollider>();

        if (playerMidCollider == null)
        {
            playerMidCollider = gameObject.AddComponent<PlayeMidCollider>();
        }

        if (chainsawDigging == null)
        {
            chainsawDigging = GetComponent<SensorChainsawDigging>();
        }

        if (chainsawAccelerator == null)
        {
            chainsawAccelerator =
                GetComponentInChildren<ChainsawAccelerator>();
        }

        if (input == null ||
            playerAnimator == null ||
            playerRigidbody == null ||
            chainsawDigging == null ||
            chainsawAccelerator == null)
        {
            Debug.LogError(
                "PlayerInputHandler・PlayerAnimator・Rigidbodyを" +
                "同じGameObjectに配置し、SensorChainsawDiggingと" +
                "ChainsawAcceleratorも設定してください。",
                this
            );

            enabled = false;
            return;
        }

        originalUseGravity = playerRigidbody.useGravity;

        // 設定アセットがない場合は、参照エラーになる前にControllerを停止する。
        // useGravityの元の値を保存した後に止めるため、OnDisableでも正しく復元できる。
        if (playerParameter == null)
        {
            Debug.LogError("SensorPlayerControllerのPlayer Parameterに、PlayerParameterアセットを設定してください。", this);
            enabled = false;
            return;
        }

        wallTopBodyColliders = GetComponentsInChildren<Collider>(true);
        // 旧シーンのStageColliderと、StageObjectを使用するシーンで同じ補正を行う。
        strictStageLayers = LayerMask.GetMask("StageObject", "StageCollider");
        EnableContinuousStageCollision();
        groundProbe = new PlayerGroundProbe(
            playerRigidbody, groundCheckTransform, playerParameter);

        playerRigidbody.useGravity = false;

        if (playerRigidbody.isKinematic)
        {
            Debug.LogError(
                "PlayerのRigidbodyのIs KinematicをOFFにしてください。",
                this
            );
        }

        if (visualRoot != null)
        {
            rightFacingRotation = visualRoot.localRotation;
            ApplyFacingRotation();
        }

        floorDiggingTiltTarget = FindFloorDiggingTiltTarget();
    }

    void OnEnable()
    {
        if (chainsawDigging != null)
        {
            chainsawDigging.MovementDiggingReleased -= BeginDiggingReleaseMomentum;
            chainsawDigging.MovementDiggingReleased += BeginDiggingReleaseMomentum;
        }

        // 長押しの参照先が無効なら、このControllerで有効化して終了時に戻す。
        if (jumpHoldAction != null && jumpHoldAction.action != null && !jumpHoldAction.action.enabled)
        {
            jumpHoldAction.action.Enable();
            enabledJumpHoldAction = true;
        }
        if (playerRigidbody != null)
        {
            playerRigidbody.useGravity = false;
        }
    }

    [Header("衝突硬直中の入力バッファ")]
    [Tooltip("衝突硬直中に押した弱攻撃・ジャンプ・食い込みを記録し、硬直が終わった直後に1回実行します。最後に押した行動を優先し、同時押しは弱攻撃、ジャンプ、食い込みの順です。")]
    [SerializeField] private bool enableImpactInputBuffer = true;

    private enum ImpactBufferedAction { None, Slash, Jump, Digging }
    private ImpactBufferedAction impactBufferedAction;
    private float impactBufferedDiggingMove;
    private bool keepBufferedDiggingFacingUntilTick;

    // ジャンプの初速と押し戻しの処理が済んだら、継続中の長押しから構えられる。
    private bool CanStartHeldDigging => !IsAttacking && !jumpPending &&
        !wallJumpLaunchPending && wallJumpDirectionHoldRemaining <= 0f &&
        !ceilingCornerJumpPending && !ceilingJumpLaunchPending && ceilingJumpReleaseRemaining <= 0f &&
        !knockbackHopPending && knockbackVelocity == 0f;

    // 衝突硬直中に押された行動を記録する。押下がないフレームでは前の予約を維持する。
    private void CaptureImpactBufferedInput()
    {
        if (!enableImpactInputBuffer || input == null || IsDamageStunned) return;
        if (input.SlashInput) impactBufferedAction = ImpactBufferedAction.Slash;
        else if (input.JumpInput) impactBufferedAction = ImpactBufferedAction.Jump;
        else if (input.WedgieInput)
        {
            impactBufferedAction = ImpactBufferedAction.Digging;
            impactBufferedDiggingMove = ReadHorizontalMoveInput();
        }
    }

    // 硬直明けに予約を1回だけ取り出す。新しい入力がある場合は新しい操作を優先する。
    private ImpactBufferedAction ConsumeImpactBufferedInput(out float diggingMove)
    {
        ImpactBufferedAction action = impactBufferedAction;
        diggingMove = action == ImpactBufferedAction.Digging ? impactBufferedDiggingMove : 0f;
        impactBufferedAction = ImpactBufferedAction.None;
        impactBufferedDiggingMove = 0f;
        if (!enableImpactInputBuffer || input.SlashInput || input.JumpInput || input.WedgieInput)
            return ImpactBufferedAction.None;
        return action;
    }

    void Update()
    {
        if (IsImpactFrameFrozen)
        {
            if (input != null) input.ResetInput();
            return;
        }
        if (IsDamageStunned)
        {
            impactBufferedAction = ImpactBufferedAction.None;
            input.ResetInput();
            return;
        }
        if (IsImpactStunned)
        {
            CaptureImpactBufferedInput();
            input.ResetInput();
            return;
        }
        if (wallJumpStunRemaining > 0f)
        {
            input.ResetInput();
            return;
        }
        CapturePostAttackDiggingInput();

        // ヒットストップ中は攻撃後に使う食い込み入力も保持する。
        if (Time.timeScale <= 0f)
        {
            if (IsAttacking && input.SlashInput)
            {
                Slash();
            }

            input.ResetInput();
            return;
        }

        bool resumeReboundDigging = false;
        float reboundDiggingMove = 0f;
        if (enemyReboundActive)
        {
            // ボタンを押したフレームの横入力を、硬直が終わるまで保存する。
            if (input.WedgieInput || (input.WedgieHeld && enemyReboundBufferedMove == 0f))
            {
                enemyReboundInputPending = true;
                enemyReboundBufferedMove = ReadHorizontalMoveInput();
            }
            if (Time.time < enemyReboundUnlockTime)
            {
                input.ResetInput();
                return;
            }
            resumeReboundDigging = enemyReboundInputPending;
            reboundDiggingMove = enemyReboundBufferedMove;
            enemyReboundBufferedMove = 0f;
            enemyReboundActive = false;
            enemyReboundInputPending = false;
        }

        // 入力ハンドラを書き換えず、このフレームの押下へ予約だけを合成する。
        ImpactBufferedAction bufferedAction = ConsumeImpactBufferedInput(out float impactDiggingMove);
        bool slashPressed = input.SlashInput || bufferedAction == ImpactBufferedAction.Slash;
        bool jumpPressed = input.JumpInput || bufferedAction == ImpactBufferedAction.Jump;
        // 食い込み解除と同時のジャンプ入力でも、敵食い込み中の入力として扱う。
        bool wasDiggingEnemy = chainsawDigging.Surface == ChainsawSurface.Enemy;
        bool diggingBuffered = resumeReboundDigging || bufferedAction == ImpactBufferedAction.Digging;
        float savedDiggingMove = resumeReboundDigging ? reboundDiggingMove : impactDiggingMove;
        bool useSavedDiggingMove = diggingBuffered && savedDiggingMove != 0f &&
            !slashPressed && !jumpPressed;
        float facingMove = useSavedDiggingMove ? savedDiggingMove : ReadHorizontalMoveInput();

        // 攻撃中は向きを固定し、左右入力による見た目と食い込み判定の反転を防ぐ。
        // 壁登りを含む食い込み中の向き固定も維持する。
        // 壁ジャンプでは硬直から横初速の保持が終わるまで、壁から離れる向きを保つ。
        if (!IsAttacking && wallTopTimeRemaining <= 0f &&
            wallJumpStunRemaining <= 0f && !wallJumpLaunchPending && wallJumpDirectionHoldRemaining <= 0f &&
            chainsawDigging.Surface != ChainsawSurface.Floor &&
            chainsawDigging.Surface != ChainsawSurface.Wall &&
            chainsawDigging.Surface != ChainsawSurface.Ceiling &&
            chainsawDigging.Surface != ChainsawSurface.Enemy &&
            // 予約した向きを、接触判定が物理更新に引き継ぐまで保持する。
            (!keepBufferedDiggingFacingUntilTick || !chainsawDigging.IsRequested || input.WedgieInput || useSavedDiggingMove) &&
            facingMove != 0f)
        {
            facingDirection = Mathf.Sign(facingMove);
            ApplyFacingRotation();
        }

        chainsawDigging.SetFacingDirection(facingDirection);
        // 入力で壁食い込みが解除される前に、離脱後の空中ジャンプを1回分確保する。
        RestoreAirJumpFromWallDigging();
        // 同時押しでは先に食い込みモーションを出さず、現在の姿勢から弱攻撃に入る。
        if (wallTopTimeRemaining <= 0f && (!slashPressed || IsAttacking))
        {
            chainsawDigging.HandleInput(
                input.WedgieInput || diggingBuffered,
                input.WedgieHeld || diggingBuffered,
                IsAttacking || ceilingJumpLaunchPending || ceilingJumpReleaseRemaining > 0f,
                facingDirection,
                IsGrounded(),
                diggingBuffered,
                allowHeldPreparation: !jumpPressed && CanStartHeldDigging
            );
        }
        // 予約した食い込みを開始できた場合は、硬直明けの反発予約による即離脱を防ぐ。
        if (diggingBuffered && chainsawDigging.IsRequested)
        {
            keepBufferedDiggingFacingUntilTick |= useSavedDiggingMove;
            knockbackVelocity = 0f;
            knockbackHopPending = false;
        }

        // この入力で新しく壁に食い込んだ場合も、同じフレームから回数を回復する。
        RestoreAirJumpFromWallDigging();

        // 同時押しの優先順位：弱攻撃 > ジャンプ > 食い込み。
        if (slashPressed)
        {
            Slash();
        }
        else if (!IsAttacking && jumpPressed)
        {
            Jump(wasDiggingEnemy);
        }

        UpdateSlash();
        input.ResetInput();
    }

    // PlayerParameterの設定を読み、食い込み・ジャンプ・移動を物理更新する。
    private void FixedUpdate()
    {
        if (IsImpactFrameFrozen)
        {
            ClearStageSideWalls();
            pendingWalkableCrest = default;
            wallRecoverySafePosition = null;
            HoldImpactFramePose();
            return;
        }
        float deltaTime = Time.fixedDeltaTime;

        if (playerRigidbody == null || playerRigidbody.isKinematic)
        {
            ClearStageSideWalls();
            wallRecoverySafePosition = null;
            ClearEnemyReleaseFlight();
            ClearWallTopClimb();
            ResetCeilingFallGrace(true);
            ascentStartSpeed = 0f;
            fallElapsedTime = 0f;
            return;
        }

        // 通常更新を早期終了する弱攻撃食い込みでも、再接続した時点で古い慣性を消す。
        if (chainsawDigging != null && chainsawDigging.IsDigging) ClearDiggingReleaseMomentum();

        // 前回の衝突による被弾は、今回のアクセルと食い込み状態を更新する前に確定する。
        if (attackHitReceiver != null) attackHitReceiver.ApplyPendingDiggingBodyContactDamage();
        if (!isActiveAndEnabled) return;

        // 前回の本体衝突による接触攻撃は、敵とプレイヤー双方の衝突通知後に確定する。
        // 被弾硬直による早期returnより先に実行する。
        if (chainsawDigging != null) chainsawDigging.FlushMovementCollisionHits();
        if (IsImpactFrameFrozen)
        {
            wallRecoverySafePosition = null;
            return;
        }

        // 押し出しで接触通知が消える前に、横を塞ぐ先端を実形状から確定する。
        RefreshStageSideWalls(deltaTime);

        // コールバックを受け取れなかった接触は、押し出し前の頭上と速度から確認する。
        TryRecoverMissedCeilingContact();

        ApplyPendingWalkableCrest();

        // 本体を壁から戻したステップでも、アクセルと各硬直の更新は続ける。
        bool recoveredFromWall = TryRecoverFromWallPenetration(out var wallRecovery,
            allowShallowSlopeContact: true);

        // 押し出された新しい位置でも再照会し、接触余白が空いた瞬間に再加速しないようにする。
        if (recoveredFromWall) RefreshStageSideWalls(deltaTime);

        wallRecoveryStepDistance = playerRigidbody.linearVelocity.magnitude * deltaTime;

        // 前回指示した上昇速度と、物理更新後の実移動を比較する。
        CheckWallClimbProgress(deltaTime);

        // 被弾硬直中は入力による移動を止め、落下と硬直時間だけを進める。
        if (TickDamageStun(deltaTime))
        {
            ClearEnemyReleaseFlight();
            return;
        }

        // 初段命中後の食い込み中は、重力・入力移動・踏み込みを適用しない。
        if (weakAttackHoldActive)
        {
            ClearEnemyReleaseFlight();
            playerRigidbody.linearVelocity = Vector3.zero;
            weakFollowVelocityApplied = false;
            if (chainsawAccelerator.isActiveAndEnabled)
            {
                chainsawAccelerator.Tick(deltaTime, chainsawDigging.IsDigging);
                if (chainsawAudioSource != null) chainsawAudioSource.pitch = chainsawAccelerator.CurrentPitch;
            }
            // 初回の本体同士の重なりを解消してから、弱攻撃の追従を処理する。
            if (weakAttackSeparationPending && !recoveredFromWall)
            {
                weakAttackSeparationPending = false;
                SeparateWeakAttackBodies();
            }
            chainsawDigging.Tick(deltaTime, facingDirection);
            if (weakAttackHoldActive && !IsImpactFrameFrozen && !recoveredFromWall)
                FollowWeakAttackTarget(deltaTime);
            return;
        }

        // 実接触と補助判定で着地を確認し、空中ジャンプ回数を回復する。
        RefreshGroundRayState();
        TickWalkEffect(deltaTime);

        if (chainsawAccelerator.isActiveAndEnabled)
        {
            chainsawAccelerator.Tick(
                deltaTime,
                chainsawDigging.IsDigging
            );

            // 更新されたアクセル値に合わせてSEのピッチを変更する。
            if (chainsawAudioSource != null)
            {
                chainsawAudioSource.pitch = chainsawAccelerator.CurrentPitch;
            }
        }

        if (TickDiggingImpactStun(deltaTime))
        {
            ClearEnemyReleaseFlight();
            return;
        }

        // 敵反発の硬直中は、直前の物理速度を使って落下まで継続する。
        if (enemyReboundActive)
        {
            ApplyEnemyReboundVelocity(playerRigidbody.linearVelocity, deltaTime);
            return;
        }

        // 壁ジャンプ前の硬直中は操作による移動を停止する。
        if (TickWallJumpStun(deltaTime))
        {
            ClearEnemyReleaseFlight();
            return;
        }

        CheckDiggingImpactSettings();

        // 無効化・削除された壁の接触記録を更新する。
        playerMidCollider.RefreshContacts(ResolvedImpactTerrainLayers);

        // 前の物理ステップで検出した頭部の角接触を先に補正する。
        ApplyPendingCornerCorrection(deltaTime);

        if (TickWallTopClimb(deltaTime))
        {
            ClearEnemyReleaseFlight();
            return;
        }

        // 食い込み状態の更新前に、前回の移動で天井に触れたか確認する。
        if (TryBeginUpperSensorImpact())
        {
            ClearEnemyReleaseFlight();
            return;
        }

        // センサー更新が天井接続を解除する前に、直前の進行速度を保存する。
        RecordCeilingTravelImpact(lastDiggingPhysicsSurface == ChainsawSurface.Ceiling
            ? lastDiggingPhysicsVelocity : playerRigidbody.linearVelocity);
        ChainsawSurface previousSurface = chainsawDigging.Surface;
        Vector3 climbedWallNormal = chainsawDigging.SurfaceNormal;
        bool wasClimbingWall = previousSurface == ChainsawSurface.Wall && wallAscentImpactArmed;
        // 接触待ちの継続には、予約された押下ではなく現在の長押しを使う。
        bool heldDiggingReady = input.WedgieHeld && CanStartHeldDigging;
        float contactMoveSpeed = chainsawDigging.IsWaitingForTerrainReattach
            ? playerRigidbody.linearVelocity.x : currentSpeed * DiggingContactSpeedScale;

        Vector3 beforeDiggingTick = playerRigidbody.position;
        chainsawDigging.Tick(
            deltaTime,
            facingDirection,
            CanUseDiggingImpact
                ? Mathf.Max(0.01f, playerParameter.surfaceStickCollisionSpeed)
                : float.PositiveInfinity,
            contactMoveSpeed,
            ResolvedImpactTerrainLayers,
            heldDiggingReady
        );
        keepBufferedDiggingFacingUntilTick = false;

        // 食い込み開始時に座標を直接変えた場合は、同じステップで補正先を確認する。
        if (playerRigidbody.position != beforeDiggingTick && TryRecoverFromWallPenetration(out _))
            return;

        bool lostFloorDiggingSupport = previousSurface == ChainsawSurface.Floor &&
            chainsawDigging.Surface == ChainsawSurface.None;

        if (chainsawDigging.TryTakeEnemyRebound(out float reboundDirection))
        {
            BeginEnemyRebound(reboundDirection, deltaTime);
            return;
        }

        Vector3 enemyReleaseBoost = chainsawDigging.TryTakeEnemyDefeatJump()
            ? ReadEnemyReleaseBoost()
            : Vector3.zero;

        // 物理更新で壁食い込みが成立した場合も、Updateを待たずに回復する。
        RestoreAirJumpFromWallDigging();

        if (chainsawDigging.TryTakeWallBounce(out float bounceDirection))
        {
            knockbackVelocity = bounceDirection * playerParameter.wallKnockbackSpeed;
            knockbackHopPending = true;
        }

        // 敵などへの乗り移りを優先し、壁を失った物理更新も上端の検出に使う。
        if (wasClimbingWall &&
            (chainsawDigging.Surface == ChainsawSurface.Wall ||
             chainsawDigging.Surface == ChainsawSurface.None) &&
            TryBeginWallTopClimb(chainsawDigging.Surface == ChainsawSurface.Wall
                ? chainsawDigging.SurfaceNormal : climbedWallNormal) &&
            TickWallTopClimb(deltaTime))
        {
            ClearEnemyReleaseFlight();
            return;
        }

        // Update内で既に壁食い込みが成立していても、開始番号で取りこぼさず初期化する。
        bool enteredWall =
            chainsawDigging.Surface == ChainsawSurface.Wall &&
            (previousSurface != ChainsawSurface.Wall ||
             handledWallEntryVersion != chainsawDigging.WallEntryVersion);

        if (enteredWall)
        {
            handledWallEntryVersion = chainsawDigging.WallEntryVersion;
            // 床食い込みの移動速度は引き継がず、壁専用の速度計算へ切り替える。
            // 壁食い込み中も現在のアクセル値を使って壁登り速度を更新する。
            useDirectWallSpeed = true;
            wallTravelSpeed = CalculateDirectWallSpeed();
        }

        // 食い込み状態と押し戻しの予約が確定してから猶予を更新する。
        UpdateCoyoteTime();

        bool isKnockbackActive =
            knockbackVelocity != 0f || knockbackHopPending;
        bool isEnemyReleaseFlying = TryGetEnemyReleaseFlightSpeed(
            enemyReleaseBoost, deltaTime, isKnockbackActive, out Vector2 enemyReleaseFlightSpeed,
            out bool enemyReleaseReachedApex);

        // 飛び出しが成立した物理更新だけ、方向に共通のアニメーションを開始する。
        if (isEnemyReleaseFlying && enemyReleaseBoost.sqrMagnitude > 0f)
        {
            playerAnimator.PlayEnemyDiggingJump(false);
            playerSound?.PlayJump(inAir: false);
        }

        // 空中攻撃中は、直前までの移動処理で管理していた横速度を保持する。
        // Rigidbodyから速度を取り直さず、通常入力による加減速も行わない。
        bool preserveAirAttackMomentum =
            IsAttacking &&
            !IsGrounded() &&
            !chainsawDigging.IsDigging;

        if (!preserveAirAttackMomentum && !isEnemyReleaseFlying)
        {
            // 地上・非攻撃時・食い込み中は、既存の移動処理を行う。
            Move();
        }

        // 攻撃中の横移動倍率を取得する。食い込みと押し戻しは既存の速度を優先する。
        float attackMovementMultiplier =
            IsAttacking && !chainsawDigging.IsDigging && !isKnockbackActive
                ? Mathf.Clamp01(playerParameter.attackMoveSpeedMultiplier)
                : 1f;

        // 押し戻し中は、引き継いだ速度や移動入力より押し戻し速度を優先する。
        if (knockbackVelocity != 0f)
        {
            currentSpeed = knockbackVelocity;

            knockbackVelocity = Mathf.MoveTowards(
                knockbackVelocity,
                0f,
                playerParameter.wallKnockbackDeceleration * deltaTime
            );
        }

        // 保持中の横速度は変更せず、実際に適用する速度へ攻撃中の倍率を掛ける。
        // 空中攻撃でも元の速度を基準にするため、毎物理更新で倍率が累積しない。
        Vector3 velocity = playerRigidbody.linearVelocity;
        velocity.x = currentSpeed * attackMovementMultiplier;
        if (chainsawDigging.TryTakeDash(out float power))
        {
            currentSpeed += facingDirection * power;
            velocity.x = currentSpeed;
        }

        bool suppressGravity = chainsawDigging.SuppressGravity;

        if (suppressGravity)
        {
            ResetCeilingFallGrace(false);
            ascentStartSpeed = 0f;
            fallElapsedTime = 0f;

            float travelScale = DiggingContactSpeedScale;
            switch (chainsawDigging.Surface)
            {
                case ChainsawSurface.Wall:
                    {
                        // 直接開始した壁登りだけ、現在の回転速度を毎物理更新で反映する。
                        if (useDirectWallSpeed)
                        {
                            wallTravelSpeed = CalculateDirectWallSpeed();
                        }

                        currentSpeed = 0f;
                        Vector3 normal = chainsawDigging.SurfaceNormal;
                        Vector3 tangent = new Vector3(normal.y, -normal.x, 0f).normalized;
                        if (tangent.y < 0f) tangent = -tangent;
                        Vector3 wallVelocity = tangent * (wallTravelSpeed * travelScale);
                        if (!chainsawDigging.TryGetWallTipFollowVelocity(wallVelocity, deltaTime, out velocity))
                            velocity = wallVelocity - normal * playerParameter.surfaceStickSpeed;
                        break;
                    }

                case ChainsawSurface.Ceiling:
                    {
                        // 天井は本体幅の支持判定と距離補正を使い、斜面や凸の継ぎ目で落下しないよう追従する。
                        if (!chainsawDigging.TryGetCeilingFollowVelocity(currentSpeed * travelScale,
                            playerParameter.surfaceStickSpeed, deltaTime, out velocity))
                        {
                            // 実際に天井が終わった場合は、空中に固定せず通常の落下へ戻す。
                            chainsawDigging.HandleTerrainContactLost(facingDirection, heldDiggingReady);
                            suppressGravity = false;
                            velocity = playerRigidbody.linearVelocity;
                            velocity.x = currentSpeed;
                        }
                        break;
                    }

                case ChainsawSurface.Floor:
                    {
                        // 次の本体位置を支える床へ追従し、坂の頂点でも上向き速度を持ち越さない。
                        if (chainsawDigging.TryGetFloorFollowVelocity(currentSpeed * travelScale,
                            deltaTime, out velocity))
                        {
                            jumpsUsed = 0;
                            RememberUphillDiggingSlope(chainsawDigging.SurfaceNormal, velocity.x);
                        }
                        else
                        {
                            // 本当に床が途切れた場合は、空中で固定せず通常の落下へ戻す。
                            lostFloorDiggingSupport = true;
                            chainsawDigging.HandleTerrainContactLost(facingDirection, heldDiggingReady);
                            suppressGravity = false;
                            velocity = playerRigidbody.linearVelocity;
                            velocity.x = currentSpeed;
                        }
                        break;
                    }

                case ChainsawSurface.Enemy:
                    {
                        currentSpeed = 0f;
                        velocity.x = 0f;
                        velocity.y = 0f;
                        break;
                    }
            }
        }

        // 食い込み解除時の慣性はジャンプ・重力の前に合成する。
        bool startsAlongReleaseSlope = ApplyDiggingReleaseMomentum(ref velocity, deltaTime, isKnockbackActive,
            lostFloorDiggingSupport);
        if (chainsawDigging.Surface != ChainsawSurface.Floor)
            lastUphillDiggingSlopeGradient = 0f;

        if (jumpPending)
        {
            ResetCeilingFallGrace(true);
            jumpPending = false;
            traceJumpLaunch = logJumpDiagnostics;
            // 力積を質量で割って初速へ加える。後続の速度代入で消えないよう直接合成する。
            float impulse = pendingJumpCount > 1
                ? playerParameter.airJumpLaunchImpulse : playerParameter.jumpLaunchImpulse;
            pendingJumpPower += Mathf.Max(0f, impulse) / Mathf.Max(0.0001f, playerRigidbody.mass);
            velocity.y = pendingJumpPower;
            jumpCeilingGraceEligible = velocity.y > 0f;
            playerSound?.PlayJump(inAir: pendingJumpCount > 1);
            variableJumpActive = true;
            jumpReleased = false;
            jumpHoldElapsed = 0f;
            jumpsUsed = pendingJumpCount;
            ClearJumpGroundState();

            ascentStartSpeed = Mathf.Max(pendingJumpPower, 0f);
            fallElapsedTime = 0f;
            ignoreGroundUntil = Time.time + playerParameter.launchGroundIgnoreSeconds;
        }

        if (knockbackHopPending)
        {
            ResetCeilingFallGrace(false);
            knockbackHopPending = false;
            variableJumpActive = false;

            velocity.y = playerParameter.wallKnockbackUpwardForce;
            ascentStartSpeed = playerParameter.wallKnockbackUpwardForce;
            fallElapsedTime = 0f;
            ignoreGroundUntil = Time.time + playerParameter.launchGroundIgnoreSeconds;
        }

        // 上向きの離脱は横方向と同じ速度曲線で進め、頂点から通常の落下へつなぐ。
        bool isEnemyReleaseAscending = isEnemyReleaseFlying && enemyReleaseFlightSpeed.y > 0f;
        if (isEnemyReleaseAscending)
            velocity.y = enemyReleaseFlightSpeed.y;
        else if (isEnemyReleaseFlying && enemyReleaseBoost.sqrMagnitude > 0f)
            velocity.y = enemyReleaseBoost.y;
        else if (enemyReleaseReachedApex)
            velocity.y = Mathf.Min(velocity.y, 0f);

        // 落下時はプレイヤー共通の重力と速度上限を1回だけ適用する。
        // 坂から離れる最初のステップは初速の角度を保ち、重力は次のステップから適用する。
        if (!suppressGravity && !isEnemyReleaseAscending && !startsAlongReleaseSlope)
        {
            ApplyJumpGravity(ref velocity, deltaTime);
        }

        // 踏み込みは通常移動とは別に、同じ攻撃中の倍率を掛けて加算する。
        if (isKnockbackActive ||
            isAirAttackCombo ||
            chainsawDigging.IsDigging)
        {
            ClearAttackMovement();
        }
        else
        {
            velocity.x += TakeAttackMoveSpeed(deltaTime);
        }

        // 壁ジャンプの初速は通常移動・食い込み速度の計算後に上書きする。
        if (wallJumpLaunchPending)
        {
            ResetCeilingFallGrace(true);
            // 壁ジャンプも天井猶予の対象とし、通常ジャンプの長押し調整は有効にしない。
            jumpCeilingGraceEligible = pendingWallJumpVelocity.y > 0f;
            wallJumpLaunchPending = false;
            variableJumpActive = false;
            jumpPending = false;
            velocity.x = pendingWallJumpVelocity.x;
            velocity.y = pendingWallJumpVelocity.y;
            playerSound?.PlayWallKick();
            wallJumpHorizontalVelocity = velocity.x;
            wallJumpDirectionHoldRemaining = playerParameter.surfaceStickJumpNoOverrideTime;
            ClearJumpGroundState();
            currentSpeed = velocity.x;
            ascentStartSpeed = Mathf.Max(velocity.y, 0f);
            fallElapsedTime = 0f;
            ignoreGroundUntil = Time.time + playerParameter.launchGroundIgnoreSeconds;
        }
        else if (wallJumpDirectionHoldRemaining > 0f)
        {
            // 壁から離れる初速を維持し、通常移動による即時上書きを防止する。
            velocity.x = wallJumpHorizontalVelocity;
            currentSpeed = velocity.x;
            wallJumpDirectionHoldRemaining = Mathf.Max(
                0f, wallJumpDirectionHoldRemaining - deltaTime);
        }

        // 角に接触して横補正したときだけ、上向きのジャンプも加える。
        // 速度決定の最後で適用し、重力計算や食い込み速度で上書きされないようにする。
        if (ceilingCornerJumpPending)
        {
            ResetCeilingFallGrace(false);
            ceilingCornerJumpPending = false;
            velocity.y = Mathf.Max(velocity.y, playerParameter.cornerJumpForce);
            ascentStartSpeed = Mathf.Max(ascentStartSpeed, velocity.y);
            fallElapsedTime = 0f;
            ignoreGroundUntil = Time.time + playerParameter.launchGroundIgnoreSeconds;
        }

        // 天井離脱中は角補正による上向き速度を上書きし、通常の落下へつなぐ。
        ApplyCeilingJumpRelease(ref velocity, deltaTime);

        if (isEnemyReleaseFlying)
        {
            velocity.x = ResolveEnemyReleaseHorizontalSpeed(enemyReleaseFlightSpeed.x, deltaTime);
            // 飛び出しの終了後も、直前の横速度から通常移動を続ける。
            currentSpeed = velocity.x;
        }
        else if (!startsAlongReleaseSlope)
        {
            // 先読みの接地だけでは、空中に残っている坂の慣性を通常の斜面歩行で上書きしない。
            bool carryingSlopeMomentumInAir = diggingReleaseSlopeGradient != 0f &&
                diggingReleaseVelocity.y != 0f && !HasJumpGroundSupport();
            if (!carryingSlopeMomentumInAir && !ceilingFallGraceActive)
                ApplyGroundSlopeMovement(ref velocity, deltaTime, isKnockbackActive);
        }

        // 敵への食い込み中だけ、開始時の位置差を維持する速度で追従する。
        // 最後に適用し、通常移動や残っていた移動予約による上書きを防ぐ。
        // Transformを直接移動せず、既存のRigidbodyと物理衝突を使用する。
        if (deltaTime > 0f &&
            chainsawDigging.TryGetEnemyFollowPosition(out Vector3 enemyFollowPosition))
        {
            velocity = (enemyFollowPosition - playerRigidbody.position) / deltaTime;
            currentSpeed = 0f;
        }

        velocity.z = 0f;
        // 復帰した直後は、入力や食い込みで壁へ戻る成分だけを止める。
        bool blockedByRecovery = recoveredFromWall && LimitMovementAfterWallRecovery(ref velocity, wallRecovery);
        // 床の食い込みから続く移動を記録する。
        UpdateFloorTravelImpact(velocity);
        // 物理衝突によって速度が0になる前の移動速度。
        RecordCeilingTravelImpact(velocity);
        lastDiggingPhysicsVelocity = velocity;
        lastDiggingPhysicsSurface = chainsawDigging.Surface;

        // 壁登りによる上昇を記録する。
        if (lastDiggingPhysicsSurface == ChainsawSurface.Wall &&
            velocity.y > 0f)
        {
            wallAscentImpactArmed = true;
        }
        else if (
            velocity.y <= 0f ||
            lastDiggingPhysicsSurface != ChainsawSurface.None)
        {
            // 下降開始、または別の面への食い込みで解除する。
            wallAscentImpactArmed = false;
        }

        // SurfaceがNoneでも上昇中なら、直前の壁登りの記録を維持する。
        debugCurrentSpeed = velocity.x;

        // 硬直・シェイクの判定には制限前の速度を残す。
        // Rigidbodyへ渡す実際の移動速度だけを、最後に制限する。
        debugVelocityBeforeWall = velocity;
        debugWallBlocked = ApplyWallMovementBlock(ref velocity) || blockedByRecovery;
        if (isEnemyReleaseFlying)
        {
            if (debugWallBlocked && enemyReleaseFlightSpeed.x != 0f && velocity.x == 0f)
                enemyReleaseFlightSegmentSpeed.x = 0f;

            // 物理衝突でどの成分を止めるかを、実際に適用した速度から判断する。
            enemyReleaseFlightLastVelocity = velocity;
        }
        debugVelocityAfterWall = velocity;
        if (traceJumpLaunch)
        {
            traceJumpLaunch = false;
            Debug.Log($"[JumpTrace] 物理反映 frame={Time.frameCount} fixed={Time.fixedTime:F3} " +
                $"回数={jumpsUsed} 設定初速={pendingJumpPower:F3} 最終速度={velocity}", this);
        }
        // 物理ソルバーが衝突で上昇速度を止める前に、今回の最終速度を保存する。
        ceilingGraceApproachSpeed = jumpCeilingGraceEligible ? Mathf.Max(0f, velocity.y) : 0f;
        playerRigidbody.linearVelocity = velocity;
        // 高速で移動した次の物理更新でも、直前の位置を復帰候補として使えるようにする。
        wallRecoveryStepDistance = velocity.magnitude * deltaTime;
        RecordWallClimbMotion(velocity);

        float animationSpeed = isEnemyReleaseFlying ? velocity.x : currentSpeed;
        playerAnimator.SetSpeed(knockbackVelocity != 0f ? 0f : animationSpeed);

        // 最終移動量で敵への接触攻撃を照会する。貫通中もTrigger通知に依存しない。
        // 命中先から被弾などが再入しても、ここより後で速度を上書きしない。
        chainsawDigging.HitMovementEnemies(velocity * deltaTime);
    }

    // 次の物理更新で比較するため、壁登りの開始番号・位置・最終指示速度を保存する。
    private void RecordWallClimbMotion(Vector3 velocity)
    {
        wallMotionSamplePending =
            logWallStallDiagnostics && chainsawDigging.Surface == ChainsawSurface.Wall;
        if (!wallMotionSamplePending) return;

        wallMotionSampleVersion = chainsawDigging.WallEntryVersion;
        wallMotionSamplePosition = playerRigidbody.position;
        wallMotionRequestedVelocity = velocity;
    }

    // 上昇停止が続いた場合だけ診断を出す。速度や位置、衝突判定は変更しない。
    private void CheckWallClimbProgress(float deltaTime)
    {
        bool canCompare =
            logWallStallDiagnostics && wallMotionSamplePending && deltaTime > 0f &&
            chainsawDigging != null && chainsawDigging.Surface == ChainsawSurface.Wall &&
            wallMotionSampleVersion == chainsawDigging.WallEntryVersion &&
            !IsDamageStunned && !IsImpactStunned && wallJumpStunRemaining <= 0f;
        wallMotionSamplePending = false;
        if (!canCompare)
        {
            wallStallElapsed = 0f;
            wallStallReported = false;
            return;
        }

        float measuredSpeed =
            (playerRigidbody.position.y - wallMotionSamplePosition.y) / deltaTime;
        float requestedSpeed = wallMotionRequestedVelocity.y;
        bool hasUpwardCommand = requestedSpeed > WALL_SPEED_EPSILON;
        bool hasProgress = hasUpwardCommand &&
            measuredSpeed >= requestedSpeed * playerParameter.wallProgressRatio;
        if (hasProgress)
        {
            wallStallElapsed = 0f;
            wallStallReported = false;
            return;
        }

        wallStallElapsed += deltaTime;
        if (wallStallReported || wallStallElapsed < playerParameter.wallStallSeconds) return;
        wallStallReported = true;

        string reason = hasUpwardCommand
            ? "上昇指示あり・実移動不足（衝突、摩擦、固定設定、別処理の上書きを確認）"
            : "上昇指示なし（速度設定、引き継ぎ、面の法線を確認）";
        Debug.LogWarning(
            $"[壁登り停止] {reason}\n" +
            $"壁速度={wallTravelSpeed:F4} 通常速度方式={useDirectWallSpeed} " +
            $"指示速度={wallMotionRequestedVelocity.ToString("F4")} " +
            $"実測上下速度={measuredSpeed:F4} " +
            $"物理速度={playerRigidbody.linearVelocity.ToString("F4")} " +
            $"法線={chainsawDigging.SurfaceNormal.ToString("F4")} " +
            $"固定={playerRigidbody.constraints}", this);
    }

    // 攻撃の入力が受理されるフレームから、攻撃終了・中断までスーパーアーマーを有効にする。
    private bool HasAttackSuperArmor =>
        IsAttacking ||
        (input != null && input.SlashInput && Time.timeScale > 0f &&
         !IsDamageStunned && !IsImpactStunned && wallJumpStunRemaining <= 0f &&
         (!enemyReboundActive || Time.time >= enemyReboundUnlockTime));

    private bool CanStartGroundHurt()
    {
        if (HasAttackSuperArmor || chainsawDigging == null || chainsawDigging.IsRequested ||
            chainsawDigging.IsDigging || !HasJumpGroundSupport() || Time.time < ignoreGroundUntil ||
            jumpPending || wallJumpLaunchPending || wallJumpStunRemaining > 0f ||
            wallJumpDirectionHoldRemaining > 0f || wallTopTimeRemaining > 0f ||
            ceilingCornerJumpPending || ceilingJumpLaunchPending || ceilingJumpReleaseRemaining > 0f ||
            enemyReleaseFlightActive || enemyReboundActive || knockbackHopPending ||
            knockbackVelocity != 0f || IsImpactStunned || IsDamageStunned)
            return false;

        if (movementEffectAnimator == null || !movementEffectAnimator.isActiveAndEnabled ||
            movementEffectAnimator.runtimeAnimatorController == null || movementEffectAnimator.layerCount == 0)
            return false;

        // 待機と歩行の間のブレンドは許可し、着地や他の行動への出入りは対象外にする。
        return IsGroundHurtState(movementEffectAnimator.GetCurrentAnimatorStateInfo(0)) &&
            (!movementEffectAnimator.IsInTransition(0) ||
             IsGroundHurtState(movementEffectAnimator.GetNextAnimatorStateInfo(0)));
    }

    private bool IsGroundHurtState(AnimatorStateInfo state)
    {
        if (groundHurtStates == null) return false;
        foreach (string path in groundHurtStates)
            if (!string.IsNullOrEmpty(path) && state.fullPathHash == Animator.StringToHash(path))
                return true;

        return false;
    }

    // 通常敵の被弾は、従来どおり待機・歩行中だけやられへ移る。
    public void BeginDamageStun(float duration)
    {
        BeginDamageStunInternal(duration, 0f);
    }

    // 実際にダメージを受けたボス攻撃専用。指定された強さを横方向の初速にする。
    public void BeginBossDamageKnockback(float duration, float horizontalVelocity)
    {
        if (float.IsNaN(horizontalVelocity) || float.IsInfinity(horizontalVelocity))
            return;

        BeginDamageStunInternal(duration, horizontalVelocity);
    }

    private void BeginDamageStunInternal(float duration, float horizontalVelocity)
    {
        bool hasBossKnockback = horizontalVelocity != 0f;
        // ノックバック値が0のボス攻撃と通常敵の被弾条件は変更しない。
        // 正の値を持つボス攻撃だけ、空中・食い込み・攻撃中の実被弾でも押し戻す。
        if (!isActiveAndEnabled || playerRigidbody == null || playerAnimator == null ||
            (!hasBossKnockback && !CanStartGroundHurt()) ||
            (hasBossKnockback && playerRigidbody.isKinematic))
            return;
        if (IsImpactFrameFrozen)
        {
            impactFramePendingHurt = Mathf.Max(impactFramePendingHurt, Mathf.Max(0.01f, duration));
            if (hasBossKnockback) impactFramePendingKnockbackX = horizontalVelocity;
            return;
        }

        ClearEnemyReleaseFlight();
        ClearCeilingJumpRelease();
        ResetCeilingTravelImpact();
        ClearDiggingReleaseMomentum();
        impactBufferedAction = ImpactBufferedAction.None;

        enemyReboundActive = false;
        enemyReboundInputPending = false;
        ClearWallTopClimb();
        ResetCeilingFallGrace(false);
        RestoreImpactConstraints();
        impactStunRemaining = 0f;
        impactBounceDirection = 0f;
        wallJumpStunRemaining = 0f;
        wallJumpDirectionHoldRemaining = 0f;
        wallJumpLaunchPending = false;
        pendingWallJumpVelocity = Vector3.zero;
        wallJumpHorizontalVelocity = 0f;
        jumpPending = false;
        pendingJumpPower = 0f;
        pendingJumpCount = 0;
        knockbackVelocity = 0f;
        knockbackHopPending = false;
        pendingCornerCorrection = Vector3.zero;
        ceilingCornerJumpPending = false;
        ceilingCornerGraceUntil = 0f;
        currentSpeed = 0f;
        wallTravelSpeed = 0f;
        useDirectWallSpeed = false;
        ascentStartSpeed = 0f;
        fallElapsedTime = 0f;
        lastGroundedTime = float.NegativeInfinity;
        ResetFloorTravelImpact();
        wallAscentImpactArmed = false;
        lastDiggingPhysicsVelocity = Vector3.zero;
        lastDiggingPhysicsSurface = ChainsawSurface.None;

        CancelAttack();
        if (chainsawDigging != null)
        {
            chainsawDigging.Cancel(true);
            chainsawDigging.TryTakeWallBounce(out _);
        }

        // 空中でも停止し続けないよう、下向きの速度は保持する。
        if (!playerRigidbody.isKinematic)
        {
            playerRigidbody.linearVelocity = new Vector3(
                0f, Mathf.Min(0f, playerRigidbody.linearVelocity.y), 0f);
        }
        damageStunRemaining = Mathf.Max(0.01f, duration);
        damageKnockbackVelocityX = horizontalVelocity;
        if (hasBossKnockback)
        {
            // 空中で被弾した場合も既存の重力で落下させ、ジャンプの上昇補助を持ち越さない。
            variableJumpActive = false;
            jumpCeilingGraceEligible = false;
        }
        ClearDiggingReleaseMomentum();
        if (input != null) input.ResetInput();
        playerAnimator.PlayHurt();
    }

    // 食い込みを離れた物理ステップで、敵から離れる方向へ跳ね返りの初速を適用する。
    private void BeginEnemyRebound(float direction, float deltaTime)
    {
        ClearEnemyReleaseFlight();
        ClearDiggingReleaseMomentum();
        ClearCeilingJumpRelease();
        ResetCeilingFallGrace(false);
        ResetCeilingTravelImpact();
        ResetFloorTravelImpact();
        wallAscentImpactArmed = false;
        pendingCornerCorrection = Vector3.zero;
        ceilingCornerJumpPending = false;
        jumpPending = false;
        variableJumpActive = false;
        knockbackVelocity = 0f;
        knockbackHopPending = false;
        chainsawDigging.TryTakeWallBounce(out _);

        enemyReboundActive = true;
        enemyReboundInputPending = input.WedgieHeld;
        enemyReboundBufferedMove = enemyReboundInputPending ? ReadHorizontalMoveInput() : 0f;
        enemyReboundUnlockTime = Time.fixedTime + chainsawDigging.EnemyReboundStunSeconds;

        Vector3 launchVelocity = new Vector3(
            direction * chainsawDigging.EnemyReboundKnockbackSpeed,
            chainsawDigging.EnemyReboundUpwardSpeed,
            0f);
        ascentStartSpeed = launchVelocity.y;
        fallElapsedTime = 0f;
        if (launchVelocity.y > 0f)
        {
            ClearJumpGroundState();
            ignoreGroundUntil = Time.time + playerParameter.launchGroundIgnoreSeconds;
        }

        playerAnimator.PlayEnemyRebound();
        ApplyEnemyReboundVelocity(launchVelocity, deltaTime);
    }

    // 跳ね返り中は通常の重力を使い、減衰・衝突後の実速度を次の物理更新まで引き継ぐ。
    private void ApplyEnemyReboundVelocity(Vector3 velocity, float deltaTime)
    {
        ApplyJumpGravity(ref velocity, deltaTime);
        velocity.z = 0f;
        playerRigidbody.linearVelocity = velocity;
        currentSpeed = velocity.x;
        lastDiggingPhysicsVelocity = velocity;
        lastDiggingPhysicsSurface = ChainsawSurface.None;
        debugCurrentSpeed = velocity.x;
        debugVelocityBeforeWall = velocity;
        debugVelocityAfterWall = velocity;
        debugWallBlocked = false;
        playerAnimator.SetSpeed(0f);
    }

    // 硬直中の落下・ボスからの押し戻しと残り時間を更新する。
    private bool TickDamageStun(float deltaTime)
    {
        if (!IsDamageStunned) return false;

        RefreshGroundRayState();
        currentSpeed = 0f;
        Vector3 velocity = playerRigidbody.linearVelocity;
        velocity.x = damageKnockbackVelocityX;
        velocity.z = 0f;

        if (damageKnockbackVelocityX != 0f)
        {
            // 次の物理ステップに移動する範囲を本体形状で確認する。
            // 壁や障害物の中へ押し込まず、遮られた押し戻しは再適用しない。
            float distance = Mathf.Abs(velocity.x) * deltaTime;
            Vector3 direction = Vector3.right * Mathf.Sign(velocity.x);
            if (!CanSweepPlayerBody(direction, distance))
            {
                velocity.x = 0f;
                damageKnockbackVelocityX = 0f;
            }
            else
            {
                // ボスの指定値を初速とし、既存の被弾硬直時間を使って0まで減衰する。
                float remainingRatio = Mathf.Clamp01(
                    (damageStunRemaining - deltaTime) / damageStunRemaining);
                damageKnockbackVelocityX *= remainingRatio;
            }
        }

        ApplyJumpGravity(ref velocity, deltaTime);
        playerRigidbody.linearVelocity = velocity;
        playerAnimator.SetSpeed(0f);
        if (input != null) input.ResetInput();

        damageStunRemaining = Mathf.Max(0f, damageStunRemaining - deltaTime);
        if (damageStunRemaining <= 0f)
        {
            damageKnockbackVelocityX = 0f;
            playerAnimator.EndHurt(true);
        }
        return true;
    }

    // 死亡・復活・無効化時に硬直を解除し、必要な場合だけ待機へ戻す。
    public void CancelDamageStun(bool returnToIdle)
    {
        if (damageKnockbackVelocityX != 0f && playerRigidbody != null && !playerRigidbody.isKinematic)
        {
            Vector3 velocity = playerRigidbody.linearVelocity;
            velocity.x = 0f;
            playerRigidbody.linearVelocity = velocity;
        }
        damageKnockbackVelocityX = 0f;
        impactFramePendingKnockbackX = 0f;
        impactFramePendingHurt = 0f;
        damageStunRemaining = 0f;
        if (playerAnimator != null) playerAnimator.EndHurt(returnToIdle);
    }

    // 壁に連続した歩行面と、その奥にプレイヤーが乗れる位置を見つける。
    private bool TryBeginWallTopClimb(Vector3 wallNormal)
    {
        if (playerParameter.wallTopMaxRise <= 0f || Mathf.Abs(wallNormal.x) < 0.5f || IsAttacking || jumpPending ||
            wallJumpLaunchPending || wallJumpDirectionHoldRemaining > 0f ||
            knockbackHopPending || knockbackVelocity != 0f ||
            ceilingCornerJumpPending || ceilingJumpLaunchPending || ceilingJumpReleaseRemaining > 0f ||
            !TryGetPlayerBodyBounds(out Bounds body))
        {
            return false;
        }

        float direction = -Mathf.Sign(wallNormal.x);
        float feetY = body.min.y;
        float probeY = feetY + playerParameter.wallTopMaxRise + playerParameter.wallTopClearance;
        int layers = chainsawDigging.TerrainLayerMask;
        if (!TryFindWallTopEdge(body, wallNormal, direction, probeY, layers, out RaycastHit lip,
                out float edgeX))
        {
            return false;
        }

        float landingX = edgeX + direction * (body.extents.x + playerParameter.wallTopClearance);
        if (!TryFindWallTopFloor(landingX, probeY, body.center.z, layers, out RaycastHit landing))
            return false;

        // 本体の最下部を上面より高くしてから、壁の奥へ移動する。
        float rise = Mathf.Max(0f, Mathf.Max(lip.point.y, landing.point.y) +
            playerParameter.wallTopClearance - feetY);
        if (rise > 0f && !CanMoveOverWallTop(Vector3.up, rise))
            return false;

        // 上昇後の横移動区間に天井や別の壁がある場合は、食い込み解除前に見送る。
        float shiftX = landingX - body.center.x;
        Vector3 upperCenter = body.center + new Vector3(shiftX * 0.5f, rise, 0f);
        Vector3 upperExtents = body.extents + Vector3.right * (Mathf.Abs(shiftX) * 0.5f);
        if (Physics.CheckBox(upperCenter, upperExtents, Quaternion.identity, layers,
                QueryTriggerInteraction.Ignore))
            return false;

        wallTopDestination = playerRigidbody.position + new Vector3(shiftX, rise, 0f);
        wallTopLandingSurface = landing.collider;
        // 補助で作る速度と区別するため、食い込みを解除する前の実際の上向き速度を保存する。
        wallTopUpwardMomentum = Mathf.Max(0f, playerRigidbody.linearVelocity.y);
        ascentStartSpeed = wallTopUpwardMomentum;
        fallElapsedTime = 0f;
        float travelDistance = Mathf.Abs(shiftX) + rise;
        // 物理更新とDamping分の余裕を確保し、妨げられた場合でも状態を残さない。
        wallTopTimeRemaining = travelDistance / Mathf.Max(0.1f, playerParameter.wallTopMoveSpeed) + 0.5f;

        // 自然に壁から離れた場合と同じく、長押しなら上端を越えた後の接触を待つ。
        if (chainsawDigging.IsDigging)
            chainsawDigging.HandleTerrainContactLost(facingDirection, input.WedgieHeld);
        // 通常の食い込み離脱慣性が、乗り越え後に再適用されないようにする。
        ClearDiggingReleaseMomentum();
        ResetCeilingFallGrace(false);
        wallAscentImpactArmed = false;
        lastDiggingPhysicsSurface = ChainsawSurface.None;
        lastDiggingPhysicsVelocity = Vector3.zero;
        playerMidCollider.ClearContacts();
        return true;
    }

    // 本体Rigidbodyが動かす物理Colliderから足元と横幅を求める。
    private bool TryGetPlayerBodyBounds(out Bounds bounds)
    {
        bounds = default;
        bool found = false;
        foreach (Collider bodyCollider in wallTopBodyColliders)
        {
            if (bodyCollider == null || !bodyCollider.enabled || bodyCollider.isTrigger ||
                !bodyCollider.gameObject.activeInHierarchy ||
                bodyCollider.attachedRigidbody != playerRigidbody)
            {
                continue;
            }

            if (!found) bounds = bodyCollider.bounds;
            else bounds.Encapsulate(bodyCollider.bounds);
            found = true;
        }
        return found;
    }

    // 上面のすぐ下に、食い込んでいた方向と同じ向きの壁面が続いていることを確認する。
    private bool TryFindWallTopEdge(Bounds body, Vector3 wallNormal, float direction, float probeY,
        int layers, out RaycastHit lip, out float edgeX)
    {
        edgeX = 0f;
        lip = default;
        Vector3 approach = Vector3.right * direction;
        for (int index = 0; index < playerParameter.wallTopProbeCount; index++)
        {
            float nearbyDistance = body.extents.x + playerParameter.wallTopClearance + index * playerParameter.wallTopProbeSpacing;
            float x = body.center.x + direction * nearbyDistance;
            if (!TryFindWallTopFloor(x, probeY, body.center.z, layers, out RaycastHit top))
                continue;

            // 上面だけに反応せず、その高さのすぐ下に実際の壁があることを調べる。
            Vector3 sideOrigin = new Vector3(body.center.x, top.point.y - playerParameter.wallTopClearance, body.center.z);
            if (!Physics.Raycast(sideOrigin, approach, out RaycastHit side, nearbyDistance, layers,
                    QueryTriggerInteraction.Ignore) ||
                side.normal.x * direction >= -0.5f || Vector3.Dot(side.normal, wallNormal) < 0.8f)
            {
                continue;
            }

            // 確定した壁面の直後に床があることを確認し、離れた別の足場を除外する。
            float lipX = side.point.x + direction * playerParameter.wallTopClearance;
            if (!TryFindWallTopFloor(lipX, probeY, body.center.z, layers, out lip) ||
                Mathf.Abs(lip.point.y - top.point.y) > playerParameter.wallTopProbeSpacing)
            {
                continue;
            }

            edgeX = side.point.x;
            return true;
        }
        return false;
    }

    // 足元より少し下まで照会し、既存の傾斜閾値を満たす地形だけを採用する。
    private bool TryFindWallTopFloor(float x, float y, float z, int layers, out RaycastHit floor)
    {
        return Physics.Raycast(new Vector3(x, y, z), Vector3.down, out floor,
                playerParameter.wallTopMaxRise + playerParameter.wallTopClearance * 2f, layers, QueryTriggerInteraction.Ignore) &&
            floor.normal.y >= GroundNormalThreshold &&
            floor.collider.attachedRigidbody != playerRigidbody;
    }

    // 壁の上を越えるときは、移動距離に乗り越え用の余裕を足して判定する。
    private bool CanMoveOverWallTop(Vector3 direction, float distance)
    {
        return CanSweepPlayerBody(direction, distance + playerParameter.wallTopStepMargin);
    }

    // 実際の本体形状で移動経路を調べ、移動方向を塞ぐ接触があれば停止する。
    private bool CanSweepPlayerBody(Vector3 direction, float distance)
    {
        foreach (RaycastHit hit in playerRigidbody.SweepTestAll(
            direction, distance, QueryTriggerInteraction.Ignore))
        {
            if (Vector3.Dot(direction, hit.normal) < -0.1f)
                return false;
        }
        return true;
    }

    // 上向きの勢いを保ちながら壁の上を越え、床の上で通常の重力と接地判定に戻す。
    private bool TickWallTopClimb(float deltaTime)
    {
        if (wallTopTimeRemaining <= 0f) return false;

        // 乗り越え中は通常の食い込み入力を止めているため、ボタンを離したときだけ待機を解除する。
        if (chainsawDigging.IsWaitingForTerrainReattach && !input.WedgieHeld)
            chainsawDigging.Cancel(false);

        wallTopTimeRemaining -= deltaTime;
        bool interrupted = IsAttacking || jumpPending || wallJumpLaunchPending ||
            knockbackHopPending || knockbackVelocity != 0f;
        if (interrupted || wallTopTimeRemaining <= 0f || wallTopLandingSurface == null ||
            !wallTopLandingSurface.enabled || !wallTopLandingSurface.gameObject.activeInHierarchy)
        {
            ClearWallTopClimb();
            return false;
        }

        Vector3 remaining = wallTopDestination - playerRigidbody.position;
        Vector3 physicsVelocity = playerRigidbody.linearVelocity;
        // 衝突や減衰で失った勢いを復元せず、補助で加えた分も持ち越さない。
        wallTopUpwardMomentum = Mathf.Min(wallTopUpwardMomentum, Mathf.Max(0f, physicsVelocity.y));

        if (remaining.y <= playerParameter.wallTopPositionTolerance &&
            Mathf.Abs(remaining.x) <= playerParameter.wallTopPositionTolerance)
        {
            // 床の上へ出たら実際の上昇分を残す。持ち上げ補助の速度だけを除く。
            if (physicsVelocity.y > wallTopUpwardMomentum)
            {
                physicsVelocity.y = wallTopUpwardMomentum;
                playerRigidbody.linearVelocity = physicsVelocity;
            }

            ClearWallTopClimb();
            return false;
        }

        float assistSpeed = Mathf.Max(0.1f, playerParameter.wallTopMoveSpeed);
        Vector3 velocity;
        if (remaining.y > playerParameter.wallTopPositionTolerance)
        {
            float liftSpeed = Mathf.Min(remaining.y / deltaTime, assistSpeed);
            velocity = Vector3.up * Mathf.Max(liftSpeed, wallTopUpwardMomentum);

            // 屋根などに当たる場合は、床を越えるのに必要な高さにだけ進める。
            if (!CanMoveOverWallTop(velocity.normalized, velocity.magnitude * deltaTime))
                velocity.y = Mathf.Min(velocity.y, remaining.y / deltaTime);
        }
        else
        {
            float moveSpeed = Mathf.Min(Mathf.Abs(remaining.x) / deltaTime, assistSpeed);
            velocity = new Vector3(Mathf.Sign(remaining.x) * moveSpeed, wallTopUpwardMomentum, 0f);

            if (velocity.y > 0f)
            {
                ApplyJumpGravity(ref velocity, deltaTime);
                velocity.y = Mathf.Max(0f, velocity.y);
            }

            // 上昇が塞がれていても、横に通れるなら床の上まで進む。
            if (velocity.y > 0f && !CanMoveOverWallTop(velocity.normalized, velocity.magnitude * deltaTime))
                velocity.y = 0f;

            wallTopUpwardMomentum = velocity.y;
        }

        if (!CanMoveOverWallTop(velocity.normalized, velocity.magnitude * deltaTime))
        {
            ClearWallTopClimb();
            return false;
        }

        currentSpeed = 0f;
        playerRigidbody.linearVelocity = velocity;
        playerAnimator.SetSpeed(0f);
        return true;
    }

    // 乗り越え用の状態を解除する。Rigidbodyの速度は通常移動へ引き継ぐ。
    private void ClearWallTopClimb()
    {
        wallTopTimeRemaining = 0f;
        wallTopLandingSurface = null;
        wallTopUpwardMomentum = 0f;
    }

    // 壁への直接食い込み速度を、基本速度と現在の回転速度から計算する。
    private float CalculateDirectWallSpeed()
    {
        float rotationSpeed = chainsawAccelerator != null
            ? Mathf.Max(0f, chainsawAccelerator.CurrentSpeed)
            : 0f;

        return Mathf.Max(0f, playerParameter.wallClimbSpeed)
            + rotationSpeed / Mathf.Max(0.01f, playerParameter.directWallSpeedDivisor);
    }

    // 設定アセットの移動速度と加減速を使い、現在速度を更新する。
    void Move()
    {
        // 敵への食い込み中は移動入力で加速せず、敵への追従処理だけで移動する。
        if (chainsawDigging.Surface == ChainsawSurface.Enemy)
        {
            currentSpeed = 0f;
            debugRotationSpeed = chainsawAccelerator.CurrentSpeed;
            debugSpeedBonus = 0f;
            debugTargetSpeed = 0f;
            return;
        }

        bool isAutoMoving =
            chainsawDigging.Surface == ChainsawSurface.Floor ||
            chainsawDigging.Surface == ChainsawSurface.Ceiling;

        // ワールドX方向の入力から目標速度を求める。自動移動中は従来の速度を使う。
        float moveInput = isAutoMoving ? facingDirection : ReadHorizontalMoveInput();
        float speedBonus = chainsawDigging.MoveSpeedBonus;
        float maximumMoveSpeed = playerParameter.moveSpeed + speedBonus;
        float targetSpeed = isAutoMoving
            ? moveInput * maximumMoveSpeed
            : CalculateHorizontalTargetSpeed(moveInput, maximumMoveSpeed);

        // 横を塞ぐ先端へは加速を開始しない。逆方向へ離れる入力はそのまま使う。
        if (CanUseStageSideWall())
        {
            if (IsStageSideBlocked(targetSpeed)) targetSpeed = 0f;
            if (IsStageSideBlocked(currentSpeed)) currentSpeed = 0f;
        }

        bool isReversing =
            (moveInput > 0f && currentSpeed < 0f) ||
            (moveInput < 0f && currentSpeed > 0f);

        if (isReversing)
        {
            currentSpeed = 0f;
        }

        float rate =
            Mathf.Abs(targetSpeed) > Mathf.Abs(currentSpeed)
                ? playerParameter.acceleration
                : playerParameter.deceleration;

        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            targetSpeed,
            rate * Time.fixedDeltaTime
        );

        debugRotationSpeed = chainsawAccelerator.CurrentSpeed;
        debugSpeedBonus = speedBonus;
        debugTargetSpeed = targetSpeed;
    }

    // デッドゾーンを取り除き、有効な横入力の強さを左右それぞれ0から最大までに換算する。
    private float ReadHorizontalMoveInput()
    {
        float moveInput = Mathf.Clamp(input.MoveInput, -1f, 1f);
        float deadZone = Mathf.Clamp01(playerParameter.moveDeadZone);
        float inputMagnitude = Mathf.Abs(moveInput);
        return inputMagnitude <= deadZone
            ? 0f
            : Mathf.Sign(moveInput) * Mathf.InverseLerp(deadZone, 1f, inputMagnitude);
    }

    // 入力があるときは最低速度から上限まで補間し、入力がないときは停止を目標にする。
    private float CalculateHorizontalTargetSpeed(float moveInput, float maximumSpeed)
    {
        if (moveInput == 0f) return 0f;

        maximumSpeed = Mathf.Max(0f, maximumSpeed);
        float minimumSpeed = Mathf.Clamp(playerParameter.minimumMoveSpeed, 0f, maximumSpeed);
        return Mathf.Sign(moveInput) * Mathf.Lerp(minimumSpeed, maximumSpeed, Mathf.Abs(moveInput));
    }

    // 壁ジャンプの硬直時間をFixedUpdateで進め、終了したらジャンプを予約する。
    private bool TickWallJumpStun(float deltaTime)
    {
        if (wallJumpStunRemaining <= 0f)
            return false;

        wallJumpStunRemaining = Mathf.Max(0f, wallJumpStunRemaining - deltaTime);
        playerRigidbody.linearVelocity = Vector3.zero;
        currentSpeed = 0f;
        input.ResetInput();
        playerAnimator.SetSpeed(0f);

        if (wallJumpStunRemaining <= 0f)
            wallJumpLaunchPending = true;

        // 硬直終了した同フレームも通常移動を行わず、次の物理更新で飛ぶ。
        return true;
    }

    // ジャンプ入力時の判定材料を記録する。ジャンプの許可条件や物理設定は変更しない。
    private void LogJumpDiagnostics(string phaseName, bool grounded, bool coyote)
    {
        if (!logJumpDiagnostics) return;
        string source = groundProbe != null ? groundProbe.Source : "Probeなし";
        bool support = groundProbe != null && groundProbe.HasJumpSupport;
        Debug.Log($"[JumpTrace] {phaseName} frame={Time.frameCount} fixed={Time.fixedTime:F3} " +
            $"接地={isGroundedByRay} 支持={support} 初段接地={grounded} 猶予={coyote} " +
            $"消費回数={jumpsUsed} 予約回数={pendingJumpCount} 予約={jumpPending} " +
            $"接地元={source} 速度={playerRigidbody.linearVelocity} " +
            $"法線={groundNormal} 接地無視残り={Mathf.Max(0f, ignoreGroundUntil - Time.time):F3}", this);
    }

    // 壁食い込み中は、離脱後に空中ジャンプを1回使える状態に揃える。
    // 壁を離れた後は回復しないため、空中ジャンプの連続使用は許可しない。
    private void RestoreAirJumpFromWallDigging()
    {
        if (chainsawDigging != null && chainsawDigging.isActiveAndEnabled &&
            chainsawDigging.Surface == ChainsawSurface.Wall)
            jumpsUsed = MaxJumpCount - 1;
    }

    // 横と上向きの飛び出しに共通の減衰をかけ、上昇区間を終えたフレームも返す。
    private bool TryGetEnemyReleaseFlightSpeed(
        Vector3 launchVelocity, float deltaTime, bool isKnockbackActive, out Vector2 speed,
        out bool reachedApex)
    {
        speed = Vector2.zero;
        reachedApex = false;
        if (chainsawDigging.Surface != ChainsawSurface.None ||
            IsAttacking || IsDamageStunned || IsImpactStunned || isKnockbackActive || jumpPending ||
            wallJumpLaunchPending || wallJumpDirectionHoldRemaining > 0f ||
            ceilingCornerJumpPending || ceilingJumpLaunchPending || ceilingJumpReleaseRemaining > 0f)
        {
            ClearEnemyReleaseFlight();
            return false;
        }

        if (launchVelocity.sqrMagnitude > 0f)
        {
            enemyReleaseFlightActive = true;
            enemyReleaseAirControlActive = false;
            enemyReleaseFlightSegmentSpeed = new Vector2(launchVelocity.x, Mathf.Max(0f, launchVelocity.y));
            enemyReleaseFlightSegmentStart = 0f;
            enemyReleaseFlightElapsed = 0f;
            variableJumpActive = false;
            ResetCeilingFallGrace(false);
            ClearDiggingReleaseMomentum();
            ascentStartSpeed = 0f;
            fallElapsedTime = 0f;
            if (launchVelocity.y > 0f)
            {
                ClearJumpGroundState();
                ignoreGroundUntil = Time.time + playerParameter.launchGroundIgnoreSeconds;
            }

            speed = enemyReleaseFlightSegmentSpeed;
        }
        else
        {
            if (!enemyReleaseFlightActive)
                return false;

            enemyReleaseFlightElapsed += deltaTime;
            float easeDuration = playerParameter.enemyReleaseEaseDuration;
            if (enemyReleaseFlightElapsed >= easeDuration)
            {
                reachedApex = enemyReleaseFlightSegmentSpeed.y > 0f;
                if (!enemyReleaseAirControlActive)
                {
                    // 減衰時間が極端に短いときも、余った初速を通常移動へ持ち越さない。
                    float targetSpeed = CalculateHorizontalTargetSpeed(ReadHorizontalMoveInput(), playerParameter.moveSpeed);
                    currentSpeed = Mathf.Clamp(currentSpeed,
                        Mathf.Min(0f, targetSpeed), Mathf.Max(0f, targetSpeed));
                }
                ClearEnemyReleaseFlight();
                return false;
            }

            // 衝突後も、離脱時に決まった終了時刻まで同じ曲線で減衰させる。
            float remaining = (easeDuration - enemyReleaseFlightElapsed) /
                (easeDuration - enemyReleaseFlightSegmentStart);
            speed = enemyReleaseFlightSegmentSpeed * (remaining * remaining);
        }

        return true;
    }

    // 飛び出しの初速を残し、減衰や衝突で横の勢いが落ちたら入力で加速する。
    private float ResolveEnemyReleaseHorizontalSpeed(float launchSpeed, float deltaTime)
    {
        if (enemyReleaseFlightElapsed <= 0f)
            return launchSpeed;

        float moveInput = ReadHorizontalMoveInput();
        float targetSpeed = CalculateHorizontalTargetSpeed(moveInput, playerParameter.moveSpeed);
        float moveSpeed = Mathf.Abs(targetSpeed);

        if (!enemyReleaseAirControlActive)
        {
            bool launchStillFaster = launchSpeed * moveInput > 0f && Mathf.Abs(launchSpeed) > moveSpeed;
            if (moveInput == 0f || launchStillFaster)
                return launchSpeed;

            // 一度入力に切り替えた後は、スティックを戻しても古い飛び出し速度に戻さない。
            enemyReleaseAirControlActive = true;
        }

        float speed = Mathf.Abs(currentSpeed);
        float rate = moveSpeed > speed ? playerParameter.acceleration : playerParameter.deceleration;
        if (currentSpeed * targetSpeed < 0f)
        {
            // 反対入力では速度を徐々に落とし、減速後に反対方向へ加速する。
            rate = Mathf.Max(rate, speed / Mathf.Max(0.001f, playerParameter.enemyReleaseTurnBrakeTime));
        }

        return Mathf.MoveTowards(currentSpeed, targetSpeed, rate * deltaTime);
    }

    // 接触面へ向かう成分だけを止め、面に沿う速度で残りの飛び出しを続ける。
    private void SlideEnemyReleaseFlightOnContact(Collision collision)
    {
        if (!enemyReleaseFlightActive)
            return;

        Vector3 velocity = enemyReleaseFlightLastVelocity;
        bool blocked = false;
        for (int i = 0; i < collision.contactCount; i++)
        {
            Vector3 normal = collision.GetContact(i).normal;
            normal.z = 0f;
            // 奥行き方向の接触は、プレイヤーの移動平面に影響させない。
            if (normal.sqrMagnitude <= 0.0001f)
                continue;

            normal.Normalize();
            float normalSpeed = Vector3.Dot(velocity, normal);
            if (normalSpeed < -0.001f)
            {
                velocity -= normal * normalSpeed;
                blocked = true;
            }
        }

        if (!blocked)
            return;

        // 面に沿った縦速度を次の通常重力の計算へ渡す。
        velocity.y = Mathf.Max(velocity.y, -playerParameter.maxFallSpeed);
        // 空中操作も壁に遮られた後の横速度から加速し直す。
        currentSpeed = velocity.x;
        Vector3 bodyVelocity = playerRigidbody.linearVelocity;
        bodyVelocity.y = velocity.y;
        playerRigidbody.linearVelocity = bodyVelocity;

        if (velocity.sqrMagnitude <= 0.0001f)
        {
            ClearEnemyReleaseFlight();
            return;
        }

        enemyReleaseFlightLastVelocity = velocity;
        enemyReleaseFlightSegmentSpeed.x = velocity.x;
        if (enemyReleaseFlightSegmentSpeed.y > 0f)
            enemyReleaseFlightSegmentSpeed.y = Mathf.Max(0f, velocity.y);
        enemyReleaseFlightSegmentStart = enemyReleaseFlightElapsed;
    }

    // 飛び出しと空中操作の状態を解除する。
    private void ClearEnemyReleaseFlight()
    {
        enemyReleaseFlightActive = false;
        enemyReleaseAirControlActive = false;
        enemyReleaseFlightSegmentSpeed = Vector2.zero;
        enemyReleaseFlightLastVelocity = Vector3.zero;
        enemyReleaseFlightSegmentStart = 0f;
        enemyReleaseFlightElapsed = 0f;
    }

    // 食い込み先を倒したときの離脱方向と初速を決める。
    private Vector3 ReadEnemyReleaseBoost()
    {
        float launchSpeed = Mathf.Max(0f, playerParameter.enemyDiggingJumpSpeed);
        Vector2 stick = ReadEnemyReleaseStickDirection();
        if (stick.sqrMagnitude > 0f)
            return stick * launchSpeed;

        return launchSpeed > 0f && TryGetEnemyDiggingJumpDirection(launchSpeed, stick, out Vector3 direction)
            ? direction * launchSpeed
            : Vector3.zero;
    }

    // Moveに割り当てられたスティックから、上下を含む入力方向を読み取る。
    private Vector2 ReadEnemyReleaseStickDirection()
    {
        InputAction moveAction = input.SharedInputActions?.FindAction("Player/Move");
        if (moveAction == null || !moveAction.enabled)
            return Vector2.zero;

        float deadZone = Mathf.Clamp01(playerParameter.moveDeadZone);
        float deadZoneSquared = deadZone * deadZone;
        StickControl activeStick = FindMoveStick(moveAction.activeControl);
        Vector2 direction = activeStick != null ? activeStick.ReadValue() : Vector2.zero;

        // Moveは横軸だけなので、真上・真下ではactiveControlがない場合もある。
        // Moveに割り当てられたスティックを調べ、親のスティックから上下も読み取る。
        if (direction.sqrMagnitude <= deadZoneSquared)
        {
            foreach (InputControl control in moveAction.controls)
            {
                StickControl stick = FindMoveStick(control);
                if (stick == null || stick == activeStick)
                    continue;

                Vector2 candidate = stick.ReadValue();
                if (candidate.sqrMagnitude > direction.sqrMagnitude)
                    direction = candidate;
            }
        }

        if (direction.sqrMagnitude <= deadZoneSquared)
            return Vector2.zero;

        return direction.normalized;
    }

    // 横軸や左右ボタンのバインドから、両軸を持つ親のスティックを取得する。
    private static StickControl FindMoveStick(InputControl control)
    {
        while (control != null)
        {
            if (control is StickControl stick)
                return stick;

            control = control.parent;
        }

        return null;
    }

    // ジャンプの候補を入力に近い順で調べ、地形に阻まれない方向を選ぶ。
    private bool TryGetEnemyDiggingJumpDirection(float launchSpeed, Vector2 stick, out Vector3 direction)
    {
        direction = Vector3.zero;
        int stageLayers = playerParameter.groundRayLayers.value | ResolvedImpactTerrainLayers |
            chainsawDigging.TerrainLayerMask;
        Collider probe = GetEnemyDiggingJumpProbe();
        if (probe == null || stageLayers == 0)
        {
            Debug.LogWarning("敵食い込みジャンプには有効な判定用Colliderとステージのレイヤー設定が必要です。", this);
            return false;
        }
        float facing = facingDirection < 0f ? -1f : 1f;
        float horizontal = stick.x == 0f ? facing : Mathf.Sign(stick.x);
        // 真上と斜め上45度の中間（22.5度）より真上側にある入力は、真上を優先する。
        bool preferUp = stick.y > 0f && Mathf.Abs(stick.x) <= stick.y * 0.41421356f;
        Vector3 diagonal = new Vector3(horizontal, 1f, 0f).normalized;
        Vector3 oppositeDiagonal = new Vector3(-horizontal, 1f, 0f).normalized;
        Vector3 first = preferUp ? Vector3.up : diagonal;
        Vector3 second = preferUp ? diagonal : Vector3.up;
        float checkDistance = Mathf.Max(playerParameter.enemyDiggingJumpProbeDistance,
            launchSpeed * Time.fixedDeltaTime);

        if (IsEnemyDiggingJumpPathClear(probe, first, checkDistance, stageLayers))
            direction = first;
        else if (IsEnemyDiggingJumpPathClear(probe, second, checkDistance, stageLayers))
            direction = second;
        else if (IsEnemyDiggingJumpPathClear(probe, oppositeDiagonal, checkDistance, stageLayers))
            direction = oppositeDiagonal;

        return direction.sqrMagnitude > 0f;
    }

    // 専用の判定が使えないときは、本体Rigidbodyの有効な物理Colliderから選ぶ。
    private Collider GetEnemyDiggingJumpProbe()
    {
        if (enemyDiggingJumpProbe != null && enemyDiggingJumpProbe.enabled &&
            enemyDiggingJumpProbe.gameObject.activeInHierarchy)
            return enemyDiggingJumpProbe;

        Collider bodyProbe = null;
        float tallest = 0f;
        foreach (Collider body in wallTopBodyColliders)
        {
            if (body == null || !body.enabled || body.isTrigger ||
                !body.gameObject.activeInHierarchy || body.attachedRigidbody != playerRigidbody ||
                !(body is BoxCollider || body is CapsuleCollider || body is SphereCollider))
                continue;

            float height = body.bounds.size.y;
            if (height > tallest)
            {
                bodyProbe = body;
                tallest = height;
            }
        }

        return bodyProbe;
    }

    // 判定用Colliderの幅で進路を検査し、接触中の面から離れる動きは許可する。
    private bool IsEnemyDiggingJumpPathClear(
        Collider probe, Vector3 direction, float distance, int stageLayers)
    {
        Transform probeTransform = probe.transform;
        Quaternion rotation = probeTransform.rotation;
        Bounds bounds = probe.bounds;
        Vector3 center = bounds.center;
        Vector3 halfSize = bounds.extents;
        Quaternion boxOrientation = Quaternion.identity;
        if (probe is BoxCollider box)
        {
            Vector3 scale = probeTransform.lossyScale;
            halfSize = Vector3.Scale(box.size,
                new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z))) * 0.5f;
            center = probeTransform.TransformPoint(box.center);
            boxOrientation = rotation;
        }

        foreach (RaycastHit hit in Physics.BoxCastAll(center, halfSize, direction, boxOrientation,
            distance, stageLayers, QueryTriggerInteraction.Ignore))
        {
            Collider stage = hit.collider;
            if (stage == null || stage.attachedRigidbody == playerRigidbody ||
                stage.transform.IsChildOf(transform))
                continue;

            if (hit.distance > 0f)
                return false;

            // 開始時に重なるBoxCastの法線は使わず、実際に重なりを解消する方向で判定する。
            if (Physics.ComputePenetration(probe, probeTransform.position, rotation,
                stage, stage.transform.position, stage.transform.rotation, out Vector3 separation, out _))
            {
                if (Vector3.Dot(direction, separation) < -0.001f)
                    return false;
            }
            // ちょうど触れていて押し分け方向が取れない場合は、進路側へ少し進めて重なりを確認する。
            else if (Physics.ComputePenetration(probe,
                probeTransform.position + direction * Mathf.Min(0.01f, distance), rotation,
                stage, stage.transform.position, stage.transform.rotation, out _, out _))
            {
                return false;
            }
        }

        return true;
    }

    // 壁ジャンプ、接地・猶予中の初段、二段目の順でジャンプを予約する。
    void Jump(bool wasDiggingEnemy)
    {
        // 天井から離れている最中に、再度上向きジャンプを予約しない。
        if (ceilingJumpLaunchPending || ceilingJumpReleaseRemaining > 0f) return;

        if (jumpPending)
        {
            return;
        }

        // 壁ジャンプ待機中は二重入力を受け付けない。
        if (wallJumpStunRemaining > 0f || wallJumpLaunchPending)
            return;

        // 食い込み解除前の状態と法線を保存する。
        ChainsawSurface surfaceBeforeJump = chainsawDigging.Surface;
        Vector3 wallNormal = chainsawDigging.SurfaceNormal;

        // 敵食い込みは、接続先の撃破を検出した物理更新でだけジャンプできる。
        if (wasDiggingEnemy || surfaceBeforeJump == ChainsawSurface.Enemy)
            return;

        // 天井食い込みは通常の上向き空中ジャンプへ入れず、下面から確実に離脱させる。
        if (surfaceBeforeJump == ChainsawSurface.Ceiling)
        {
            BeginCeilingJumpRelease();
            return;
        }

        bool wasDiggingFloor =
            surfaceBeforeJump == ChainsawSurface.Floor;

        bool wallJump = chainsawDigging.TryGetWallJump(out _);
        bool refreshedGround = false;
        if (!wallJump && chainsawDigging.HasBufferedWallJump)
        {
            // 離脱後は着地が優先。空中なら直前の壁で壁ジャンプを成立させる。
            RefreshGroundRayState();
            refreshedGround = true;
            if (!HasJumpGroundSupport())
                wallJump = chainsawDigging.TryTakeBufferedWallJump(out wallNormal);
        }

        // 食い込み中とホールド解除直後で、同じ壁ジャンプ速度と角度を使う。
        if (wallJump && Mathf.Abs(wallNormal.x) > 0.01f)
        {
            ResetCeilingFallGrace(false);
            // 壁から飛び出した後に、壁登りの天井硬直でジャンプの上昇を消さない。
            wallAscentImpactArmed = false;
            pendingCornerCorrection = Vector3.zero;
            ceilingCornerJumpPending = false;
            ceilingCornerGraceUntil = 0f;
            float horizontalDirection = Mathf.Sign(wallNormal.x);
            float angleRadians = playerParameter.surfaceStickJumpAngle * Mathf.Deg2Rad;
            pendingWallJumpVelocity = new Vector3(
                horizontalDirection * Mathf.Cos(angleRadians) * playerParameter.surfaceStickJumpForce,
                Mathf.Sin(angleRadians) * playerParameter.surfaceStickJumpForce,
                0f);

            chainsawDigging.Cancel(true);
            // 食い込み解除後、壁から飛び出す方向に見た目と次の食い込み判定をそろえる。
            facingDirection = horizontalDirection;
            ApplyFacingRotation();
            chainsawDigging.SetFacingDirection(facingDirection);

            pendingJumpCount = 1;
            jumpsUsed = 1;
            jumpPending = false;
            currentSpeed = 0f;
            knockbackVelocity = 0f;
            knockbackHopPending = false;
            lastGroundedTime = float.NegativeInfinity;
            wallJumpStunRemaining = playerParameter.surfaceStickJumpStunTime;
            wallJumpDirectionHoldRemaining = 0f;
            wallJumpLaunchPending = playerParameter.surfaceStickJumpStunTime <= 0f;
            playerRigidbody.linearVelocity = Vector3.zero;
            // 壁ジャンプ専用アニメーションを再生する。硬直と跳躍処理は変更しない。
            playerAnimator.PlayWallJump();
            SpawnMovementEffect(jumpEffect);
            return;
        }

        chainsawDigging.Cancel(true);

        // ジャンプ入力の瞬間にも更新し、直前の物理フレームの判定ズレを防ぐ。
        if (!refreshedGround) RefreshGroundRayState();
        // 先読みの接地ではなく、本体の支持を確認できた場合だけ初段を許可する。
        bool isGrounded = wasDiggingFloor || HasJumpGroundSupport();

        // 初段をまだ使っておらず、最後の接地から設定時間以内なら許可する。
        // 壁・天井・敵への食い込み中や押し戻し中には適用しない。
        bool canUseCoyoteTime =
            surfaceBeforeJump == ChainsawSurface.None &&
            playerParameter.coyoteTime > 0f &&
            jumpsUsed == 0 &&
            !IsImpactStunned &&
            !knockbackHopPending &&
            knockbackVelocity == 0f &&
            Time.time - lastGroundedTime <= playerParameter.coyoteTime;

        // 壁ジャンプの判定が成立しているのに法線が取れない場合、
        // 通常ジャンプへ置き換えず、真上に飛ぶ旧挙動を防ぐ。
        if (wallJump)
        {
            Debug.LogWarning("壁ジャンプの方向を確定できませんでした。壁のSurfaceNormalを確認してください。", this);
            return;
        }

        LogJumpDiagnostics("入力判定", isGrounded, canUseCoyoteTime);

        if (isGrounded || canUseCoyoteTime)
        {
            // 猶予中も、通常の初段と同じ強さ・回数でジャンプする。
            pendingJumpPower = playerParameter.jumpForce;
            pendingJumpCount = 1;
        }
        else
        {
            // 猶予を過ぎた場合は、従来どおり二段目として扱う。
            int effectiveJumpCount = Mathf.Max(jumpsUsed, 1);

            if (effectiveJumpCount >= MaxJumpCount)
            {
                return;
            }

            pendingJumpPower = playerParameter.airJumpForce;
            pendingJumpCount = effectiveJumpCount + 1;
        }

        jumpPending = true;
        SpawnMovementEffect(pendingJumpCount > 1 ? doubleJumpEffect : jumpEffect);
        LogJumpDiagnostics("予約確定", isGrounded, canUseCoyoteTime);

        // 予約時点で猶予を消費し、初段を連続使用できないようにする。
        lastGroundedTime = float.NegativeInfinity;

        // 確定したジャンプ回数に応じて、初段と空中ジャンプのアニメーションを切り替える。
        if (pendingJumpCount > 1)
        {
            playerAnimator.PlayDoubleJump();
        }
        else
        {
            playerAnimator.PlayJump();
        }
    }

    // 実接触と本体形状の照会で地面を選び、接地状態とジャンプ回数を更新する。
    // isGroundedByRayは既存参照との互換名で、物理接触による接地も含む。
    private void RefreshGroundRayState()
    {
        if (groundProbe == null)
        {
            isGroundedByRay = false;
            groundNormal = Vector3.up;
            return;
        }

        int groundMask = playerParameter.groundRayLayers.value != 0
            ? playerParameter.groundRayLayers.value
            : ResolvedImpactTerrainLayers;

        bool allowGrounding = !jumpPending && !wallJumpLaunchPending &&
            wallJumpStunRemaining <= 0f && !IsImpactStunned &&
            Time.time >= ignoreGroundUntil;

        float requestedSpeed = currentSpeed;
        if (Mathf.Abs(requestedSpeed) <= 0.01f)
        {
            requestedSpeed = chainsawDigging.IsDigging
                ? facingDirection * playerParameter.moveSpeed
                : CalculateHorizontalTargetSpeed(ReadHorizontalMoveInput(), playerParameter.moveSpeed);
        }

        // 壁で止める向きには、前方の斜面先読みも行わない。
        if (CanUseStageSideWall() && IsStageSideBlocked(requestedSpeed)) requestedSpeed = 0f;
        groundProbe.Refresh(groundMask, requestedSpeed, Time.fixedDeltaTime, allowGrounding);
        bool hasSupport = groundProbe.TryGetSupport(out SensorChainsawContact support);

        // 接地の可否は既存のGroundProbeへ任せる。
        // 足元Transformと接触点の距離で、正常な着地を追加拒否しない。
        isGroundedByRay = groundProbe.IsGrounded && hasSupport;
        groundNormal = groundProbe.Normal;
        debugGroundSource = groundProbe.Source;
        debugGroundCollider = hasSupport ? support.Collider : null;

        // 下り追従や前方の先読みだけでは回数を戻さず、本体の支持確認を必要とする。
        if (HasJumpGroundSupport())
        {
            jumpsUsed = 0;
            chainsawDigging.ClearWallJumpReleaseBuffer();
        }
        ObserveLandingEffect();
    }

    // 移動補助用の接地と区別し、ジャンプ回数を回復できる支持面かを返す。
    private bool HasJumpGroundSupport()
    {
        if (chainsawDigging != null && chainsawDigging.Surface == ChainsawSurface.Floor)
            return true;

        return isGroundedByRay && groundProbe != null && groundProbe.HasJumpSupport;
    }

    // ジャンプ前の接触記録と接地結果を破棄し、空中での回数回復を防ぐ。
    private void ClearJumpGroundState()
    {
        pendingWalkableCrest = default;
        if (groundProbe != null) groundProbe.Clear();
        isGroundedByRay = false;
        groundNormal = Vector3.up;
        debugGroundCollider = null;
        debugGroundSource = "ジャンプ離地";
        lastGroundedTime = float.NegativeInfinity;
    }

    // 許可する斜面の高低差を考慮し、接地Rayの開始高さと探索距離を求める。
    private void GetGroundRayGeometry(
        out float sideOffset,
        out float startHeight,
        out float rayDistance)
    {
        sideOffset = Mathf.Max(
            0f,
            playerParameter.groundRaySideOffset);

        float normalThreshold = Mathf.Clamp(
            playerParameter.groundRayNormalThreshold,
            0.1f,
            1f);

        // 法線Yをcosとみなし、許可角度のtanから左右の最大高低差を求める。
        float maximumSlopeRise =
            sideOffset *
            Mathf.Sqrt(Mathf.Max(
                0f,
                1f - normalThreshold * normalThreshold)) /
            normalThreshold;

        startHeight =
            Mathf.Max(0.01f, playerParameter.groundRayStartHeight) +
            maximumSlopeRise;

        float searchBelowFeet = Mathf.Max(0f, playerParameter.groundRayContactTolerance);

        rayDistance = Mathf.Max(
            playerParameter.groundRayDistance,
            startHeight + searchBelowFeet);
    }
    // Sceneビューで3本の接地Rayの位置と長さを表示する。
    // 実際の接地判定と同じ開始位置・長さで3本のRayを表示する。
    private void OnDrawGizmosSelected()
    {
        if (groundCheckTransform == null || playerParameter == null)
        {
            return;
        }

        GetGroundRayGeometry(
            out float sideOffset,
            out float startHeight,
            out float rayDistance);

        Vector3 center =
            groundCheckTransform.position + Vector3.up * startHeight;

        Gizmos.color =
            Application.isPlaying && isGroundedByRay
                ? Color.green
                : Color.yellow;

        for (int index = -1; index <= 1; index++)
        {
            Vector3 origin =
                center + Vector3.right * (sideOffset * index);

            Gizmos.DrawLine(
                origin,
                origin + Vector3.down * rayDistance);
        }
    }

    // 通常接地中の移動速度を斜面に沿わせ、下りと停止時の接地を補助する。
    private void ApplyGroundSlopeMovement(
        ref Vector3 velocity,
        float deltaTime,
        bool isKnockbackActive)
    {
        // 専用の速度を使う動作は、斜面歩行で上書きしない。
        if (!isGroundedByRay ||
            groundProbe == null ||
            chainsawDigging.IsDigging ||
            isKnockbackActive ||
            jumpPending ||
            wallJumpLaunchPending ||
            wallJumpStunRemaining > 0f ||
            wallJumpDirectionHoldRemaining > 0f ||
            Time.time < ignoreGroundUntil)
        {
            return;
        }

        // 横壁へ向かう成分から坂登りの上向き速度を作らない。
        if (CanUseStageSideWall() && (IsStageSideBlocked(velocity.x) ||
            (Mathf.Abs(velocity.x) <= WALL_SPEED_EPSILON && IsStageSideBlocked(ReadHorizontalMoveInput()))))
        {
            velocity.x = 0f;
            if (IsStageSideBlocked(currentSpeed)) currentSpeed = 0f;
            return;
        }

        // 踏み込みも含めた今回の速度から、坂へ届くまでと到達後を計算する。
        if (!groundProbe.TryGetSlopeWalkVelocity(velocity.x, deltaTime, out Vector3 slopeVelocity))
            return;

        velocity = slopeVelocity;
        ascentStartSpeed = 0f;
        fallElapsedTime = 0f;
    }

    // 通常の上昇・落下と攻撃時の重力を更新する。天井猶予中は残った上昇の勢いだけを減らし、上下移動を止める。
    private void ApplyJumpGravity(
        ref Vector3 velocity,
        float deltaTime)
    {
        // 坂を登る上向き速度を、ジャンプ上昇と誤認しない。
        // ジャンプや押し戻しの発動直後は、既存の接地無視時間を優先する。
        bool isGrounded =
            isGroundedByRay &&
            Time.time >= ignoreGroundUntil;
        // 接触を保っている間だけ、衝突前に残った上昇速度で従来の重力を計算する。
        // Rigidbodyへはこの仮の上昇速度を渡さず、天井へ押し込み続けることを防ぐ。
        bool delayingCeilingFall = PrepareCeilingFallGrace(ref velocity, isGrounded && HasJumpGroundSupport());
        if (delayingCeilingFall)
            isGrounded = false;

        // 猶予で上下を止めている間を除き、上昇が終わったら新規接触を受け付けない。
        if (isGrounded || (!delayingCeilingFall && velocity.y <= 0f))
            jumpCeilingGraceEligible = false;

        // 食い込みや着地へ、通常ジャンプの長押し状態を持ち越さない。
        if (isGrounded || chainsawDigging.IsDigging)
            variableJumpActive = false;

        float gravityMultiplier;

        if (isGrounded)
        {
            ascentStartSpeed = 0f;
            fallElapsedTime = 0f;
            gravityMultiplier = 1f;
        }
        else if (velocity.y > 0f)
        {
            fallElapsedTime = 0f;
            ascentStartSpeed = Mathf.Max(
                ascentStartSpeed,
                velocity.y
            );

            float ascentProgress = 1f - Mathf.Clamp01(
                velocity.y /
                Mathf.Max(ascentStartSpeed, 0.001f)
            );

            // 上昇中は従来のジャンプ開始補正に、上昇専用の倍率を掛ける。
            gravityMultiplier = Mathf.Max(0f, playerParameter.airAscentGravityMultiplier) * Mathf.SmoothStep(
                playerParameter.jumpStartGravityMultiplier,
                1f,
                ascentProgress
            );
        }
        else
        {
            ascentStartSpeed = 0f;

            float fallProgress = Mathf.Clamp01(
                fallElapsedTime /
                Mathf.Max(playerParameter.fallGravityIncreaseTime, 0.01f)
            );

            // 頂点から先は、落下専用の倍率で従来の落下加速を調整する。
            gravityMultiplier = Mathf.Max(0f, playerParameter.airDescentGravityMultiplier) * Mathf.SmoothStep(
                1f,
                playerParameter.maxFallGravityMultiplier,
                fallProgress
            );

            fallElapsedTime += deltaTime;
        }

        // 天井に当たった後の入力で、保存済みの上昇速度を再び早離し短縮しない。
        float variableGravityScale = delayingCeilingFall ? 1f : ApplyVariableJump(ref velocity, deltaTime);

        // 通常時・接地中・攻撃データ未設定時は、既存の重力を使う。
        float attackGravityMultiplier = 1f;

        if (IsAttacking &&
            !isGrounded &&
            CurrentAttackData != null)
        {
            // Inspector以外から負の値が設定されても、重力を反転させない。
            attackGravityMultiplier = Mathf.Max(
                0f,
                CurrentAttackData.airAttackGravityScale
            );
        }

        // 速度そのものではなく、今回の物理更新で加える重力に倍率を掛ける。
        velocity +=
            Physics.gravity *
            playerParameter.gravityScale *
            gravityMultiplier *
            variableGravityScale *
            attackGravityMultiplier *
            deltaTime;

        // 攻撃中も既存の落下速度上限を維持する。
        velocity.y = Mathf.Max(
            velocity.y,
            -playerParameter.maxFallSpeed
        );

        if (delayingCeilingFall)
        {
            ceilingFallGraceUpwardSpeed = Mathf.Max(0f, velocity.y);
            ceilingFallGraceElapsed += deltaTime;
            velocity.y = 0f;
            fallElapsedTime = 0f;
            if (ceilingFallGraceUpwardSpeed <= 0f ||
                ceilingFallGraceElapsed >= Mathf.Max(0f, playerParameter.ceilingFallGraceMaxSeconds))
                ResetCeilingFallGrace(false);
        }
    }

    // 上向きに飛んだジャンプだけを対象にし、食い込み・被弾・離脱時の上下移動と区別する。
    private bool CanTrackCeilingJump()
    {
        return playerParameter.enableCeilingFallGrace && playerParameter.ceilingFallGraceMaxSeconds > 0f &&
            jumpCeilingGraceEligible && !IsDamageStunned && !IsImpactStunned &&
            wallJumpStunRemaining <= 0f && !wallJumpLaunchPending && !jumpPending &&
            !ceilingCornerJumpPending && !ceilingJumpLaunchPending && ceilingJumpReleaseRemaining <= 0f &&
            !knockbackHopPending && chainsawDigging != null && !chainsawDigging.IsDigging &&
            lastDiggingPhysicsSurface == ChainsawSurface.None;
    }

    // ジャンプ中の地形の下面を判定する。地面Ray・食い込み・強衝突で使う地形を対象にする。
    private bool IsJumpCeilingFace(Collider body, Collider terrain, Vector3 normal)
    {
        int terrainLayers = playerParameter.groundRayLayers.value | ResolvedImpactTerrainLayers |
            chainsawDigging.TerrainLayerMask;
        return IsWallRecoveryBody(body) && IsWallRecoveryPair(body, terrain) &&
            (terrainLayers & (1 << terrain.gameObject.layer)) != 0 &&
            Mathf.Abs(normal.z) <= 0.5f &&
            normal.y <= -Mathf.Clamp(playerParameter.impactSurfaceNormalThreshold, 0.1f, 1f);
    }

    // 物理衝突で確認した天井を、角補正で速度や姿勢を変える前に記録する。
    private bool RecordCeilingFallGraceContact(Collision collision)
    {
        if (!CanTrackCeilingJump() || (!ceilingFallGraceActive &&
            (ceilingFallGraceConsumed || ceilingGraceApproachSpeed <= playerParameter.ceilingGraceMinimumUpwardSpeed)))
            return false;

        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            if (!IsJumpCeilingFace(contact.thisCollider, contact.otherCollider, contact.normal))
                continue;

            if (IsStageSideContact(contact.otherCollider, contact.point)) continue;
            KeepCeilingFallGraceContact(contact.thisCollider, contact.otherCollider, contact.point);
            return true;
        }
        return false;
    }

    // 天井接触のたびに接点を更新し、最初の1回だけ衝突前の上昇速度を保存する。
    private void KeepCeilingFallGraceContact(Collider body, Collider terrain, Vector3 point)
    {
        ceilingFallGraceContactTime = Time.fixedTime;
        ceilingGraceTerrain = terrain;
        ceilingGraceBody = body;
        ceilingGraceContactOffset = point - playerRigidbody.position;
        ceilingGraceRecoveryOffsetY = 0f;

        if (ceilingFallGraceActive)
            return;

        ceilingFallGraceActive = true;
        ceilingFallGraceConsumed = true;
        ceilingFallGraceUpwardSpeed = ceilingGraceApproachSpeed;
        ceilingFallGraceElapsed = 0f;
        fallElapsedTime = 0f;
        if (logJumpDiagnostics)
            Debug.Log($"[JumpTrace] 天井猶予開始 上昇速度={ceilingFallGraceUpwardSpeed:F3} 上限={playerParameter.ceilingFallGraceMaxSeconds:F3}s", this);
    }

    // Rigidbodyへ渡した上昇速度が衝突で止まった場合だけ、見失った天井接触を短いRayで補う。
    private void TryRecoverMissedCeilingContact()
    {
        if (ceilingFallGraceActive || ceilingFallGraceConsumed || !CanTrackCeilingJump() ||
            ceilingGraceApproachSpeed <= playerParameter.ceilingGraceMinimumUpwardSpeed ||
            playerRigidbody.linearVelocity.y > playerParameter.ceilingGraceMinimumUpwardSpeed)
            return;

        Collider body = headCollider;
        if (!IsWallRecoveryBody(body))
            return;

        Bounds head = body.bounds;
        head.center += playerRigidbody.position - playerRigidbody.transform.position;
        float reach = body.contactOffset + Physics.defaultContactOffset + WALL_RECOVERY_CLEARANCE;
        Vector3 start = new Vector3(head.center.x, head.max.y - reach, head.center.z);
        int layers = playerParameter.groundRayLayers.value | ResolvedImpactTerrainLayers | chainsawDigging.TerrainLayerMask;
        for (int i = -1; i <= 1; i++)
        {
            Vector3 origin = start + Vector3.right * (head.extents.x * 0.8f * i);
            if (!Physics.Raycast(origin, Vector3.up, out RaycastHit hit, reach * 2f, layers, QueryTriggerInteraction.Ignore) ||
                !IsJumpCeilingFace(body, hit.collider, hit.normal))
                continue;

            // 胴体横の先端を、上昇を止める頭上の天井として再登録しない。
            if (IsStageSideContact(hit.collider, hit.point)) continue;
            KeepCeilingFallGraceContact(body, hit.collider, hit.point);
            return;
        }
    }

    // 上下速度を止めて接触通知が途切れた場合も、直前の接点の近くに同じ天井があれば猶予を保つ。
    private bool HasNearbyJumpCeiling()
    {
        if (ceilingGraceTerrain == null || !ceilingGraceTerrain.enabled ||
            !ceilingGraceTerrain.gameObject.activeInHierarchy || ceilingGraceTerrain.isTrigger ||
            !IsWallRecoveryBody(ceilingGraceBody))
            return false;

        float reach = ceilingGraceBody.contactOffset + ceilingGraceTerrain.contactOffset + WALL_RECOVERY_CLEARANCE;
        Vector3 contactPoint = playerRigidbody.position + ceilingGraceContactOffset +
            Vector3.up * ceilingGraceRecoveryOffsetY;
        Ray ray = new Ray(contactPoint - Vector3.up * reach, Vector3.up);
        return ceilingGraceTerrain.Raycast(ray, out RaycastHit hit, reach * 2f) &&
            IsJumpCeilingFace(ceilingGraceBody, ceilingGraceTerrain, hit.normal);
    }

    // 接触・ジャンプ状態と時間上限を確認し、有効な場合だけ重力計算用の上昇速度へ置き換える。
    private bool PrepareCeilingFallGrace(ref Vector3 velocity, bool isGrounded)
    {
        if (!ceilingFallGraceActive) return false;
        if (!CanTrackCeilingJump() || isGrounded ||
            (Time.fixedTime - ceilingFallGraceContactTime > Time.fixedDeltaTime * 1.5f + 0.001f &&
                !HasNearbyJumpCeiling()) ||
            ceilingFallGraceElapsed >= playerParameter.ceilingFallGraceMaxSeconds)
        {
            ResetCeilingFallGrace(false);
            return false;
        }
        velocity.y = ceilingFallGraceUpwardSpeed;
        return true;
    }

    // 天井猶予とジャンプの上昇状態を解除する。新しいジャンプでは接触を再度受け付ける。
    private void ResetCeilingFallGrace(bool allowNewGrace)
    {
        if (ceilingFallGraceActive && logJumpDiagnostics)
            Debug.Log($"[JumpTrace] 天井猶予終了 経過={ceilingFallGraceElapsed:F3}s 残り上昇速度={ceilingFallGraceUpwardSpeed:F3}", this);

        ceilingFallGraceActive = false;
        jumpCeilingGraceEligible = false;
        ceilingGraceApproachSpeed = 0f;
        ceilingGraceTerrain = null;
        ceilingGraceBody = null;
        ceilingGraceContactOffset = Vector3.zero;
        ceilingGraceRecoveryOffsetY = 0f;
        ceilingFallGraceUpwardSpeed = 0f;
        ceilingFallGraceElapsed = 0f;
        ceilingFallGraceContactTime = float.NegativeInfinity;
        if (allowNewGrace) ceilingFallGraceConsumed = false;
    }
    // 自分で開始した通常・二段ジャンプだけ、長押し・早離し・落下の調整を行う。
    private float ApplyVariableJump(ref Vector3 velocity, float deltaTime)
    {
        if (!variableJumpActive) return 1f;
        if (velocity.y <= 0f) return playerParameter.jumpFallGravityScale;

        InputAction action = jumpHoldAction != null ? jumpHoldAction.action : null;
        // 未設定や入力無効時は、意図せずジャンプを短縮しない。
        if (action == null || !action.enabled) return 1f;

        if (!jumpReleased && !action.IsPressed())
        {
            jumpReleased = true;
            velocity.y *= playerParameter.jumpReleaseSpeedRatio;
        }

        jumpHoldElapsed += deltaTime;
        // 一度離した後の押し直しでは、同じジャンプの上昇補助を再開しない。
        return !jumpReleased && jumpHoldElapsed <= playerParameter.jumpHoldMaxSeconds
            ? playerParameter.jumpHoldGravityScale : 1f;
    }

    private bool IsGrounded()
    {
        if (chainsawDigging != null && chainsawDigging.Surface == ChainsawSurface.Floor)
            return true;

        return isGroundedByRay;
    }

    // 接地・角補正・食い込み衝突を処理し、通常ジャンプの天井猶予を記録する。
    void OnCollisionEnter(Collision collision)
    {
        if (!isActiveAndEnabled || IsImpactFrameFrozen)
        {
            return;
        }

        // 敵側の接触ダメージ通知がない場合に備え、食い込み中の本体衝突を記録する。
        if (attackHitReceiver != null && IsNormalDigging)
            attackHitReceiver.QueueDiggingBodyContactDamage(collision.collider);

        // 被弾側の通知が先に食い込みを解除していても、移動を指示した時点の接触攻撃を記録する。
        if (chainsawDigging != null) chainsawDigging.QueueMovementEnemyCollision(collision);
        // 胴体の横を塞ぐ先端は、床・天井の法線だけで接地や天井猶予へ入れない。
        float tipWallNormalX = FindStageTipWallNormal(collision, out Collider tipWallBody, out float tipWallY);
        if (groundProbe != null) groundProbe.RecordContact(collision, tipWallNormalX != 0f ? tipWallY : (float?)null);
        bool wasEnemyReleaseFlying = enemyReleaseFlightActive;
        SlideEnemyReleaseFlightOnContact(collision);
        if (IsDamageStunned) return;
        if (tipWallNormalX != 0f)
        {
            // 同じ地形の側面を天井と誤認していた場合だけ猶予を解除する。
            if (ceilingFallGraceActive && ceilingGraceTerrain == collision.collider)
                ResetCeilingFallGrace(false);
            UpdateWallContact(collision, tipWallNormalX, tipWallBody);
            return;
        }

        bool hasCeilingGraceContact = RecordCeilingFallGraceContact(collision);

        // 頭部が天井の端に軽く当たったときだけ、横移動を予約する。
        // 天井移動中の実際の壁衝突は、頭部の小さな角補正より先に判定する。
        bool ceilingTravel = lastDiggingPhysicsSurface == ChainsawSurface.Ceiling || HasRecentCeilingTravelImpact;
        if (ceilingTravel) TryBeginDiggingImpact(collision);
        bool correctingCeilingCorner = !hasCeilingGraceContact && !wasEnemyReleaseFlying && !IsImpactStunned &&
            TryQueueCeilingCornerCorrection(collision);
        if (!ceilingTravel && !correctingCeilingCorner)
            TryBeginDiggingImpact(collision);

        UpdateWallContact(collision);
    }

    // 継続接触を更新する。天井猶予は接触通知ごとに延長せず、同じジャンプでは一度だけ開始する。
    void OnCollisionStay(Collision collision)
    {
        if (!isActiveAndEnabled || IsImpactFrameFrozen)
        {
            return;
        }

        // 被弾側の通知が先に食い込みを解除していても、移動を指示した時点の接触攻撃を記録する。
        if (chainsawDigging != null) chainsawDigging.QueueMovementEnemyCollision(collision);
        // 胴体の横を塞ぐ先端は、床・天井の法線だけで接地や天井猶予へ入れない。
        float tipWallNormalX = FindStageTipWallNormal(collision, out Collider tipWallBody, out float tipWallY);
        if (groundProbe != null) groundProbe.RecordContact(collision, tipWallNormalX != 0f ? tipWallY : (float?)null);
        bool wasEnemyReleaseFlying = enemyReleaseFlightActive;
        SlideEnemyReleaseFlightOnContact(collision);
        if (IsDamageStunned) return;
        if (tipWallNormalX != 0f)
        {
            // 同じ地形の側面を天井と誤認していた場合だけ猶予を解除する。
            if (ceilingFallGraceActive && ceilingGraceTerrain == collision.collider)
                ResetCeilingFallGrace(false);
            UpdateWallContact(collision, tipWallNormalX, tipWallBody);
            return;
        }

        bool hasCeilingGraceContact = RecordCeilingFallGraceContact(collision);

        // 同じ地形への接触中も、角の状態を判定し直す。
        // 天井移動中の実際の壁衝突は、頭部の小さな角補正より先に判定する。
        bool ceilingTravel = lastDiggingPhysicsSurface == ChainsawSurface.Ceiling || HasRecentCeilingTravelImpact;
        if (ceilingTravel) TryBeginDiggingImpact(collision);
        bool correctingCeilingCorner = !hasCeilingGraceContact && !wasEnemyReleaseFlying && !IsImpactStunned &&
            TryQueueCeilingCornerCorrection(collision);
        if (!ceilingTravel && !correctingCeilingCorner)
            TryBeginDiggingImpact(collision);

        UpdateWallContact(collision);
    }

    void OnTriggerEnter(Collider other)
    {
        OnTriggerStay(other);
    }

    void OnTriggerStay(Collider other)
    {
        if (isActiveAndEnabled && !IsImpactFrameFrozen && attackHitReceiver != null)
            attackHitReceiver.ObserveDiggingBodyTrigger(other);
    }

    void OnTriggerExit(Collider other)
    {
        if (attackHitReceiver != null)
            attackHitReceiver.RemoveSeparatedBodyTrigger(other);
    }

    // 接触が終了した地形を、接地と壁停止の両方から解除する。
    void OnCollisionExit(Collision collision)
    {
        if (groundProbe != null) groundProbe.RemoveContact(collision.collider);
        if (pendingWalkableCrest.terrain == collision.collider) pendingWalkableCrest = default;
        if (playerMidCollider != null)
        {
            playerMidCollider.RemoveContact(
                collision.collider,
                ResolvedImpactTerrainLayers
            );
        }
    }

    // 通常歩行で、ジャンプや食い込みなどの専用移動が始まっていないときだけ頂点補正を行う。
    private bool CanCorrectWalkableCrest()
    {
        return enableCornerCorrection && CanUseNormalTerrainContact() && !IsAttacking && !jumpPending && !knockbackHopPending &&
            !ceilingCornerJumpPending && !ceilingJumpLaunchPending && ceilingJumpReleaseRemaining <= 0f &&
            Time.time >= ignoreGroundUntil && TryGetGroundSupport(out _);
    }

    // 足元の横接触が、実際につながった斜面と平地の頂点なら壁停止から外す。
    internal bool TryRecordWalkableCrestContact(Collider terrain, ContactPoint contact, Vector3 normal)
    {
        Collider body = contact.thisCollider;
        if (!CanCorrectWalkableCrest() || !IsWallRecoveryBody(body) || body == headCollider ||
            !IsWallRecoveryPair(body, terrain) || terrain.attachedRigidbody != null)
            return false;

        Vector3 position = playerRigidbody.position;
        float feetY = body.bounds.min.y + position.y - playerRigidbody.transform.position.y;
        if (contact.point.y < feetY - WALKABLE_CREST_HEIGHT_TOLERANCE ||
            contact.point.y > feetY + WALKABLE_CREST_MAX_LIFT)
            return false;

        int layers = strictStageLayers | playerParameter.groundRayLayers.value | ResolvedImpactTerrainLayers;
        Vector3 point = contact.point;
        if (!TryReadWalkableCrestFace(body, point, -WALKABLE_CREST_SAMPLE_OFFSET, layers, out RaycastHit left,
                out float leftGradient, out float leftY) ||
            !TryReadWalkableCrestFace(body, point, WALKABLE_CREST_SAMPLE_OFFSET, layers, out RaycastHit right,
                out float rightGradient, out float rightY) ||
            (left.collider != terrain && right.collider != terrain))
            return false;

        bool leftFlat = left.normal.y >= playerParameter.flatGroundNormalY;
        bool rightFlat = right.normal.y >= playerParameter.flatGroundNormalY;
        if (leftFlat == rightFlat || leftGradient <= rightGradient ||
            Mathf.Abs(leftY - rightY) > WALKABLE_CREST_HEIGHT_TOLERANCE)
            return false;

        float crestY = Mathf.Max(leftY, rightY);
        if (Mathf.Abs(crestY - point.y) > WALKABLE_CREST_HEIGHT_TOLERANCE)
            return false;

        // 同じColliderでも、頂点の上に垂直な面が続く場合は壁として残す。
        float outward = Mathf.Sign(normal.x);
        Vector3 above = new Vector3(point.x + outward * WALKABLE_CREST_SAMPLE_OFFSET,
            crestY + WALKABLE_CREST_HEIGHT_TOLERANCE * 2f, point.z);
        if (terrain.Raycast(new Ray(above, Vector3.left * outward), out RaycastHit wall,
                WALKABLE_CREST_SAMPLE_OFFSET * 2f) && Mathf.Abs(wall.normal.y) < GroundNormalThreshold)
            return false;

        float direction = -outward;
        if (ReadHorizontalMoveInput() * direction > 0f)
            pendingWalkableCrest = (terrain, direction, crestY, Time.fixedTimeAsDouble);
        return true;
    }

    // 実際の床面を接点の横座標まで延ばし、継ぎ目に高さの段差があるかを比較できるようにする。
    private bool TryReadWalkableCrestFace(Collider body, Vector3 point, float offset, int layers,
        out RaycastHit hit, out float gradient, out float edgeY)
    {
        gradient = 0f;
        edgeY = 0f;
        Vector3 start = point + new Vector3(offset, WALKABLE_CREST_MAX_LIFT, 0f);
        if (!Physics.Raycast(start, Vector3.down, out hit, WALKABLE_CREST_MAX_LIFT * 2f,
                layers, QueryTriggerInteraction.Ignore) ||
            !IsWallRecoveryPair(body, hit.collider) || hit.collider.attachedRigidbody != null ||
            hit.normal.y < GroundNormalThreshold || Mathf.Abs(hit.normal.z) > 0.5f)
            return false;

        gradient = -hit.normal.x / hit.normal.y;
        edgeY = hit.point.y - gradient * offset;
        return true;
    }

    // 確認した継ぎ目だけを足元の必要分だけ持ち上げる。前進は通常の物理移動で行う。
    private void ApplyPendingWalkableCrest()
    {
        var crest = pendingWalkableCrest;
        pendingWalkableCrest = default;
        if (crest.terrain == null || !crest.terrain.enabled || !crest.terrain.gameObject.activeInHierarchy ||
            Time.fixedTimeAsDouble - crest.time > Time.fixedDeltaTime * 1.5d ||
            !CanCorrectWalkableCrest() || ReadHorizontalMoveInput() * crest.direction <= 0f ||
            !TryGetPlayerBodyBounds(out Bounds bounds))
            return;

        Vector3 position = playerRigidbody.position;
        float feetY = bounds.min.y + position.y - playerRigidbody.transform.position.y;
        float lift = crest.height - feetY + STAGE_RECOVERY_CLEARANCE;
        if (lift <= 0f || lift > WALKABLE_CREST_MAX_LIFT ||
            !CanSweepPlayerBody(Vector3.up, lift) ||
            !IsPlayerBodyDestinationClear(position + Vector3.up * lift))
            return;

        playerRigidbody.position = position + Vector3.up * lift;
    }

    // 通常移動の接触補正が、食い込み・硬直などの専用移動と競合しないようにする。
    private bool CanUseNormalTerrainContact()
    {
        return playerRigidbody != null && !playerRigidbody.isKinematic &&
            (playerRigidbody.constraints & (RigidbodyConstraints.FreezePositionX |
                RigidbodyConstraints.FreezePositionY)) == 0 &&
            !IsImpactFrameFrozen && !IsImpactStunned && !IsDamageStunned &&
            !weakAttackHoldActive && !enemyReboundActive && !enemyReleaseFlightActive &&
            knockbackVelocity == 0f && wallTopTimeRemaining <= 0f && wallJumpStunRemaining <= 0f &&
            !wallJumpLaunchPending && wallJumpDirectionHoldRemaining <= 0f &&
            !wallAscentImpactArmed && !floorTravelImpactArmed && !HasRecentCeilingTravelImpact &&
            chainsawDigging != null && !chainsawDigging.IsDigging &&
            lastDiggingPhysicsSurface == ChainsawSurface.None;
    }

    // 通常の横移動にだけ側面の先読みを使い、各種の専用移動を変更しない。
    private bool CanUseStageSideWall()
    {
        return playerRigidbody != null && !playerRigidbody.isKinematic &&
            (playerRigidbody.constraints & (RigidbodyConstraints.FreezePositionX |
                RigidbodyConstraints.FreezePositionY)) == 0 &&
            !IsImpactFrameFrozen && !IsImpactStunned && !IsDamageStunned &&
            !weakAttackHoldActive && !enemyReboundActive && !enemyReleaseFlightActive &&
            knockbackVelocity == 0f && !knockbackHopPending && wallTopTimeRemaining <= 0f &&
            wallJumpStunRemaining <= 0f && !wallJumpLaunchPending && wallJumpDirectionHoldRemaining <= 0f &&
            !ceilingJumpLaunchPending && ceilingJumpReleaseRemaining <= 0f &&
            chainsawDigging != null && !chainsawDigging.IsDigging &&
            lastDiggingPhysicsSurface == ChainsawSurface.None;
    }

    // 入力・慣性の次の移動範囲を、本体の横から毎物理ステップ調べる。
    // OnCollisionExitで接触履歴が消えても、先端が胴体の横にある間は判定を続ける。
    private void RefreshStageSideWalls(float deltaTime)
    {
        bool checkLeftAgain = leftStageSideWall.terrain != null;
        bool checkRightAgain = rightStageSideWall.terrain != null;
        ClearStageSideWalls();
        if (!CanUseStageSideWall() || strictStageLayers == 0 || !TryGetStageSideBody(out Collider body, out Bounds bounds))
            return;

        float target = CalculateHorizontalTargetSpeed(ReadHorizontalMoveInput(),
            playerParameter.moveSpeed + chainsawDigging.MoveSpeedBonus);
        float nextSpeed = Mathf.MoveTowards(currentSpeed, target,
            Mathf.Max(0f, playerParameter.acceleration) * deltaTime);
        float actual = playerRigidbody.linearVelocity.x;
        float attackSpeed = attackMoveTimeRemaining > 0f ? attackMoveDirection * attackMoveSpeed : 0f;
        float rightSpeed = Mathf.Max(0f, Mathf.Max(nextSpeed, Mathf.Max(currentSpeed, actual))) +
            Mathf.Max(0f, attackSpeed);
        float leftSpeed = Mathf.Max(0f, Mathf.Max(-nextSpeed, Mathf.Max(-currentSpeed, -actual))) +
            Mathf.Max(0f, -attackSpeed);

        if (target < 0f || leftSpeed > WALL_SPEED_EPSILON || checkLeftAgain)
            leftStageSideWall = ProbeStageSide(body, bounds, -1f, leftSpeed * deltaTime, checkLeftAgain);
        if (target > 0f || rightSpeed > WALL_SPEED_EPSILON || checkRightAgain)
            rightStageSideWall = ProbeStageSide(body, bounds, 1f, rightSpeed * deltaTime, checkRightAgain);

        // 側面と同じ地形から誤った天井猶予や先端への乗り上げが作られないようにする。
        RegisterStageSideWall(leftStageSideWall);
        RegisterStageSideWall(rightStageSideWall);
    }

    // 無効化や専用移動に入った場合、通常移動の先読み結果を破棄する。
    private void ClearStageSideWalls()
    {
        leftStageSideWall = default;
        rightStageSideWall = default;
        if (groundProbe != null) groundProbe.ClearPredictedSideWalls();
    }

    // 頭・武器のTriggerではなく、実際に地形と衝突する最も背の高い本体Colliderを使用する。
    private bool TryGetStageSideBody(out Collider body, out Bounds bounds)
    {
        body = null;
        bounds = default;
        foreach (Collider candidate in wallTopBodyColliders)
        {
            if (!IsWallRecoveryBody(candidate) || candidate == headCollider) continue;
            Bounds candidateBounds = candidate.bounds;
            if (body != null && candidateBounds.size.y <= bounds.size.y) continue;
            body = candidate;
            bounds = candidateBounds;
        }
        if (body == null) return false;
        bounds.center += playerRigidbody.position - playerRigidbody.transform.position;
        return true;
    }

    // 横方向の近接照会。上下の面が突き出す形状、または胴体の中央を直接塞ぐ面だけを採用する。
    // 床面の傾きだけで壁にせず、普通に上れる斜面や足元の頂点は除外する。
    private StageSideWall ProbeStageSide(Collider body, Bounds bounds, float direction, float travel, bool wasBlocked)
    {
        float skin = Mathf.Max(STAGE_SIDE_MIN_SKIN, body.contactOffset + Physics.defaultContactOffset +
            WALL_RECOVERY_CLEARANCE);
        float reach = Mathf.Max(0f, travel) + (wasBlocked ? Mathf.Max(skin, STAGE_SIDE_RELEASE_SKIN) : skin);
        // 近くに地形がない場合、複数のRay照会は行わない。
        Vector3 boxCenter = bounds.center + Vector3.right * direction * (bounds.extents.x + reach) * 0.5f;
        Vector3 boxExtents = new Vector3((bounds.extents.x + reach) * 0.5f + skin,
            bounds.extents.y * 0.90f, bounds.extents.z + skin);
        if (!Physics.CheckBox(boxCenter, boxExtents, Quaternion.identity, strictStageLayers,
                QueryTriggerInteraction.Ignore))
            return default;

        float step = bounds.size.y / STAGE_SIDE_RAY_STEPS;
        float startX = bounds.center.x - direction * (bounds.extents.x + skin);
        float distance = bounds.size.x + reach + skin + bounds.size.y;
        StageSideWall best = default;

        // 背の高いCapsuleの中央と、両側の奥行きも照会する。
        // Meshの継ぎ目が中央に重なった場合に、片方のRayだけで見落とさない。
        for (int zSample = 0; zSample < 3; zSample++)
        {
            if (zSample > 0 && best.terrain != null) break;
            float z = bounds.center.z + (zSample == 0 ? 0f : (zSample == 1 ? -1f : 1f) * bounds.extents.z * 0.6f);
            RaycastHit lower = default;
            for (int i = -1; i <= STAGE_SIDE_RAY_STEPS + 1; i++)
            {
                float y = bounds.min.y + i * step;
                Vector3 origin = new Vector3(startX, y, z);
                if (!TryReadStageTipFace(null, body, origin, Vector3.right * direction,
                        distance, strictStageLayers, out RaycastHit hit) ||
                    Mathf.Abs(hit.normal.z) > 0.5f || hit.normal.x * direction > -STAGE_TIP_MIN_FACE_COMPONENT)
                {
                    lower = default;
                    continue;
                }

                // 頂点の片側だけの接触でも、胴体の中央に実面があれば横壁として止める。
                // 通常の床・天井の接触位置（足・頭）はこの条件に含めない。
                float heightRatio = (hit.point.y - bounds.min.y) / Mathf.Max(bounds.size.y, 0.001f);
                if (heightRatio >= 0.28f && heightRatio <= 0.72f &&
                    TryCreateStageSideWall(body, bounds, direction, hit.point, hit.collider, null,
                        reach, skin, out StageSideWall side))
                    KeepNearestStageSideWall(ref best, side);

                // 下の面と上の面が逆向きに合流する場所を求める。平坦な坂は対象外。
                if (hit.normal.y <= -STAGE_TIP_MIN_FACE_COMPONENT)
                {
                    lower = hit;
                    continue;
                }

                if (hit.normal.y < STAGE_TIP_MIN_FACE_COMPONENT || lower.collider == null) continue;
                if (TryIntersectStageSideFaces(lower, hit, out Vector3 tip))
                {
                    float verify = Mathf.Min(step * 0.24f, 0.03f);
                    if (TryCreateStageSideWall(body, bounds, direction, tip, hit.collider, lower.collider,
                            reach, skin, out StageSideWall apex) &&
                        MatchesStageTipFace(null, body, tip, -direction, verify, hit, strictStageLayers) &&
                        MatchesStageTipFace(null, body, tip, -direction, -verify, lower, strictStageLayers))
                        KeepNearestStageSideWall(ref best, apex);
                }
                lower = default;
            }
        }
        return best;
    }

    // 2つの斜面の交点が、サンプルした上下の面の間に実在することを確認する。
    private bool TryIntersectStageSideFaces(RaycastHit lower, RaycastHit upper, out Vector3 point)
    {
        point = default;
        float lowerSlope = -lower.normal.y / lower.normal.x;
        float upperSlope = -upper.normal.y / upper.normal.x;
        float slopeDifference = lowerSlope - upperSlope;
        if (Mathf.Abs(slopeDifference) < WALL_SPEED_EPSILON) return false;

        float height = (upper.point.x - lower.point.x -
            upperSlope * (upper.point.y - lower.point.y)) / slopeDifference;
        if (height < -WALL_RECOVERY_CLEARANCE ||
            height > upper.point.y - lower.point.y + WALL_RECOVERY_CLEARANCE)
            return false;

        point = new Vector3(lower.point.x + lowerSlope * height, lower.point.y + height, lower.point.z);
        return true;
    }

    // 実際の本体Colliderの横にあり、次の移動距離と接触余白の範囲内にある面だけを採用する。
    private bool TryCreateStageSideWall(Collider body, Bounds bounds, float direction, Vector3 point,
        Collider terrain, Collider secondTerrain, float reach, float skin, out StageSideWall wall)
    {
        wall = default;
        float endMargin = Mathf.Min(bounds.size.y * 0.12f, Mathf.Max(skin, 0.045f));
        if (point.y <= bounds.min.y + endMargin || point.y >= bounds.max.y - endMargin ||
            (point.x - bounds.center.x) * direction < -skin)
            return false;

        // Rigidbody補間のTransform位置と物理位置の差を取り除き、本体の形状から距離を得る。
        // Capsuleの丸い頭・足から横に大きく離れた点を誤検知しない。
        Vector3 offset = playerRigidbody.position - playerRigidbody.transform.position;
        Vector3 closest = body.ClosestPoint(point - offset) + offset;
        float gap = Mathf.Max(0f, (point.x - closest.x) * direction);
        if (gap > reach || Mathf.Abs(point.y - closest.y) > skin ||
            Mathf.Abs(point.z - closest.z) > skin)
            return false;

        wall = new StageSideWall
        {
            terrain = terrain,
            secondTerrain = secondTerrain,
            body = body,
            point = point,
            normalX = -direction,
            gap = gap
        };
        return true;
    }

    // 複数の照会候補がある場合、一番近い側面を採用する。
    private void KeepNearestStageSideWall(ref StageSideWall best, StageSideWall candidate)
    {
        if (best.terrain == null || candidate.gap < best.gap ||
            (candidate.secondTerrain != null && best.secondTerrain == null &&
                candidate.gap <= best.gap + WALL_RECOVERY_CLEARANCE))
            best = candidate;
    }

    // 先読みの壁を接地側にも通知し、胴体の接触を床として利用しないようにする。
    private void RegisterStageSideWall(StageSideWall wall)
    {
        if (wall.terrain == null) return;
        if (groundProbe != null)
        {
            groundProbe.AddPredictedSideWall(wall.terrain);
            if (wall.secondTerrain != null) groundProbe.AddPredictedSideWall(wall.secondTerrain);
        }
        if (ceilingFallGraceActive && IsMatchingStageSideContact(wall, ceilingGraceTerrain,
                playerRigidbody.position + ceilingGraceContactOffset))
            ResetCeilingFallGrace(false);
        if (pendingWalkableCrest.terrain != null &&
            (pendingWalkableCrest.terrain == wall.terrain || pendingWalkableCrest.terrain == wall.secondTerrain))
            pendingWalkableCrest = default;
        // 胴体で壁に触れている場合、天井角用の押し出しや自動ジャンプを重ねない。
        if (wall.gap <= STAGE_SIDE_RELEASE_SKIN && pendingCornerCorrection.x != 0f)
        {
            pendingCornerCorrection = Vector3.zero;
            ceilingCornerJumpPending = false;
        }
    }

    // 横へ向かう速度だけを止め、離れる向きとY方向は制限しない。
    private bool IsStageSideBlocked(float speed)
    {
        return speed < -WALL_SPEED_EPSILON && IsValidStageSideWall(leftStageSideWall) ||
            speed > WALL_SPEED_EPSILON && IsValidStageSideWall(rightStageSideWall);
    }

    // 無効化や破棄された地形による停止を残さない。
    private bool IsValidStageSideWall(StageSideWall wall)
    {
        return wall.terrain != null && wall.terrain.enabled && wall.terrain.gameObject.activeInHierarchy &&
            IsWallRecoveryBody(wall.body) && IsWallRecoveryPair(wall.body, wall.terrain);
    }

    // 同じ大きなMeshColliderの離れた床・天井まで壁扱いしないよう、接点の高さも確認する。
    private bool IsMatchingStageSideContact(StageSideWall wall, Collider terrain, Vector3 point)
    {
        return IsValidStageSideWall(wall) && terrain != null &&
            (terrain == wall.terrain || terrain == wall.secondTerrain) &&
            TryGetStageSideBody(out _, out Bounds bounds) &&
            point.y > bounds.min.y + bounds.size.y * 0.16f &&
            point.y < bounds.max.y - bounds.size.y * 0.10f &&
            Mathf.Abs(point.x - wall.point.x) <= bounds.size.x + STAGE_SIDE_MIN_SKIN;
    }

    // 天井用の補助判定に来た接触が、本当は胴体横で止める面かを確認する。
    private bool IsStageSideContact(Collider terrain, Vector3 point)
    {
        return CanUseStageSideWall() &&
            (IsMatchingStageSideContact(leftStageSideWall, terrain, point) ||
             IsMatchingStageSideContact(rightStageSideWall, terrain, point));
    }

    // 胴体の横にある凸の先端を検出し、通常の壁と同じ水平法線へ分類する。
    // 接触後に横速度が0になっても判定を継続し、再び先端へ押し込まない。
    private float FindStageTipWallNormal(Collision collision, out Collider tipBody, out float tipY)
    {
        tipBody = null;
        tipY = 0f;
        Collider terrain = collision.collider;
        if (!CanUseStageSideWall() || playerMidCollider == null || terrain == null ||
            terrain.attachedRigidbody != null || !TryGetStageSideBody(out _, out Bounds bodyBounds))
            return 0f;

        bool strictTerrain = (strictStageLayers & (1 << terrain.gameObject.layer)) != 0;
        if (!strictTerrain && !playerMidCollider.CanRecordTerrain(terrain, ResolvedImpactTerrainLayers))
            return 0f;

        int layers = strictStageLayers | playerParameter.groundRayLayers.value |
            ResolvedImpactTerrainLayers | chainsawDigging.TerrainLayerMask;
        if ((layers & (1 << terrain.gameObject.layer)) == 0) return 0f;

        // 足元の頂点と、頭の上にある通常の天井角は従来の判定へ任せる。
        float endMargin = Mathf.Min(bodyBounds.size.y * 0.12f,
            Mathf.Max(STAGE_SIDE_MIN_SKIN, terrain.contactOffset * 2f));
        float bestSide = 0f;
        float outwardResult = 0f;
        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            Collider body = contact.thisCollider;
            if (!IsWallRecoveryBody(body) || !IsWallRecoveryPair(body, terrain) ||
                Mathf.Abs(contact.normal.z) > 0.5f)
                continue;

            Vector3 normal = new Vector3(contact.normal.x, contact.normal.y, 0f).normalized;
            float side = Mathf.Abs(normal.x);
            float outward = Mathf.Sign(normal.x);
            StageSideWall predicted = outward > 0f ? leftStageSideWall : rightStageSideWall;
            // 実形状で横壁を確定済みなら、角の接触法線が一時的に真上・真下でも分類を維持する。
            if (IsMatchingStageSideContact(leftStageSideWall, terrain, contact.point))
                predicted = leftStageSideWall;
            else if (IsMatchingStageSideContact(rightStageSideWall, terrain, contact.point))
                predicted = rightStageSideWall;
            bool confirmedSide = IsMatchingStageSideContact(predicted, terrain, contact.point);
            if (confirmedSide)
            {
                side = 1f;
                outward = predicted.normalX;
            }
            if (side < STAGE_TIP_MIN_FACE_COMPONENT || side <= bestSide) continue;

            Vector3 tip;
            float heightRatio = (contact.point.y - bodyBounds.min.y) / Mathf.Max(bodyBounds.size.y, 0.001f);
            if (confirmedSide)
                tip = predicted.point;
            else if (!TryGetStageTipPoint(terrain, contact, outward, bodyBounds, layers, out tip))
            {
                // 角のRayがMeshColliderの継ぎ目で失敗しても、胴体中央への実衝突は壁にする。
                // 足元の坂や真上の天井には、この代替判定を適用しない。
                if (!strictTerrain || heightRatio < 0.28f || heightRatio > 0.72f) continue;
                tip = contact.point;
            }

            if (tip.y <= bodyBounds.min.y + endMargin || tip.y >= bodyBounds.max.y - endMargin ||
                (bodyBounds.center.x - tip.x) * outward < -STAGE_SIDE_MIN_SKIN)
                continue;

            bestSide = side;
            outwardResult = outward;
            tipBody = body;
            tipY = tip.y;
            if (strictTerrain && !IsValidStageSideWall(predicted))
            {
                StageSideWall wall = new StageSideWall
                {
                    terrain = terrain,
                    body = body,
                    point = tip,
                    normalX = outward
                };
                if (outward > 0f) leftStageSideWall = wall;
                else rightStageSideWall = wall;
                RegisterStageSideWall(wall);
            }
        }
        return outwardResult;
    }

    // 接点近傍の上下二面を照会する。単独の斜面・平面では上下逆向きの法線が揃わない。
    private bool TryGetStageTipPoint(Collider terrain, ContactPoint contact, float outward,
        Bounds bodyBounds, int layers, out Vector3 tip)
    {
        tip = default;
        float skin = terrain.contactOffset + contact.thisCollider.contactOffset;
        float maxHeight = Mathf.Max(skin * 2f,
            Mathf.Min(bodyBounds.extents.y * 0.75f, bodyBounds.extents.x + STAGE_TIP_SAMPLE_HEIGHT));
        float minHeight = Mathf.Min(maxHeight, Mathf.Max(skin * 2f, STAGE_TIP_SAMPLE_HEIGHT));

        // 小さな先端を先に探し、接点が斜面側へずれた場合は身体の幅まで広げて確認する。
        for (int sample = 0; sample < 2; sample++)
        {
            float height = sample == 0 ? minHeight : maxHeight;
            if (sample == 1 && height <= minHeight + WALL_SPEED_EPSILON) break;
            float reach = Mathf.Max(height * 3f, bodyBounds.extents.x + skin);
            Vector3 origin = contact.point + Vector3.right * (reach * outward);
            Vector3 towardTerrain = Vector3.left * outward;
            if (!TryReadStageTipFace(terrain, contact.thisCollider, origin + Vector3.up * height,
                    towardTerrain, reach * 2f, layers, out RaycastHit upper) ||
                !TryReadStageTipFace(terrain, contact.thisCollider, origin - Vector3.up * height,
                    towardTerrain, reach * 2f, layers, out RaycastHit lower) ||
                (upper.collider != terrain && lower.collider != terrain) ||
                Mathf.Abs(upper.normal.z) > 0.5f || Mathf.Abs(lower.normal.z) > 0.5f)
                continue;

            Vector3 upperNormal = new Vector3(upper.normal.x, upper.normal.y, 0f).normalized;
            Vector3 lowerNormal = new Vector3(lower.normal.x, lower.normal.y, 0f).normalized;
            if (upperNormal.x * outward < STAGE_TIP_MIN_FACE_COMPONENT ||
                lowerNormal.x * outward < STAGE_TIP_MIN_FACE_COMPONENT ||
                upperNormal.y < STAGE_TIP_MIN_FACE_COMPONENT ||
                lowerNormal.y > -STAGE_TIP_MIN_FACE_COMPONENT)
                continue;

            // 二面の直線を交差させ、実際に接点の近くで突き出した先端になっているかを調べる。
            float upperSlope = -upperNormal.y / upperNormal.x;
            float lowerSlope = -lowerNormal.y / lowerNormal.x;
            float upperX = upper.point.x - upperSlope * (upper.point.y - contact.point.y);
            float lowerX = lower.point.x - lowerSlope * (lower.point.y - contact.point.y);
            float offsetY = (lowerX - upperX) / (upperSlope - lowerSlope);
            float tipX = upperX + upperSlope * offsetY;
            if (Mathf.Abs(offsetY) > height ||
                Mathf.Abs(tipX - contact.point.x) > Mathf.Max(skin * 2f, height))
                continue;

            Vector3 candidate = new Vector3(tipX, contact.point.y + offsetY, contact.point.z);
            // 別の地形の斜面を仮想的につなげて誤検出しないよう、予測した頂点のすぐ上下にも実面があるか確認する。
            float verifyHeight = Mathf.Max(skin, 0.01f);
            if (!MatchesStageTipFace(terrain, contact.thisCollider, candidate, outward,
                    verifyHeight, upper, layers) ||
                !MatchesStageTipFace(terrain, contact.thisCollider, candidate, outward,
                    -verifyHeight, lower, layers))
                continue;

            tip = candidate;
            return true;
        }
        return false;
    }

    // 同じColliderの面を優先し、分割された地形は物理的に衝突できる近傍の面だけで補う。
    private bool TryReadStageTipFace(Collider terrain, Collider body, Vector3 origin, Vector3 direction,
        float distance, int layers, out RaycastHit nearest)
    {
        if (terrain != null && terrain.Raycast(new Ray(origin, direction), out nearest, distance))
            return true;

        int count;
        while (true)
        {
            count = Physics.RaycastNonAlloc(origin, direction, stageTipRayHits, distance, layers,
                QueryTriggerInteraction.Ignore);
            if (count < stageTipRayHits.Length) break;
            System.Array.Resize(ref stageTipRayHits, stageTipRayHits.Length * 2);
        }

        nearest = default;
        float best = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = stageTipRayHits[i];
            if (hit.distance >= best || !IsWallRecoveryPair(body, hit.collider) ||
                hit.collider.attachedRigidbody != null)
                continue;
            best = hit.distance;
            nearest = hit;
        }
        return nearest.collider != null;
    }

    // 外挿した頂点付近でも同じ斜面に接触することを確かめ、隙間や無関係な面を除外する。
    private bool MatchesStageTipFace(Collider terrain, Collider body, Vector3 tip, float outward,
        float height, RaycastHit expected, int layers)
    {
        float faceX = tip.x - expected.normal.y / expected.normal.x * height;
        float tolerance = Mathf.Max(body.contactOffset + expected.collider.contactOffset, 0.01f);
        Vector3 origin = new Vector3(faceX + outward * tolerance * 2f, tip.y + height, tip.z);
        return TryReadStageTipFace(terrain, body, origin, Vector3.left * outward, tolerance * 4f,
                layers, out RaycastHit actual) &&
            actual.collider == expected.collider &&
            Mathf.Abs(actual.point.x - faceX) <= tolerance &&
            Vector3.Dot(actual.normal, expected.normal) >= 0.98f;
    }

    [Header("天井角補正の確認")]
    [SerializeField] private bool logCornerCorrection = false;

    // BoxColliderの天井端を使って、横方向の食い込み量を算出する。
    // Raycastは角で失敗しやすいため、BoxColliderでは使わない。
    private bool TryQueueCeilingCornerCorrection(Collision collision)
    {
        if (enemyReboundActive || wallTopTimeRemaining > 0f || !enableCornerCorrection || headCollider == null ||
            !headCollider.enabled || headCollider.isTrigger ||
            playerRigidbody == null || IsImpactStunned || wallJumpLaunchPending || wallJumpStunRemaining > 0f ||
            (chainsawDigging != null && chainsawDigging.Surface == ChainsawSurface.Ceiling) ||
            ceilingJumpLaunchPending || ceilingJumpReleaseRemaining > 0f ||
            Time.time < ceilingCornerGraceUntil)
            return false;

        float upwardSpeed = Mathf.Max(playerRigidbody.linearVelocity.y,
                                      lastDiggingPhysicsVelocity.y);
        if (upwardSpeed <= 0.05f)
            return false;

        Collider terrain = collision.collider;
        if (terrain == null || terrain.isTrigger ||
            (ResolvedImpactTerrainLayers & (1 << terrain.gameObject.layer)) == 0)
            return false;

        bool headTouched = false;
        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            if (contact.thisCollider == headCollider)
            {
                headTouched = true;
                break;
            }
        }
        if (!headTouched)
            return false;

        Bounds head = headCollider.bounds;
        Bounds ceiling = terrain.bounds;

        // 現在の角補正は、回転していないBoxCollider地形に限定する。
        // MeshColliderや斜面はboundsだけでは誤検出するため補正しない。
        BoxCollider box = terrain as BoxCollider;
        if (box == null ||
            Mathf.Abs(Vector3.Dot(terrain.transform.right, Vector3.right)) < 0.999f ||
            Mathf.Abs(Vector3.Dot(terrain.transform.up, Vector3.up)) < 0.999f)
        {
            if (logCornerCorrection)
                Debug.Log("[天井角補正] 地形が軸平行BoxColliderではないため未対応: " + terrain.name, this);
            return false;
        }

        // 頭が天井下面に近い場合のみ。真横の壁接触は対象外。
        float underside = ceiling.min.y;
        if (underside < head.center.y - 0.02f ||
            underside > head.max.y + 0.06f)
            return false;

        // 頭の中央まで天井に入っていたら平面衝突として扱う。
        float overlap;
        float direction;
        if (head.center.x < ceiling.min.x && head.max.x > ceiling.min.x)
        {
            overlap = head.max.x - ceiling.min.x;
            direction = -1f;
        }
        else if (head.center.x > ceiling.max.x && head.min.x < ceiling.max.x)
        {
            overlap = ceiling.max.x - head.min.x;
            direction = 1f;
        }
        else
            return false;

        if (overlap < playerParameter.minimumCornerOverlap || overlap > playerParameter.cornerTolerance)
        {
            if (logCornerCorrection)
                Debug.Log($"[天井角補正] 重なりが範囲外: {overlap:F3} / 許容 {playerParameter.cornerTolerance:F3}", this);
            return false;
        }

        float correctionX = direction * (overlap + playerParameter.cornerCorrectionExtraMargin);
        if (Mathf.Abs(correctionX) > Mathf.Abs(pendingCornerCorrection.x))
            pendingCornerCorrection.x = correctionX;

        ceilingCornerJumpPending = true;
        ceilingCornerGraceUntil = Time.time + playerParameter.ceilingCornerGraceSeconds;
        if (logCornerCorrection)
            Debug.Log($"[天井角補正] 成功: {terrain.name} 横補正 {correctionX:F3}", this);
        return true;
    }

    // 設定アセットの押し出し速度で、予約済みの天井角補正を進める。
    private void ApplyPendingCornerCorrection(float deltaTime)
    {
        // 天井追従と通常ジャンプの角補正を重ねず、角の内部へ持ち上げる予約を消す。
        if (chainsawDigging != null && chainsawDigging.Surface == ChainsawSurface.Ceiling)
        {
            pendingCornerCorrection = Vector3.zero;
            ceilingCornerJumpPending = false;
            return;
        }
        if (pendingCornerCorrection == Vector3.zero)
            return;

        float amount = Mathf.MoveTowards(0f, pendingCornerCorrection.x,
                                        playerParameter.cornerPushSpeed * deltaTime);
        pendingCornerCorrection.x -= amount;
        // 補正はプレイヤーのRigidbody全体に適用する。
        playerRigidbody.MovePosition(playerRigidbody.position + Vector3.right * amount);

        if (Mathf.Abs(pendingCornerCorrection.x) < 0.0001f)
            pendingCornerCorrection = Vector3.zero;
    }

    // 壁との接触を記録し、既存の横方向の停止を適用する。
    private void UpdateWallContact(Collision collision, float tipWallNormalX = 0f, Collider tipWallBody = null)
    {
        if (playerMidCollider == null)
        {
            return;
        }

        playerMidCollider.RecordContact(
            collision,
            ResolvedImpactTerrainLayers,
            this,
            tipWallNormalX,
            tipWallBody
        );

        // 衝突したフレームにも、壁方向の移動と歩行速度を止める。
        Vector3 velocity = playerRigidbody.linearVelocity;

        if (ApplyWallMovementBlock(ref velocity))
        {
            playerRigidbody.linearVelocity = velocity;
            playerAnimator.SetSpeed(0f);
            debugCurrentSpeed = velocity.x;
        }
    }

    private bool ApplyWallMovementBlock(ref Vector3 velocity)
    {
        // 跳ね返り中の停止はRigidbodyの実衝突に任せ、接触履歴で速度を消さない。
        if (enemyReboundActive) return false;

        // 通常移動の先読みで確定した横壁は、食い込み用センサーの天井判定に上書きさせない。
        bool stageSideBlocked = false;
        if (CanUseStageSideWall())
        {
            // Moveで既に止まっている場合も既存の壁停止デバッグ表示へ反映する。
            stageSideBlocked = IsStageSideBlocked(ReadHorizontalMoveInput());
            if (IsStageSideBlocked(velocity.x))
            {
                velocity.x = 0f;
                stageSideBlocked = true;
            }
            if (IsStageSideBlocked(currentSpeed))
            {
                currentSpeed = 0f;
                stageSideBlocked = true;
            }
            if (IsStageSideBlocked(attackMoveDirection))
            {
                ClearAttackMovement();
                stageSideBlocked = true;
            }
        }

        // 本体幅の照会で天井の支持を確定した場合、角接触で残った壁停止を重ねない。
        // 凸の先端では法線が真下になる場合もあるため、法線Xの大きさで判定しない。
        // Rigidbodyの実衝突は維持するため、実際の垂直壁をすり抜けることはない。
        if (chainsawDigging.HasCeilingBodySupport)
            return stageSideBlocked;

        // 硬直・壁登り・敵への食い込みは既存の専用処理を優先する。
        if (playerMidCollider == null ||
            wallTopTimeRemaining > 0f ||
            IsImpactStunned ||
            chainsawDigging.Surface == ChainsawSurface.Wall ||
            chainsawDigging.Surface == ChainsawSurface.Enemy)
        {
            return stageSideBlocked;
        }

        // 壁へ向かう横移動だけを止める。
        // 上下移動と、壁から離れる方向への移動は残す。
        bool blocked = playerMidCollider.IsBlocked(velocity.x);

        if (blocked)
        {
            velocity.x = 0f;
        }

        // 歩行アニメーションに渡す速度も止める。
        if (playerMidCollider.IsBlocked(currentSpeed))
        {
            currentSpeed = 0f;
            blocked = true;
        }

        // 押し戻された先にも壁がある場合は、その方向への移動を止める。
        if (playerMidCollider.IsBlocked(knockbackVelocity))
        {
            knockbackVelocity = 0f;
        }

        // 攻撃自体は継続し、壁方向の踏み込みだけを終了する。
        if (playerMidCollider.IsBlocked(attackMoveDirection))
        {
            ClearAttackMovement();
            blocked = true;
        }

        return blocked || stageSideBlocked;
    }

    // 離散判定で動いている本体だけ、静的な壁への連続衝突判定を有効にする。
    private void EnableContinuousStageCollision()
    {
        if (playerRigidbody.isKinematic ||
            playerRigidbody.collisionDetectionMode != CollisionDetectionMode.Discrete)
            return;

        foreach (Collider body in wallTopBodyColliders)
        {
            if (body.attachedRigidbody == playerRigidbody && !body.isTrigger &&
                (body is BoxCollider || body is SphereCollider || body is CapsuleCollider))
            {
                playerRigidbody.collisionDetectionMode = CollisionDetectionMode.Continuous;
                return;
            }
        }
    }

    // 本体の重なりを直接照会し、壁の外か直前に通れた位置へ戻す。
    private bool TryRecoverFromWallPenetration(
        out (float normalX, Vector3 offset, bool wedged, Vector3 stageNormal) recovery,
        bool allowShallowSlopeContact = false)
    {
        recovery = default;
        if (!isActiveAndEnabled || IsImpactFrameFrozen || playerRigidbody.isKinematic)
            return false;

        // 強衝突の硬直で一時固定している場合も、座標の復帰だけは許可する。
        RigidbodyConstraints constraints = impactConstraintsHeld ? constraintsBeforeImpact : playerRigidbody.constraints;
        if (!TryGetPlayerBodyBounds(out Bounds bodyBounds))
            return false;

        bool allowX = (constraints & RigidbodyConstraints.FreezePositionX) == 0;
        bool allowY = (constraints & RigidbodyConstraints.FreezePositionY) == 0;
        if (!allowX && !allowY)
            return false;

        Vector3 position = playerRigidbody.position;
        if (TryFindStageSeparation(position, bodyBounds, allowX, allowY, out Vector3 separation,
                recordCeilingContact: true,
                allowShallowSlopeContact: allowShallowSlopeContact && allowY && !impactConstraintsHeld))
            return TryResolveStagePenetration(position, bodyBounds, allowX, allowY, separation, out recovery);

        int terrainLayers = playerParameter.groundRayLayers.value | ResolvedImpactTerrainLayers |
            chainsawDigging.TerrainLayerMask;
        if (!allowX || terrainLayers == 0)
            return false;

        if (!TryFindWallPush(position, bodyBounds, terrainLayers, out float pushX, out bool wedged,
                out bool hasOverlap))
        {
            // 押し出す横方向が見つからないだけなら、侵入前の退避位置を保持する。
            if (!hasOverlap)
                wallRecoverySafePosition = position;
            return false;
        }

        float normalX = Mathf.Sign(pushX);
        Vector3 candidate = position;
        float maxPush = bodyBounds.size.x;
        // 継ぎ目で複数の面が重なっていても、同じ方向の候補を順に検証する。
        for (int attempt = 0; attempt < WALL_RECOVERY_MAX_PUSHES && !wedged; attempt++)
        {
            candidate.x += pushX;
            if (Mathf.Abs(candidate.x - position.x) > maxPush)
                break;

            if (TryApplyWallRecovery(position, candidate, normalX, false, out recovery))
                return true;

            if (!TryFindWallPush(candidate, bodyBounds, terrainLayers, out pushX, out wedged, out _) ||
                pushX * normalX <= 0f)
                break;
        }

        // 狭い隙間や逆側の壁で押し出し先が塞がる場合は、直前の位置も照会してから戻す。
        if (!wallRecoverySafePosition.HasValue)
            return false;

        Vector3 previous = wallRecoverySafePosition.Value;
        previous.z = position.z;
        float maxDistance = wallRecoveryStepDistance + bodyBounds.size.magnitude;
        if ((previous - position).sqrMagnitude > maxDistance * maxDistance)
            return false;

        Vector3 previousX = new Vector3(previous.x, position.y, position.z);
        if (TryApplyWallRecovery(position, previousX, normalX, wedged, out recovery))
            return true;

        return (constraints & RigidbodyConstraints.FreezePositionY) == 0 &&
            TryApplyWallRecovery(position, previous, normalX, wedged, out recovery);
    }

    // Stageへの重なりを一つずつ解消し、全てのColliderが外に出た候補だけを採用する。
    private bool TryResolveStagePenetration(Vector3 position, Bounds bounds, bool allowX, bool allowY,
        Vector3 separation, out (float normalX, Vector3 offset, bool wedged, Vector3 stageNormal) recovery)
    {
        recovery = default;
        float reach = bounds.size.magnitude + STAGE_RECOVERY_CLEARANCE;
        Vector3 candidate = position;
        for (int attempt = 0; attempt < STAGE_RECOVERY_MAX_PUSHES && separation.sqrMagnitude > 0f; attempt++)
        {
            candidate += separation;
            Vector3 offset = candidate - position;
            if (offset.sqrMagnitude > reach * reach)
                break;

            if (!TryFindStageSeparation(candidate, bounds, allowX, allowY, out separation))
            {
                if (TryApplyStageRecovery(position, candidate, out recovery))
                    return true;
                break;
            }
        }

        // 複数の面に挟まれた場合は、記録した位置が今も空いていることを確認して戻す。
        if (!wallRecoverySafePosition.HasValue)
            return false;

        Vector3 previous = wallRecoverySafePosition.Value;
        previous.z = position.z;
        if (!allowX) previous.x = position.x;
        if (!allowY) previous.y = position.y;
        reach += wallRecoveryStepDistance;
        return (previous - position).sqrMagnitude <= reach * reach &&
            TryApplyStageRecovery(position, previous, out recovery);
    }

    // 本体とStageの実形状を照会し、直接解消する必要がある重なりの補正量を求める。
    private bool TryFindStageSeparation(Vector3 position, Bounds bounds, bool allowX, bool allowY,
        out Vector3 separation, bool recordCeilingContact = false, bool allowShallowSlopeContact = false)
    {
        separation = Vector3.zero;
        if (strictStageLayers == 0)
            return false;

        Vector3 offset = position - playerRigidbody.transform.position;
        int count = FindWallRecoveryOverlaps(bounds, offset, strictStageLayers);
        bool hasOverlap = false;
        foreach (Collider body in wallTopBodyColliders)
        {
            if (!IsWallRecoveryBody(body))
                continue;

            Transform bodyTransform = body.transform;
            for (int i = 0; i < count; i++)
            {
                Collider terrain = wallRecoveryOverlaps[i];
                if (!IsWallRecoveryPair(body, terrain) ||
                    !Physics.ComputePenetration(body, bodyTransform.position + offset, bodyTransform.rotation,
                        terrain, terrain.transform.position, terrain.transform.rotation,
                        out Vector3 direction, out float depth) || depth <= 0f)
                    continue;

                // 横から当たった先端では斜面方向へ押し上げず、分離法線に必要な横距離を使う。
                // 足元の通常斜面・真上の天井への補正は従来どおりにする。
                float tipOutward = playerMidCollider != null ? playerMidCollider.GetTipWallNormal(terrain, body) : 0f;
                // 通知より先に確認した横壁も、元の斜面方向ではなく横方向へ押し出す。
                if (CanUseStageSideWall())
                {
                    if (leftStageSideWall.body == body && IsValidStageSideWall(leftStageSideWall) &&
                        (terrain == leftStageSideWall.terrain || terrain == leftStageSideWall.secondTerrain) &&
                        leftStageSideWall.gap <= STAGE_SIDE_MIN_SKIN && direction.x > 0f)
                        tipOutward = leftStageSideWall.normalX;
                    if (rightStageSideWall.body == body && IsValidStageSideWall(rightStageSideWall) &&
                        (terrain == rightStageSideWall.terrain || terrain == rightStageSideWall.secondTerrain) &&
                        rightStageSideWall.gap <= STAGE_SIDE_MIN_SKIN && direction.x < 0f)
                        tipOutward = rightStageSideWall.normalX;
                }
                if (allowX && tipOutward * direction.x >= STAGE_TIP_MIN_FACE_COMPONENT)
                {
                    hasOverlap = true;
                    Vector3 sidePush = Vector3.right * tipOutward *
                        ((depth + STAGE_RECOVERY_CLEARANCE) / Mathf.Abs(direction.x));
                    if (sidePush.sqrMagnitude > separation.sqrMagnitude)
                        separation = sidePush;
                    continue;
                }

                // 通常の物理更新では、坂のごく浅い接触はRigidbodyの衝突解決に任せる。
                // 壁・天井・深い重なりと、座標変更後の検証には従来の押し出しを使う。
                if (allowShallowSlopeContact && IsShallowWalkableSlopeContact(body, terrain, direction, depth))
                    continue;

                hasOverlap = true;
                if (recordCeilingContact)
                    TryRecordStageCeilingPenetration(body, terrain, offset, direction, depth);

                Vector3 planar = new Vector3(allowX ? direction.x : 0f, allowY ? direction.y : 0f, 0f);
                Vector3 push = planar.sqrMagnitude >= 0.25f
                    ? planar * ((depth + STAGE_RECOVERY_CLEARANCE) / planar.sqrMagnitude)
                    : FindStagePlanarEscape(body.bounds, terrain.bounds, offset, allowX, allowY);
                if (push.sqrMagnitude > separation.sqrMagnitude)
                    separation = push;
            }
        }

        return hasOverlap;
    }

    // 接触余白内で、通常移動が可能な上向きの斜面かを確認する。
    private bool IsShallowWalkableSlopeContact(Collider body, Collider terrain, Vector3 direction, float depth)
    {
        float contactTolerance = Mathf.Min(WALL_RECOVERY_CLEARANCE, body.contactOffset + terrain.contactOffset);
        if (depth > contactTolerance || Mathf.Abs(direction.z) > 0.5f || direction.y <= 0f)
            return false;

        Vector3 normal = new Vector3(direction.x, direction.y, 0f).normalized;
        return normal.y >= GroundNormalThreshold && normal.y < playerParameter.flatGroundNormalY;
    }

    // 押し出す前の実際の重なりを使い、物理通知がなくてもジャンプの天井接触を確定する。
    private void TryRecordStageCeilingPenetration(Collider body, Collider terrain, Vector3 positionOffset,
        Vector3 direction, float depth)
    {
        if (ceilingFallGraceActive || ceilingFallGraceConsumed || direction.y >= 0f ||
            ceilingGraceApproachSpeed <= playerParameter.ceilingGraceMinimumUpwardSpeed ||
            !CanTrackCeilingJump())
            return;

        Bounds bodyBounds = body.bounds;
        bodyBounds.center += positionOffset;
        float reach = body.contactOffset + terrain.contactOffset + WALL_RECOVERY_CLEARANCE;
        // めり込んだぶんだけ始点を下げ、対象のColliderを直接調べる。
        float depthAlongY = depth / Mathf.Max(0.25f, -direction.y);
        float bottom = Mathf.Min(bodyBounds.center.y, bodyBounds.max.y - depthAlongY) - reach;
        float distance = bodyBounds.max.y + reach - bottom;
        for (int sample = -1; sample <= 1; sample++)
        {
            Vector3 origin = new Vector3(bodyBounds.center.x + bodyBounds.extents.x * 0.8f * sample,
                bottom, bodyBounds.center.z);
            if (!terrain.Raycast(new Ray(origin, Vector3.up), out RaycastHit hit, distance) ||
                !IsJumpCeilingFace(body, terrain, hit.normal))
                continue;

            if (IsStageSideContact(terrain, hit.point)) continue;
            KeepCeilingFallGraceContact(body, terrain, hit.point);
            return;
        }
    }

    // 天井への押し出しと、落下猶予の処理が同じ物理ステップで重なっているかを返す。
    private bool IsStageCeilingRecoveryDuringGrace(Vector3 normal)
    {
        return ceilingFallGraceActive &&
            normal.y <= -Mathf.Clamp(playerParameter.impactSurfaceNormalThreshold, 0.1f, 1f);
    }

    // 奥行き側の法線しか得られないときは、XY平面内で最短の外側候補を求める。
    private static Vector3 FindStagePlanarEscape(Bounds body, Bounds terrain, Vector3 offset, bool allowX, bool allowY)
    {
        body.center += offset;
        float left = terrain.min.x - body.max.x - STAGE_RECOVERY_CLEARANCE;
        float right = terrain.max.x - body.min.x + STAGE_RECOVERY_CLEARANCE;
        float down = terrain.min.y - body.max.y - STAGE_RECOVERY_CLEARANCE;
        float up = terrain.max.y - body.min.y + STAGE_RECOVERY_CLEARANCE;
        float x = Mathf.Abs(left) <= Mathf.Abs(right) ? left : right;
        float y = Mathf.Abs(down) <= Mathf.Abs(up) ? down : up;
        if (allowX && (!allowY || Mathf.Abs(x) <= Mathf.Abs(y)))
            return Vector3.right * x;
        return Vector3.up * y;
    }

    // 斜面は法線に向かう速度だけを止め、横壁のときは既存の横移動制限も使う。
    private bool TryApplyStageRecovery(Vector3 position, Vector3 candidate,
        out (float normalX, Vector3 offset, bool wedged, Vector3 stageNormal) recovery)
    {
        Vector3 offset = candidate - position;
        Vector3 normal = offset.sqrMagnitude > 0f ? offset / offset.magnitude : Vector3.zero;
        float normalX = Mathf.Abs(normal.x) >= 0.5f && Mathf.Abs(normal.y) < GroundNormalThreshold
            ? Mathf.Sign(normal.x) : 0f;
        return TryApplyWallRecovery(position, candidate, normalX, false, out recovery, normal);
    }

    // 押し出しを打ち消す速度だけを取り除き、離れる向きや壁に沿う移動は残す。
    private bool LimitMovementAfterWallRecovery(ref Vector3 velocity,
        (float normalX, Vector3 offset, bool wedged, Vector3 stageNormal) recovery)
    {
        if (IsStageCeilingRecoveryDuringGrace(recovery.stageNormal))
        {
            // 斜め天井に横から入る成分だけ止める。壁補正から下向き速度を作らない。
            bool blockedSideways = velocity.x * recovery.stageNormal.x < 0f;
            bool blockedVertical = velocity.y != 0f;
            if (blockedSideways) velocity.x = 0f;
            velocity.y = 0f;
            return blockedSideways || blockedVertical;
        }

        float intoStage = Vector3.Dot(velocity, recovery.stageNormal);
        if (intoStage < 0f) velocity -= recovery.stageNormal * intoStage;

        bool blockedX = velocity.x != 0f && (recovery.wedged || recovery.normalX * velocity.x < 0f);
        bool blockedY = recovery.stageNormal.sqrMagnitude == 0f && recovery.offset.y * velocity.y < 0f;
        if (blockedX) velocity.x = 0f;
        if (blockedY) velocity.y = 0f;
        if (recovery.wedged || recovery.normalX * currentSpeed < 0f) currentSpeed = 0f;
        return blockedX || blockedY || intoStage < 0f;
    }

    // 本体Colliderと周辺地形の実形状を確認し、左右それぞれに必要な押し出し量を集める。
    private bool TryFindWallPush(Vector3 position, Bounds bodyBounds, int terrainLayers,
        out float pushX, out bool wedged, out bool hasOverlap)
    {
        hasOverlap = false;
        Vector3 offset = position - playerRigidbody.transform.position;
        int count = FindWallRecoveryOverlaps(bodyBounds, offset, terrainLayers);
        float pushLeft = 0f;
        float pushRight = 0f;
        foreach (Collider body in wallTopBodyColliders)
        {
            if (!IsWallRecoveryBody(body))
                continue;

            Transform bodyTransform = body.transform;
            Bounds currentBounds = body.bounds;
            currentBounds.center += offset;
            for (int i = 0; i < count; i++)
            {
                Collider terrain = wallRecoveryOverlaps[i];
                if (!IsWallRecoveryPair(body, terrain) ||
                    !Physics.ComputePenetration(body, bodyTransform.position + offset, bodyTransform.rotation,
                        terrain, terrain.transform.position, terrain.transform.rotation,
                        out Vector3 direction, out float depth) ||
                    depth <= WALL_RECOVERY_CLEARANCE)
                    continue;

                hasOverlap = true;
                float amount = GetWallPushX(currentBounds, terrain.bounds, position, direction, depth);
                pushLeft = Mathf.Min(pushLeft, amount);
                pushRight = Mathf.Max(pushRight, amount);
            }
        }

        wedged = pushLeft < 0f && pushRight > 0f;
        pushX = pushRight >= -pushLeft ? pushRight : pushLeft;
        return pushX != 0f;
    }

    // 横の壁面を優先する。深い重なりで別軸の法線が返った場合は、侵入前の側を確認する。
    private float GetWallPushX(Bounds body, Bounds wall, Vector3 position, Vector3 direction, float depth)
    {
        bool isSideWall = Mathf.Abs(direction.x) >= 0.5f &&
            Mathf.Abs(direction.y) < GroundNormalThreshold && Mathf.Abs(direction.z) <= 0.5f;
        if (wallRecoverySafePosition.HasValue &&
            (isSideWall || (depth > WALL_RECOVERY_DEEP_OVERLAP &&
                body.center.y > wall.min.y && body.center.y < wall.max.y)))
        {
            Vector3 previousOffset = wallRecoverySafePosition.Value - position;
            bool wasAtWallHeight = body.min.y + previousOffset.y < wall.max.y &&
                body.max.y + previousOffset.y > wall.min.y;
            if (wasAtWallHeight)
            {
                if ((!isSideWall || direction.x > 0f) && body.max.x + previousOffset.x <= wall.min.x)
                    return wall.min.x - body.max.x - WALL_RECOVERY_CLEARANCE;
                if ((!isSideWall || direction.x < 0f) && body.min.x + previousOffset.x >= wall.max.x)
                    return wall.max.x - body.min.x + WALL_RECOVERY_CLEARANCE;
            }
        }

        return isSideWall ? (depth + WALL_RECOVERY_CLEARANCE) / direction.x : 0f;
    }

    // 候補位置に本体が入ることを確認し、壁へ戻る成分だけを止めて復帰する。
    private bool TryApplyWallRecovery(Vector3 position, Vector3 destination, float normalX, bool wedged,
        out (float normalX, Vector3 offset, bool wedged, Vector3 stageNormal) recovery, Vector3 stageNormal = default)
    {
        recovery = default;
        Vector3 offset = destination - position;
        float minimumOffset = stageNormal.sqrMagnitude > 0f ? 0f : WALL_RECOVERY_CLEARANCE;
        if (offset.sqrMagnitude == 0f || offset.sqrMagnitude < minimumOffset * minimumOffset ||
            !IsPlayerBodyDestinationClear(destination))
            return false;

        bool preserveCeilingGrace = IsStageCeilingRecoveryDuringGrace(stageNormal);
        if (preserveCeilingGrace && offset.y < 0f && ceilingGraceBody != null && ceilingGraceTerrain != null)
        {
            // 微小な位置補正を接点へ反映する。横移動や大きな離脱は再照会で検出する。
            float contactRange = ceilingGraceBody.contactOffset + ceilingGraceTerrain.contactOffset +
                WALL_RECOVERY_CLEARANCE;
            if (-offset.y <= contactRange)
                ceilingGraceRecoveryOffsetY = Mathf.Min(contactRange, ceilingGraceRecoveryOffsetY - offset.y);
        }

        playerRigidbody.position = destination;
        wallRecoverySafePosition = destination;
        recovery = (normalX, offset, wedged, stageNormal);
        pendingCornerCorrection = Vector3.zero;
        ceilingCornerJumpPending = false;
        Vector3 velocity = playerRigidbody.linearVelocity;
        debugVelocityBeforeWall = velocity;
        bool cancelVerticalMotion = offset.y * velocity.y < 0f;
        LimitMovementAfterWallRecovery(ref velocity, recovery);
        if (wedged || normalX * knockbackVelocity < 0f) knockbackVelocity = 0f;
        if (wedged || normalX * damageKnockbackVelocityX < 0f) damageKnockbackVelocityX = 0f;
        if (wedged || normalX * attackMoveDirection < 0f) ClearAttackMovement();
        if (wedged || normalX * wallJumpHorizontalVelocity < 0f) wallJumpDirectionHoldRemaining = 0f;
        if (wedged || normalX * diggingReleaseVelocity.x < 0f) ClearDiggingReleaseMomentum();

        if (cancelVerticalMotion && !preserveCeilingGrace)
        {
            ascentStartSpeed = 0f;
            fallElapsedTime = 0f;
        }

        playerRigidbody.linearVelocity = velocity;
        lastDiggingPhysicsVelocity = velocity;
        debugVelocityAfterWall = velocity;
        debugCurrentSpeed = velocity.x;
        debugWallBlocked = true;
        return true;
    }

    // 候補位置で頭や胴体が、地形や別の物理Colliderに重ならないことを確認する。
    private bool IsPlayerBodyDestinationClear(Vector3 destination)
    {
        if (!TryGetPlayerBodyBounds(out Bounds bodyBounds))
            return false;

        Vector3 offset = destination - playerRigidbody.transform.position;
        int count = FindWallRecoveryOverlaps(bodyBounds, offset, Physics.AllLayers);
        foreach (Collider body in wallTopBodyColliders)
        {
            if (!IsWallRecoveryBody(body))
                continue;

            Transform bodyTransform = body.transform;
            for (int i = 0; i < count; i++)
            {
                Collider other = wallRecoveryOverlaps[i];
                if (IsWallRecoveryPair(body, other) &&
                    Physics.ComputePenetration(body, bodyTransform.position + offset, bodyTransform.rotation,
                        other, other.transform.position, other.transform.rotation,
                        out _, out float depth) &&
                    depth > ((strictStageLayers & (1 << other.gameObject.layer)) != 0 ? 0f : WALL_RECOVERY_CLEARANCE))
                    return false;
            }
        }

        return true;
    }

    // 本体全体の周辺を一度だけ照会する。密集時はバッファを広げて候補の欠落を防ぐ。
    private int FindWallRecoveryOverlaps(Bounds bodyBounds, Vector3 offset, int layers)
    {
        Vector3 interpolationOffset = playerRigidbody.position - playerRigidbody.transform.position;
        Vector3 padding = new Vector3(Mathf.Abs(interpolationOffset.x),
            Mathf.Abs(interpolationOffset.y), Mathf.Abs(interpolationOffset.z));
        while (true)
        {
            int count = Physics.OverlapBoxNonAlloc(bodyBounds.center + offset, bodyBounds.extents + padding,
                wallRecoveryOverlaps, Quaternion.identity, layers, QueryTriggerInteraction.Ignore);
            if (count < wallRecoveryOverlaps.Length)
                return count;

            System.Array.Resize(ref wallRecoveryOverlaps, wallRecoveryOverlaps.Length * 2);
        }
    }

    // トリガーや衝突無視の相手を補正の対象から外す。
    private bool IsWallRecoveryPair(Collider body, Collider other)
    {
        return other != null && !other.isTrigger && other.attachedRigidbody != playerRigidbody &&
            !Physics.GetIgnoreCollision(body, other) && CanCollideForWallRecovery(body, other);
    }

    // レイヤー行列とCollider・Rigidbodyの個別指定から、物理衝突する組み合わせを判定する。
    private bool CanCollideForWallRecovery(Collider body, Collider other)
    {
        int bodyLayer = body.gameObject.layer;
        int otherLayer = other.gameObject.layer;
        int bodyLayerBit = 1 << bodyLayer;
        int otherLayerBit = 1 << otherLayer;
        bool layerCollision = !Physics.GetIgnoreLayerCollision(bodyLayer, otherLayer);

        Rigidbody otherBody = other.attachedRigidbody;
        int bodyIncludes = body.includeLayers.value | playerRigidbody.includeLayers.value;
        int bodyExcludes = body.excludeLayers.value | playerRigidbody.excludeLayers.value;
        int otherIncludes = other.includeLayers.value | (otherBody != null ? otherBody.includeLayers.value : 0);
        int otherExcludes = other.excludeLayers.value | (otherBody != null ? otherBody.excludeLayers.value : 0);

        bool bodyDecision = (bodyExcludes & otherLayerBit) == 0 &&
            (layerCollision || (bodyIncludes & otherLayerBit) != 0);
        bool otherDecision = (otherExcludes & bodyLayerBit) == 0 &&
            (layerCollision || (otherIncludes & bodyLayerBit) != 0);
        if (bodyDecision == otherDecision)
            return bodyDecision;

        bool bodyOverride = ((bodyIncludes | bodyExcludes) & otherLayerBit) != 0;
        bool otherOverride = ((otherIncludes | otherExcludes) & bodyLayerBit) != 0;
        if (!bodyOverride) return otherDecision;
        if (!otherOverride) return bodyDecision;
        if (body.layerOverridePriority == other.layerOverridePriority) return false;
        return body.layerOverridePriority > other.layerOverridePriority ? bodyDecision : otherDecision;
    }

    // プレイヤーのRigidbodyに属する、有効な物理Colliderを判定する。
    private bool IsWallRecoveryBody(Collider body)
    {
        return body != null && body.enabled && body.gameObject.activeInHierarchy &&
            !body.isTrigger && body.attachedRigidbody == playerRigidbody;
    }

    // アニメーション更新後のポーズに、床食い込み中の坂の角度を重ねる。
    private void LateUpdate()
    {
        if (IsImpactFrameFrozen) HoldImpactFramePose();
        else UpdateFloorDiggingVisual();
        FollowAttackTrails();
    }

    // 手動指定を優先し、未指定なら物理判定を含まないモデルの親を探す。
    private Transform FindFloorDiggingTiltTarget()
    {
        if (floorDiggingModelRoot != null)
        {
            if (CanTiltFloorDiggingModel(floorDiggingModelRoot)) return floorDiggingModelRoot;

            if (alignFloorDiggingVisual)
                Debug.LogWarning("Floor Digging Model Rootには、接地判定や本体Colliderを含まない子モデルを指定してください。", this);
            return null;
        }

        if (CanTiltFloorDiggingModel(visualRoot)) return visualRoot;

        foreach (SkinnedMeshRenderer renderer in GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            Transform candidate = renderer.transform;
            Transform rootBone = renderer.rootBone;

            // メッシュと骨が別の枝にある場合は、両方を含む親までたどる。
            while (candidate != transform && rootBone != null && !rootBone.IsChildOf(candidate))
                candidate = candidate.parent;

            if (!CanTiltFloorDiggingModel(candidate)) continue;

            // モデル全体を一緒に傾けるため、安全に回せる範囲で親まで広げる。
            while (CanTiltFloorDiggingModel(candidate.parent))
                candidate = candidate.parent;

            return candidate;
        }

        return null;
    }

    // モデルを回転させてもRigidbody、接地位置、本体Colliderを動かさないことを確認する。
    private bool CanTiltFloorDiggingModel(Transform candidate)
    {
        if (candidate == null || candidate == transform || !candidate.IsChildOf(transform) ||
            groundCheckTransform.IsChildOf(candidate))
            return false;

        foreach (Collider bodyCollider in wallTopBodyColliders)
        {
            if (bodyCollider != null && !bodyCollider.isTrigger && bodyCollider.transform.IsChildOf(candidate))
                return false;
        }

        return true;
    }

    // 移動に採用した床の法線から、親の左右反転を考慮した表示用の傾きを作る。
    private void UpdateFloorDiggingVisual()
    {
        if (!alignFloorDiggingVisual || floorDiggingTiltTarget == null ||
            chainsawDigging == null || !chainsawDigging.isActiveAndEnabled ||
            chainsawDigging.Surface != ChainsawSurface.Floor)
        {
            RestoreFloorDiggingVisual();
            return;
        }

        Vector3 normal = chainsawDigging.SurfaceNormal;
        Transform parent = floorDiggingTiltTarget.parent;
        if (normal.y <= 0f || normal.x == 0f || parent == null)
        {
            RestoreFloorDiggingVisual();
            return;
        }

        Vector3 localLevel = parent.InverseTransformVector(Vector3.right);
        Vector3 localTangent = parent.InverseTransformVector(new Vector3(normal.y, -normal.x, 0f));
        Quaternion pose = floorDiggingTiltTarget.localRotation;

        // Animatorが姿勢を更新した場合だけ補正の基準を取り直し、傾きを毎フレーム加算しない。
        if (!floorDiggingVisualApplied || !pose.Equals(floorDiggingAppliedRotation))
            floorDiggingRotationBeforeTilt = pose;

        Quaternion tilt = Quaternion.FromToRotation(localLevel, localTangent);
        floorDiggingTiltTarget.localRotation = tilt * floorDiggingRotationBeforeTilt;
        floorDiggingAppliedRotation = floorDiggingTiltTarget.localRotation;
        floorDiggingVisualApplied = true;
    }

    // 平地・離脱・死亡時は、この処理が加えた傾きだけを戻す。
    private void RestoreFloorDiggingVisual()
    {
        if (floorDiggingVisualApplied && floorDiggingTiltTarget != null &&
            floorDiggingTiltTarget.localRotation.Equals(floorDiggingAppliedRotation))
            floorDiggingTiltTarget.localRotation = floorDiggingRotationBeforeTilt;

        floorDiggingVisualApplied = false;
    }

    // 入力方向に合わせて、従来どおり見た目のXスケールを切り替える。
    private void ApplyFacingRotation()
    {
        if (visualRoot == null)
        {
            return;
        }

        // 移動計算と共通の向きから反転し、回転による反転を重ねない。
        Vector3 scale = visualRoot.localScale;
        scale.x = facingDirection < 0f ? -1f : 1f;
        visualRoot.localScale = scale;
        visualRoot.localRotation = rightFacingRotation;
    }

    private bool weakAttackHoldActive;
    private bool weakAttackSeparationPending;
    private bool weakFollowVelocityApplied;
    private bool postAttackDiggingPressed;
    private float postAttackDiggingMove;

    private AttackTrail weakStartTrail;

    // 攻撃が終了した斬撃は、残り時間だけ再生しながら次の食い込み停止の対象から外す。
    private void ReleaseWeakStartEffect()
    {
        if (weakStartTrail == null) return;

        weakStartTrail.SetPaused(IsImpactFrameFrozen, Time.timeAsDouble);
        weakStartTrail = null;
    }

    // 初段命中後の食い込み中は、踏み込みと入力による移動を止める。
    public void BeginWeakAttackHold()
    {
        ClearCeilingJumpRelease();
        weakAttackHoldActive = true;
        weakAttackSeparationPending = true;
        RefreshAttackTrailPause();
        ClearAttackMovement();
        playerRigidbody.linearVelocity = Vector3.zero;
    }

    // 画面のXY平面で本体が重なる場合、プレイヤーを元の側へ必要な距離だけ離す。
    private void SeparateWeakAttackBodies()
    {
        if ((playerRigidbody.constraints & RigidbodyConstraints.FreezePositionX) != 0 ||
            !chainsawDigging.TryGetWeakAttackSeparationTarget(out Bounds targetBounds, out float gap) ||
            !TryGetPlayerBodyBounds(out Bounds bodyBounds))
            return;

        // 補間された見た目の座標と、現在の物理座標との差を打ち消す。
        Vector3 currentPosition = playerRigidbody.position;
        bodyBounds.center += currentPosition - playerRigidbody.transform.position;
        if (bodyBounds.max.x <= targetBounds.min.x || bodyBounds.min.x >= targetBounds.max.x ||
            bodyBounds.max.y <= targetBounds.min.y || bodyBounds.min.y >= targetBounds.max.y)
            return;

        float centerDeltaX = bodyBounds.center.x - targetBounds.center.x;
        float side = Mathf.Approximately(centerDeltaX, 0f)
            ? -Mathf.Sign(facingDirection)
            : Mathf.Sign(centerDeltaX);
        float offsetX = side < 0f
            ? targetBounds.min.x - bodyBounds.max.x - gap
            : targetBounds.max.x - bodyBounds.min.x + gap;

        Vector3 destination = currentPosition + Vector3.right * offsetX;
        if ((offsetX != 0f &&
                !CanSweepPlayerBody(Vector3.right * Mathf.Sign(offsetX), Mathf.Abs(offsetX))) ||
            !IsPlayerBodyDestinationClear(destination))
            return;

        playerRigidbody.position = destination;
        chainsawDigging.OffsetWeakEnemyFollow(destination - currentPosition);
    }

    // 敵の移動に合わせ、プレイヤー本体が地形や別のColliderに入らない範囲で追従速度を設定する。
    private void FollowWeakAttackTarget(float deltaTime)
    {
        if (deltaTime <= 0f || !chainsawDigging.TryGetWeakEnemyFollowPosition(out Vector3 target))
            return;

        Vector3 current = playerRigidbody.position;
        Vector3 requested = target - current;
        requested.z = 0f;
        RigidbodyConstraints constraints = playerRigidbody.constraints;
        if ((constraints & RigidbodyConstraints.FreezePositionX) != 0) requested.x = 0f;
        if ((constraints & RigidbodyConstraints.FreezePositionY) != 0) requested.y = 0f;
        if (requested.sqrMagnitude <= 0f) return;

        int terrainLayers = strictStageLayers | playerParameter.groundRayLayers.value | ResolvedImpactTerrainLayers;
        Vector3 allowed = chainsawDigging.LimitEnemyDiggingDisplacement(requested,
            stopAtEnemyBody: false, additionalTerrainLayers: terrainLayers);
        bool checkedDestination = false;

        // 下降が床に止められた場合、元の位置から下方向を制限して横移動を照会し直す。
        if (requested.y < allowed.y && Mathf.Abs(requested.x) > Mathf.Abs(allowed.x))
        {
            Vector3 floorFollow = new Vector3(requested.x, allowed.y, 0f);
            Vector3 floorAllowed = chainsawDigging.LimitEnemyDiggingDisplacement(floorFollow,
                stopAtEnemyBody: false, additionalTerrainLayers: terrainLayers);
            if (Mathf.Abs(floorAllowed.x) > Mathf.Abs(allowed.x) &&
                IsPlayerBodyDestinationClear(current + floorAllowed))
            {
                allowed = floorAllowed;
                checkedDestination = true;
            }
        }

        if (allowed.sqrMagnitude <= 0f ||
            (!checkedDestination && !IsPlayerBodyDestinationClear(current + allowed))) return;

        playerRigidbody.linearVelocity = allowed / deltaTime;
        weakFollowVelocityApplied = true;
    }

    // 弱攻撃の食い込み停止を解除し、通常の物理制御へ戻す。
    public void EndWeakAttackHold()
    {
        // 接続を終えたら追従速度を残さず、振り抜きや落下の制御へ戻す。
        if (weakFollowVelocityApplied && playerRigidbody != null && !playerRigidbody.isKinematic)
            playerRigidbody.linearVelocity = Vector3.zero;
        weakFollowVelocityApplied = false;
        weakAttackHoldActive = false;
        weakAttackSeparationPending = false;
        RefreshAttackTrailPause();
    }

    // 弱攻撃は1回のアニメーションだけ実行し、連打で次段を予約しない。
    void Slash()
    {
        if (!IsAttacking)
        {
            jumpPending = false;
            bool groundedBeforeAttack = IsGrounded();
            // 弱攻撃のブレンド元として、食い込みの見た目の姿勢を残しておく。
            chainsawDigging.Cancel(true, keepAnimationPose: true);

            isAirAttackCombo = !groundedBeforeAttack;
            StartSlash(1);
            if (!IsAttacking) playerAnimator.ExitDiggingImmediately();
        }

    }

    // 攻撃の再生完了と、Animatorの遷移でステートを抜けた場合の両方を処理する。
    void UpdateSlash()
    {
        if (!IsAttacking || Time.timeScale <= 0f) return;
        if (playerAnimator.UsesAnimatorWeakAttackExit)
        {
            playerAnimator.SetWeakAttackExit(!weakAttackHoldActive, CanResumeDiggingAfterSlash());
            SynchronizeAnimatorWeakAttackExit();
            if (!IsAttacking) return;
        }

        if (Time.frameCount == attackStartFrame) return;

        if (!playerAnimator.TryGetAttackPlayback(out float progress, out bool exitedAttackState,
            out bool transitioningToIdle))
        {
            if (!playerAnimator.UsesAnimatorWeakAttackExit && exitedAttackState && attackStateObserved && !weakAttackHoldActive)
            {
                // Animatorが選んだ遷移先を使い、必要なら長押し中の食い込みへ切り替える。
                FinishSlash(false);
                return;
            }

            stateWaitTime += Time.deltaTime;

            if (attackStateObserved || stateWaitTime > 0.5f)
            {
                Debug.LogWarning(
                    "攻撃が中断されたか、攻撃ステートを再生できませんでした。" +
                    "Animator設定を確認してください。",
                    this
                );

                CancelAttack();
            }

            return;
        }

        attackStateObserved = true;

        if (playerAnimator.UsesAnimatorWeakAttackExit) return;

        // 旧Controllerを使う場合は、従来の再生終了判定で遷移を要求する。
        if (progress >= 1f || (transitioningToIdle && !weakAttackHoldActive && CanResumeDiggingAfterSlash()))
        {
            FinishSlash(!transitioningToIdle);
        }
    }

    // Animatorが出口を選んだ後で、攻撃を閉じて選ばれた食い込みを開始する。
    public void SynchronizeAnimatorWeakAttackExit()
    {
        if (!IsAttacking || weakAttackHoldActive || Time.timeScale <= 0f) return;

        if (!attackStateObserved && playerAnimator.TryGetAttackProgress(out _))
            attackStateObserved = true;
        if (!playerAnimator.TryGetWeakAttackExit(attackStateObserved, out bool startsDigging)) return;

        if (!CompleteSlash(startsDigging, adoptAnimatorTransition: true) && startsDigging)
        {
            playerAnimator.EndSlash(true);
        }
    }

    // 地上・空中の攻撃を開始し、開始に成功した場合に対応するエフェクトを1回生成する。
    void StartSlash(int step)
    {
        // 食い込み付き弱攻撃は専用SOで開始し、振り抜き命中時まで保持する。
        AttackData data = isAirAttackCombo && airWeakAttackFinisherData != null
            ? airWeakAttackFinisherData
            : weakAttackFinisherData;
        if (data == null)
        {
            Debug.LogError("食い込み付き弱攻撃のWeak Attack Finisher Dataを設定してください。", this);
            CancelAttack();
            return;
        }

        bool startedInAir = isAirAttackCombo;

        // 弱攻撃入力時に確定した空中判定でモーションを選び、途中着地では切り替えない。
        if (!playerAnimator.StartSlash(step, data, isAirAttackCombo))
        {
            CancelAttack();
            return;
        }

        slashStep = step;
        CurrentAttackData = data;

        // 次段の開始時に接地状態を再判定する。
        // 空中で始めたコンボでも、着地後に開始する段は踏み込みを許可する。
        // 1撃目はSlashで判定した開始状態を維持する。
        if (step > 1)
        {
            isAirAttackCombo = !IsGrounded();
        }

        BeginAttackMovement(data);

        IsAttacking = true;
        CapturePostAttackDiggingInput();
        nextSlashReserved = false;

        attackStartFrame = Time.frameCount;
        attackStateObserved = false;
        stateWaitTime = 0f;

        // モーション選択に使った攻撃開始時の空中判定で、生成するエフェクトを選ぶ。
        pendingSwingEffect = startedInAir ? airSwingEffect : groundSwingEffect;
        pendingStartEffect = startedInAir ? airAttackEffect : groundAttackEffect;
    }

    // Animation Eventで、攻撃開始時に選んだ演出を一度だけ再生する。
    public void PlayWeakSwingEffect()
    {
        if (!IsAttacking) return;

        MovementEffectSetting startEffect = pendingStartEffect;
        MovementEffectSetting swingEffect = pendingSwingEffect;
        pendingStartEffect = null;
        pendingSwingEffect = null;

        SpawnMovementEffect(startEffect, true);
        if (swingEffect != startEffect)
        {
            SpawnMovementEffect(swingEffect, true);
        }
    }

    private void BeginAttackMovement(AttackData data)
    {
        ClearAttackMovement();

        if (data == null ||
            isAirAttackCombo ||
            !IsGrounded())
        {
            return;
        }

        float distance = Mathf.Max(0f, data.attackMoveRange);

        if (distance <= 0f)
        {
            return;
        }

        float duration = Mathf.Max(
            0.01f,
            data.attackMoveDuration
        );

        attackMoveTimeRemaining = duration;
        attackMoveSpeed = distance / duration;
        attackMoveDirection = facingDirection < 0f ? -1f : 1f;
    }

    private float TakeAttackMoveSpeed(float deltaTime)
    {
        if (!IsAttacking || !IsGrounded())
        {
            ClearAttackMovement();
            return 0f;
        }

        if (deltaTime <= 0f ||
            attackMoveTimeRemaining <= 0f)
        {
            return 0f;
        }

        // 最後のステップは残り時間分だけ移動させる。
        float stepTime = Mathf.Min(
            deltaTime,
            attackMoveTimeRemaining
        );

        float speed =
            attackMoveDirection *
            attackMoveSpeed *
            stepTime /
            deltaTime;

        attackMoveTimeRemaining = Mathf.Max(
            0f,
            attackMoveTimeRemaining - stepTime
        );

        return speed;
    }

    private void ClearAttackMovement()
    {
        attackMoveTimeRemaining = 0f;
        attackMoveSpeed = 0f;
        attackMoveDirection = 0f;
    }

    // 弱攻撃後の食い込み用に、ボタンと横入力を同じフレームで記録する。
    private void CapturePostAttackDiggingInput()
    {
        if (!IsAttacking) return;

        if (input.WedgieInput)
        {
            postAttackDiggingPressed = true;
            postAttackDiggingMove = ReadHorizontalMoveInput();
        }
        else if (input.WedgieHeld && postAttackDiggingMove == 0f)
        {
            postAttackDiggingMove = ReadHorizontalMoveInput();
        }
    }

    // 旧Animatorの攻撃終了時は、食い込みが成立しなければ待機へ戻す。
    void FinishSlash(bool returnToIdle)
    {
        if (!CompleteSlash(allowDigging: true, adoptAnimatorTransition: false) && returnToIdle)
            playerAnimator.ReturnToIdleAfterSlash();
    }

    // 当たり判定を閉じ、攻撃終了後の最初の食い込み判定へ予約した向きを渡す。
    private bool CompleteSlash(bool allowDigging, bool adoptAnimatorTransition)
    {
        bool resumeDigging = allowDigging && CanResumeDiggingAfterSlash();
        float move = postAttackDiggingMove != 0f ? postAttackDiggingMove : ReadHorizontalMoveInput();

        playerAnimator.EndSlash(false);
        ClearSlashState();
        // 弱攻撃の出口を抜けた時点から、通常の食い込みが再開できるまで待つ。
        chainsawDigging.BeginPreparationCooldown();
        if (!resumeDigging) return false;

        if (move != 0f)
        {
            facingDirection = Mathf.Sign(move);
            ApplyFacingRotation();
        }

        bool started = chainsawDigging.ResumeHeldDiggingAfterAttack(
            facingDirection, IsGrounded(), adoptAnimatorTransition, bufferedPress: true);
        keepBufferedDiggingFacingUntilTick |= started && move != 0f;
        return started;
    }

    // 弱攻撃から食い込みへ直接遷移できるかを、Animatorにも共通で返す。
    private bool CanResumeDiggingAfterSlash()
    {
        return !chainsawDigging.IsPreparationCooldownEnabled &&
            (postAttackDiggingPressed || input.WedgieHeld) && chainsawDigging.CanResumeHeldDigging &&
            wallTopTimeRemaining <= 0f && !ceilingJumpLaunchPending && ceilingJumpReleaseRemaining <= 0f;
    }

    public void CancelAttack()
    {
        if (playerAnimator != null)
        {
            playerAnimator.EndSlash(false);
        }

        ClearSlashState();
    }

    void ClearSlashState()
    {
        ReleaseWeakStartEffect();
        pendingStartEffect = null;
        pendingSwingEffect = null;
        EndWeakAttackHold();
        ClearAttackMovement();

        IsAttacking = false;
        postAttackDiggingPressed = false;
        postAttackDiggingMove = 0f;
        nextSlashReserved = false;
        slashStep = 0;
        CurrentAttackData = null;
        isAirAttackCombo = false;
    }

    private void CheckDiggingImpactSettings()
    {
        if (impactSettingsChecked || !enableDiggingImpact)
        {
            return;
        }

        impactSettingsChecked = true;

        ResolveImpactCameraShake();

        if (ResolvedImpactTerrainLayers == 0)
        {
            Debug.LogWarning(
                "食い込み硬直：DetectorのTerrain Layers、または" +
                "Impact Terrain Layersに地形Layerを設定してください。",
                this
            );
        }

        if (impactCameraShake == null ||
            !impactCameraShake.isActiveAndEnabled)
        {
            Debug.LogWarning(
                "食い込み硬直：有効なCameraShake_Systemを" +
                "Impact Camera Shakeに設定してください。" +
                "硬直だけは実行できます。",
                this
            );
        }
    }

    private void ResolveImpactCameraShake()
    {
        if (impactCameraShake != null)
        {
            return;
        }

        Camera mainCamera = Camera.main;

        if (mainCamera == null)
        {
            return;
        }

        impactCameraShake =
            mainCamera.GetComponentInParent<CameraShake_System>();

        if (impactCameraShake == null)
        {
            impactCameraShake =
                mainCamera.GetComponentInChildren<CameraShake_System>();
        }
    }

    private void UpdateFloorTravelImpact(Vector3 velocity)
    {
        ChainsawSurface surface = chainsawDigging.Surface;

        if (surface == ChainsawSurface.Floor)
        {
            // 床の食い込みで移動していた方向を記録する。
            floorTravelImpactArmed =
                Mathf.Abs(velocity.x) > 0.01f;

            floorTravelImpactDirection =
                floorTravelImpactArmed
                    ? Mathf.Sign(velocity.x)
                    : 0f;

            return;
        }

        // 床を離れた後も、元の方向へ移動していれば維持する。
        // 落下に移っても解除しない。
        //
        // 別の面への食い込み・停止・反転で解除する。
        if (surface != ChainsawSurface.None ||
            velocity.x * floorTravelImpactDirection <= 0.01f)
        {
            ResetFloorTravelImpact();
        }
    }

    private void ResetFloorTravelImpact()
    {
        floorTravelImpactArmed = false;
        floorTravelImpactDirection = 0f;
    }
    // 設定アセットの法線閾値と衝突速度を使い、上センサーから硬直を判定する。
    private bool TryBeginUpperSensorImpact()
    {
        if (Time.time < ceilingCornerGraceUntil)
            return false;

        if (!CanUseDiggingImpact ||
            IsImpactStunned ||
            !wallAscentImpactArmed ||
            lastDiggingPhysicsVelocity.y <= 0f)
        {
            return false;
        }

        if (!chainsawDigging.TryGetCeilingContact(
            out SensorChainsawContact ceiling))
        {
            return false;
        }

        int targetLayer = 1 << ceiling.Collider.gameObject.layer;

        if ((ResolvedImpactTerrainLayers & targetLayer) == 0)
        {
            return false;
        }

        Vector3 normal = ceiling.Normal;

        if (Mathf.Abs(normal.z) > 0.5f)
        {
            return false;
        }

        normal = new Vector3(
            normal.x,
            normal.y,
            0f
        ).normalized;

        if (normal.y > -playerParameter.impactSurfaceNormalThreshold)
        {
            return false;
        }

        // 天井の面へ向かう速度で判定する。
        float approachSpeed =
            -Vector3.Dot(lastDiggingPhysicsVelocity, normal);

        if (approachSpeed <
            Mathf.Max(0.01f, playerParameter.surfaceStickCollisionSpeed))
        {
            return false;
        }

        BeginDiggingImpactStun(0f, ChainsawSurface.Wall);
        return true;
    }
    // 設定アセットの閾値を使い、壁・天井への物理衝突で硬直を判定する。
    private void TryBeginDiggingImpact(Collision collision)
    {
        if (!isActiveAndEnabled ||
            !CanUseDiggingImpact ||
            IsImpactStunned ||
            playerRigidbody == null ||
            playerRigidbody.isKinematic ||
            chainsawDigging == null ||
            !chainsawDigging.isActiveAndEnabled)
        {
            return;
        }

        bool wasClimbing =
            wallAscentImpactArmed ||
            lastDiggingPhysicsSurface == ChainsawSurface.Wall;

        bool wasSliding =
            floorTravelImpactArmed ||
            lastDiggingPhysicsSurface == ChainsawSurface.Floor;

        bool wasCeilingTravel = lastDiggingPhysicsSurface == ChainsawSurface.Ceiling ||
            HasRecentCeilingTravelImpact;

        if (!wasClimbing && !wasSliding && !wasCeilingTravel)
        {
            return;
        }

        for (int i = 0; i < collision.contactCount; i++)
        {
            ContactPoint contact = collision.GetContact(i);
            Collider target = contact.otherCollider;

            if (target == null || target.isTrigger)
            {
                continue;
            }

            int targetLayer = 1 << target.gameObject.layer;

            if ((ResolvedImpactTerrainLayers & targetLayer) == 0)
            {
                continue;
            }

            if (target.transform == transform ||
                target.transform.IsChildOf(transform))
            {
                continue;
            }

            Vector3 normal = contact.normal;

            if (Mathf.Abs(normal.z) > 0.5f)
            {
                continue;
            }

            normal = new Vector3(
                normal.x,
                normal.y,
                0f
            ).normalized;

            bool hitsCeiling =
                wasClimbing &&
                normal.y <= -playerParameter.impactSurfaceNormalThreshold &&
                lastDiggingPhysicsVelocity.y > 0f;

            // 歩行可能な上向きの面は、食い込み中も壁衝突として扱わない。
            bool isWalkableSlope =
                normal.y >= Mathf.Clamp(
                    playerParameter.groundRayNormalThreshold,
                    0.1f,
                    1f);

            bool hitsWall =
                (wasSliding || wasCeilingTravel) &&
                !isWalkableSlope &&
                Mathf.Abs(normal.y) < playerParameter.impactSurfaceNormalThreshold;

            // 頭部の角を通過している間は、天井硬直だけ抑制する。
            if (hitsCeiling && Time.time < ceilingCornerGraceUntil)
                continue;

            if (!hitsCeiling && !hitsWall)
            {
                continue;
            }

            float approachSpeed =
                -Vector3.Dot(lastDiggingPhysicsVelocity, normal);
            // センサー解除や壁停止で今回の速度が0になっていても、衝突直前の天井移動で判定する。
            if (hitsWall && wasCeilingTravel && HasRecentCeilingTravelImpact)
                approachSpeed = Mathf.Max(approachSpeed, -Vector3.Dot(ceilingTravelImpactVelocity, normal));

            if (approachSpeed <
                Mathf.Max(0.01f, playerParameter.surfaceStickCollisionSpeed))
            {
                continue;
            }

            BeginDiggingImpactStun(
                hitsWall ? Mathf.Sign(normal.x) : 0f,
                hitsCeiling ? ChainsawSurface.Wall : wasSliding ? ChainsawSurface.Floor : ChainsawSurface.Ceiling
            );

            return;
        }
    }
    // 設定アセットの時間と揺れの値を使い、硬直とカメラシェイクを開始する。
    private void BeginDiggingImpactStun(float bounceDirection, ChainsawSurface origin)
    {
        ClearCeilingJumpRelease();
        ResetCeilingTravelImpact();
        ClearDiggingReleaseMomentum();
        impactBufferedAction = ImpactBufferedAction.None;
        ResetCeilingFallGrace(false);
        // 硬直終了後に衝突前のジャンプ猶予を持ち越さない。
        lastGroundedTime = float.NegativeInfinity;
        ResetFloorTravelImpact();
        wallAscentImpactArmed = false;

        if (logDiggingImpact)
        {
            Debug.Log(
                "食い込み強衝突：硬直開始（" +
                (bounceDirection == 0f ? "天井" : "壁") +
                "）",
                this
            );
        }

        impactStunRemaining =
            Mathf.Max(0.01f, playerParameter.diggingImpactStunDuration);
        playerSound?.PlayImpact(origin);

        // 床→壁の場合は、硬直終了後に既存ののけぞりを行う。
        impactBounceDirection = bounceDirection;

        chainsawDigging.Cancel(true);
        chainsawDigging.TryTakeWallBounce(out _);

        CancelAttack();

        jumpPending = false;
        pendingJumpPower = 0f;
        pendingJumpCount = 0;

        knockbackVelocity = 0f;
        knockbackHopPending = false;

        currentSpeed = 0f;
        wallTravelSpeed = 0f;
        ascentStartSpeed = 0f;
        fallElapsedTime = 0f;

        lastDiggingPhysicsVelocity = Vector3.zero;
        lastDiggingPhysicsSurface = ChainsawSurface.None;

        input.ResetInput();

        // 硬直前の制約を保存してから固定する。
        constraintsBeforeImpact = playerRigidbody.constraints;
        impactConstraintsHeld = true;

        playerRigidbody.linearVelocity = Vector3.zero;
        playerRigidbody.angularVelocity = Vector3.zero;
        playerRigidbody.constraints = RigidbodyConstraints.FreezeAll;

        playerAnimator.SetSpeed(0f);

        debugCurrentSpeed = 0f;
        debugSpeedBonus = 0f;
        debugTargetSpeed = 0f;

        ResolveImpactCameraShake();

        if (impactCameraShake != null &&
            impactCameraShake.isActiveAndEnabled)
        {
            impactCameraShake.Shake(
                playerParameter.impactShakeDuration,
                playerParameter.impactShakeMagnitude
            );
        }
    }

    // 初段ジャンプ用の最終接地時刻を記録し、使用済みの猶予を解除する。
    private void UpdateCoyoteTime()
    {
        ChainsawSurface surface = chainsawDigging.Surface;

        if (jumpPending ||
            jumpsUsed > 0 ||
            IsImpactStunned ||
            knockbackHopPending ||
            knockbackVelocity != 0f ||
            surface == ChainsawSurface.Wall ||
            surface == ChainsawSurface.Ceiling ||
            surface == ChainsawSurface.Enemy)
        {
            lastGroundedTime = float.NegativeInfinity;
            return;
        }

        // 本体の支持を確認できた時刻だけを記録する。
        // 下り追従や前方の先読みだけでコヨーテタイムを延長しない。
        if (HasJumpGroundSupport())
        {
            lastGroundedTime = Time.time;
        }
    }

    // 操作を停止し、通常の無効化処理とリスポーン専用の状態初期化を行う。
    public void PrepareForRespawn()
    {
        // OnDisableで接地・壁・角補正・硬直・攻撃・食い込みを解除する。
        enabled = false;

        // 既存のOnDisableで初期化されていない移動状態を解除する。
        knockbackVelocity = 0f;
        knockbackHopPending = false;
        pendingJumpPower = 0f;
        wallTravelSpeed = 0f;
        ascentStartSpeed = 0f;
        fallElapsedTime = 0f;
        ignoreGroundUntil = 0f;

        attackStartFrame = 0;
        attackStateObserved = false;
        stateWaitTime = 0f;

        // 食い込み解除後に残る可能性がある反発予約を消費する。
        if (chainsawDigging != null)
        {
            chainsawDigging.TryTakeWallBounce(out _);
        }

        if (playerAnimator != null)
        {
            playerAnimator.SetSpeed(0f);
        }

        ClearRespawnInput();
    }

    // 演出中や操作再開直前に、予約されている入力を破棄する。
    public void ClearRespawnInput()
    {
        if (input != null)
        {
            input.ResetInput();
        }
    }

    // 復活時の向きを、見た目・カメラ参照値・食い込み判定へ反映する。
    public void SetRespawnFacing(bool faceRight)
    {
        facingDirection = faceRight ? 1f : -1f;
        ApplyFacingRotation();

        if (chainsawDigging != null)
        {
            chainsawDigging.SetFacingDirection(facingDirection);
        }
    }
    // 実行中の硬直残り時間を減らし、終了時に設定アセットの速度で押し戻す。
    private bool TickDiggingImpactStun(float deltaTime)
    {
        if (!IsImpactStunned)
        {
            return false;
        }

        // Updateより先に物理更新が来ても、入力リセット前に押下を保持する。
        CaptureImpactBufferedInput();
        playerRigidbody.linearVelocity = Vector3.zero;
        playerRigidbody.angularVelocity = Vector3.zero;

        lastDiggingPhysicsVelocity = Vector3.zero;
        lastDiggingPhysicsSurface = ChainsawSurface.None;

        debugRotationSpeed = chainsawAccelerator.CurrentSpeed;

        input.ResetInput();

        impactStunRemaining = Mathf.Max(
            0f,
            impactStunRemaining - deltaTime
        );

        if (!IsImpactStunned)
        {
            RestoreImpactConstraints();

            if (impactBounceDirection != 0f)
            {
                knockbackVelocity =
                    impactBounceDirection * playerParameter.wallKnockbackSpeed;

                knockbackHopPending = true;
            }

            impactBounceDirection = 0f;
        }

        return true;
    }

    private void RestoreImpactConstraints()
    {
        if (!impactConstraintsHeld)
        {
            return;
        }

        if (playerRigidbody != null)
        {
            playerRigidbody.constraints = constraintsBeforeImpact;
        }

        impactConstraintsHeld = false;
    }

    // 接地・食い込み・攻撃などの実行状態を解除し、物理設定を復元する。
    void OnDisable()
    {
        if (IsImpactFrameFrozen) impactFrameOwner.CancelForPlayer(this);
        ClearStageSideWalls();
        pendingWalkableCrest = default;
        wallRecoverySafePosition = null;
        wallRecoveryStepDistance = 0f;
        diggingContactSlowStart = float.NegativeInfinity;
        keepBufferedDiggingFacingUntilTick = false;
        impactBufferedDiggingMove = 0f;
        enemyReboundBufferedMove = 0f;
        enemyReboundActive = false;
        enemyReboundInputPending = false;
        ClearEnemyReleaseFlight();
        foreach (var trail in attackTrails)
            if (trail.Effect != null) Destroy(trail.Effect.gameObject);
        attackTrails.Clear();
        weakStartTrail = null;
        ClearWallTopClimb();
        ClearCeilingJumpRelease();
        ResetCeilingTravelImpact();
        ClearDiggingReleaseMomentum();
        if (chainsawDigging != null)
            chainsawDigging.MovementDiggingReleased -= BeginDiggingReleaseMomentum;
        impactBufferedAction = ImpactBufferedAction.None;
        // 死亡などでControllerが停止しても、床の傾きを見た目に残さない。
        RestoreFloorDiggingVisual();
        ResetCeilingFallGrace(true);
        walkEffectRemaining = 0f;
        effectGroundStateInitialized = false;
        variableJumpActive = false;
        jumpReleased = false;
        jumpHoldElapsed = 0f;
        if (enabledJumpHoldAction && jumpHoldAction != null && jumpHoldAction.action != null)
            jumpHoldAction.action.Disable();
        enabledJumpHoldAction = false;
        CancelDamageStun(false);
        if (groundProbe != null) groundProbe.Clear();
        debugGroundCollider = null;
        debugGroundSource = "未接地";
        isGroundedByRay = false;
        groundNormal = Vector3.up;
        // 再有効化時に以前の接地時刻を持ち越さない。
        lastGroundedTime = float.NegativeInfinity;
        isGroundedByRay = false;
        // 再有効化時に、古い壁や先端の接触情報を持ち越さない。
        if (playerMidCollider != null)
        {
            playerMidCollider.ClearContacts();
        }
        ResetFloorTravelImpact();
        wallAscentImpactArmed = false;
        pendingCornerCorrection = Vector3.zero;
        ceilingCornerJumpPending = false;
        ceilingCornerGraceUntil = 0f;
        impactSettingsChecked = false;
        RestoreImpactConstraints();

        impactStunRemaining = 0f;
        impactBounceDirection = 0f;
        wallJumpStunRemaining = 0f;
        wallJumpDirectionHoldRemaining = 0f;
        wallJumpLaunchPending = false;
        pendingWallJumpVelocity = Vector3.zero;
        wallJumpHorizontalVelocity = 0f;
        lastDiggingPhysicsVelocity = Vector3.zero;
        lastDiggingPhysicsSurface = ChainsawSurface.None;
        jumpsUsed = 0;
        pendingJumpCount = 0;
        jumpPending = false;
        currentSpeed = 0f;

        // 再有効化時に、以前の壁登りの速度方式を持ち越さない。
        useDirectWallSpeed = false;
        wallTravelSpeed = 0f;

        if (chainsawDigging != null)
        {
            chainsawDigging.Cancel(true);
        }

        if (playerRigidbody != null)
        {
            playerRigidbody.useGravity = originalUseGravity;
        }

        if (playerAnimator != null)
        {
            playerAnimator.EndSlash(true);
        }

        ClearSlashState();

        if (input != null)
        {
            input.ResetInput();
        }
    }

    private static readonly int SLASH_PROGRESS = Shader.PropertyToID("_Progress");
    private static readonly int SLASH_ALPHA = Shader.PropertyToID("_GlobalAlpha");
    private MaterialPropertyBlock slashProperties;

    // 斬撃シェーダーを使う粒子だけに、その攻撃の進行度を反映する。
    private void SetSlashProgress(ParticleSystemRenderer[] renderers, float progress)
    {
        slashProperties ??= new MaterialPropertyBlock();
        foreach (var renderer in renderers)
        {
            if (renderer == null || renderer.sharedMaterial == null ||
                !renderer.sharedMaterial.HasProperty(SLASH_PROGRESS)) continue;
            renderer.GetPropertyBlock(slashProperties);
            slashProperties.SetFloat(SLASH_PROGRESS, progress);
            slashProperties.SetFloat(SLASH_ALPHA, 1f);
            renderer.SetPropertyBlock(slashProperties);
        }
    }

    private sealed class AttackTrail
    {
        internal Transform Effect;
        internal Transform Tip;
        internal Quaternion Offset;
        internal Vector3 Scale;
        internal ParticleSystemRenderer[] Renderers;
        internal float Progress;
        internal bool Reverse;
        internal double ExpiresAt;
        internal double LastProgressTime;
        private double pausedAt = double.NaN;
        private readonly List<(ParticleSystem particles, float speed)> pausedParticles = new();
        private readonly List<(Animator animator, float speed)> pausedAnimators = new();

        internal bool IsPaused => !double.IsNaN(pausedAt);

        // 一時停止した粒子とAnimatorを、そのフレームの見た目のまま維持して続きから再開する。
        internal void SetPaused(bool paused, double now)
        {
            if (IsPaused == paused || Effect == null) return;

            if (paused)
            {
                pausedAt = now;
                foreach (var particles in Effect.GetComponentsInChildren<ParticleSystem>(true))
                {
                    // Stop後にEmitした粒子も保持するため、シミュレーション速度を止める。
                    var main = particles.main;
                    pausedParticles.Add((particles, main.simulationSpeed));
                    main.simulationSpeed = 0f;
                }

                foreach (var animator in Effect.GetComponentsInChildren<Animator>(true))
                {
                    pausedAnimators.Add((animator, animator.speed));
                    animator.speed = 0f;
                }
                return;
            }

            ExpiresAt += now - pausedAt;
            LastProgressTime = now;
            pausedAt = double.NaN;
            foreach (var entry in pausedParticles)
            {
                if (entry.particles == null) continue;
                var main = entry.particles.main;
                main.simulationSpeed = entry.speed;
            }
            foreach (var entry in pausedAnimators)
                if (entry.animator != null) entry.animator.speed = entry.speed;
            pausedParticles.Clear();
            pausedAnimators.Clear();
        }
    }

    private readonly List<AttackTrail> attackTrails = new();

    // インパクトフレームでは全斬撃を止め、弱攻撃の食い込みでは開始演出だけを止める。
    private void RefreshAttackTrailPause()
    {
        double now = Time.timeAsDouble;
        foreach (AttackTrail trail in attackTrails)
        {
            if (trail.Effect != null)
                trail.SetPaused(IsImpactFrameFrozen || (weakAttackHoldActive && trail == weakStartTrail), now);
        }
    }

    // 寿命とシェーダーの進行を更新し、インパクトフレーム中は放出口の姿勢も固定する。
    private void FollowAttackTrails()
    {
        double now = Time.timeAsDouble;
        for (int i = attackTrails.Count - 1; i >= 0; i--)
        {
            var trail = attackTrails[i];
            if (trail.Effect == null || trail.Tip == null || (!trail.IsPaused && now >= trail.ExpiresAt))
            {
                if (trail.Effect != null) Destroy(trail.Effect.gameObject);
                if (trail == weakStartTrail) weakStartTrail = null;
                attackTrails.RemoveAt(i);
                continue;
            }
            if (IsImpactFrameFrozen) continue;

            if (trail.Progress < 1f && !trail.IsPaused)
            {
                float elapsed = (float)(now - trail.LastProgressTime);
                trail.Progress = Mathf.Min(1f, trail.Progress + elapsed / Mathf.Max(0.01f, playerParameter.slashEffectDuration));
                trail.LastProgressTime = now;
                SetSlashProgress(trail.Renderers, trail.Reverse ? 1f - trail.Progress : trail.Progress);
            }
            ApplyAttackTrailPose(trail.Effect, trail.Tip, trail.Offset, trail.Scale);
        }
    }

    // 武器の鏡映を含む座標軸から放出口の姿勢を作り、元のエフェクトの大きさを保つ。
    private void ApplyAttackTrailPose(Transform effect, Transform tip, Quaternion offset, Vector3 scale)
    {
        Quaternion rotation = tip.rotation * offset;
        if (facingDirection < 0f)
        {
            // プレイヤーの左右軸に対して、右向き時の放出方向を鏡写しにする。
            Vector3 right = visualRoot != null ? visualRoot.right : transform.right;
            Vector3 forward = Vector3.Reflect(rotation * Vector3.forward, right);
            Vector3 up = Vector3.Reflect(rotation * Vector3.up, right);
            rotation = Quaternion.LookRotation(forward, up);
            scale.x = -scale.x;
        }

        effect.SetPositionAndRotation(tip.position, rotation);
        effect.localScale = scale;
    }

    // Prefabと放出口の参照に対応する寿命を、プレイヤーのSOから取得する。
    private float GetMovementEffectLifetime(MovementEffectSetting setting)
    {
        if (setting == walkEffect) return playerParameter.walkEffectLifetime;
        if (setting == jumpEffect) return playerParameter.jumpEffectLifetime;
        if (setting == doubleJumpEffect) return playerParameter.doubleJumpEffectLifetime;
        if (setting == landingEffect) return playerParameter.landingEffectLifetime;
        if (setting == groundAttackEffect) return playerParameter.groundAttackEffectLifetime;
        if (setting == airAttackEffect) return playerParameter.airAttackEffectLifetime;
        if (setting == groundSwingEffect) return playerParameter.groundSwingEffectLifetime;
        return playerParameter.airSwingEffectLifetime;
    }

    // 設定した空オブジェクトから生成し、攻撃時は刃先への追従を登録して再生と寿命を設定する。
    private void SpawnMovementEffect(MovementEffectSetting setting, bool followSpawnPoint = false)
    {
        if (setting == null || setting.Prefab == null || setting.SpawnPoint == null)
            return;

        GameObject instance = Instantiate(setting.Prefab, setting.SpawnPoint.position,
            setting.SpawnPoint.rotation * setting.Prefab.transform.rotation);
        float lifetime = Mathf.Max(0.01f, GetMovementEffectLifetime(setting));
        AttackTrail attackTrail = null;
        if (followSpawnPoint)
        {
            Quaternion offset = setting.Prefab.transform.rotation;
            Vector3 scale = setting.Prefab.transform.localScale;
            ApplyAttackTrailPose(instance.transform, setting.SpawnPoint, offset, scale);
            var slashRenderers = instance.GetComponentsInChildren<ParticleSystemRenderer>(true);
            // 攻撃開始時に選ばれた地上用の演出は、シェーダーの終端から再生する。
            bool reverse = setting == groundAttackEffect || setting == groundSwingEffect;
            SetSlashProgress(slashRenderers, reverse ? 1f : 0f);
            double now = Time.timeAsDouble;
            attackTrail = new AttackTrail
            {
                Effect = instance.transform,
                Tip = setting.SpawnPoint,
                Offset = offset,
                Scale = scale,
                Renderers = slashRenderers,
                Reverse = reverse,
                ExpiresAt = now + lifetime,
                LastProgressTime = now - Time.deltaTime
            };
            // 地上・空中とも放出済みの斬撃を放出口へ追従させ、高速移動中の置き去りを防ぐ。
            foreach (var particles in instance.GetComponentsInChildren<ParticleSystem>(true))
            {
                // 自動再生で設定前に出た粒子を消し、座標空間を確定してから下の共通処理で再生する。
                particles.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                var main = particles.main;
                main.simulationSpace = ParticleSystemSimulationSpace.Local;
                var trails = particles.trails;
                if (trails.enabled) trails.worldSpace = false;
            }
            // カメラ向きの粒子は、攻撃開始時の向きに合わせてテクスチャも左右反転する。
            if (facingDirection < 0f)
            {
                foreach (var renderer in instance.GetComponentsInChildren<ParticleSystemRenderer>(true))
                {
                    if (renderer.renderMode != ParticleSystemRenderMode.Billboard ||
                        (renderer.alignment != ParticleSystemRenderSpace.View &&
                         renderer.alignment != ParticleSystemRenderSpace.Facing))
                        continue;

                    Vector3 flip = renderer.flip;
                    flip.x = 1f - flip.x;
                    renderer.flip = flip;
                }
            }
            foreach (var trail in instance.GetComponentsInChildren<TrailRenderer>(true))
                trail.Clear();
        }
        instance.SetActive(true);
        // Play On AwakeがオフのParticleSystemにも対応する。子の非表示設定は維持する。
        foreach (ParticleSystem particles in instance.GetComponentsInChildren<ParticleSystem>())
        {
            if (!particles.isPlaying) particles.Play(false);
        }
        if (attackTrail == null)
        {
            Destroy(instance, lifetime);
            return;
        }

        if (setting == groundAttackEffect || setting == airAttackEffect)
        {
            ReleaseWeakStartEffect();
            weakStartTrail = attackTrail;
        }
        attackTrails.Add(attackTrail);
        attackTrail.SetPaused(IsImpactFrameFrozen || (weakAttackHoldActive && attackTrail == weakStartTrail), Time.timeAsDouble);
    }

    // 接地移動中の足音を鳴らし、歩行クリップ登録時は従来の視覚効果も生成する。
    private void TickWalkEffect(float deltaTime)
    {
        bool movingOnGround = !IsAttacking && !IsDamageStunned && !IsImpactStunned &&
            wallJumpStunRemaining <= 0f && !wallJumpLaunchPending && !jumpPending &&
            chainsawDigging != null && !chainsawDigging.IsDigging &&
            HasJumpGroundSupport() && Time.time >= ignoreGroundUntil &&
            Mathf.Abs(playerRigidbody.linearVelocity.x) > 0.01f;
        playerSound?.TickFootstep(movingOnGround && !enemyReboundActive && knockbackVelocity == 0f &&
            !knockbackHopPending && wallTopTimeRemaining <= 0f && ReadHorizontalMoveInput() != 0f);
        if (!movingOnGround || !IsWalkEffectAnimationPlaying())
        {
            walkEffectRemaining = 0f;
            return;
        }

        walkEffectRemaining -= deltaTime;
        if (walkEffectRemaining > 0f) return;
        SpawnMovementEffect(walkEffect);
        walkEffectRemaining = Mathf.Max(0.02f, playerParameter.walkEffectInterval);
    }

    // 現在と遷移先のクリップを確認し、名前を推測せず登録済み歩行モーションを判別する。
    private bool IsWalkEffectAnimationPlaying()
    {
        if (movementEffectAnimator == null || !movementEffectAnimator.isActiveAndEnabled ||
            movementEffectAnimator.runtimeAnimatorController == null || movementEffectAnimator.speed <= 0f ||
            playerParameter.walkEffectAnimatorLayer < 0 || playerParameter.walkEffectAnimatorLayer >= movementEffectAnimator.layerCount ||
            walkEffectClips == null || walkEffectClips.Length == 0)
            return false;

        if (playerParameter.walkEffectAnimatorLayer > 0 &&
            movementEffectAnimator.GetLayerWeight(playerParameter.walkEffectAnimatorLayer) < playerParameter.walkEffectMinimumWeight)
            return false;

        AnimatorStateInfo current = movementEffectAnimator.GetCurrentAnimatorStateInfo(playerParameter.walkEffectAnimatorLayer);
        movementEffectAnimator.GetCurrentAnimatorClipInfo(playerParameter.walkEffectAnimatorLayer, movementEffectClipInfos);
        if (Mathf.Abs(current.speed * current.speedMultiplier) > 0.001f && ContainsWalkEffectClip())
            return true;

        if (!movementEffectAnimator.IsInTransition(playerParameter.walkEffectAnimatorLayer)) return false;
        AnimatorStateInfo next = movementEffectAnimator.GetNextAnimatorStateInfo(playerParameter.walkEffectAnimatorLayer);
        movementEffectAnimator.GetNextAnimatorClipInfo(playerParameter.walkEffectAnimatorLayer, movementEffectClipInfos);
        return Mathf.Abs(next.speed * next.speedMultiplier) > 0.001f && ContainsWalkEffectClip();
    }

    // ブレンドの重みが十分あるクリップが、歩行用として登録されているか確認する。
    private bool ContainsWalkEffectClip()
    {
        foreach (AnimatorClipInfo info in movementEffectClipInfos)
        {
            if (info.clip == null || info.weight < playerParameter.walkEffectMinimumWeight) continue;
            foreach (AnimationClip clip in walkEffectClips)
                if (clip != null && clip == info.clip) return true;
        }
        return false;
    }

    // 実際のジャンプ用支持が空中から接地へ戻った瞬間だけ着地エフェクトを出す。
    // 複数回の接地照会でも経過時間を重複加算せず、初期配置や復活では出さない。
    private void ObserveLandingEffect()
    {
        bool supported = HasJumpGroundSupport();
        if (!effectGroundStateInitialized)
        {
            effectGroundStateInitialized = true;
            effectWasSupported = supported;
            effectAirStartedAt = Time.time;
            return;
        }

        if (!supported && effectWasSupported)
            effectAirStartedAt = Time.time;

        if (supported && !effectWasSupported &&
            Time.time - effectAirStartedAt >= playerParameter.landingEffectMinimumAirSeconds &&
            !jumpPending && !wallJumpLaunchPending && wallJumpStunRemaining <= 0f &&
            chainsawDigging != null && !chainsawDigging.IsDigging)
        {
            playerSound?.PlayLand();
            SpawnMovementEffect(landingEffect);
        }

        effectWasSupported = supported;
    }

#if UNITY_EDITOR
    // 既存のPrefab・シーンの値をSOへ移すために、元のシリアライズ名を保持する。
    [SerializeField, HideInInspector] private string numericSettingsMigrationAssetGuid;
    [SerializeField, HideInInspector] private int walkEffectAnimatorLayer;
    [SerializeField, HideInInspector] private float walkEffectInterval = 0.15f;
    [SerializeField, HideInInspector] private float walkEffectMinimumWeight = 0.1f;
    [SerializeField, HideInInspector] private float landingEffectMinimumAirSeconds = 0.08f;
    [SerializeField, HideInInspector]
    private AnimationCurve diggingReleaseMomentumCurve =
        AnimationCurve.Linear(0f, 1f, 0.6f, 0f);
    [SerializeField, HideInInspector] private float uphillDiggingReleaseSpeedMultiplier = 1.5f;
    [SerializeField, HideInInspector] private float directWallSpeedDivisor = 100f;
    [SerializeField, HideInInspector] private float wallTopMaxRise = 0.85f;
    [SerializeField, HideInInspector] private float wallTopMoveSpeed = 8f;
    [SerializeField, HideInInspector] private float diggingContactSpeedMultiplier = 0.8f;
    [SerializeField, HideInInspector] private float diggingContactRecoverySeconds = 0.2f;
    [SerializeField, HideInInspector] private float ceilingJumpReleaseSpeed = 6f;
    [SerializeField, HideInInspector] private float ceilingJumpReleaseDuration = 0.12f;
    [SerializeField, HideInInspector] private LayerMask impactTerrainLayers;
    [SerializeField, HideInInspector] private float slashEffectDuration = 0.25f;
#endif
}
