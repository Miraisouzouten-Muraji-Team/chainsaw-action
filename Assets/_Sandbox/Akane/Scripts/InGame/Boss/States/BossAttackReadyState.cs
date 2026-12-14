namespace Project.InGame.Boss
{
    /// <summary>
    /// 攻撃直前の射程確認と最終方向補正を行う。
    /// 距離調整への復帰は行わない。
    /// </summary>
    public sealed class BossAttackReadyState : IBossState
    {
        private readonly BossContext context;

        public BossStateType Type => BossStateType.AttackReady;

        public BossAttackReadyState(BossContext context)
        {
            this.context = context;
        }

        public void Enter()
        {
            var boss = context.Boss;

            boss.Facing.ConsumeResume(BossStateType.AttackReady);
            boss.PhysicsMotor?.StopHorizontal();
        }

        public void Tick(float deltaTime)
        {
            var boss = context.Boss;

            // 最大射程外や盾破壊などの場合は攻撃を中止する。
            // 適正射程の判定は行わない。
            if (!boss.IsSelectedAttackInRange() ||
                !boss.CanRotateFacing)
            {
                CancelAttack();
                return;
            }

            int desiredDirection =
                boss.GetAttackFacingDirection();

            // 既にプレイヤー方向を向いている場合は
            // そのまま攻撃を開始する。
            if (desiredDirection == boss.FacingDirection)
            {
                BeginAttack();
                return;
            }

            // 通常の振り向き制限とは別枠で、
            // 攻撃直前の振り向きを一度だけ許可する。
            if (!boss.Facing.FinalTurnUsed &&
                boss.TryStartFinalFacingTurn(desiredDirection))
            {
                return;
            }

            // 足踏み済みなら、立て直しの反転だけを一度行う。
            if (!boss.TryStartFinalFacingCorrection(desiredDirection))
                CancelAttack();
        }

        /// <summary>
        /// 攻撃開始時の向きを確定する。
        /// </summary>
        private void BeginAttack()
        {
            var boss = context.Boss;

            if (!boss.IsSelectedAttackInRange())
            {
                CancelAttack();
                return;
            }

            boss.StateMachine.ChangeState(
                BossStateType.Attack);
        }

        private void CancelAttack()
        {
            var boss = context.Boss;

            boss.ClearSelectedAttack();

            boss.StateMachine.ChangeState(
                BossStateType.Idle);
        }

        public void Exit()
        {
        }
    }
}
