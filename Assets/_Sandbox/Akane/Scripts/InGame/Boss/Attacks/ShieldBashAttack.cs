using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 上昇・溜め・落下・着地衝撃波を順に実行する。
    /// </summary>
    public sealed class ShieldBashAttack : BossAttackStrategyBase
    {
        private const float MAX_ASCENT_WAIT_SECONDS = 5f;
        private const float MAX_FALL_WAIT_SECONDS = 8f;

        public ShieldBashAttack(BossAttackDefinition definition)
            : base(definition) { }

        protected override async UniTask ExecuteAsync(
            BossContext context,
            CancellationToken cancellationToken)
        {
            BossShieldBashParameters parameters =
                Definition.GetParameters<BossShieldBashParameters>();

            BossPhysicsMotor motor = context.Boss.PhysicsMotor;
            BossAttackHitboxController hitboxes = context.Boss.AttackHitboxes;
            BossShieldMotionController shield = context.Boss.ShieldMotion;

            float preparationTime = parameters.GetPreparationTime(true);
            context.Boss.Telegraph?.Show(preparationTime);
            await WaitForPhaseAsync(context, BossAnimationEventType.LiftOff, preparationTime, cancellationToken);

            motor.BeginAscentAbove(context.Player, parameters.AscentDuration, parameters.MinVerticalSpeed);

            float ascentElapsed = 0f;
            while (motor.IsAscending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await UniTask.Yield(
                    PlayerLoopTiming.FixedUpdate, cancellationToken);
                ascentElapsed += Time.fixedDeltaTime;

                if (ascentElapsed >= MAX_ASCENT_WAIT_SECONDS)
                {
                    Debug.LogWarning(
                        "ShieldBashAttack: 上昇が完了しませんでした。",
                        context.Boss);
                    motor.EndScriptedMotion();
                    return;
                }
            }

            if (motor.AscentBlocked)
            {
                Debug.LogWarning("ShieldBashAttack: 上昇中に障害物へ接触しました。", context.Boss);

                motor.EndScriptedMotion();
                return;
            }

            // 正常に上昇できた場合だけ、上空で溜める。
            motor.HoldInAir();
            await DelayAsync(parameters.AirHoldDuration, cancellationToken);
            if (UsesAnimationEvents)
                await context.Animation.WaitForEventAsync(BossAnimationEventType.Action, cancellationToken);
            context.Boss.Telegraph?.Hide();

            float damage = GetAttackDamage(context);
            hitboxes.BeginShieldBash(Definition, damage);
            OpenAttackWindow(context);
            context.Boss.Sound?.PlayAttackAction(Definition.Type);
            Definition.ActiveEffect?.Play(shield.BashImpactAnchorPosition, Quaternion.identity);
            motor.BeginFall(Mathf.Max(parameters.FallSpeed, parameters.MinVerticalSpeed));

            float fallElapsed = 0f;
            while (!motor.IsGrounded)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await UniTask.Yield(
                    PlayerLoopTiming.FixedUpdate, cancellationToken);
                fallElapsed += Time.fixedDeltaTime;

                if (fallElapsed >= MAX_FALL_WAIT_SECONDS)
                {
                    Debug.LogWarning(
                        "ShieldBashAttack: 地面へ着地できませんでした。",
                        context.Boss);
                    hitboxes.EndShieldBash();
                    CloseAttackWindow(context);
                    motor.EndScriptedMotion();
                    return;
                }
            }

            // PhysXの接触点はボス外周の端に寄るため、盾の直下の地面を使う。
            Vector3 impact = motor.ResolveGroundPoint(shield.BashImpactAnchorPosition, motor.LastLandingPoint);
            context.Boss.Sound?.PlayShieldSlamImpact();
            parameters.LandingEffect?.Play(impact, Quaternion.identity);
            hitboxes.EndShieldBash();
            hitboxes.HitShockwaveOnce(
                Definition, damage, parameters.ShockwaveWidth, impact);
            CloseAttackWindow(context);

            await DelayAsync(Definition.RecoveryTime, cancellationToken);
        }

        protected override void OnExit(BossContext context)
        {
            context.Boss.AttackHitboxes?.CloseAll();
            context.Boss.PhysicsMotor?.EndScriptedMotion();
        }
    }
}
