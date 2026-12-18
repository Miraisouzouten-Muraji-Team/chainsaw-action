using System.Collections.Generic;
using UnityEngine;

namespace Project.InGame.Boss
{
    [CreateAssetMenu(fileName = "Boss Parameters", menuName = "Project/Boss/Boss Parameters")]
    public sealed class BossParameters : ScriptableObject
    {
        [SerializeField, HideInInspector] private int tuningVersion;
        public bool HasMigratedTuning => tuningVersion >= 1;

        [Header("耐久力と攻撃力")]
        [SerializeField, Min(1f)] private float maxHealth = 500f;
        [SerializeField, Min(1f)] private float shieldMaxHealth = 50f;
        [SerializeField, Min(0f)] private float shieldRespawnTime = 20f;
        [SerializeField, Min(0f)] private float attackPower = 50f;

        [Header("行動")]
        [SerializeField, Min(0f)] private float idleDuration = 2f;
        [SerializeField, Min(0f)] private float moveSpeed = 4f;
        [SerializeField, Min(0f)] private float noShieldIdleDuration = 1.5f;
        [SerializeField, Min(0f)] private float noShieldMoveSpeed = 6f;
        [SerializeField, Min(0.1f)] private float blockedMoveTime = 0.5f;
        [SerializeField, Min(0.1f)] private float maxDistanceAdjustmentTime = 12f;

        [Header("振り向き")]
        [SerializeField, Min(0f)] private float turnDeadZone = 0.5f;
        [SerializeField, Min(0f)] private float oppositeHoldTime = 0.25f;
        [SerializeField, Min(0f)] private float turnCooldown = 0.8f;
        [SerializeField, Min(0)] private int maxTurnsPerCycle = 1;
        [SerializeField, Min(0.12f)] private float finalCorrectionTime = 0.2f;

        [Header("攻撃")]
        [SerializeField, Min(0f)] private float overheadClearance = 1f;
        [SerializeField] private List<BossAttackDefinition> attackDefinitions = new();

        [Header("攻撃予告・実行精度")]
        [SerializeField, Min(0f)] private float attackWarningLeadTime = 0.2f;
        [SerializeField, Range(2, 12)] private int weaponSweepSamples = 6;
        [SerializeField, Min(0.1f)] private float animationEventTimeout = 10f;

        [Header("盾再生成・撃破")]
        [SerializeField, Min(0f)] private float shieldDissolveDuration = 1f;
        [SerializeField, Min(0f)] private float defeatHideDelay = 0.18f;

        public float AttackWarningLeadTime => Mathf.Max(0f, attackWarningLeadTime);
        public int WeaponSweepSamples => Mathf.Clamp(weaponSweepSamples, 2, 12);
        public float AnimationEventTimeout => Mathf.Max(0.1f, animationEventTimeout);
        public float ShieldDissolveDuration => Mathf.Max(0f, shieldDissolveDuration);
        public float DefeatHideDelay => Mathf.Max(0f, defeatHideDelay);

        internal float MaxHealth => Mathf.Max(1f, maxHealth);
        internal float ShieldMaxHealth => Mathf.Max(1f, shieldMaxHealth);
        internal float ShieldRespawnTime => Mathf.Max(0f, shieldRespawnTime);
        internal float AttackPower => Mathf.Max(0f, attackPower);
        internal float IdleDuration => Mathf.Max(0f, idleDuration);
        internal float MoveSpeed => Mathf.Max(0f, moveSpeed);
        internal float NoShieldIdleDuration => Mathf.Max(0f, noShieldIdleDuration);
        internal float NoShieldMoveSpeed => Mathf.Max(0f, noShieldMoveSpeed);
        internal float BlockedMoveTime => Mathf.Max(0.1f, blockedMoveTime);
        internal float MaxDistanceAdjustmentTime => Mathf.Max(0.1f, maxDistanceAdjustmentTime);
        internal float TurnDeadZone => Mathf.Max(0f, turnDeadZone);
        internal float OppositeHoldTime => Mathf.Max(0f, oppositeHoldTime);
        internal float TurnCooldown => Mathf.Max(0f, turnCooldown);
        internal int MaxTurnsPerCycle => Mathf.Max(0, maxTurnsPerCycle);
        internal float FinalCorrectionTime => Mathf.Max(0.12f, finalCorrectionTime);
        internal float OverheadClearance => Mathf.Max(0f, overheadClearance);
        internal IReadOnlyList<BossAttackDefinition> AttackDefinitions => attackDefinitions;
    }
}
