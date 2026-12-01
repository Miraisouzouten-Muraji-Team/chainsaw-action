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
    //[Tooltip("文字送り・スライド送りに使用する決定ボタンのInput Action")]
    //[SerializeField] private InputActionReference submitAction;
    [Tooltip("決定ボタンの入力設定に使用するInput Actionsアセット")]
    [SerializeField] private InputActionAsset inputActions;

    [Header("シーン遷移")]
    [Tooltip("次のシーンへ遷移するときに使用するTransitionManager")]
    [SerializeField] private TransitionManager transitionManager;

    [Tooltip("すべてのストーリーが終了した後に遷移するシーン名")]
    [SerializeField] private string nextSceneName = "Stage1Scene";

    [Header("演出時間")]
    [Tooltip("文字を1文字ずつ表示する間隔（秒）")]
    [SerializeField] private float characterInterval = 0.04f;

    [Tooltip("通常再生で全文表示された後、次のスライドへ進むまでの待機時間（秒）")]
    [SerializeField] private float normalWaitTime = 1f;

    [Tooltip("スライド切り替え時のフェードにかける時間（秒）")]
    [SerializeField] private float fadeDuration = 0.5f;

    [Header("スキップ後の待機時間計算")]
    [Tooltip("待機時間計算の基準となる文字数。この文字数以下なら基準時間を使用する")]
    [SerializeField] private int baseCharacters = 5;

    [Tooltip("基準文字数以下の場合に適用する待機時間（秒）")]
    [SerializeField] private float baseSeconds = 1f;

    [Tooltip("この文字数が増えるごとに待機時間を増加させる")]
    [SerializeField] private int characterStep = 10;

    [Tooltip("文字数の増加幅ごとに追加する待機時間（秒）")]
    [SerializeField] private float secondStep = 1f;

    // スライドの内容
    // 新しいスライドを追加するときは、ここに1行追加する。
    private StorySlide[] slides =
    {
        new StorySlide(
            "Story/Slide1",
            "機械技術が飛躍的に発展した近未来。\r\n" +
            "機械は人々の暮らしを支え、社会に欠かせない存在となっていた。\r\n" +
            "しかし、その発展の裏では、機械事故によって人生を狂わされる人々もいた。"
        ),

        new StorySlide(
            "Story/Slide2",
            "ある日、とある事務所に一人の男が現れる。\r\n" +
            "彼は機械の事故で最愛の娘を失った父親であった。\r\n" +
            "娘の死に対する責任を認めようとしない開発会社。\r\n" +
            "会社への復讐を果たすため、依頼を持ちかける。"
        ),

        new StorySlide(
            "Story/Slide3",
            "依頼を引き受けたのは、機械の解体を専門とする解体屋。\r\n" +
            "特殊なチェーンソーを手に、開発会社へと立ち向かう。\r\n" +
            "立ちはだかる強固な装甲も、容赦なく削り、切断する。\r\n" +
            "今、解体屋の仕事が始まる。"
        ),
    };

    private bool isTransitioning;

    private InputAction submitInputAction;

    private bool enabledActionByThis;

    //private void Start()
    //{
    //    // Submitアクションが無効なら有効化する。
    //    if (submitAction != null &&
    //        !submitAction.action.enabled)
    //    {
    //        submitAction.action.Enable();
    //        enabledActionByThis = true;
    //    }

    //    PlayStoryAsync(this.GetCancellationTokenOnDestroy())
    //        .Forget();
    //}

    private void Start()
    {
        // Input Actionsアセットが設定されていない場合
        if (inputActions == null)
        {
            Debug.LogError("Input Actionsが設定されていません。");
            return;
        }

        // UIマップからSubmitアクションを取得する。
        submitInputAction = inputActions
            .FindActionMap("UI")
            .FindAction("Submit");

        // Submitアクションが見つからない場合
        if (submitInputAction == null)
        {
            Debug.LogError("UI/Submitが見つかりません。");
            return;
        }

        // アクションが無効なら有効化する。
        if (!submitInputAction.enabled)
        {
            submitInputAction.Enable();
            enabledActionByThis = true;
        }

        PlayStoryAsync(this.GetCancellationTokenOnDestroy())
            .Forget();
    }

    private void OnDestroy()
    {
        // 自分で有効化した場合だけ無効化する。
        if (enabledActionByThis && submitInputAction != null)
        {
            submitInputAction.Disable();
        }
    }

    /// <summary>
    /// ストーリー全体を再生する。
    /// </summary>
    private async UniTask PlayStoryAsync(
    CancellationToken token)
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

            // スライドの背景と文章を設定する。
            SetSlide(slides[i]);

            // 2枚目以降はフェードインする。
            if (i > 0)
            {
                await FadeInAsync(token);
            }

            // テキストを表示するまで1秒待機する。
            await UniTask.Delay(600, cancellationToken: token);

            // 文字送りを実行する。
            int skippedCharacters =
                await TypeTextAsync(token);

            // スキップした場合は文字数に応じた時間を待つ。
            // 通常再生の場合は1秒待つ。
            float waitTime = skippedCharacters > 0
                ? CalculateWaitTime(skippedCharacters)
                : normalWaitTime;

            await WaitForNextSlideAsync(waitTime, token);

            // 次のスライドへ進む前にフェードアウトする。
            await FadeOutAsync(token);
        }

        // 全スライド終了後、ステージ1へ。
        ChangeToNextScene();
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
    /// スライドの背景とテキストを設定する。
    /// </summary>
    private void SetSlide(StorySlide slide)
    {
        backgroundImage.sprite =
            Resources.Load<Sprite>(slide.backgroundPath);

        storyText.text = slide.message;

        storyText.maxVisibleCharacters = 0;

        storyText.ForceMeshUpdate();
    }

    /// <summary>
    /// テキストを1文字ずつ表示する。
    /// 戻り値は一気に表示した文字数。
    /// </summary>
    private async UniTask<int> TypeTextAsync(
        CancellationToken token)
    {
        int totalCharacters = storyText.textInfo.characterCount;

        int visibleCharacters = 0;

        float elapsed = 0f;

        while (visibleCharacters < totalCharacters)
        {
            token.ThrowIfCancellationRequested();

            await UniTask.Yield(PlayerLoopTiming.Update, token);

            // 決定ボタンが押されたら残りを一気に表示。
            if (submitInputAction.WasPressedThisFrame())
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

                    // 改行後、1.0秒間待機する。
                    while (waitElapsed < 1.0f)
                    {
                        await UniTask.Yield(
                            PlayerLoopTiming.Update,
                            token
                        );

                        // 待機中にスキップされた場合
                        if (submitInputAction.WasPressedThisFrame())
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

        // 通常の文字送りが完了した場合。
        return 0;
    }

    /// <summary>
    /// スキップした文字数から待機時間を計算する。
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
                (float)additionalCharacters / characterStep
            );

        return baseSeconds + steps * secondStep;
    }

    /// <summary>
    /// 指定時間待機する。
    /// 決定ボタンが押された場合は待機を中断する。
    /// </summary>
    private async UniTask WaitForNextSlideAsync(
        float waitTime,
        CancellationToken token)
    {
        float elapsed = 0f;

        while (elapsed < waitTime)
        {
            token.ThrowIfCancellationRequested();

            await UniTask.Yield(PlayerLoopTiming.Update, token);

            // もう一度押されたら待機を中断する。
            if (submitInputAction.WasPressedThisFrame())
            {
                return;
            }

            elapsed += Time.deltaTime;
        }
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
