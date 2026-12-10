using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 選択した攻撃の適正距離まで移動する状態。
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

        private bool allowAttackOutsidePreferredRange;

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
            adjustmentElapsed = 0f;

            ResetMovementSegment();
        }

        public void Tick(float deltaTime)
        {
            var boss = context.Boss;

            adjustmentElapsed += deltaTime;

            // 着地モーション中は横移動を行わない。
            if (landing)
            {
                UpdateLanding(deltaTime);
                return;
            }

            // 攻撃選択の解除や盾の破壊を確認する。
            if (!boss.HasValidSelectedAttack())
            {
                StartLanding();
                return;
            }

            var definition = boss.SelectedAttack.Definition;

            float distance = boss.DistanceToPlayer;

            // 目標距離に到達した場合は着地へ移行する。
            if (!boss.NeedsAttackDistanceAdjustment(distance))
            {
                StartLanding();
                return;
            }

            // プレイヤーを追い続ける状態を防止する。
            if (adjustmentElapsed >= boss.MaxDistanceAdjustmentTime)
            {
                StartLanding(true);
                return;
            }

            // 既存の振り向き処理を維持する。
            if (boss.TryGetFacingTurn(out _))
            {
                if (moved)
                {
                    StartLanding();
                }
                else
                {
                    boss.StateMachine.ChangeState(
                        BossStateType.Turn);
                }

                return;
            }

            boss.FacePlayer(deltaTime);

            float targetDistance = boss.TargetAttackDistance;

            // 適正射程を使用しない場合は最大射程へ接近する。
            // 誤差で射程外に停止しないよう僅かに内側を目標にする。
            if (!definition.UsePreferredDistance)
            {
                targetDistance = Mathf.Max(0f, definition.Range - definition.DistanceTolerance);
            }

            // 毎フレーム現在距離を確認し、
            // 前進と後退を動的に切り替える。
            bool nextBackward = definition.UsePreferredDistance && distance < targetDistance;

            bool currentHasShield = context.Shield.IsActive;

            UpdateMoveAnimation(nextBackward, currentHasShield);

            // 壁などによって移動できない場合の対策。
            if (IsMovementBlocked(deltaTime))
            {
                StartLanding(true);
                return;
            }

            boss.MoveToTargetDistance(targetDistance, deltaTime);
        }

        /// <summary>
        /// 移動モーションの開始・方向変更を管理する。
        /// </summary>
        private void UpdateMoveAnimation(bool nextBackward, bool currentHasShield)
        {
            bool directionChanged = moved && backward != nextBackward;

            bool shieldChanged = moved && hasShield != currentHasShield;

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

            context.Animation?.PlayMove(backward, hasShield);
        }

        /// <summary>
        /// 横移動指示を出しているにもかかわらず、
        /// 一定時間位置が変化しない場合を検出する。
        /// </summary>
        private bool IsMovementBlocked(float deltaTime)
        {
            var boss = context.Boss;

            float currentX = boss.transform.position.x;

            float movement = Mathf.Abs(currentX - progressPositionX);

            if (movement >= MOVE_PROGRESS_THRESHOLD)
            {
                progressPositionX = currentX;
                blockedElapsed = 0f;
                return false;
            }

            blockedElapsed += deltaTime;

            return blockedElapsed >= boss.BlockedMoveTime;
        }

        /// <summary>
        /// 移動不能判定に使用する位置と時間を初期化する。
        /// </summary>
        private void ResetMovementProgress()
        {
            progressPositionX = context.Boss.transform.position.x;

            blockedElapsed = 0f;
        }

        /// <summary>
        /// 横移動を停止し、着地モーションを開始する。
        /// </summary>
        private void StartLanding(
            bool allowOutsidePreferredRange = false)
        {
            var boss = context.Boss;

            boss.PhysicsMotor?.StopHorizontal();

            allowAttackOutsidePreferredRange = allowOutsidePreferredRange;

            landingElapsed = 0f;

            landing = moved && context.Animation?.TryPlayMoveLanding(backward) == true;

            if (!landing)
            {
                FinishMove();
            }
        }

        /// <summary>
        /// 着地モーションの完了を待機する。
        /// </summary>
        private void UpdateLanding(float deltaTime)
        {
            landingElapsed += deltaTime;

            bool finished =
                context.Animation == null ||
                context.Animation.IsMoveLandingFinished();

            if (finished ||
                landingElapsed >= LANDING_TIMEOUT)
            {
                FinishMove();
            }
        }

        /// <summary>
        /// 着地後の距離を再確認して次の行動を決定する。
        /// </summary>
        private void FinishMove()
        {
            var boss = context.Boss;

            landing = false;

            if (!boss.HasValidSelectedAttack())
            {
                CancelMove();
                return;
            }

            var definition = boss.SelectedAttack.Definition;

            float distance = boss.DistanceToPlayer;

            bool adjustmentTimedOut = adjustmentElapsed >= boss.MaxDistanceAdjustmentTime;

            bool canFallback = allowAttackOutsidePreferredRange || adjustmentTimedOut;

            // 距離調整が不可能で、最大射程にも入っていない場合は
            // 現在の攻撃を中止する。
            if (canFallback && !definition.IsInAttackRange(distance))
            {
                CancelMove();
                return;
            }

            // 着地完了時にプレイヤーの方向を再確認する。
            if (boss.TryGetFacingTurn(out _))
            {
                boss.StateMachine.ChangeState(BossStateType.Turn);

                return;
            }

            bool needsAdjustment =
                boss.NeedsAttackDistanceAdjustment(distance);

            // 着地中にプレイヤーが移動した場合は、
            // 同じ攻撃・同じ目標距離で移動を再開する。
            if (needsAdjustment && !canFallback)
            {
                ResetMovementSegment();
                return;
            }

            // 適正距離への到達、または移動不能時の代替処理。
            if (definition.IsInAttackRange(distance))
            {
                boss.StateMachine.ChangeState(BossStateType.Attack);

                return;
            }

            CancelMove();
        }

        /// <summary>
        /// 移動モーションと着地処理を初期化する。
        /// 距離調整の合計時間は維持する。
        /// </summary>
        private void ResetMovementSegment()
        {
            moved = false;
            backward = false;
            landing = false;

            hasShield = context.Shield.IsActive;

            landingElapsed = 0f;
            allowAttackOutsidePreferredRange = false;

            ResetMovementProgress();
        }

        /// <summary>
        /// 選択中の攻撃を中止して待機状態へ戻る。
        /// </summary>
        private void CancelMove()
        {
            var boss = context.Boss;

            boss.ClearSelectedAttack();

            boss.StateMachine.ChangeState(BossStateType.Idle);
        }

        public void Exit()
        {
            context.Boss.PhysicsMotor?.StopHorizontal();
        }
    }
}
