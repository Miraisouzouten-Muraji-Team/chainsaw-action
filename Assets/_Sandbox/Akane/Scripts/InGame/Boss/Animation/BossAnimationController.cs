using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// ボスのアニメーション再生と攻撃イベントを管理する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BossAnimationController : MonoBehaviour
    {
        private const int ANIMATION_LAYER = 0;
        private const string STATE_PATH_PREFIX = "Base Layer.";
        private const string NO_SHIELD_IDLE_STATE = "Idle_NoShield";
        private static readonly int ShieldThrowTime = Animator.StringToHash("ShieldThrowTime");
        private static readonly int TurnStateHash = GetStateHash("Turn");

        [Header("制御方式")]
        [SerializeField]
        private BossAnimationMode animationMode = BossAnimationMode.Procedural;

        [Header("通常モーション")]
        [SerializeField] private string idleState = "Idle";
        [SerializeField] private string moveForwardState = "MoveForward";
        [SerializeField] private string deadState = "Dead";
        [Tooltip("振り向きクリップの回転量。正は右回り、負は左回りです。")]
        [SerializeField] private float turnClipYaw = -220f;

        [Header("同期設定")]
        [SerializeField, Min(0.1f)]
        private float eventTimeout = 10f;

        [Tooltip("武器のボーンと攻撃判定の接続完了後に有効化する。")]
        [SerializeField] private bool weaponAnimationReady;

        private Animator animator;
        private int landingStateHash;
        private BossAnimationEventReceiver motionReceiver;
        private bool turnActive;
        private bool turnStarted;
        private float turnYaw;
        private bool hasShieldThrowTimeParameter;
        private int activeStateHash;
        private int requestedTriggerHash;
        private int attackGeneration;
        private bool attackActive;
        private bool requiresHitboxOff;
        private string eventError;

        private BossAnimationEventType lastEvent;

        public BossAnimationMode Mode => animationMode;

        public bool UsesAnimator =>
            animationMode == BossAnimationMode.Animator &&
            animator != null &&
            animator.isActiveAndEnabled &&
            animator.runtimeAnimatorController != null;

        public bool CanPlayTurn => UsesAnimator && motionReceiver != null && motionReceiver.isActiveAndEnabled &&
            Mathf.Abs(turnClipYaw) > 0.001f && animator.HasState(ANIMATION_LAYER, TurnStateHash);

        public float AuthoredTurnDirection => Mathf.Sign(turnClipYaw);
        public float TurnProgress => Mathf.Clamp01(turnYaw / turnClipYaw);

        /// <summary>
        /// BossControllerが保持するAnimatorを登録する。
        /// </summary>
        public void Initialize(Animator targetAnimator)
        {
            animator = targetAnimator;

            if (animator != null)
            {
                motionReceiver = animator.GetComponent<BossAnimationEventReceiver>();
                // The receiver consumes only the turn's root rotation.
                animator.applyRootMotion = CanPlayTurn;
                foreach (var parameter in animator.parameters)
                {
                    if (parameter.type == AnimatorControllerParameterType.Float &&
                        parameter.nameHash == ShieldThrowTime)
                    {
                        hasShieldThrowTimeParameter = true;
                        break;
                    }
                }
            }

            if (animationMode == BossAnimationMode.Animator &&
                !UsesAnimator)
            {
                Debug.LogWarning(
                    "BossAnimationController: Animatorが未設定です。仮モーションを使用します。",
                    this);
            }
        }

        /// <summary>
        /// 待機モーションを再生する。
        /// </summary>
        public void PlayIdle(bool hasShield = true)
        {
            CancelAttack();
            ClearRequestedTrigger();

            if (!UsesAnimator)
                return;

            int stateHash = GetStateHash(GetIdleState(hasShield));
            if (!animator.HasState(ANIMATION_LAYER, stateHash))
                return;

            animator.speed = 1f;
            var destination = animator.IsInTransition(ANIMATION_LAYER)
                ? animator.GetNextAnimatorStateInfo(ANIMATION_LAYER)
                : animator.GetCurrentAnimatorStateInfo(ANIMATION_LAYER);
            if (destination.fullPathHash != stateHash)
                animator.CrossFadeInFixedTime(stateHash, 0.15f, ANIMATION_LAYER, 0f);
        }

        public void SetShieldThrowProgress(float normalizedTime)
        {
            if (UsesAnimator && hasShieldThrowTimeParameter)
                animator.SetFloat(ShieldThrowTime, Mathf.Clamp01(normalizedTime));
        }

        /// <summary>
        /// 前進モーションを再生する。
        /// </summary>
        public void PlayMove(bool backward, bool hasShield)
        {
            CancelAttack();
            string state = backward
                ? (hasShield ? "MoveBackward" : "MoveBackward_NoShield")
                : moveForwardState;
            TryPlayState(state);
        }

        public bool TryPlayMoveLanding(bool backward)
        {
            if (!UsesAnimator)
                return false;

            string stateName = backward ? "LandBackward" : "LandForward";
            int stateHash = GetStateHash(stateName);
            if (!animator.HasState(ANIMATION_LAYER, stateHash))
                return false;

            landingStateHash = stateHash;
            RequestState(stateName, stateHash, restartIfCurrent: true);
            return true;
        }

        public bool IsMoveLandingFinished()
        {
            if (!UsesAnimator || landingStateHash == 0)
                return true;

            var state = animator.GetCurrentAnimatorStateInfo(ANIMATION_LAYER);
            return state.fullPathHash == landingStateHash && state.normalizedTime >= 1f;
        }

        public bool TryPlayTurn()
        {
            if (!CanPlayTurn)
                return false;

            turnYaw = 0f;
            turnActive = true;
            turnStarted = false;
            RequestState("Turn", TurnStateHash, restartIfCurrent: true);
            return true;
        }

        public bool IsTurnFinished()
        {
            if (!CanPlayTurn)
                return true;

            if (!turnStarted || animator.IsInTransition(ANIMATION_LAYER))
                return false;

            var state = animator.GetCurrentAnimatorStateInfo(ANIMATION_LAYER);
            return state.fullPathHash == TurnStateHash && state.normalizedTime >= 1f;
        }

        public void EndTurn()
        {
            turnActive = false;
            ClearRequestedTrigger();
        }

        internal void ReceiveRootMotion(Animator source)
        {
            if (!turnActive || source != animator)
                return;

            var state = source.IsInTransition(ANIMATION_LAYER)
                ? source.GetNextAnimatorStateInfo(ANIMATION_LAYER)
                : source.GetCurrentAnimatorStateInfo(ANIMATION_LAYER);
            if (state.fullPathHash != TurnStateHash)
                return;
            if (!turnStarted)
            {
                if (state.normalizedTime >= 1f)
                    return;
                turnStarted = true;
            }

            Vector3 forward = source.deltaRotation * Vector3.forward;
            turnYaw += Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// 死亡モーションを再生する。
        /// </summary>
        public void PlayDeath()
        {
            CancelAttack();

            if (!UsesAnimator)
                return;

            ClearRequestedTrigger();

            // 死亡モーションが未実装の場合は現在の姿勢で停止する。
            if (!TryPlayState(deadState))
            {
                animator.speed = 0f;
            }
        }

        /// <summary>
        /// 指定された攻撃モーションを開始する。
        /// 戻り値はAnimation Event方式を使用するかどうか。
        /// </summary>
        public bool BeginAttack(
            BossAttackDefinition definition,
            bool hasShield)
        {
            CancelAttack();

            if (!UsesAnimator || definition == null)
                return false;

            string stateName = definition.GetAnimatorState(hasShield);

            // モーション未登録の攻撃は従来方式で実行する。
            if (string.IsNullOrWhiteSpace(stateName))
            {
                TryPlayState(GetIdleState(hasShield));
                return false;
            }

            bool isMelee =
                definition.Type == BossAttackType.Thrust ||
                definition.Type == BossAttackType.VerticalSlash;

            // 武器判定が未接続の状態で仮モーションを止めない。
            if (isMelee && !weaponAnimationReady)
            {
                TryPlayState(GetIdleState(hasShield));
                return false;
            }

            int stateHash = GetStateHash(stateName);

            if (!animator.HasState(ANIMATION_LAYER, stateHash))
            {
                throw new InvalidOperationException(
                    $"BossAnimationController: {stateName}が存在しません。");
            }

            activeStateHash = stateHash;
            requiresHitboxOff = isMelee;
            lastEvent = default;
            eventError = null;
            attackActive = true;

            if (definition.Type == BossAttackType.ShieldThrow)
                SetShieldThrowProgress(0f);

            RequestState(stateName, stateHash);

            return true;
        }

        /// <summary>
        /// Animation Eventの通知を受け取る。
        /// 実行中の攻撃以外からの通知は無視する。
        /// </summary>
        public void ReceiveEvent(
            Animator source,
            AnimationEvent animationEvent)
        {
            if (!attackActive ||
                source != animator ||
                animationEvent == null ||
                !animationEvent.isFiredByAnimator)
            {
                return;
            }

            if (animationEvent.animatorStateInfo.fullPathHash !=
                activeStateHash)
            {
                return;
            }

            var eventType = (BossAnimationEventType)animationEvent.intParameter;

            // 同じイベントの重複通知は無視する。
            if ((int)eventType <= (int)lastEvent) { return; }

            BossAnimationEventType expectedEvent = GetNextExpectedEvent();

            if (eventType != expectedEvent)
            {
                eventError =
                    $"イベント順序が不正です。期待値: {expectedEvent}, 受信値: {eventType}";

                return;
            }

            lastEvent = eventType;
        }

        /// <summary>
        /// 次に受信すべきイベントを取得する。
        /// </summary>
        private BossAnimationEventType GetNextExpectedEvent()
        {
            if (lastEvent == default)
                return BossAnimationEventType.Action;

            if (lastEvent == BossAnimationEventType.Action &&
                requiresHitboxOff)
            {
                return BossAnimationEventType.HitboxOff;
            }

            return BossAnimationEventType.Finished;
        }

        /// <summary>
        /// 指定したイベントを受信するまで待機する。
        /// 通知済みの場合は即座に処理を再開する。
        /// </summary>
        public async UniTask WaitForEventAsync(
            BossAnimationEventType eventType,
            CancellationToken cancellationToken)
        {
            int generation = attackGeneration;
            float elapsedTime = 0f;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!attackActive ||
                    generation != attackGeneration ||
                    !UsesAnimator)
                {
                    throw new InvalidOperationException(
                        "BossAnimationController: 攻撃モーションが中断されました。");
                }

                if (!string.IsNullOrEmpty(eventError))
                {
                    throw new InvalidOperationException(eventError);
                }

                if ((int)lastEvent >= (int)eventType)
                {
                    // 判定開始前に次のイベントまで到達した場合は
                    // 遅れて攻撃を発生させない。
                    if (eventType == BossAnimationEventType.Action &&
                        lastEvent != BossAnimationEventType.Action)
                    {
                        throw new InvalidOperationException(
                            "BossAnimationController: 攻撃開始イベントを処理する前に次の区間へ進みました。");
                    }

                    return;
                }

                if (elapsedTime >= eventTimeout)
                {
                    throw new TimeoutException(
                        $"BossAnimationController: {eventType}の通知がありません。");
                }

                await UniTask.Yield(
                    PlayerLoopTiming.FixedUpdate,
                    cancellationToken);

                elapsedTime += Time.fixedDeltaTime;
            }
        }

        /// <summary>
        /// 実行中の攻撃イベント受付を終了する。
        /// </summary>
        public void CancelAttack()
        {
            attackGeneration++;

            attackActive = false;
            activeStateHash = 0;
            requiresHitboxOff = false;
            lastEvent = default;
            eventError = null;
        }

        /// <summary>
        /// 通常モーションの遷移を要求する。
        /// </summary>
        private bool TryPlayState(string stateName)
        {
            if (!UsesAnimator ||
                string.IsNullOrWhiteSpace(stateName))
            {
                return false;
            }

            int stateHash = GetStateHash(stateName);

            if (!animator.HasState(ANIMATION_LAYER, stateHash))
            {
                Debug.LogWarning(
                    $"BossAnimationController: {stateName}が存在しません。",
                    this);

                return false;
            }

            RequestState(stateName, stateHash);
            return true;
        }

        private string GetIdleState(bool hasShield)
        {
            return !hasShield && UsesAnimator &&
                animator.HasState(ANIMATION_LAYER, GetStateHash(NO_SHIELD_IDLE_STATE))
                ? NO_SHIELD_IDLE_STATE
                : idleState;
        }

        private void RequestState(string stateName, int stateHash, bool restartIfCurrent = false)
        {
            ClearRequestedTrigger();
            animator.speed = 1f;

            if (restartIfCurrent && animator.GetCurrentAnimatorStateInfo(ANIMATION_LAYER).fullPathHash == stateHash)
            {
                animator.Play(stateHash, ANIMATION_LAYER, 0f);
                return;
            }

            string shortName = stateName.StartsWith(STATE_PATH_PREFIX, StringComparison.Ordinal)
                ? stateName.Substring(STATE_PATH_PREFIX.Length)
                : stateName;
            int triggerHash = Animator.StringToHash("Play_" + shortName);

            foreach (AnimatorControllerParameter parameter in animator.parameters)
            {
                if (parameter.type != AnimatorControllerParameterType.Trigger ||
                    parameter.nameHash != triggerHash)
                    continue;

                bool transitioning = animator.IsInTransition(ANIMATION_LAYER);
                AnimatorStateInfo destination = transitioning
                    ? animator.GetNextAnimatorStateInfo(ANIMATION_LAYER)
                    : animator.GetCurrentAnimatorStateInfo(ANIMATION_LAYER);
                if (destination.fullPathHash == stateHash)
                {
                    if (restartIfCurrent)
                        animator.Play(stateHash, ANIMATION_LAYER, 0f);
                    return;
                }

                animator.SetTrigger(triggerHash);
                requestedTriggerHash = triggerHash;
                return;
            }

            // 個別のAnimator Controllerに遷移用Triggerがない場合は従来どおり再生する。
            animator.Play(stateHash, ANIMATION_LAYER, 0f);
        }

        private void ClearRequestedTrigger()
        {
            if (requestedTriggerHash != 0 && UsesAnimator)
                animator.ResetTrigger(requestedTriggerHash);

            requestedTriggerHash = 0;
        }

        /// <summary>
        /// ステート名をAnimatorの完全パスへ変換する。
        /// </summary>
        private static int GetStateHash(string stateName)
        {
            string statePath =
                stateName.StartsWith(
                    STATE_PATH_PREFIX,
                    StringComparison.Ordinal)
                    ? stateName
                    : STATE_PATH_PREFIX + stateName;

            return Animator.StringToHash(statePath);
        }

        private void OnDisable()
        {
            ClearRequestedTrigger();
            CancelAttack();
        }
    }
}
