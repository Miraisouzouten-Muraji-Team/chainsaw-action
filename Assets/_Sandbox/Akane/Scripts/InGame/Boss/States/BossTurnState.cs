using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 振り向きの姿勢の進捗と、モデルの回転・反転を同期する。
    /// </summary>
    public sealed class BossTurnState : IBossState
    {
        private const float PivotDuration = 0.22f;
        private const float TurnTimeout = 1.25f;
        private const float SettleStart = 0.88f;
        private const float SettleDuration = 0.15f;

        private readonly BossContext context;
        private float elapsed;
        private bool usesAnimation;
        private float settleElapsed;
        private bool reachedEndOfRotation;

        public BossStateType Type => BossStateType.Turn;

        public BossTurnState(BossContext context)
        {
            this.context = context;
        }

        public void Enter()
        {
            var boss = context.Boss;
            boss.PhysicsMotor?.StopHorizontal();

            if (!boss.Facing.IsTurning)
            {
                boss.ClearSelectedAttack();
                boss.StateMachine.ChangeState(BossStateType.Idle);
                return;
            }

            elapsed = 0f;
            settleElapsed = 0f;
            reachedEndOfRotation = false;
            usesAnimation = context.Animation?.TryPlayTurn() == true;
        }

        public void Tick(float deltaTime) { }

        internal void UpdatePose(float deltaTime)
        {
            if (deltaTime <= 0f)
                return;

            elapsed += deltaTime;
            var boss = context.Boss;

            if (reachedEndOfRotation)
            {
                if (settleElapsed == 0f)
                    boss.BeginFacingSettle();

                settleElapsed += deltaTime;
                boss.PresentFacingSettle(Mathf.SmoothStep(0f, 1f, settleElapsed / SettleDuration));
                if (settleElapsed >= SettleDuration)
                    boss.CompleteFacingTurn();
                return;
            }

            float progress;
            if (usesAnimation)
            {
                bool hasProgress = context.Animation.TryGetTurnProgress(out progress);
                if (elapsed >= TurnTimeout && progress < 1f)
                {
                    boss.ClearSelectedAttack();
                    boss.StateMachine.ChangeState(BossStateType.Idle);
                    return;
                }
                if (!hasProgress)
                    return;
            }
            else
            {
                float duration = boss.Facing.IsCorrectionTurn ? boss.Facing.FinalCorrectionTime : PivotDuration;
                progress = Mathf.Clamp01(elapsed / duration);
            }

            // 180度の姿勢を一度描画してから、構えに戻る区間で反転後の表示へつなぐ。
            float rotationEnd = usesAnimation ? SettleStart : 1f;
            boss.PresentFacingTurn(Mathf.Clamp01(progress / rotationEnd));
            reachedEndOfRotation = progress >= rotationEnd;
        }

        public void Exit()
        {
            context.Animation?.EndTurn();
            context.Boss.Facing.CancelTurn();
            context.Boss.LockAttackFacing();
        }
    }
}
