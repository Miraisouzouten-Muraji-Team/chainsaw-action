using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace Project.InGame.Boss
{
    /// <summary>
    /// ボスの攻撃種類。
    /// </summary>
    public enum BossAttackType
    {
        ShieldBash,
        ShieldThrow,
        Thrust,
        VerticalSlash,
        Laser
    }

    /// <summary>
    /// 攻撃の共通設定と専用設定を保持する。
    /// </summary>
    [CreateAssetMenu(
        fileName = "BossAttack",
        menuName = "Project/Boss/Attack Definition")]
    public sealed class BossAttackDefinition : ScriptableObject
    {
        [Header("攻撃種類")]
        [SerializeField] private BossAttackType type;

        [Header("射程と移動")]
        [Tooltip("攻撃を開始できる最大距離。")]
        [SerializeField, Min(0.01f)]
        private float range = 5f;

        [Tooltip("適正射程に合わせて前進・後退する。")]
        [SerializeField]
        private bool usePreferredDistance;

        [Tooltip("適正射程の下限。")]
        [SerializeField, Min(0f)]
        private float minPreferredDistance = 2f;

        [Tooltip("適正射程の上限。")]
        [SerializeField, Min(0f)]
        private float maxPreferredDistance = 3f;

        [Tooltip("抽選した目標距離への到達許容誤差。")]
        [SerializeField, Min(0.01f)]
        private float distanceTolerance = 0.15f;

        [Header("共通")]
        [SerializeField, Min(0f)]
        private float recoveryTime = 1f;

        [SerializeField, Min(0f)]
        [Tooltip("プレイヤーが被弾時に参照するノックバックの強さ。0ならノックバックなし。")]
        private float knockbackPower;

        [Header("アニメーション")]
        [FormerlySerializedAs("animatorTrigger")]
        [SerializeField] private string animatorState;

        [SerializeField] private string noShieldAnimatorState;

        [SerializeField] private bool useAnimationEvents;

        [Header("エフェクト")]
        [SerializeField] private BossAttackEffect preparationEffect = new();
        [SerializeField] private BossAttackEffect activeEffect = new();

        [SerializeReference]
        private BossAttackParameters parameters;

        internal BossAttackEffect LaserImpactEffect => (parameters as BossLaserParameters)?.ImpactEffect;

        public BossAttackType Type => type;
        internal bool UseAnimationEvents => useAnimationEvents;
        public float Range => Mathf.Max(0.01f, range);
        public bool UsePreferredDistance => usePreferredDistance;

        public float MinPreferredDistance =>
            Mathf.Clamp(minPreferredDistance, 0f, Range);

        public float MaxPreferredDistance =>
            Mathf.Clamp(
                maxPreferredDistance,
                MinPreferredDistance,
                Range);

        public float DistanceTolerance =>
            Mathf.Max(0.01f, distanceTolerance);

        public float RecoveryTime => recoveryTime;

        /// <summary>プレイヤーへ渡す命中情報の AttackData から参照する強さ。</summary>
        public float KnockbackPower => float.IsNaN(knockbackPower) || float.IsInfinity(knockbackPower)
            ? 0f : Mathf.Max(0f, knockbackPower);

        internal BossAttackEffect PreparationEffect => preparationEffect;
        internal BossAttackEffect ActiveEffect => activeEffect;

        public string AnimatorState => animatorState;
        public string NoShieldAnimatorState => noShieldAnimatorState;

        public bool RequiresShield =>
            type == BossAttackType.ShieldBash ||
            type == BossAttackType.ShieldThrow;

        public bool IsConfigured =>
            parameters != null &&
            parameters.Type == type;

        /// <summary>
        /// 適正射程内から目標距離を抽選する。
        /// 適正射程を使用しない場合は最大射程を返す。
        /// </summary>
        public float DrawPreferredDistance()
        {
            if (!UsePreferredDistance)
            {
                return Range;
            }

            return UnityEngine.Random.Range(
                MinPreferredDistance,
                MaxPreferredDistance);
        }

        /// <summary>
        /// 指定された距離から攻撃を開始できるか。
        /// </summary>
        public bool IsInAttackRange(float distance)
        {
            return distance >= 0f && distance <= Range;
        }

        /// <summary>
        /// 抽選された目標距離に到達しているか。
        /// </summary>
        public bool IsPreferredDistance(
            float distance,
            float targetDistance)
        {
            if (!IsInAttackRange(distance))
            {
                return false;
            }

            if (!UsePreferredDistance)
            {
                return true;
            }

            float minDistance = MinPreferredDistance;
            float maxDistance = MaxPreferredDistance;

            targetDistance = Mathf.Clamp(
                targetDistance,
                minDistance,
                maxDistance);

            // 上限と下限が同じ場合は固定距離として扱う。
            if (Mathf.Approximately(minDistance, maxDistance))
            {
                return Mathf.Abs(distance - targetDistance)
                    <= DistanceTolerance;
            }

            // 適正射程内、かつ抽選した目標距離付近で停止する。
            float minArrivalDistance = Mathf.Max(
                minDistance,
                targetDistance - DistanceTolerance);

            float maxArrivalDistance = Mathf.Min(
                maxDistance,
                targetDistance + DistanceTolerance);

            return distance >= minArrivalDistance &&
                   distance <= maxArrivalDistance;
        }

        /// <summary>
        /// 攻撃開始時点の盾状態から使用するモーションを取得する。
        /// </summary>
        public string GetAnimatorState(bool hasShield)
        {
            if (!hasShield &&
                !string.IsNullOrWhiteSpace(noShieldAnimatorState))
            {
                return noShieldAnimatorState;
            }

            return animatorState;
        }

        /// <summary>
        /// 指定した攻撃専用データを取得する。
        /// </summary>
        public T GetParameters<T>()
            where T : BossAttackParameters
        {
            if (!IsConfigured ||
                parameters is not T typedParameters)
            {
                throw new InvalidOperationException(
                    $"{name}: 攻撃種類と設定データが一致していません。");
            }

            return typedParameters;
        }

        /// <summary>
        /// 盾の有無に応じた準備時間を返す。
        /// </summary>
        public float GetPreparationTime(bool hasShield)
        {
            return IsConfigured
                ? parameters.GetPreparationTime(hasShield)
                : 0f;
        }

        public float GetDamageMultiplier(bool hasShield)
        {
            return IsConfigured
                ? parameters.GetDamageMultiplier(hasShield)
                : 0f;
        }

        private void OnValidate()
        {
            range = Mathf.Max(0.01f, range);

            minPreferredDistance = Mathf.Clamp(
                minPreferredDistance, 0f, range);

            maxPreferredDistance = Mathf.Clamp(
                maxPreferredDistance,
                minPreferredDistance,
                range);

            distanceTolerance = Mathf.Max(
                0.01f, distanceTolerance);
        }
    }
}
