using System;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 攻撃固有の設定を表す基底クラス。
    /// </summary>
    [Serializable]
    public abstract class BossAttackParameters
    {
        // 旧アセットではPrefabの設定を引き続き利用する。移行済みアセットのみSOを正とする。
        [SerializeField, HideInInspector] private int tuningVersion;
        public bool HasMigratedTuning => tuningVersion >= 1;

        public abstract BossAttackType Type { get; }
        public abstract float GetPreparationTime(bool hasShield);
        public abstract float GetDamageMultiplier(bool hasShield);

        public static BossAttackParameters Create(BossAttackType type)
        {
            BossAttackParameters result = type switch
            {
                BossAttackType.ShieldBash => new BossShieldBashParameters(),
                BossAttackType.ShieldThrow => new BossShieldThrowParameters(),
                BossAttackType.Thrust => new BossThrustParameters(),
                BossAttackType.VerticalSlash => new BossVerticalSlashParameters(),
                BossAttackType.Laser => new BossLaserParameters(),
                _ => throw new ArgumentOutOfRangeException(nameof(type))
            };
            result.tuningVersion = 1;
            return result;
        }
    }

    /// <summary>
    /// 突き・縦切りに共通する1状態分の設定。
    /// </summary>
    [Serializable]
    public sealed class BossMeleeVariant
    {
        [SerializeField, Min(0f)] private float preparationTime;
        [SerializeField, Min(0f)] private float activeTime;
        [SerializeField, Min(0f)] private float damageMultiplier;
        [SerializeField, Min(0.01f)] private float animationSpeed;

        public float PreparationTime => preparationTime;
        public float ActiveTime => activeTime;
        public float DamageMultiplier => damageMultiplier;
        public float AnimationSpeed => animationSpeed;

        public BossMeleeVariant(
            float preparationTime,
            float activeTime,
            float damageMultiplier,
            float animationSpeed)
        {
            this.preparationTime = preparationTime;
            this.activeTime = activeTime;
            this.damageMultiplier = damageMultiplier;
            this.animationSpeed = animationSpeed;
        }
    }

    /// <summary>盾の攻撃用BoxColliderのローカル空間設定。</summary>
    [Serializable]
    public sealed class BossAttackBoxParameters
    {
        [SerializeField] private Vector3 size = new(0.455568f, 2.998536f, 1.2722175f);
        [SerializeField] private Vector3 center = new(0f, -0.38f, 0.002198279f);

        public Vector3 Size => new(Mathf.Max(0.01f, size.x), Mathf.Max(0.01f, size.y), Mathf.Max(0.01f, size.z));
        public Vector3 Center => center;
    }

    /// <summary>
    /// 盾を叩きつける攻撃の設定。
    /// </summary>
    [Serializable]
    public sealed class BossShieldBashParameters : BossAttackParameters
    {
        [SerializeField, Min(0f)] private float preparationTime = 0.5f;
        [SerializeField, Min(0f)] private float damageMultiplier = 1f;
        [SerializeField, Min(0.01f)] private float ascentDuration = 1f;
        [Tooltip("上昇と落下の上下速度の下限（ワールド単位/秒）。0なら元の速度。")]
        [SerializeField, Min(0f)] private float minVerticalSpeed;
        [SerializeField] private BossAttackEffect landingEffect;
        [SerializeField, Min(0f)] private float airHoldDuration = 0.5f;
        [SerializeField, Min(0.01f)] private float fallSpeed = 20f;
        [SerializeField, Min(0.01f)] private float shockwaveWidth = 8f;

        [Header("当たり判定")]
        [SerializeField] private BossAttackBoxParameters attackBox = new();
        [SerializeField, Min(0.01f)] private float shockwaveHeight = 2f;
        [SerializeField, Min(0.01f)] private float shockwaveDepth = 3f;

        public BossAttackBoxParameters AttackBox => attackBox;
        public float ShockwaveHeight => Mathf.Max(0.01f, shockwaveHeight);
        public float ShockwaveDepth => Mathf.Max(0.01f, shockwaveDepth);
        public override BossAttackType Type => BossAttackType.ShieldBash;
        public float AscentDuration => ascentDuration;
        public float MinVerticalSpeed => Mathf.Max(0f, minVerticalSpeed);
        public BossAttackEffect LandingEffect => landingEffect;
        public float AirHoldDuration => airHoldDuration;
        public float FallSpeed => fallSpeed;
        public float ShockwaveWidth => shockwaveWidth;

        public override float GetPreparationTime(bool hasShield) =>
            preparationTime;

        public override float GetDamageMultiplier(bool hasShield) =>
            damageMultiplier;
    }

    /// <summary>
    /// 盾投げの往路・待機・帰還設定。
    /// </summary>
    [Serializable]
    public sealed class BossShieldThrowParameters : BossAttackParameters
    {
        private enum ReturnEffectDuration
        {
            [InspectorName("時間指定")] Timed,
            [InspectorName("帰還完了まで")] UntilReturn
        }

        [SerializeField, Min(0f)] private float preparationTime = 0.5f;
        [SerializeField, Min(0f)] private float damageMultiplier = 0.4f;
        [SerializeField, Min(0.01f)] private float outboundDuration = 3f;
        [SerializeField, Min(0f)] private float returnDelay = 4f;
        [SerializeField, Min(0.01f)] private float returnMaxSpeed = 10f;
        [SerializeField, Min(0f)] private float returnDistance = 0.12f;
        [SerializeField, Min(0f)] private float arcHeight = 4f;
        [Tooltip("投擲弧で上下に移動する際の速度の下限（ワールド単位/秒）。0なら元の速度。")]
        [SerializeField, Min(0f)] private float minVerticalSpeed;
        [SerializeField] private BossAttackEffect landingEffect;
        [SerializeField] private BossAttackEffect returnEffect;
        [SerializeField, InspectorName("帰還エフェクトの表示時間")]
        [Tooltip("時間指定では Return Effect の Lifetime が上限です。どちらも盾の帰還完了・中断時に終了します。")]
        private ReturnEffectDuration returnEffectDuration;
        [SerializeField, Min(0.01f)] private float accelerationDuration = 2f;
        [SerializeField]
        private AnimationCurve accelerationCurve =
            AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        [Header("帰還・地面検出")]
        [SerializeField, Min(0f)] private float groundRayHeight = 1f;
        [SerializeField, Min(0f)] private float groundRayDistance = 50f;
        [SerializeField, Min(0f)] private float returnInitialSpeed = 0.2f;
        [SerializeField, Min(0.01f)] private float catchBlendDistance = 1.25f;
        [Header("当たり判定")]
        [SerializeField] private BossAttackBoxParameters attackBox = new();

        [SerializeField, Range(0f, 1f)] private float releasePose = 0.5f;

        public float ReleasePose => Mathf.Clamp01(releasePose);
        public float GroundRayHeight => Mathf.Max(0f, groundRayHeight);
        public float GroundRayDistance => Mathf.Max(0f, groundRayDistance);
        public float ReturnInitialSpeed => Mathf.Max(0f, returnInitialSpeed);
        public float CatchBlendDistance => Mathf.Max(0.01f, catchBlendDistance);
        public BossAttackBoxParameters AttackBox => attackBox;
        public override BossAttackType Type => BossAttackType.ShieldThrow;
        public float OutboundDuration => outboundDuration;
        public float ReturnDelay => returnDelay;
        public float ReturnMaxSpeed => Mathf.Max(0.01f, returnMaxSpeed);
        public float ReturnDistance => returnDistance;
        public float ArcHeight => arcHeight;
        public float MinVerticalSpeed => Mathf.Max(0f, minVerticalSpeed);
        public BossAttackEffect LandingEffect => landingEffect;
        public BossAttackEffect ReturnEffect => returnEffect;
        internal bool UseReturnEffectLifetime => returnEffectDuration == ReturnEffectDuration.Timed;
        public float AccelerationDuration => accelerationDuration;
        public AnimationCurve AccelerationCurve => accelerationCurve;

        public override float GetPreparationTime(bool hasShield) =>
            preparationTime;

        public override float GetDamageMultiplier(bool hasShield) =>
            damageMultiplier;
    }

    /// <summary>
    /// チェーンソーによる突きの設定。
    /// </summary>
    [Serializable]
    public sealed class BossThrustParameters : BossAttackParameters
    {
        [Header("盾あり")]
        [SerializeField]
        private BossMeleeVariant shielded =
            new(1f, 2f, 0.5f, 1f);

        [Header("盾なし")]
        [SerializeField]
        private BossMeleeVariant unshielded =
            new(0.9f, 1f, 0.6f, 1.2f);

        [Header("仮モーション")]
        [SerializeField, Range(0f, 45f)] private float maxThrustTilt = 12f;
        [SerializeField, Min(0f)] private float thrustDistance = 2f;
        [SerializeField, Min(0f)] private float thrustPullbackDistance = 0.5f;

        [Header("突きの投影判定（Prefabメッシュ基準）")]
        [SerializeField] private Vector3 hitboxScaleMultiplier = Vector3.one;
        [SerializeField] private Vector3 hitboxOffset = Vector3.zero;

        public Vector3 HitboxScaleMultiplier => new(Mathf.Max(0.01f, hitboxScaleMultiplier.x),
            Mathf.Max(0.01f, hitboxScaleMultiplier.y), Mathf.Max(0.01f, hitboxScaleMultiplier.z));
        public Vector3 HitboxOffset => hitboxOffset;
        public float MaxThrustTilt => Mathf.Clamp(maxThrustTilt, 0f, 45f);
        public float ThrustDistance => Mathf.Max(0f, thrustDistance);
        public float ThrustPullbackDistance => Mathf.Max(0f, thrustPullbackDistance);
        public override BossAttackType Type => BossAttackType.Thrust;

        public BossMeleeVariant GetVariant(bool hasShield) =>
            hasShield ? shielded : unshielded;

        public override float GetPreparationTime(bool hasShield) =>
            GetVariant(hasShield).PreparationTime;

        public override float GetDamageMultiplier(bool hasShield) =>
            GetVariant(hasShield).DamageMultiplier;
    }

    /// <summary>
    /// チェーンソーによる縦切りの設定。
    /// </summary>
    public enum VerticalSlashDropMode { Anchor, Distance }

    [Serializable]
    public sealed class BossVerticalSlashParameters : BossAttackParameters
    {
        [Header("盾あり")]
        [SerializeField]
        private BossMeleeVariant shielded =
            new(0.75f, 1f, 0.8f, 1f);

        [Header("盾なし")]
        [SerializeField]
        private BossMeleeVariant unshielded =
            new(1f, 1f, 0.85f, 0.95f);

        [Header("武器モーション")]
        [SerializeField, Range(-180f, 180f)] private float raiseAngle = -90f;
        [SerializeField, Range(-180f, 180f)] private float finishAngle = 90f;

        [Header("縦切りの当たり判定")]
        [SerializeField, Min(0.01f)] private float hitboxRadius = 2f;
        [SerializeField] private Vector3 hitboxOffset = Vector3.zero;
        [SerializeField] private Vector3 hitboxLocalForward = Vector3.left;
        [SerializeField] private VerticalSlashDropMode dropMode = VerticalSlashDropMode.Anchor;
        [SerializeField, Min(0f)] private float dropDistance = 2f;
        [SerializeField, Min(0f)] private float rectangleWidthPadding = 0.5f;

        [SerializeField, Min(0.01f)] private float trailLifetime = 0.16f;

        public float TrailLifetime => Mathf.Max(0.01f, trailLifetime);
        public float HitboxRadius => Mathf.Max(0.01f, hitboxRadius);
        public Vector3 HitboxOffset => hitboxOffset;
        public Vector3 HitboxLocalForward => hitboxLocalForward;
        public VerticalSlashDropMode DropMode => dropMode;
        public float DropDistance => Mathf.Max(0f, dropDistance);
        public float RectangleWidthPadding => Mathf.Max(0f, rectangleWidthPadding);

        public override BossAttackType Type => BossAttackType.VerticalSlash;
        public float RaiseAngle => raiseAngle;
        public float FinishAngle => finishAngle;

        public BossMeleeVariant GetVariant(bool hasShield) =>
            hasShield ? shielded : unshielded;

        public override float GetPreparationTime(bool hasShield) =>
            GetVariant(hasShield).PreparationTime;

        public override float GetDamageMultiplier(bool hasShield) =>
            GetVariant(hasShield).DamageMultiplier;
    }

    /// <summary>
    /// レーザーの1状態分の設定。
    /// </summary>
    [Serializable]
    public sealed class BossLaserVariant
    {
        [SerializeField, Min(0f)] private float preparationTime;
        [SerializeField, Min(1)] private int shotCount;
        [SerializeField, Min(0.01f)] private float speed;
        [SerializeField, Min(0f)] private float aimWidth;
        [SerializeField, Min(0f)] private float damageMultiplier;

        public float PreparationTime => preparationTime;
        public int ShotCount => shotCount;
        public float Speed => speed;
        public float AimWidth => aimWidth;
        public float DamageMultiplier => damageMultiplier;

        public BossLaserVariant(
            float preparationTime,
            int shotCount,
            float speed,
            float aimWidth,
            float damageMultiplier)
        {
            this.preparationTime = preparationTime;
            this.shotCount = shotCount;
            this.speed = speed;
            this.aimWidth = aimWidth;
            this.damageMultiplier = damageMultiplier;
        }
    }

    /// <summary>
    /// レーザー連射攻撃の設定。
    /// </summary>
    [Serializable]
    public sealed class BossLaserParameters : BossAttackParameters
    {
        [Header("共通")]
        [SerializeField, Min(0f)] private float shotInterval = 0.5f;
        [SerializeField] private BossAttackEffect impactEffect = new();

        [Header("盾あり")]
        [SerializeField]
        private BossLaserVariant shielded =
            new(1f, 5, 10f, 3f, 0.1f);

        [Header("盾なし")]
        [SerializeField]
        private BossLaserVariant unshielded =
            new(1f, 8, 12.5f, 5f, 0.1f);

        [Header("弾の移動と当たり判定")]
        [Tooltip("AIの最大射程とは独立した飛翔距離（寿命の計算に使用）。")]
        [SerializeField, Min(0.01f)] private float projectileTravelDistance = 50f;
        [SerializeField, Min(0f)] private float projectileLifetimePadding = 1f;
        [SerializeField, Min(0.01f)] private float sweepRadius = 0.075f;
        [SerializeField, Min(0.01f)] private float capsuleRadius = 0.49999997f;
        [SerializeField, Min(0.01f)] private float capsuleHeight = 0.99999994f;

        public float ProjectileTravelDistance => Mathf.Max(0.01f, projectileTravelDistance);
        public float ProjectileLifetimePadding => Mathf.Max(0f, projectileLifetimePadding);
        public float SweepRadius => Mathf.Max(0.01f, sweepRadius);
        public float CapsuleRadius => Mathf.Max(0.01f, capsuleRadius);
        public float CapsuleHeight => Mathf.Max(CapsuleRadius * 2f, capsuleHeight);
        public override BossAttackType Type => BossAttackType.Laser;
        public float ShotInterval => shotInterval;
        public BossAttackEffect ImpactEffect => impactEffect;

        public BossLaserVariant GetVariant(bool hasShield) =>
            hasShield ? shielded : unshielded;

        public override float GetPreparationTime(bool hasShield) =>
            GetVariant(hasShield).PreparationTime;

        public override float GetDamageMultiplier(bool hasShield) =>
            GetVariant(hasShield).DamageMultiplier;
    }
}
