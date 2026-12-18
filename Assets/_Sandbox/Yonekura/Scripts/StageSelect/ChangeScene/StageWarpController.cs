using System;
using UnityEngine;
using DG.Tweening;

/// <summary>
/// ステージ選択カードの2段階ワープ演出を管理する。
/// </summary>
public class StageWarpController : MonoBehaviour
{
    //[Header("第1段階：画像全体の拡大")]
    [Header("ワープ演出")]
    [SerializeField, Min(0.1f)]
    private float firstExpandDuration = 0.8f;

    //[Header("第2段階：表示領域の拡大")]
    [SerializeField, Min(0.1f)]
    private float secondExpandDuration = 0.6f;

    [SerializeField, Min(1f)]
    private float screenMargin = 1.03f;

    [SerializeField]
    //private Ease secondExpandEase = Ease.InCubic;
    private AnimationCurve expandCurve;

    private Tween activeTween;
    private bool isPlaying;

    /// <summary>
    /// カードを共通の進行度で拡大し、演出完了後に処理を実行する。
    /// </summary>
    public bool PlayWarp(StageCardView targetCardView, Action onComplete = null)
    {
        if (isPlaying)
            return false;

        if (targetCardView == null)
        {
            Debug.LogError("拡大対象のカードが設定されていません。");
            return false;
        }

        RectTransform targetCard = targetCardView.GetComponent<RectTransform>();
        RectTransform stageView = targetCardView.StageViewRect;
        RectTransform frame = targetCardView.FrameRect;
        RectTransform screenshot = targetCardView.ScreenshotRect;

        if (targetCard == null || stageView == null ||
            frame == null || screenshot == null)
        {
            Debug.LogError("ワープ演出に必要なRectTransformが設定されていません。");
            return false;
        }

        RectTransform parentRect = targetCard.parent as RectTransform;
        RectTransform frameParent = frame.parent as RectTransform;

        if (parentRect == null || frameParent == null)
        {
            Debug.LogError("必要な親RectTransformが見つかりません。");
            return false;
        }

        Canvas canvas = targetCard.GetComponentInParent<Canvas>();

        if (canvas == null)
        {
            Debug.LogError("カードのCanvasが見つかりません。");
            return false;
        }

        Camera eventCamera = canvas.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay
            ? null
            : canvas.rootCanvas.worldCamera;

        // 画像の画面上の大きさを取得する。
        Vector2 imageScreenSize = GetScreenSize(screenshot, eventCamera);

        if (imageScreenSize.x <= 0f || imageScreenSize.y <= 0f)
        {
            Debug.LogError("画像のサイズを取得できませんでした。");
            return false;
        }

        // 画像が画面全体を覆うために必要な拡大率を求める。
        float fitScale = Mathf.Max(
            Screen.width / imageScreenSize.x,
            Screen.height / imageScreenSize.y
        );

        // 画像の中心を画面中央に合わせる。
        Vector2 imageCenter = GetScreenCenter(screenshot, eventCamera);
        Vector2 screenCenter = new Vector2(
            Screen.width * 0.5f,
            Screen.height * 0.5f
        );

        RectTransformUtility.ScreenPointToLocalPointInRectangle(
            parentRect,
            imageCenter,
            eventCamera,
            out Vector2 imageLocalCenter
        );

        RectTransformUtility.ScreenPointToLocalPointInRectangle(
            parentRect,
            screenCenter,
            eventCamera,
            out Vector2 screenLocalCenter
        );

        Vector2 targetPosition = targetCard.anchoredPosition
            + screenLocalCenter - imageLocalCenter;

        Vector3 targetScale = targetCard.localScale * fitScale;

        // 第1段階終了時の状態を一時的に再現する。
        Vector2 originalPosition = targetCard.anchoredPosition;
        Vector3 originalScale = targetCard.localScale;

        targetCard.anchoredPosition = targetPosition;
        targetCard.localScale = targetScale;

        bool hasTargets = TryCalculateSecondStageTargets(
            targetCard,
            frameParent,
            eventCamera,
            out Vector2 targetOffsetMin,
            out Vector2 targetOffsetMax,
            out Vector2 frameCenter,
            out Vector2 frameSize
        );

        // 計算後は元の状態に戻す。
        targetCard.anchoredPosition = originalPosition;
        targetCard.localScale = originalScale;

        if (!hasTargets)
        {
            Debug.LogError("第2段階の目標値を計算できませんでした。");
            return false;
        }

        // 各要素の開始時の値を保存する。
        Vector2 startPosition = targetCard.anchoredPosition;
        Vector3 startScale = targetCard.localScale;

        Vector2 startOffsetMin = stageView.offsetMin;
        Vector2 startOffsetMax = stageView.offsetMax;

        Vector2 startFramePosition = frame.anchoredPosition;
        Vector2 startFrameSize = frame.sizeDelta;

        // 第1段階と第2段階の時間配分を求める。
        float totalDuration = firstExpandDuration + secondExpandDuration;
        float firstPhaseEnd = firstExpandDuration / totalDuration;

        isPlaying = true;

        // 共通の進行度を0から1まで動かす。
        float progress = 0f;

        activeTween = DOTween.To(
            () => progress,
            value =>
            {
                progress = value;

                // ワープ進行度30%までにクリアマークをフェードアウトする。
                float clearMarkProgress = Mathf.Clamp01(progress / 0.3f);

                targetCardView.SetClearMarkAlpha(1f - clearMarkProgress);

                // 共通の進行度から各段階の進行度を求める。
                float firstProgress = Mathf.Clamp01(
                    progress / firstPhaseEnd
                );

                float secondProgress = Mathf.Clamp01(
                    (progress - firstPhaseEnd) / (1f - firstPhaseEnd)
                );

                // 第1段階：カードと画像を拡大する。
                targetCard.anchoredPosition = Vector2.LerpUnclamped(
                    startPosition,
                    targetPosition,
                    firstProgress
                );

                targetCard.localScale = Vector3.LerpUnclamped(
                    startScale,
                    targetScale,
                    firstProgress
                );

                // 第2段階：表示領域とFrameを拡大する。
                stageView.offsetMin = Vector2.LerpUnclamped(
                    startOffsetMin,
                    targetOffsetMin,
                    secondProgress
                );

                stageView.offsetMax = Vector2.LerpUnclamped(
                    startOffsetMax,
                    targetOffsetMax,
                    secondProgress
                );

                frame.anchoredPosition = Vector2.LerpUnclamped(
                    startFramePosition,
                    frameCenter,
                    secondProgress
                );

                frame.sizeDelta = Vector2.LerpUnclamped(
                    startFrameSize,
                    frameSize,
                    secondProgress
                );
            },
            1f,
            totalDuration
        )
        .SetEase(expandCurve)
        .OnComplete(() =>
        {
            Debug.Log($"[Warp] 演出完了: {Time.time}");
            FinishWarp(onComplete);
        });

        // ワープ演出の開始に成功したことを返す。
        return true;
    }

    /// <summary>
    /// RectTransformの画面上の幅と高さを取得する。
    /// </summary>
    private Vector2 GetScreenSize(RectTransform rect, Camera eventCamera)
    {
        Vector3[] corners = new Vector3[4];
        rect.GetWorldCorners(corners);

        Vector2 min = RectTransformUtility.WorldToScreenPoint(
            eventCamera, corners[0]);

        Vector2 max = min;

        for (int i = 1; i < corners.Length; i++)
        {
            Vector2 point = RectTransformUtility.WorldToScreenPoint(
                eventCamera, corners[i]);

            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }

        return max - min;
    }

    /// <summary>
    /// 第2段階で使用する表示領域とFrameの目標値を計算する。
    /// </summary>
    private bool TryCalculateSecondStageTargets(
        RectTransform targetCard,
        RectTransform frameParent,
        Camera eventCamera,
        out Vector2 targetOffsetMin,
        out Vector2 targetOffsetMax,
        out Vector2 frameCenter,
        out Vector2 frameSize)
    {
        targetOffsetMin = Vector2.zero;
        targetOffsetMax = Vector2.zero;
        frameCenter = Vector2.zero;
        frameSize = Vector2.zero;

        Vector2[] screenCorners =
        {
        new Vector2(0f, 0f),
        new Vector2(Screen.width, 0f),
        new Vector2(0f, Screen.height),
        new Vector2(Screen.width, Screen.height)
    };

        Vector2 frameLocalMin = Vector2.zero;
        Vector2 frameLocalMax = Vector2.zero;

        for (int i = 0; i < screenCorners.Length; i++)
        {
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                frameParent,
                screenCorners[i],
                eventCamera,
                out Vector2 point))
            {
                return false;
            }

            if (i == 0)
            {
                frameLocalMin = point;
                frameLocalMax = point;
            }
            else
            {
                frameLocalMin = Vector2.Min(frameLocalMin, point);
                frameLocalMax = Vector2.Max(frameLocalMax, point);
            }
        }

        frameCenter = (frameLocalMin + frameLocalMax) * 0.5f;
        frameSize = (frameLocalMax - frameLocalMin) * screenMargin;

        // StageViewのStretchアンカー用のオフセットを計算する。
        targetOffsetMin = frameLocalMin - targetCard.rect.min;
        targetOffsetMax = frameLocalMax - targetCard.rect.max;

        return true;
    }

    /// <summary>
    /// RectTransformの画面上の中心を取得する。
    /// </summary>
    private Vector2 GetScreenCenter(RectTransform rect, Camera eventCamera)
    {
        Vector3[] corners = new Vector3[4];
        rect.GetWorldCorners(corners);

        Vector2 min = RectTransformUtility.WorldToScreenPoint(
            eventCamera, corners[0]);

        Vector2 max = min;

        for (int i = 1; i < corners.Length; i++)
        {
            Vector2 point = RectTransformUtility.WorldToScreenPoint(
                eventCamera, corners[i]);

            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }

        return (min + max) * 0.5f;
    }

    /// <summary>
    /// ワープ演出を終了し、完了処理を実行する。
    /// </summary>
    private void FinishWarp(Action onComplete)
    {
        isPlaying = false;
        activeTween = null;

        onComplete?.Invoke();
    }

    private void OnDestroy()
    {
        activeTween?.Kill();
    }
}
