using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using DG.Tweening;
using Cysharp.Threading.Tasks;

/// <summary>
/// シーン遷移時のトランジション演出を管理する。
/// </summary>
public class TransitionManager : MonoBehaviour
{
    // 次のシーンで使用するトランジション
    private static TransitionType nextTransitionType;
    private static bool hasNextTransition;

    /// <summary>
    /// 使用するトランジションの種類。
    /// </summary>
    public enum TransitionType
    {
        Fade,               //フェードアウト
        DiagonalWipe,       //斜めワイプ
        CircleWipe,         //円形ワイプ
        ZigzagWipe          //ジグザグワイプ
    }

    [Header("トランジションUI設定")]
    [Tooltip("フェード演出に使用するImageを設定してください。")]
    [SerializeField] private Image fadeImage;

    [Tooltip("斜めワイプ演出に使用するPanelを設定してください。")]
    [SerializeField] private RectTransform diagonalWipePanel;

    [Tooltip("円形ワイプ演出に使用するPanelを設定してください。")]
    [SerializeField] private RectTransform circleWipePanel;

    [Tooltip("ジグザグワイプ演出に使用するGraphicを設定してください。")]
    [SerializeField] private ZigzagWipeGraphic zigzagWipePanel;

    [Header("トランジション時間・距離設定")]
    [Tooltip("斜めワイプでPanelを移動させる距離を設定してください。")]
    [SerializeField] private float moveDistance = 3500f;

    [Tooltip("フェード・斜めワイプ・円形ワイプの基本再生時間を設定してください。")]
    [SerializeField] private float duration = 0.5f;

    [Tooltip("円形ワイプの遷移前の再生時間を設定してください。")]
    [SerializeField] private float circleWipeDuration = 1f;

    [Tooltip("ジグザグワイプの再生時間を設定してください。")]
    [SerializeField] private float zigzagWipeDuration = 0.5f;

    // 初期化
    private void Start()
    {
        // 最初はすべてのトランジションを非表示
        HideAllTransitions();

        // 遷移前で選択されているトランジションのみ再生
        if (hasNextTransition)
        {
            hasNextTransition = false;
            PlayStartTransition().Forget();
        }
    }

    // すべてのトランジションを非表示
    private void HideAllTransitions()
    {
        if (fadeImage != null)
            fadeImage.gameObject.SetActive(false);

        if (diagonalWipePanel != null)
            diagonalWipePanel.gameObject.SetActive(false);

        if (circleWipePanel != null)
            circleWipePanel.gameObject.SetActive(false);

        if (zigzagWipePanel != null)
            zigzagWipePanel.gameObject.SetActive(false);
    }

    // シーン開始時のトランジション
    private async UniTask PlayStartTransition()
    {
        switch (nextTransitionType)
        {
            // フェード
            case TransitionType.Fade:
                if (fadeImage != null)
                {
                    fadeImage.gameObject.SetActive(true);

                    // 画面を完全に黒くした状態から開始
                    SetImageAlpha(fadeImage, 1f);

                    // 黒い画面から透明になるまでフェード
                    Tween tween = fadeImage
                        .DOFade(0f, duration)
                        .SetEase(Ease.InOutCubic);

                    // DOTweenの処理が終了するまで待機
                    await tween.ToUniTask();

                    // フェード終了時、Imageを非表示(普段の画面にフェード用Imageが表示されない)
                    fadeImage.gameObject.SetActive(false);
                }
                break;

            // 斜めワイプ
            case TransitionType.DiagonalWipe:
                if (diagonalWipePanel != null)
                {
                    diagonalWipePanel.gameObject.SetActive(true);

                    // Panelを画面中央に配置
                    diagonalWipePanel.anchoredPosition = new Vector2(
                        0f,
                        diagonalWipePanel.anchoredPosition.y
                    );

                    // PanelをX方向に-moveDistanceまで移動
                    Tween tween = diagonalWipePanel
                        .DOAnchorPosX(-moveDistance, duration)
                        .SetEase(Ease.InOutCubic);

                    await tween.ToUniTask();

                    diagonalWipePanel.gameObject.SetActive(false);
                }
                break;

            // 円形ワイプ
            case TransitionType.CircleWipe:
                if (circleWipePanel != null)
                {
                    circleWipePanel.gameObject.SetActive(true);

                    // 画面全体を覆える大きさから開始し、徐々に縮小させる
                    circleWipePanel.localScale = Vector3.one * 30f;

                    // 大きな円を0.01まで縮小
                    Tween tween = circleWipePanel
                        .DOScale(Vector3.one * 0.01f, duration)
                        .SetEase(Ease.InOutCubic);

                    await tween.ToUniTask();

                    circleWipePanel.gameObject.SetActive(false);
                }
                break;

            // ジグザグワイプ
            case TransitionType.ZigzagWipe:
                if (zigzagWipePanel != null)
                {
                    zigzagWipePanel.gameObject.SetActive(true);

                    // 1から2まで動かして画面を開く
                    await AnimateZigzag(1f, 2f);

                    zigzagWipePanel.gameObject.SetActive(false);
                }
                break;
        }
    }

    /// <summary>
    /// 指定したトランジションを再生してシーンを切り替える。
    /// </summary>
    /// <param name="sceneName">遷移先のシーン名。</param>
    /// <param name="transitionType">使用するトランジションの種類。</param>
    public void TransitionToScene(
        string sceneName,
        TransitionType transitionType)
    {
        // 遷移後で使用するトランジションを保存
        nextTransitionType = transitionType;

        // 遷移後、トランジションを再生することを記録
        hasNextTransition = true;

        // 選択されたトランジションによって処理を分ける
        switch (transitionType)
        {
            // フェード
            case TransitionType.Fade:
                Fade(sceneName).Forget();
                break;

            // 斜めワイプ
            case TransitionType.DiagonalWipe:
                DiagonalWipe(sceneName).Forget();
                break;

            // 円形ワイプ
            case TransitionType.CircleWipe:
                CircleWipe(sceneName).Forget();
                break;

            // ジグザグワイプ
            case TransitionType.ZigzagWipe:
                ZigzagWipe(sceneName).Forget();
                break;
        }
    }

    // ジグザグワイプの遷移前後の処理
    // 4本の帯を同じ時間・間隔で動かす
    private async UniTask AnimateZigzag(float startProgress, float endProgress)
    {
        // 帯ごとの開始間隔
        float[] startIntervals = { 0.02f, 0.06f, 0.06f };

        // すべての帯を開始位置に揃える
        zigzagWipePanel.SetAllProgress(startProgress);

        // 4本の完了を待つ処理
        UniTask[] tasks = new UniTask[4];

        for (int i = 0; i < 4; i++)
        {
            int index = i;

            Tween tween = DOTween.To(
                () => zigzagWipePanel.GetBarProgress(index),
                value => zigzagWipePanel.SetBarProgress(index, value),
                endProgress,
                zigzagWipeDuration
            ).SetEase(Ease.Linear);

            tasks[index] = tween.ToUniTask();

            if (i < 3)
            {
                await UniTask.Delay(
                    System.TimeSpan.FromSeconds(startIntervals[i]),
                    ignoreTimeScale: true
                );
            }
        }

        // 4本すべてのアニメーションが終わるまで待つ
        await UniTask.WhenAll(tasks);
    }

    // Imageのアルファ値を設定
    private void SetImageAlpha(Image image, float alpha)
    {
        image.color = new Color(
            image.color.r,
            image.color.g,
            image.color.b,
            alpha
        );
    }

    // フェードでシーン遷移
    private async UniTask Fade(string sceneName)
    {
        fadeImage.gameObject.SetActive(true);

        // 最初は透明状態
        SetImageAlpha(fadeImage, 0f);

        // Imageを透明から不透明に
        Tween tween = fadeImage
            .DOFade(1f, duration)
            .SetEase(Ease.InOutCubic);

        await tween.ToUniTask();

        SceneManager.LoadScene(sceneName);
    }

    // 斜めワイプでシーン遷移
    private async UniTask DiagonalWipe(string sceneName)
    {
        diagonalWipePanel.gameObject.SetActive(true);

        // Panelを画面外の左側に配置
        diagonalWipePanel.anchoredPosition = new Vector2(
            -moveDistance,
            diagonalWipePanel.anchoredPosition.y
        );

        // Panelを画面中央まで移動
        Tween tween = diagonalWipePanel
            .DOAnchorPosX(0f, duration)
            .SetEase(Ease.InOutCubic);

        await tween.ToUniTask();

        SceneManager.LoadScene(sceneName);
    }

    // 円形ワイプでシーン遷移
    private async UniTask CircleWipe(string sceneName)
    {
        circleWipePanel.gameObject.SetActive(true);

        // 円を見えない大きさに
        circleWipePanel.localScale = Vector3.one * 0.01f;

        // 円を0.01から30まで拡大
        Tween tween = circleWipePanel
            .DOScale(Vector3.one * 30f, circleWipeDuration)
            .SetEase(Ease.InOutCubic);

        await tween.ToUniTask();

        SceneManager.LoadScene(sceneName);
    }

    // ジグザグワイプでシーン遷移
    private async UniTask ZigzagWipe(string sceneName)
    {
        if (zigzagWipePanel == null)
        {
            Debug.LogError("ZigzagWipePanelが設定されていません！");
            return;
        }

        zigzagWipePanel.gameObject.SetActive(true);

        // 0から1まで動かして画面を覆う
        await AnimateZigzag(0f, 1f);

        // 画面を覆った状態を維持してからシーンを切り替える
        await UniTask.NextFrame();

        SceneManager.LoadScene(sceneName);
    }
}
