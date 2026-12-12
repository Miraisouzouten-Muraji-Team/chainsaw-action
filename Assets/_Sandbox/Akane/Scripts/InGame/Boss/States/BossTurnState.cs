using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 確定済みの方向へモデルを回転させる。
    /// </summary>
    public sealed class BossTurnState : IBossState
    {
        private const float TURN_TIMEOUT = 2f;
        private const float ROTATION_TOLERANCE = 0.1f;

        private readonly BossContext context;

        private Quaternion start;
        private Quaternion target;

        private float turnAngle;
        private float elapsed;

        private bool usesAnimation;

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

                boss.StateMachine.ChangeState(
                    BossStateType.Idle);

                return;
            }

            elapsed = 0f;

            start = boss.FacingRotation;

            target = boss.GetFacingRotation(
                boss.Facing.TargetDirection);

            turnAngle = Mathf.DeltaAngle(
                start.eulerAngles.y,
                target.eulerAngles.y);

            if (Quaternion.Angle(start, target)
                <= ROTATION_TOLERANCE)
            {
                Finish();
                return;
            }

            usesAnimation =
                context.Animation?.TryPlayTurn() == true;

            if (usesAnimation &&
                Mathf.Abs(turnAngle) > 179.9f)
            {
                turnAngle =
                    180f *
                    context.Animation.AuthoredTurnDirection;
            }
        }

        public void Tick(float deltaTime)
        {
            elapsed += deltaTime;

            if (usesAnimation &&
                context.Animation?.CanPlayTurn == true)
            {
                UpdateAnimationTurn();
            }
            else
            {
                UpdateProceduralTurn(deltaTime);
            }
        }

        /// <summary>
        /// Root Motionの回転進捗を使用する。
        /// </summary>
        private void UpdateAnimationTurn()
        {
            var boss = context.Boss;
            var animation = context.Animation;

            if (animation.IsTurnFinished() ||
                elapsed >= TURN_TIMEOUT)
            {
                Finish();
                return;
            }

            Quaternion rotation =
                Quaternion.AngleAxis(
                    turnAngle * animation.TurnProgress,
                    Vector3.up) * start;

            boss.SetFacingRotation(rotation);
        }

        /// <summary>
        /// Turnモーションがない場合の代替回転。
        /// </summary>
        private void UpdateProceduralTurn(float deltaTime)
        {
            var boss = context.Boss;

            Quaternion rotation =
                Quaternion.RotateTowards(
                    boss.FacingRotation,
                    target,
                    boss.FacingRotationSpeed * deltaTime);

            boss.SetFacingRotation(rotation);

            if (Quaternion.Angle(rotation, target)
                    <= ROTATION_TOLERANCE ||
                elapsed >= TURN_TIMEOUT)
            {
                Finish();
            }
        }

        private void Finish()
        {
            // Playerの現在方向はここでは再判定しない。
            context.Boss.CompleteFacingTurn();
        }

        public void Exit()
        {
            context.Animation?.EndTurn();

            context.Boss.Facing.CancelTurn();
        }
    }
}
