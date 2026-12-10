using UnityEngine;

namespace Project.InGame.Boss
{
    public sealed class BossTurnState : IBossState
    {
        private const float TurnTimeout = 2f;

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
            if (!boss.TryGetFacingTurn(out target) || !context.Animation.TryPlayTurn())
            {
                Finish(false);
                return;
            }

            elapsed = 0f;
            start = boss.FacingRotation;
            turnAngle = Mathf.DeltaAngle(start.eulerAngles.y, target.eulerAngles.y);
            if (Mathf.Abs(turnAngle) > 179.9f)
                turnAngle = 180f * context.Animation.AuthoredTurnDirection;
        }

        public void Tick(float deltaTime)
        {
            elapsed += deltaTime;
            if (context.Animation.IsTurnFinished() || elapsed >= TurnTimeout)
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
                boss.SetFacingRotation(target);

            var attack = boss.SelectedAttack?.Definition;
            if (attack == null || (attack.RequiresShield && !context.Shield.IsActive))
            {
                boss.ClearSelectedAttack();
                boss.StateMachine.ChangeState(BossStateType.Idle);
                return;
            }

            float distance = boss.DistanceToPlayer;
            bool needsMove = distance > attack.Range || BossMoveState.ShouldRetreat(attack, distance)
                || (completedTurn && boss.TryGetFacingTurn(out _));
            boss.StateMachine.ChangeState(needsMove ? BossStateType.Move : BossStateType.Attack);
        }

        public void Exit()
        {
            context.Animation?.EndTurn();
        }
    }
}
