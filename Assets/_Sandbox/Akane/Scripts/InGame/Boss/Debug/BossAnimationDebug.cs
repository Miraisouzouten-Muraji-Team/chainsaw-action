using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// Animatorの再生状態を確認するデバッグ用コンポーネント。
    /// </summary>
    [RequireComponent(typeof(Animator))]
    public sealed class BossAnimationDebug : MonoBehaviour
    {
        private const float LOG_INTERVAL = 1f;

        private Animator animator;
        private float nextLogTime;

        private void Awake()
        {
            animator = GetComponent<Animator>();
        }

        private void Update()
        {
            if (Time.unscaledTime < nextLogTime)
                return;

            nextLogTime = Time.unscaledTime + LOG_INTERVAL;

            if (!animator.isInitialized)
            {
                Debug.LogWarning("Animatorが初期化されていません。");
                return;
            }

            AnimatorStateInfo state =
                animator.GetCurrentAnimatorStateInfo(0);

            AnimatorClipInfo[] clips =
                animator.GetCurrentAnimatorClipInfo(0);

            Debug.Log(
                $"StateHash: {state.fullPathHash}\n" +
                $"NormalizedTime: {state.normalizedTime:F3}\n" +
                $"StateLength: {state.length:F3}\n" +
                $"StateSpeed: {state.speed}\n" +
                $"AnimatorSpeed: {animator.speed}\n" +
                $"IsInTransition: {animator.IsInTransition(0)}\n" +
                $"ClipCount: {clips.Length}");

            foreach (AnimatorClipInfo info in clips)
            {
#if UNITY_EDITOR
                Debug.Log(
                    $"Clip Asset Path: {UnityEditor.AssetDatabase.GetAssetPath(info.clip)}");
                Debug.Log(
                    $"Controller Path: {UnityEditor.AssetDatabase.GetAssetPath(animator.runtimeAnimatorController)}");
#endif
                Debug.Log(
                    $"Clip: {info.clip.name}\n" +
                    $"Length: {info.clip.length:F3}\n" +
                    $"FrameRate: {info.clip.frameRate}\n" +
                    $"Weight: {info.weight:F3}\n" +
                    $"Loop: {info.clip.isLooping}");
            }
        }
    }
}
