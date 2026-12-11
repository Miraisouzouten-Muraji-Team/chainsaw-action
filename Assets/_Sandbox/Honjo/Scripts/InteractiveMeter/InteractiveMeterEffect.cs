using UnityEngine;
using UnityEngine.UI;

public class InteractiveMeterEffect : MonoBehaviour
{

    [SerializeField]Animator m_bonusMaterAnimator = null;
    [SerializeField]private Image fillImage;

    private ChainsawAccelerator accelerator;

    [SerializeField] private float bonusValue = 40;

    // Fill Amountの変化にかける時間
    [SerializeField] private float fillDuration = 0.2f;

    void Start()
    {
        accelerator = FindFirstObjectByType<ChainsawAccelerator>();
        if (!accelerator) { this.enabled = false; return; }
    }


    void Update()
    {
        bool isBonus = accelerator.CurrentSpeed >= bonusValue;

        if (m_bonusMaterAnimator)
        {
            m_bonusMaterAnimator.SetBool("IsBonus", isBonus);
        }

        if (fillImage)
        {
            // 条件に応じて目標値を変更
            float targetValue = isBonus ? 1f : 0f;

            // 0.2秒かけて目標値まで変化
            fillImage.fillAmount = Mathf.MoveTowards(
                fillImage.fillAmount,
                targetValue,
                Time.deltaTime / fillDuration
            ) ;
        }
    }
}
