namespace Project.InGame.Boss
{
    /// <summary>
    /// 選択された攻撃Strategyを実行する。
    /// </summary>
    public sealed class BossAttackState : IBossState
    {
        private readonly BossContext context;

        private IBossAttackStrategy currentAttack;

        public BossStateType Type => BossStateType.Attack;

        public BossAttackState(BossContext context)
        {
            this.context = context;
        }

        public void Enter()
        {
            var boss = context.Boss;

            if (!boss.IsSelectedAttackInRange())
            {
                boss.ClearSelectedAttack();

                boss.StateMachine.ChangeState(
                    BossStateType.Idle);

                return;
            }

            currentAttack = boss.SelectedAttack;

            boss.PhysicsMotor?.StopHorizontal();

            // AttackReadyで確定した方向を維持する。
            boss.LockAttackFacing();

            currentAttack.Enter(context);
        }

        public void Tick(float deltaTime)
        {
            if (currentAttack == null)
            {
                return;
            }

            currentAttack.Tick(context, deltaTime);

            if (context.Health.IsDead)
            {
                return;
            }

            if (currentAttack.IsFinished)
            {
                context.Boss.StateMachine.ChangeState(
                    BossStateType.Idle);
            }
        }

        public void Exit()
        {
            currentAttack?.Exit(context);

            currentAttack = null;

            context.Boss.ClearSelectedAttack();
        }
    }
}
