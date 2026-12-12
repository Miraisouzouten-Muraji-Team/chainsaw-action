namespace Project.InGame.Boss
{
    /// <summary>
    /// 待機、盾の再生成、攻撃抽選を管理する。
    /// </summary>
    public sealed class BossIdleState : IBossState
    {
        private readonly BossContext context;

        private float elapsedTime;
        private bool hasShield;

        public BossStateType Type => BossStateType.Idle;

        public BossIdleState(BossContext context)
        {
            this.context = context;
        }

        public void Enter()
        {
            var boss = context.Boss;

            bool resumed =
                boss.Facing.ConsumeResume(BossStateType.Idle);

            if (!resumed)
            {
                elapsedTime = 0f;

                boss.Facing.BeginAttackCycle();
            }

            hasShield = context.Shield.IsActive;

            context.Animation?.PlayIdle(hasShield);

            if (!resumed)
            {
                context.Shield.TryRestore();
            }
        }

        public void Tick(float deltaTime)
        {
            var boss = context.Boss;

            if (hasShield != context.Shield.IsActive)
            {
                hasShield = context.Shield.IsActive;

                context.Animation?.PlayIdle(hasShield);
            }

            if (context.Shield.IsRestoring)
            {
                return;
            }

            elapsedTime += deltaTime;

            if (boss.TryStartFacingTurn())
            {
                return;
            }

            if (elapsedTime < boss.IdleDuration)
            {
                return;
            }

            boss.SelectNextAttack();

            if (!boss.HasValidSelectedAttack())
            {
                boss.ClearSelectedAttack();

                elapsedTime = 0f;
                return;
            }

            BossStateType nextState =
                boss.DistanceAdjustmentFinished
                    ? BossStateType.AttackReady
                    : BossStateType.Move;

            boss.StateMachine.ChangeState(nextState);
        }

        public void Exit()
        {
        }
    }
}
