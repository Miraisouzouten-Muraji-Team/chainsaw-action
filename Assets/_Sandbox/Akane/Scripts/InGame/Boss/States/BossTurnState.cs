using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 振り向きモーションに合わせてモデルを回転させる。
    /// </summary>
    public sealed class BossTurnState : IBossState
    {
        private const float TURN_TIMEOUT = 2f;

        private readonly BossContext context;

        private Quaternion start;
        private Quaternion target;

        private float turnAngle;
        private float elapsed;

        public BossStateType Type => BossStateType.Turn;

        public BossTurnState(BossContext context)
        {
            this.context = context;
        }

        public void Enter()
        {
            var boss = context.Boss;

            boss.PhysicsMotor?.StopHorizontal();

            if (!boss.TryGetFacingTurn(out target) ||
                context.Animation?.TryPlayTurn() != true)
            {
                Finish(false);
                return;
            }

            elapsed = 0f;

            start = boss.FacingRotation;

            turnAngle = Mathf.DeltaAngle(start.eulerAngles.y, target.eulerAngles.y);

            if (Mathf.Abs(turnAngle) > 179.9f)
            {
                turnAngle = 180f * context.Animation.AuthoredTurnDirection;
            }
        }

        public void Tick(float deltaTime)
        {
            elapsed += deltaTime;

            if (context.Animation == null ||
                context.Animation.IsTurnFinished() ||
                elapsed >= TURN_TIMEOUT)
            {
                Finish(true);
                return;
            }

            context.Boss.SetFacingRotation(
                Quaternion.AngleAxis(turnAngle * context.Animation.TurnProgress, Vector3.up) * start);
        }

        private void Finish(bool completedTurn)
        {
            var boss = context.Boss;

            if (completedTurn)
            {
                boss.SetFacingRotation(target);
            }

            if (!boss.HasValidSelectedAttack())
            {
                boss.ClearSelectedAttack();

                boss.StateMachine.ChangeState(BossStateType.Idle);

                return;
            }

            float distance = boss.DistanceToPlayer;

            // 振り向き前に抽選した目標距離を再利用する。
            bool needsMove =
                boss.NeedsAttackDistanceAdjustment(distance) ||
                (completedTurn && boss.TryGetFacingTurn(out _));

            boss.StateMachine.ChangeState(needsMove ? BossStateType.Move : BossStateType.Attack);
        }

        public void Exit()
        {
            context.Animation?.EndTurn();
        }
    }
}
