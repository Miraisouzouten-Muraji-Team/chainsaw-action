using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 攻撃直前の射程確認と最終方向補正を行う。
    /// 距離調整への復帰は行わない。
    /// </summary>
    public sealed class BossAttackReadyState : IBossState
    {
        private const float ROTATION_TOLERANCE = 0.1f;

        private readonly BossContext context;

        private float correctionElapsed;

        public BossStateType Type => BossStateType.AttackReady;

        public BossAttackReadyState(BossContext context)
        {
            this.context = context;
        }

        public void Enter()
        {
            var boss = context.Boss;

            bool resumed =
                boss.Facing.ConsumeResume(
                    BossStateType.AttackReady);

            if (!resumed)
            {
                correctionElapsed = 0f;
            }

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

            Quaternion targetRotation =
                boss.GetFacingRotation(desiredDirection);

            float angle = Quaternion.Angle(
                boss.FacingRotation,
                targetRotation);

            // 既にプレイヤー方向を向いている場合は
            // そのまま攻撃を開始する。
            if (angle <= ROTATION_TOLERANCE)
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

            // 最終振り向き中にPlayerが再び移動した場合は、
            // Turnモーションを繰り返さず短時間で補正する。
            UpdateFinalCorrection(
                targetRotation,
                deltaTime);
        }

        /// <summary>
        /// 制限時間内でプレイヤー方向へ回転する。
        /// </summary>
        private void UpdateFinalCorrection(
            Quaternion targetRotation,
            float deltaTime)
        {
            var boss = context.Boss;

            float maxTime =
                boss.Facing.FinalCorrectionTime;

            correctionElapsed += deltaTime;

            // 補正時間を超えた場合は最終方向を確定する。
            if (maxTime <= 0f ||
                correctionElapsed >= maxTime)
            {
                BeginAttack();
                return;
            }

            // 最大180度の回転を指定時間内に完了させる。
            float correctionSpeed =
                180f / maxTime;

            Quaternion rotation =
                Quaternion.RotateTowards(
                    boss.FacingRotation,
                    targetRotation,
                    correctionSpeed * deltaTime);

            boss.SetFacingRotation(rotation);

            if (Quaternion.Angle(rotation, targetRotation)
                <= ROTATION_TOLERANCE)
            {
                BeginAttack();
            }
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

            boss.ConfirmAttackFacing();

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
