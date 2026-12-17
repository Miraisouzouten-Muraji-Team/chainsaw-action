using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// ステージセレクトのカード1枚分の表示を管理する。
/// </summary>
public class StageCardView : MonoBehaviour
{
    [Header("表示設定")]
    [Tooltip("ステージのスクリーンショットを表示する用のImageです。")]
    [SerializeField] private Image screenshotImage;

    [Tooltip("キューブマップを投影したSphereの映像を表示する用のRawImageです。")]
    [SerializeField] private RawImage previewImage;

    [Tooltip("ステージ名を表示するTextMeshProです。")]
    [SerializeField] private TMP_Text stageNameText;

    [Tooltip("カード全体の透明度を制御するCanvasGroupです。")]
    [SerializeField] private CanvasGroup canvasGroup;

    [Header("進行状態の表示")]
    [Tooltip("ステージクリア時に表示するクリアマークです。")]
    [SerializeField] private GameObject clearMark;

    [Tooltip("ステージがロックされている場合に表示するマークです。")]
    [SerializeField] private GameObject lockMark;

    [Tooltip("クリアマークの透明度を制御するCanvasGroupです。")]
    [SerializeField] private CanvasGroup clearMarkCanvasGroup;

    [Header("ロック時の画像色")]
    [Tooltip("ロック中のステージ画像に適用する色です。")]
    [SerializeField] private Color lockedColor = Color.gray;

    [Header("ワープ演出用")]
    [Tooltip("StageViewのRectTransformです。")]
    [SerializeField] private RectTransform stageViewRect;

    [Tooltip("FrameのRectTransformです。")]
    [SerializeField] private RectTransform frameRect;

    /// <summary>
    /// カードの透明度を制御するCanvasGroup。
    /// </summary>
    public CanvasGroup Group => canvasGroup;

    public RectTransform StageViewRect => stageViewRect;
    public RectTransform FrameRect => frameRect;

    public RectTransform ScreenshotRect => screenshotImage.rectTransform;

    /// <summary>
    /// ステージ情報と進行状態をカードに反映する。
    /// </summary>
    public void SetData(
        string displayName,
        Sprite screenshot,
        StageAreaStatus status)
    {
        bool hasStage = !string.IsNullOrEmpty(displayName);

        if (screenshotImage != null)
        {
            screenshotImage.sprite = screenshot;
            screenshotImage.enabled = hasStage && screenshot != null;
            screenshotImage.color =
                status == StageAreaStatus.Locked
                    ? lockedColor
                    : Color.white;
        }

        if (previewImage != null)
        {
            previewImage.enabled = false;
            previewImage.color =
                status == StageAreaStatus.Locked
                    ? lockedColor
                    : Color.white;
        }

        if (stageNameText != null)
            stageNameText.text = hasStage ? displayName : "";

        if (clearMark != null)
        {
            bool isCleared =
                hasStage && status == StageAreaStatus.Cleared;

            clearMark.SetActive(isCleared);

            if (clearMarkCanvasGroup != null)
                clearMarkCanvasGroup.alpha = 1f;
        }

        if (lockMark != null)
            lockMark.SetActive(
                hasStage && status == StageAreaStatus.Locked);
    }

    /// <summary>
    /// カードの透明度と大きさを設定する。
    /// </summary>
    public void SetAppearance(float alpha, float scale)
    {
        if (canvasGroup != null)
            canvasGroup.alpha = alpha;

        transform.localScale = Vector3.one * scale;
    }

    /// <summary>
    /// クリアマークの透明度を設定する。
    /// </summary>
    public void SetClearMarkAlpha(float alpha)
    {
        if (clearMarkCanvasGroup == null)
            return;

        clearMarkCanvasGroup.alpha = Mathf.Clamp01(alpha);
    }

    /// <summary>
    /// Sphereを撮影した映像をカードに表示する。
    /// </summary>
    public void SetPreviewTexture(Texture texture)
    {
        if (previewImage == null)
            return;

        previewImage.texture = texture;
    }

    /// <summary>
    /// 通常画像とSphereの映像を切り替える。
    /// </summary>
    public void SetPreviewActive(bool isActive)
    {
        if (previewImage != null)
            previewImage.enabled = isActive && previewImage.texture != null;

        if (screenshotImage != null)
            screenshotImage.enabled = !isActive && screenshotImage.sprite != null;
    }
}
