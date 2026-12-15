using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using TMPro;
using DG.Tweening;
using Cysharp.Threading.Tasks;
using System.Threading;

/// <summary>
/// ストーリースライドの再生と進行を管理する。
/// </summary>
public class StoryManager : MonoBehaviour
{
    [Header("表示設定")]
    [Tooltip("スライドの背景画像を表示するImage")]
    [SerializeField] private Image backgroundImage;

    [Tooltip("ストーリー文章を表示するTextMeshPro")]
    [SerializeField] private TextMeshProUGUI storyText;

    [Tooltip("ストーリー全体のフェードを制御するCanvasGroup")]
    [SerializeField] private CanvasGroup canvasGroup;

    [Header("入力設定")]
    [Tooltip("決定ボタンやスキップボタンの入力設定に使用するInput Actionsアセット")]
    [SerializeField] private InputActionAsset inputActions;

    [Header("シーン遷移")]
    [Tooltip("次のシーンへ遷移するときに使用するTransitionManager")]
    [SerializeField] private TransitionManager transitionManager;

    [Tooltip("すべてのストーリーが終了した後に遷移するシーン名")]
    [SerializeField] private string nextSceneName = "Stage1Scene";

    [Header("演出時間")]
    [Tooltip("文字を1文字ずつ表示する間隔（秒）")]
    [SerializeField] private float characterInterval = 0.06f;

    [Tooltip("通常再生で文章が表示された後の待機時間（秒）")]
    [SerializeField] private float normalWaitTime = 3f;

    [Tooltip("スライド切り替え時のフェードにかける時間（秒）")]
    [SerializeField] private float fadeDuration = 0.5f;

    [Header("スキップ後の待機時間計算")]
    [Tooltip("待機時間計算の基準となる文字数")]
    [SerializeField] private int baseCharacters = 5;

    [Tooltip("基準文字数以下の場合に適用する待機時間（秒）")]
    [SerializeField] private float baseSeconds = 1f;

    [Tooltip("この文字数が増えるごとに待機時間を増加させる")]
    [SerializeField] private int characterStep = 10;

    [Tooltip("文字数の増加幅ごとに追加する待機時間（秒）")]
    [SerializeField] private float secondStep = 1f;

    [Header("ストーリースキップ")]
    [Tooltip("スキップボタンを長押ししてスキップするまでの時間（秒）")]
    [SerializeField] private float skipHoldDuration = 2f;

    [Tooltip("長押し中の進行状況を表示するサークルゲージ")]
    [SerializeField] private Image skipGaugeImage;

    // 長押し時間の計測
    private float skipHoldElapsed;

    // ストーリースキップが成立したか
    private bool isStorySkipped;

    // シーン遷移が開始されたか
    private bool isTransitioning;

    // シーン遷移用
    private LoadScene loadScene;

    // 入力アクション
    private InputAction submitInputAction;
    private InputAction skipInputAction;

    // 自分で有効化したInputActionか
    private bool enabledSubmitActionByThis;
    private bool enabledSkipActionByThis;

    // スライドの内容
    private StorySlide[] slides =
    {
        new StorySlide(
            "Story/Slide1",
            "機械技術が飛躍的に発展した近未来。\r\n" +
            "機械は人々の暮らしを支え、社会に欠かせない存在となっていた。",

            "しかし、その発展の裏では、機械によって人生を狂わされる人々もいた。"
        ),

        new StorySlide(
            "Story/Slide2",
            "ある日、とある事務所に一人の男が現れる。\r\n" +
            "彼は機械の事故で最愛の娘を失った父親であった。",

            "娘の死に対する責任を認めようとしない開発会社。\r\n" +
            "会社への復讐を果たすため、主人公に依頼を持ちかける。"
        ),

        new StorySlide(
            "Story/Slide3",
            "依頼を引き受けたのは、機械の解体を専門とする解体屋。\r\n" +
            "特殊なチェーンソーを手に、開発会社へと立ち向かう。",

            "立ちはだかる強固な装甲も、容赦なく削り、切断する。\r\n" +
            "今、解体屋の仕事が始まる。"
        ),
    };

    private void Awake()
    {
        loadScene = GetComponent<LoadScene>();
    }

    private void Start()
    {
        // Input Actionsアセットが設定されていない場合
        if (inputActions == null)
        {
            Debug.LogError("Input Actionsが設定されていません。");
            return;
        }

        // UIマップからアクションを取得する。
        InputActionMap uiActionMap =
            inputActions.FindActionMap("UI", false);

        if (uiActionMap == null)
        {
            Debug.LogError("UIマップが見つかりません。");
            return;
        }

        submitInputAction = uiActionMap.FindAction("Submit", false);
        skipInputAction = uiActionMap.FindAction("Skip", false);

        // Submitアクションが見つからない場合
        if (submitInputAction == null)
        {
            Debug.LogError("UI/Submitが見つかりません。");
            return;
        }

        // Skipアクションが見つからない場合
        if (skipInputAction == null)
        {
            Debug.LogError("UI/Skipが見つかりません。");
            return;
        }

        // アクションが無効なら有効化する。
        if (!submitInputAction.enabled)
        {
            submitInputAction.Enable();
            enabledSubmitActionByThis = true;
        }

        if (!skipInputAction.enabled)
        {
            skipInputAction.Enable();
            enabledSkipActionByThis = true;
        }

        // ゲージを初期化する。
        if (skipGaugeImage != null)
        {
            skipGaugeImage.fillAmount = 0f;
        }

        PlayStoryAsync(this.GetCancellationTokenOnDestroy())
            .Forget();
    }

    private void Update()
    {
        if (skipInputAction == null ||
            isStorySkipped ||
            isTransitioning)
        {
            return;
        }

        // 長押し入力を監視する。
        CheckSkipInput();
    }

    private void OnDestroy()
    {
        // 自分で有効化した場合だけ無効化する。
        if (enabledSubmitActionByThis && submitInputAction != null)
        {
            submitInputAction.Disable();
        }

        if (enabledSkipActionByThis && skipInputAction != null)
        {
            skipInputAction.Disable();
        }
    }

    /// <summary>
    /// ストーリー全体を再生する。
    /// </summary>
    private async UniTask PlayStoryAsync(CancellationToken token)
    {
        if (slides == null || slides.Length == 0)
        {
            Debug.LogError("ストーリースライドがありません。");
            return;
        }

        canvasGroup.alpha = 1f;

        for (int i = 0; i < slides.Length; i++)
        {
            token.ThrowIfCancellationRequested();

            // スライドの背景を設定する。
            SetSlide(slides[i]);

            // 2枚目以降はフェードインする。
            if (i > 0)
            {
                await FadeInAsync(token);

                if (isStorySkipped)
                {
                    await SkipStoryAsync(token);
                    return;
                }
            }

            // スライド内の文章を順番に表示する。
            for (int j = 0; j < slides[i].messages.Length; j++)
            {
                token.ThrowIfCancellationRequested();

                if (isStorySkipped)
                {
                    await SkipStoryAsync(token);
                    return;
                }

                // 文章を設定する。
                SetMessage(slides[i].messages[j]);

                // 最初の文章を表示する前に少し待機する。
                if (j == 0)
                {
                    await WaitForDelayAsync(0.7f, token);

                    if (isStorySkipped)
                    {
                        await SkipStoryAsync(token);
                        return;
                    }
                }

                // 文字送りを実行する。
                int skippedCharacters =
                    await TypeTextAsync(token);

                if (isStorySkipped)
                {
                    await SkipStoryAsync(token);
                    return;
                }

                // スキップした場合は文字数に応じた時間を待つ。
                // 通常再生の場合は通常の待機時間を使用する。
                float waitTime = skippedCharacters > 0
                    ? CalculateWaitTime(skippedCharacters)
                    : normalWaitTime;

                // 決定入力で次の文章へ進む。
                await WaitForNextSlideAsync(waitTime, token);

                if (isStorySkipped)
                {
                    await SkipStoryAsync(token);
                    return;
                }
            }

            // すべての文章が終わったらフェードアウトする。
            await FadeOutAsync(token);

            // フェードアウト中にスキップが成立していた場合。
            // すでにフェードアウト済みなので、再度実行しない。
            if (isStorySkipped)
            {
                ChangeToNextScene();
                return;
            }
        }

        // 全スライド終了後、次のシーンへ。
        ChangeToNextScene();
    }

    /// <summary>
    /// スキップ成立後、フェードアウトして次のシーンへ遷移する。
    /// </summary>
    private async UniTask SkipStoryAsync(CancellationToken token)
    {
        if (isTransitioning)
        {
            return;
        }

        // スキップ成立時のフェードアウト。
        await FadeOutAsync(token);

        // フェードアウト完了後にシーン遷移する。
        ChangeToNextScene();
    }

    /// <summary>
    /// スライドの背景画像と文章を初期化する。
    /// </summary>
    private void SetSlide(StorySlide slide)
    {
        backgroundImage.sprite =
            Resources.Load<Sprite>(slide.backgroundPath);

        storyText.text = "";
        storyText.maxVisibleCharacters = 0;
    }

    /// <summary>
    /// 表示する文章を設定する。
    /// </summary>
    private void SetMessage(string message)
    {
        storyText.text = message;

        storyText.maxVisibleCharacters = 0;

        storyText.ForceMeshUpdate();
    }

    /// <summary>
    /// 指定時間だけ待機する。
    /// 長押しスキップが成立した場合は待機を中断する。
    /// </summary>
    private async UniTask WaitForDelayAsync(
        float duration,
        CancellationToken token)
    {
        float elapsed = 0f;

        while (elapsed < duration)
        {
            token.ThrowIfCancellationRequested();

            if (isStorySkipped)
            {
                return;
            }

            await UniTask.Yield(PlayerLoopTiming.Update, token);

            elapsed += Time.deltaTime;
        }
    }

    /// <summary>
    /// テキストを1文字ずつ表示する。
    /// 決定入力でスキップされた場合は一気に表示する。
    /// </summary>
    /// <returns>スキップした文字数。通常再生の場合は0。</returns>
    private async UniTask<int> TypeTextAsync(
        CancellationToken token)
    {
        int totalCharacters = storyText.textInfo.characterCount;

        int visibleCharacters = 0;

        float elapsed = 0f;

        while (visibleCharacters < totalCharacters)
        {
            token.ThrowIfCancellationRequested();

            if (isStorySkipped)
            {
                return 0;
            }

            await UniTask.Yield(PlayerLoopTiming.Update, token);

            if (isStorySkipped)
            {
                return 0;
            }

            // 決定ボタンが押されたら残りを一気に表示。
            if (submitInputAction != null && submitInputAction.WasPressedThisFrame())
            {
                int remainingCharacters =
                    totalCharacters - visibleCharacters;

                storyText.maxVisibleCharacters =
                    totalCharacters;

                return remainingCharacters;
            }

            elapsed += Time.deltaTime;

            if (elapsed >= characterInterval)
            {
                elapsed = 0f;

                visibleCharacters++;

                storyText.maxVisibleCharacters =
                    visibleCharacters;

                // 改行文字が表示された場合
                if (storyText.textInfo.characterInfo[
                    visibleCharacters - 1
                ].character == '\n')
                {
                    float waitElapsed = 0f;

                    // 改行後、1秒間待機する。
                    while (waitElapsed < 1.0f)
                    {
                        token.ThrowIfCancellationRequested();

                        if (isStorySkipped)
                        {
                            return 0;
                        }

                        await UniTask.Yield(
                            PlayerLoopTiming.Update,
                            token
                        );

                        if (isStorySkipped)
                        {
                            return 0;
                        }

                        // 待機中に決定ボタンが押された場合
                        if (submitInputAction != null && submitInputAction.WasPressedThisFrame())
                        {
                            int remainingCharacters =
                                totalCharacters - visibleCharacters;

                            storyText.maxVisibleCharacters =
                                totalCharacters;

                            return remainingCharacters;
                        }

                        waitElapsed += Time.deltaTime;
                    }
                }
            }
        }

        return 0;
    }

    /// <summary>
    /// スキップした文字数に応じて待機時間を計算する。
    /// </summary>
    private float CalculateWaitTime(int skippedCharacters)
    {
        if (skippedCharacters <= baseCharacters)
        {
            return baseSeconds;
        }

        int additionalCharacters =
            skippedCharacters - baseCharacters;

        int steps =
            Mathf.CeilToInt(
                (float)additionalCharacters /
                Mathf.Max(1, characterStep)
            );

        return baseSeconds + steps * secondStep;
    }

    /// <summary>
    /// 指定時間だけ待機する。
    /// 決定入力で待機を中断できる。
    /// </summary>
    private async UniTask WaitForNextSlideAsync(
        float waitTime,
        CancellationToken token)
    {
        float elapsed = 0f;

        while (elapsed < waitTime)
        {
            token.ThrowIfCancellationRequested();

            if (isStorySkipped)
            {
                return;
            }

            await UniTask.Yield(PlayerLoopTiming.Update, token);

            if (isStorySkipped)
            {
                return;
            }

            // もう一度押されたら待機を中断する。
            if (submitInputAction != null && submitInputAction.WasPressedThisFrame())
            {
                return;
            }

            elapsed += Time.deltaTime;
        }
    }

    /// <summary>
    /// スキップボタンの長押しを監視する。
    /// 長押し時間に応じてサークルゲージを更新する。
    /// </summary>
    private void CheckSkipInput()
    {
        // ボタンが離された場合
        if (!skipInputAction.IsPressed())
        {
            // タイマーをリセットする。
            skipHoldElapsed = 0f;

            // ゲージを元に戻す。
            if (skipGaugeImage != null)
            {
                skipGaugeImage.fillAmount = 0f;
            }

            return;
        }

        // 長押し時間を加算する。
        skipHoldElapsed += Time.deltaTime;

        // ゲージの進行率を計算する。
        float progress =
            Mathf.Clamp01(
                skipHoldElapsed / Mathf.Max(0.01f, skipHoldDuration)
            );

        // サークルゲージに反映する。
        if (skipGaugeImage != null)
        {
            skipGaugeImage.fillAmount = progress;
        }

        // 指定時間に到達した場合
        if (progress >= 1f)
        {
            isStorySkipped = true;

            // ゲージを満タンに維持する。
            if (skipGaugeImage != null)
            {
                skipGaugeImage.fillAmount = 1f;
            }
        }
    }

    /// <summary>
    /// スライドをフェードインする。
    /// </summary>
    private async UniTask FadeInAsync(
        CancellationToken token)
    {
        await canvasGroup
            .DOFade(1f, fadeDuration)
            .SetEase(Ease.Linear)
            .ToUniTask(cancellationToken: token);
    }

    /// <summary>
    /// スライドをフェードアウトする。
    /// </summary>
    private async UniTask FadeOutAsync(
        CancellationToken token)
    {
        await canvasGroup
            .DOFade(0f, fadeDuration)
            .SetEase(Ease.Linear)
            .ToUniTask(cancellationToken: token);
    }

    /// <summary>
    /// 次のシーンへ遷移する。
    /// </summary>
    private void ChangeToNextScene()
    {
        if (isTransitioning)
        {
            return;
        }

        isTransitioning = true;

        // LoadSceneが設定されている場合
        if (loadScene != null)
        {
            loadScene.LoadSceneNext(nextSceneName);
            return;
        }

        // TransitionManagerが設定されていない場合
        if (transitionManager == null)
        {
            Debug.LogError(
                "TransitionManagerが設定されていません。"
            );

            return;
        }

        transitionManager.TransitionToScene(
            nextSceneName,
            TransitionManager.TransitionType.ZigzagWipe
        );
    }
}
