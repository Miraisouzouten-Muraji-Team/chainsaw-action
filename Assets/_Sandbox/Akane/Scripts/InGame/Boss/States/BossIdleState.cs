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
            if (context.Boss.TryGetFacingTurn(out _))
            {
                context.Boss.StateMachine.ChangeState(BossStateType.Turn);
                return;
            }
            context.Boss.FacePlayer(deltaTime);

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

            if (elapsedTime < context.Boss.IdleDuration)
            {
                return;
            }

            context.Boss.SelectNextAttack();

            IBossAttackStrategy attack =
                context.Boss.SelectedAttack;

            if (attack == null)
            {
                elapsedTime = 0f;
                return;
            }

            float distance = context.Boss.DistanceToPlayer;
            BossStateType nextState =
                distance > attack.Definition.Range ||
                BossMoveState.ShouldRetreat(attack.Definition, distance)
                    ? BossStateType.Move
                    : BossStateType.Attack;

            context.Boss.StateMachine.ChangeState(nextState);
        }

        public void Exit()
        {
        }
    }
}
