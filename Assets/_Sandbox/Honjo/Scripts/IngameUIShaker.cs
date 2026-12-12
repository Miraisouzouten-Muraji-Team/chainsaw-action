using UnityEngine;
using UnityEngine.UI;

public class IngameUIShaker : MonoBehaviour
{
    UIShake uiShake;

    [Header("ゲージの参照")]
    [Tooltip("現在のHP量に応じて表示するゲージのImageコンポーネント")]
    [SerializeField] private Image currentHPBar;
    DiagonalClipImage diagonalClipImage;
    float lateVisibleRatio = 0;

    private void Awake()
    {
        uiShake = GetComponent<UIShake>();
    }

    private void Start()
    {
        if (currentHPBar == null)
        {
            Debug.LogError(
                "CurrentHPBarを設定してください。",
                this);
            enabled = false;
            return;
        }
        diagonalClipImage = currentHPBar.GetComponent<DiagonalClipImage>();
    }


    private void Update()
    {
        if(lateVisibleRatio > diagonalClipImage.VisibleRatio)
        {
            uiShake.OneShake();
        }
        lateVisibleRatio = diagonalClipImage.VisibleRatio;
    }

}
