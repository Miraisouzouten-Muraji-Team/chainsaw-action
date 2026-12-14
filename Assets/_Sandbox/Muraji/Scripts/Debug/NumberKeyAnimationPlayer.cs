using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.InputSystem;
using UnityEngine.Playables;

// 数字キーまたはUIボタンから、指定されたアニメーションクリップを再生する。
[DisallowMultipleComponent]
public sealed class NumberKeyAnimationPlayer : MonoBehaviour
{
    private static readonly Key[] TOP_KEYS =
    {
        Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5,
        Key.Digit6, Key.Digit7, Key.Digit8, Key.Digit9
    };

    private static readonly Key[] NUMPAD_KEYS =
    {
        Key.Numpad1, Key.Numpad2, Key.Numpad3, Key.Numpad4, Key.Numpad5,
        Key.Numpad6, Key.Numpad7, Key.Numpad8, Key.Numpad9
    };

    [Tooltip("再生先のAnimatorです。空欄の場合は取り付け先とその子から探します。")]
    [SerializeField] private Animator targetAnimator;

    [Tooltip("再生中もアニメーションイベントを呼ぶ場合は有効にします。通常は無効にして、攻撃やSEなどのイベント発火を防ぎます。")]
    [SerializeField] private bool sendAnimationEvents;

    [Header("数字キーに割り当てるクリップ")]
    [InspectorName("1"), Tooltip("1キーで再生するクリップです。")]
    [SerializeField] private AnimationClip clip1;
    [InspectorName("2"), Tooltip("2キーで再生するクリップです。")]
    [SerializeField] private AnimationClip clip2;
    [InspectorName("3"), Tooltip("3キーで再生するクリップです。")]
    [SerializeField] private AnimationClip clip3;
    [InspectorName("4"), Tooltip("4キーで再生するクリップです。")]
    [SerializeField] private AnimationClip clip4;
    [InspectorName("5"), Tooltip("5キーで再生するクリップです。")]
    [SerializeField] private AnimationClip clip5;
    [InspectorName("6"), Tooltip("6キーで再生するクリップです。")]
    [SerializeField] private AnimationClip clip6;
    [InspectorName("7"), Tooltip("7キーで再生するクリップです。")]
    [SerializeField] private AnimationClip clip7;
    [InspectorName("8"), Tooltip("8キーで再生するクリップです。")]
    [SerializeField] private AnimationClip clip8;
    [InspectorName("9"), Tooltip("9キーで再生するクリップです。")]
    [SerializeField] private AnimationClip clip9;

    private Animator playingAnimator;
    private bool savedFireEvents;
    private AnimationClip playingClip;
    private AnimationClipPlayable playable;
    private PlayableGraph graph;

    // 再生先のAnimatorを一度だけ決める。
    private void Awake()
    {
        if (targetAnimator == null)
            targetAnimator = GetComponentInChildren<Animator>(true);
    }

    // キーを押したフレームだけ処理し、単発クリップが終わったら通常の描画へ戻す。
    private void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard != null)
        {
            if (keyboard.escapeKey.wasPressedThisFrame)
            {
                StopAnimation();
                return;
            }

            for (int i = 0; i < TOP_KEYS.Length; i++)
            {
                if (!keyboard[TOP_KEYS[i]].wasPressedThisFrame &&
                    !keyboard[NUMPAD_KEYS[i]].wasPressedThisFrame) continue;
                if (!GetClip(i + 1)) continue;

                PlayAnimation(i + 1);
                return;
            }
        }

        if (!graph.IsValid()) return;
        if (!playingAnimator || !playingAnimator.isActiveAndEnabled || !playingClip ||
            (!playingClip.isLooping && playable.GetTime() >= playingClip.length))
            StopAnimation();
    }

    // 指定番号のクリップを先頭から再生する。UI ButtonのOn Clickにも指定できる。
    public void PlayAnimation(int number)
    {
        if (!isActiveAndEnabled) return;
        AnimationClip clip = GetClip(number);
        if (!clip) return;

        if (!targetAnimator || !targetAnimator.isActiveAndEnabled)
        {
            Debug.LogWarning("有効なAnimatorをTarget Animatorに設定してください。", this);
            return;
        }
        if (clip.legacy)
        {
            Debug.LogWarning($"クリップ「{clip.name}」はLegacyです。Animatorで再生できるクリップを指定してください。", this);
            return;
        }

        StopAnimation();
        graph = PlayableGraph.Create("Number Key Animation Player");
        graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
        playable = AnimationClipPlayable.Create(graph, clip);
        var output = AnimationPlayableOutput.Create(graph, "Animation", targetAnimator);
        output.SetSourcePlayable(playable);

        playingAnimator = targetAnimator;
        playingClip = clip;
        savedFireEvents = playingAnimator.fireEvents;
        if (!sendAnimationEvents)
            playingAnimator.fireEvents = false;
        graph.Play();
    }

    // 一時再生を終了し、Animatorに設定されていたイベントの動作を復元する。
    public void StopAnimation()
    {
        if (graph.IsValid()) graph.Destroy();
        if (playingAnimator) playingAnimator.fireEvents = savedFireEvents;
        graph = default;
        playable = default;
        playingAnimator = null;
        playingClip = null;
    }

    // 対象を無効化した場合も一時再生を片付ける。
    private void OnDisable()
    {
        StopAnimation();
    }

    // 数字キーと同じ番号の設定を取得する。
    private AnimationClip GetClip(int number) => number switch
    {
        1 => clip1,
        2 => clip2,
        3 => clip3,
        4 => clip4,
        5 => clip5,
        6 => clip6,
        7 => clip7,
        8 => clip8,
        9 => clip9,
        _ => null
    };
}
