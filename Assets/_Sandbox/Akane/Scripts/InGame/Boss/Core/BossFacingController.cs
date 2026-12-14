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
        [SerializeField, HideInInspector, Min(0f)]
        private float deadZone = 0.5f;

        [Tooltip("反対側への連続滞在時間。")]
        [SerializeField, HideInInspector, Min(0f)]
        private float oppositeHoldTime = 0.25f;

        [Tooltip("通常の振り向き後のクールダウン。")]
        [SerializeField, HideInInspector, Min(0f)]
        private float turnCooldown = 0.8f;

        [Tooltip("1攻撃サイクル内の通常振り向き回数。")]
        [SerializeField, HideInInspector, Min(0)]
        private int maxTurnsPerCycle = 1;

        [Tooltip("足踏みを再生済みの場合の反転時間。")]
        [SerializeField, HideInInspector, Min(.12f)]
        private float finalCorrectionTime = 0.2f;

        private BossParameters parameters;

        private int direction = 1;
        private int targetDirection = 1;

        private bool isTurning;
        private bool isPlayerOpposite;
        private bool finalTurnUsed;
        private bool finalCorrectionUsed;

        private float oppositeElapsed;
        private float cooldownRemaining;

        private int turnCount;

        private BossStateType returnState;
        private BossStateType? resumeState;

        public int Direction => direction;
        public int TargetDirection => targetDirection;

        public bool IsTurning => isTurning;
        public bool FinalTurnUsed => finalTurnUsed;
        internal bool IsCorrectionTurn { get; private set; }

        public int TurnCount => turnCount;
        public float OppositeElapsed => oppositeElapsed;
        public float CooldownRemaining => cooldownRemaining;

        public float FinalCorrectionTime =>
            parameters != null ? parameters.FinalCorrectionTime : Mathf.Max(0.12f, finalCorrectionTime);

        internal void SetParameters(BossParameters value)
        {
            parameters = value;
        }

        public BossStateType ReturnState => returnState;

        public bool CanTurn =>
            !isTurning &&
            isPlayerOpposite &&
            oppositeElapsed >= (parameters != null ? parameters.OppositeHoldTime : oppositeHoldTime) &&
            cooldownRemaining <= 0f &&
            turnCount < (parameters != null ? parameters.MaxTurnsPerCycle : maxTurnsPerCycle);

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
                playerDeltaX * direction < -(parameters != null ? parameters.TurnDeadZone : deadZone);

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

        internal bool TryBeginFinalCorrection(int desiredDirection)
        {
            if (isTurning || !finalTurnUsed || finalCorrectionUsed || desiredDirection == direction)
                return false;

            finalCorrectionUsed = true;
            BeginTurn(desiredDirection, BossStateType.AttackReady);
            IsCorrectionTurn = true;
            return true;
        }

        private void BeginTurn(
            int desiredDirection,
            BossStateType nextState)
        {
            isTurning = true;
            IsCorrectionTurn = false;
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
            IsCorrectionTurn = false;
            cooldownRemaining = parameters != null ? parameters.TurnCooldown : turnCooldown;

            resumeState = shouldResume
                ? returnState
                : null;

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
            IsCorrectionTurn = false;
            targetDirection = direction;
            resumeState = null;

            cooldownRemaining = parameters != null ? parameters.TurnCooldown : turnCooldown;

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
            finalCorrectionUsed = false;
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
