using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 盾を投げ、地面に沿って戻す。
    /// </summary>
    public sealed class ShieldThrowAttack : BossAttackStrategyBase
    {
        // 1.5 秒クリップの投げ切り (0.75 秒)。
        private const float RELEASE_POSE = 0.5f;

        public ShieldThrowAttack(BossAttackDefinition definition)
            : base(definition) { }

        protected override async UniTask ExecuteAsync(
            BossContext context,
            CancellationToken cancellationToken)
        {
            BossShieldThrowParameters parameters =
                Definition.GetParameters<BossShieldThrowParameters>();

            float preparationTime = parameters.GetPreparationTime(true);
            context.Boss.Telegraph?.Show(preparationTime);
            bool scrubLegacyAnimation = HasAttackAnimation && !UsesAnimationEvents;
            if (scrubLegacyAnimation)
            {
                float elapsed = 0f;
                while (elapsed < preparationTime)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
                    elapsed += Time.deltaTime;
                    context.Animation.SetShieldThrowProgress(
                        (parameters.HasMigratedTuning ? parameters.ReleasePose : RELEASE_POSE) * Mathf.Clamp01(elapsed / preparationTime));
                }
                context.Animation.SetShieldThrowProgress(parameters.HasMigratedTuning ? parameters.ReleasePose : RELEASE_POSE);
            }
            else
            {
                await WaitForPhaseAsync(context, BossAnimationEventType.Action, preparationTime, cancellationToken);
            }
            context.Boss.Telegraph?.Hide();

            if (context.Player == null)
                return;

            Vector3 targetPosition = context.Player.position;
            targetPosition.z = context.Boss.GetPlayerAimPosition().z;

            await context.Boss.ShieldMotion.ThrowAsync(
                targetPosition,
                Definition,
                parameters,
                GetAttackDamage(context),
                scrubLegacyAnimation
                    ? remaining => context.Animation.SetShieldThrowProgress((parameters.HasMigratedTuning ? parameters.ReleasePose : RELEASE_POSE) * remaining)
                    : null,
                isOpen =>
                {
                    if (isOpen)
                        OpenAttackWindow(context);
                    else
                        CloseAttackWindow(context);
                },
                cancellationToken);

            await DelayAsync(Definition.RecoveryTime, cancellationToken);
        }

        protected override void OnExit(BossContext context)
        {
            context.Boss.ShieldMotion?.CancelMotion();
        }
    }
}
