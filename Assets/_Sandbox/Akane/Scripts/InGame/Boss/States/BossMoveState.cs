namespace Project.InGame.Boss
{
    /// <summary>
    /// 選択した攻撃の目標距離まで移動する状態。
    /// </summary>
    public sealed class BossMoveState : IBossState
    {
        private const float ArrivalTolerance = 0.05f;
        private const float RetreatMargin = 0.65f;
        private const float LandingTimeout = 1.5f;
        private const float BlockedRetreatTime = 0.35f;

        private readonly BossContext context;
        private bool moved;
        private bool backward;
        private bool landing;
        private float landingElapsed;
        private float retreatProgressDistance;
        private float retreatBlockedElapsed;

        public BossStateType Type => BossStateType.Move;

        public BossMoveState(BossContext context)
        {
            this.context = context;
        }

        public static bool ShouldRetreat(BossAttackDefinition attack, float distance)
        {
            return (attack.Type == BossAttackType.Thrust ||
                    attack.Type == BossAttackType.VerticalSlash) &&
                distance < PreferredDistance(attack) - RetreatMargin;
        }

        private static float PreferredDistance(BossAttackDefinition attack) =>
            attack.Range * attack.TargetDistanceRatio;

        public void Enter()
        {
            moved = false;
            backward = false;
            landing = false;
            landingElapsed = 0f;
            retreatProgressDistance = 0f;
            retreatBlockedElapsed = 0f;
        }

        public void Tick(float deltaTime)
        {
            var boss = context.Boss;
            var attack = boss.SelectedAttack;

            if (landing)
            {
                landingElapsed += deltaTime;
                if (landingElapsed >= LandingTimeout || context.Animation.IsMoveLandingFinished())
                    FinishMove();
                return;
            }

            if (attack == null || (attack.Definition.RequiresShield && !context.Shield.IsActive))
            {
                StartLanding();
                return;
            }

            if (boss.TryGetFacingTurn(out _))
            {
                if (moved)
                    StartLanding();
                else
                    boss.StateMachine.ChangeState(BossStateType.Turn);
                return;
            }
            boss.FacePlayer(deltaTime);

            float distance = boss.DistanceToPlayer;
            float targetDistance = PreferredDistance(attack.Definition);
            if (!moved)
                backward = ShouldRetreat(attack.Definition, distance);

            bool arrived = backward
                ? distance >= targetDistance - ArrivalTolerance
                : distance <= targetDistance + ArrivalTolerance;
            if (arrived)
            {
                StartLanding();
                return;
            }

            if (!moved)
            {
                moved = true;
                retreatProgressDistance = distance;
                context.Animation?.PlayMove(backward, context.Shield.IsActive);
            }

            if (backward)
            {
                if (distance > retreatProgressDistance + ArrivalTolerance)
                {
                    retreatProgressDistance = distance;
                    retreatBlockedElapsed = 0f;
                }
                else if ((retreatBlockedElapsed += deltaTime) >= BlockedRetreatTime)
                {
                    StartLanding();
                    return;
                }
            }

            boss.MoveToTargetDistance(targetDistance, deltaTime);
        }

        private void StartLanding()
        {
            context.Boss.PhysicsMotor?.StopHorizontal();
            landing = moved && context.Animation?.TryPlayMoveLanding(backward) == true;
            if (!landing)
                FinishMove();
        }

        private void FinishMove()
        {
            var boss = context.Boss;
            var attack = boss.SelectedAttack?.Definition;
            if (attack == null || (attack.RequiresShield && !context.Shield.IsActive))
            {
                boss.ClearSelectedAttack();
                boss.StateMachine.ChangeState(BossStateType.Idle);
                return;
            }

            if (boss.TryGetFacingTurn(out _))
                boss.StateMachine.ChangeState(BossStateType.Turn);
            else
                boss.StateMachine.ChangeState(boss.DistanceToPlayer <= attack.Range
                    ? BossStateType.Attack
                    : BossStateType.Idle);
        }

        public void Exit()
        {
            context.Boss.PhysicsMotor?.StopHorizontal();
        }
    }
}
