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
        private const float ReleasePose = 0.5f;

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
            if (UsesAnimationEvents)
            {
                float elapsed = 0f;
                while (elapsed < preparationTime)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, cancellationToken);
                    elapsed += Time.deltaTime;
                    context.Animation.SetShieldThrowProgress(
                        ReleasePose * Mathf.Clamp01(elapsed / preparationTime));
                }
                context.Animation.SetShieldThrowProgress(ReleasePose);
            }
            else
            {
                await DelayAsync(preparationTime, cancellationToken);
            }
            context.Boss.Telegraph?.Hide();

            OpenAttackWindow(context);

            await context.Boss.ShieldMotion.ThrowAsync(
                context.Player,
                Definition,
                parameters,
                GetAttackDamage(context),
                UsesAnimationEvents
                    ? remaining => context.Animation.SetShieldThrowProgress(ReleasePose * remaining)
                    : null,
                cancellationToken);

            CloseAttackWindow(context);
            await DelayAsync(Definition.RecoveryTime, cancellationToken);
        }

        protected override void OnExit(BossContext context)
        {
            context.Boss.ShieldMotion?.CancelMotion();
        }
    }
}
