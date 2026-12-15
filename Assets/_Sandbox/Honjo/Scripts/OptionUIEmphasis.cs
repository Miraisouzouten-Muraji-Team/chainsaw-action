
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using TMPro;

/// <summary>
/// 現在選択中のUIを取得・管理するクラス。
/// </summary>
public class OptionUIEmphasis : MonoBehaviour
{
    /// <summary>
    /// 現在選択中のUI。
    /// </summary>
    public GameObject CurrentSelectedUI { get; private set; }

    [System.Serializable]
    public struct SelectButton
    {
        public string UIname;
        public RectTransform rectTransform;
        public TextMeshProUGUI textMeshProUGUI;
    }


    [SerializeField] SelectButton[] list;

    [Header("拡大倍率")]
    [SerializeField] float scaleMult = 1.1f;
    [SerializeField] float scaleFontMult = 1.1f;

    // 元のサイズを保存
    private Vector3[] originalScales;
    private float[] originalFontSizes;

    private void Start()
    {
        // 初期サイズを保存
        originalScales = new Vector3[list.Length];
        originalFontSizes = new float[list.Length];

        for (int i = 0; i < list.Length; i++)
        {
            if (list[i].rectTransform != null)
            {
                originalScales[i] = list[i].rectTransform.localScale;
            }

            if (list[i].textMeshProUGUI != null)
            {
                originalFontSizes[i] = list[i].textMeshProUGUI.fontSize;
            }
        }
    }

    private void Update()
    {
        // EventSystemが存在しない場合は処理しない
        if (EventSystem.current == null)
            return;

        // 現在選択中のUIを取得
        GameObject currentSelected =
            EventSystem.current.currentSelectedGameObject;

        // 選択対象が変更されていなければ処理しない
        if (CurrentSelectedUI == currentSelected)
            return;

        // 前の選択対象を元に戻す
        ResetUI(CurrentSelectedUI);

        // 新しい選択対象を設定
        CurrentSelectedUI = currentSelected;

        // 新しい選択対象を拡大
        EmphasisUI(CurrentSelectedUI);
    }

    /// <summary>
    /// UIを強調表示する。
    /// </summary>
    private void EmphasisUI(GameObject target)
    {
        if (target == null)
            return;

        for (int i = 0; i < list.Length; i++)
        {
            if (list[i].UIname != target.name)
                continue;

            if (list[i].rectTransform != null)
            {
                list[i].rectTransform.localScale =
                    originalScales[i] * scaleMult;
            }

            if (list[i].textMeshProUGUI != null)
            {
                list[i].textMeshProUGUI.fontSize =
                    originalFontSizes[i] * scaleFontMult;
            }

            break;
        }
    }

    /// <summary>
    /// UIのサイズを元に戻す。
    /// </summary>
    private void ResetUI(GameObject target)
    {
        if (target == null)
            return;

        for (int i = 0; i < list.Length; i++)
        {
            if (list[i].UIname != target.name)
                continue;

            if (list[i].rectTransform != null)
            {
                list[i].rectTransform.localScale =
                    originalScales[i];
            }

            if (list[i].textMeshProUGUI != null)
            {
                list[i].textMeshProUGUI.fontSize =
                    originalFontSizes[i];
            }

            break;
        }
    }
}
