namespace Project.InGame.Boss
{
    /// <summary>
    /// 行動の区切りと盾の再生成を管理する待機状態。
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
            elapsedTime = 0f;

            // 待機モーションを再生する。
            hasShield = context.Shield.IsActive;

            context.Animation?.PlayIdle(hasShield);

            context.Shield.TryRestore();
        }

        public void Tick(float deltaTime)
        {
            var boss = context.Boss;

            if (boss.TryGetFacingTurn(out _))
            {
                boss.StateMachine.ChangeState(
                    BossStateType.Turn);

                return;
            }

            boss.FacePlayer(deltaTime);

            if (hasShield != context.Shield.IsActive)
            {
                hasShield = context.Shield.IsActive;

                context.Animation?.PlayIdle(hasShield);
            }

            // 盾の再生成が完了するまで新しい行動を開始しない。
            if (context.Shield.IsRestoring)
            {
                return;
            }

            elapsedTime += deltaTime;

            if (elapsedTime < boss.IdleDuration)
            {
                return;
            }

            // 次の攻撃と適正射程内の目標距離を抽選する。
            boss.SelectNextAttack();

            if (!boss.HasValidSelectedAttack())
            {
                boss.ClearSelectedAttack();
                elapsedTime = 0f;
                return;
            }

            float distance = boss.DistanceToPlayer;

            BossStateType nextState =
                boss.NeedsAttackDistanceAdjustment(distance)
                    ? BossStateType.Move
                    : BossStateType.Attack;

            boss.StateMachine.ChangeState(nextState);
        }

        public void Exit()
        {
        }
    }
}
