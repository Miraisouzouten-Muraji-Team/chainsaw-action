using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 抽選された目標距離まで移動する。
    /// 一度到達した距離調整は再開しない。
    /// </summary>
    public sealed class BossMoveState : IBossState
    {
        private const float LANDING_TIMEOUT = 1.5f;
        private const float MOVE_PROGRESS_THRESHOLD = 0.01f;

        private readonly BossContext context;

        private bool moved;
        private bool backward;
        private bool landing;
        private bool hasShield;

        private float landingElapsed;
        private float adjustmentElapsed;

        private float progressPositionX;
        private float blockedElapsed;

        public BossStateType Type => BossStateType.Move;

        public BossMoveState(BossContext context)
        {
            this.context = context;
        }

        public void Enter()
        {
            var boss = context.Boss;

            bool resumed =
                boss.Facing.ConsumeResume(BossStateType.Move);

            // 通常の振り向きから復帰した場合は
            // 距離調整の経過時間を維持する。
            if (!resumed)
            {
                adjustmentElapsed = 0f;
            }

            ResetMovementSegment();
        }

        public void Tick(float deltaTime)
        {
            var boss = context.Boss;

            adjustmentElapsed += deltaTime;

            if (landing)
            {
                UpdateLanding(deltaTime);
                return;
            }

            if (!boss.HasValidSelectedAttack())
            {
                StartLanding();
                return;
            }

            // 一度でも目標距離に到達していれば、
            // 現在の距離に関係なく移動を終了する。
            if (boss.DistanceAdjustmentFinished)
            {
                StartLanding();
                return;
            }

            // 目標距離へ到達できない状態が続く場合は
            // 距離調整を打ち切る。
            if (adjustmentElapsed >= boss.MaxDistanceAdjustmentTime)
            {
                boss.FinishDistanceAdjustment();

                StartLanding();
                return;
            }

            // 距離調整がまだ完了していない場合だけ
            // 通常の振り向きを許可する。
            if (boss.CanStartFacingTurn())
            {
                if (moved)
                {
                    StartLanding();
                    return;
                }

                if (boss.TryStartFacingTurn())
                {
                    return;
                }
            }

            var definition = boss.SelectedAttack.Definition;

            float targetDistance =
                boss.TargetAttackDistance;

            if (!definition.UsePreferredDistance)
            {
                targetDistance = Mathf.Max(
                    0f,
                    definition.Range - definition.DistanceTolerance);
            }

            float targetX =
                boss.GetTargetPositionX(targetDistance);

            bool nextBackward =
                boss.IsBackwardMovement(targetX);

            UpdateMoveAnimation(
                nextBackward,
                context.Shield.IsActive);

            if (IsMovementBlocked(deltaTime))
            {
                boss.FinishDistanceAdjustment();

                StartLanding();
                return;
            }

            boss.MoveToTargetX(targetX);
        }

        /// <summary>
        /// 移動方向と盾状態に合わせてモーションを変更する。
        /// </summary>
        private void UpdateMoveAnimation(
            bool nextBackward,
            bool currentHasShield)
        {
            bool directionChanged =
                moved && backward != nextBackward;

            bool shieldChanged =
                moved && hasShield != currentHasShield;

            if (moved &&
                !directionChanged &&
                !shieldChanged)
            {
                return;
            }

            if (!moved || directionChanged)
            {
                ResetMovementProgress();
            }

            moved = true;
            backward = nextBackward;
            hasShield = currentHasShield;

            context.Animation?.PlayMove(
                backward,
                hasShield);
        }

        /// <summary>
        /// 壁などによる移動不能を検出する。
        /// </summary>
        private bool IsMovementBlocked(float deltaTime)
        {
            var boss = context.Boss;

            float currentX = boss.transform.position.x;

            float movement =
                Mathf.Abs(currentX - progressPositionX);

            if (movement >= MOVE_PROGRESS_THRESHOLD)
            {
                progressPositionX = currentX;
                blockedElapsed = 0f;

                return false;
            }

            blockedElapsed += deltaTime;

            return blockedElapsed >= boss.BlockedMoveTime;
        }

        private void ResetMovementProgress()
        {
            progressPositionX =
                context.Boss.transform.position.x;

            blockedElapsed = 0f;
        }

        /// <summary>
        /// 横移動を停止して着地モーションを開始する。
        /// </summary>
        private void StartLanding()
        {
            var boss = context.Boss;

            boss.PhysicsMotor?.StopHorizontal();

            landingElapsed = 0f;

            landing =
                moved &&
                context.Animation?.TryPlayMoveLanding(backward)
                    == true;

            if (!landing)
            {
                if (moved)
                    boss.Sound?.PlayFootstep();

                FinishLanding();
            }
        }

        private void UpdateLanding(float deltaTime)
        {
            landingElapsed += deltaTime;

            bool finished =
                context.Animation == null ||
                context.Animation.IsMoveLandingFinished();

            if (finished ||
                landingElapsed >= LANDING_TIMEOUT)
            {
                FinishLanding();
            }
        }

        /// <summary>
        /// 着地後の次の行動を決定する。
        /// </summary>
        private void FinishLanding()
        {
            var boss = context.Boss;

            landing = false;

            if (!boss.HasValidSelectedAttack())
            {
                CancelMove();
                return;
            }

            if (adjustmentElapsed >= boss.MaxDistanceAdjustmentTime)
            {
                boss.FinishDistanceAdjustment();
            }

            // 到達または打ち切り済みの場合は、
            // 適正射程を再確認せず攻撃準備へ移行する。
            if (boss.DistanceAdjustmentFinished)
            {
                boss.StateMachine.ChangeState(
                    BossStateType.AttackReady);

                return;
            }

            // 通常の振り向きを目的として着地した場合。
            if (boss.TryStartFacingTurn())
            {
                return;
            }

            // 距離調整がまだ未完了であり、
            // 振り向き条件が消滅した場合だけ移動を再開する。
            ResetMovementSegment();
        }

        /// <summary>
        /// 移動モーション関連の状態だけを初期化する。
        /// 距離調整の完了状態と経過時間は維持する。
        /// </summary>
        private void ResetMovementSegment()
        {
            moved = false;
            backward = false;
            landing = false;

            hasShield = context.Shield.IsActive;

            landingElapsed = 0f;

            ResetMovementProgress();
        }

        private void CancelMove()
        {
            var boss = context.Boss;

            boss.ClearSelectedAttack();

            boss.StateMachine.ChangeState(
                BossStateType.Idle);
        }

        public void Exit()
        {
            context.Boss.PhysicsMotor?.StopHorizontal();
        }
    }
}
