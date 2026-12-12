using System;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// ボスの正面方向と振り向き条件を管理する。
    /// </summary>
    [Serializable]
    public sealed class BossFacingController
    {
        [Tooltip("通常の振り向きを検出しない中心付近の範囲。")]
        [SerializeField, Min(0f)]
        private float deadZone = 0.5f;

        [Tooltip("反対側への連続滞在時間。")]
        [SerializeField, Min(0f)]
        private float oppositeHoldTime = 0.25f;

        [Tooltip("通常の振り向き後のクールダウン。")]
        [SerializeField, Min(0f)]
        private float turnCooldown = 0.8f;

        [Tooltip("1攻撃サイクル内の通常振り向き回数。")]
        [SerializeField, Min(0)]
        private int maxTurnsPerCycle = 1;

        [Tooltip("最終振り向き後の方向補正に使用できる最大時間。")]
        [SerializeField, Min(0f)]
        private float finalCorrectionTime = 0.2f;

        private int direction = 1;
        private int targetDirection = 1;

        private bool isTurning;
        private bool isPlayerOpposite;
        private bool finalTurnUsed;

        private float oppositeElapsed;
        private float cooldownRemaining;

        private int turnCount;

        private BossStateType returnState;
        private BossStateType? resumeState;

        public int Direction => direction;
        public int TargetDirection => targetDirection;

        public bool IsTurning => isTurning;
        public bool FinalTurnUsed => finalTurnUsed;

        public int TurnCount => turnCount;
        public float OppositeElapsed => oppositeElapsed;
        public float CooldownRemaining => cooldownRemaining;

        public float FinalCorrectionTime =>
            Mathf.Max(0f, finalCorrectionTime);

        public BossStateType ReturnState => returnState;

        public bool CanTurn =>
            !isTurning &&
            isPlayerOpposite &&
            oppositeElapsed >= oppositeHoldTime &&
            cooldownRemaining <= 0f &&
            turnCount < maxTurnsPerCycle;

        /// <summary>
        /// モデルの初期方向を設定する。
        /// </summary>
        public void Initialize(int initialDirection)
        {
            direction = initialDirection < 0 ? -1 : 1;
            targetDirection = direction;

            isTurning = false;
            cooldownRemaining = 0f;

            returnState = BossStateType.Idle;

            BeginAttackCycle();
        }

        /// <summary>
        /// 通常の振り向き条件を更新する。
        /// </summary>
        public void Tick(
            float playerDeltaX,
            float deltaTime,
            bool canTrackPlayer)
        {
            cooldownRemaining = Mathf.Max(
                0f,
                cooldownRemaining - deltaTime);

            if (isTurning || !canTrackPlayer)
            {
                ResetOppositeDetection();
                return;
            }

            isPlayerOpposite =
                playerDeltaX * direction < -deadZone;

            if (isPlayerOpposite)
            {
                oppositeElapsed += deltaTime;
            }
            else
            {
                oppositeElapsed = 0f;
            }
        }

        /// <summary>
        /// 通常の振り向きを開始する。
        /// </summary>
        public bool TryBeginNormalTurn(
            BossStateType sourceState)
        {
            if (!CanTurn)
            {
                return false;
            }

            if (sourceState != BossStateType.Idle &&
                sourceState != BossStateType.Move)
            {
                return false;
            }

            turnCount++;

            BeginTurn(
                -direction,
                sourceState);

            return true;
        }

        /// <summary>
        /// 攻撃直前の振り向きを開始する。
        /// 通常の振り向き制限は適用しない。
        /// </summary>
        public bool TryBeginFinalTurn(int desiredDirection)
        {
            desiredDirection =
                desiredDirection < 0 ? -1 : 1;

            if (isTurning ||
                finalTurnUsed ||
                desiredDirection == direction)
            {
                return false;
            }

            finalTurnUsed = true;

            BeginTurn(
                desiredDirection,
                BossStateType.AttackReady);

            return true;
        }

        private void BeginTurn(
            int desiredDirection,
            BossStateType nextState)
        {
            isTurning = true;
            targetDirection = desiredDirection;
            returnState = nextState;

            resumeState = null;

            ResetOppositeDetection();
        }

        /// <summary>
        /// 振り向き完了後の方向を確定する。
        /// </summary>
        public void CompleteTurn(bool shouldResume = true)
        {
            if (!isTurning)
            {
                return;
            }

            direction = targetDirection;

            isTurning = false;
            cooldownRemaining = turnCooldown;

            resumeState = shouldResume
                ? returnState
                : null;

            ResetOppositeDetection();
        }

        /// <summary>
        /// 最終方向補正後の正面方向を確定する。
        /// </summary>
        public void CommitDirection(int desiredDirection)
        {
            int newDirection =
                desiredDirection < 0 ? -1 : 1;

            if (direction != newDirection)
            {
                cooldownRemaining = turnCooldown;
            }

            direction = newDirection;
            targetDirection = newDirection;

            ResetOppositeDetection();
        }

        /// <summary>
        /// 死亡や無効化による振り向き中断。
        /// </summary>
        public void CancelTurn()
        {
            if (!isTurning)
            {
                return;
            }

            isTurning = false;
            targetDirection = direction;
            resumeState = null;

            cooldownRemaining = turnCooldown;

            ResetOppositeDetection();
        }

        /// <summary>
        /// 振り向きからの復帰かどうかを取得する。
        /// </summary>
        public bool ConsumeResume(BossStateType state)
        {
            bool resumed = resumeState == state;

            resumeState = null;

            return resumed;
        }

        /// <summary>
        /// 新しい攻撃サイクルを開始する。
        /// クールダウンは維持する。
        /// </summary>
        public void BeginAttackCycle()
        {
            turnCount = 0;
            finalTurnUsed = false;
            resumeState = null;

            ResetOppositeDetection();
        }

        private void ResetOppositeDetection()
        {
            isPlayerOpposite = false;
            oppositeElapsed = 0f;
        }
    }
}
