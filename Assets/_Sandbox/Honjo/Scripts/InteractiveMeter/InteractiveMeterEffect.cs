using UnityEngine;

public class InteractiveMeterEffect : MonoBehaviour
{

    [SerializeField]Animator m_bonusMaterAnimator = null;
    [SerializeField]Animator m_bonusLightningAnimator = null;

    private ChainsawAccelerator accelerator;

    [SerializeField] private float bonusValue = 40;

    void Start()
    {
        accelerator = FindFirstObjectByType<ChainsawAccelerator>();
        if (!accelerator) { this.enabled = false; return; }
    }

    
    void Update()
    {
        //Debug.Log(accelerator.CurrentSpeed);
        if(accelerator.CurrentSpeed >= bonusValue)
        {
            if (m_bonusMaterAnimator)
            {
                m_bonusMaterAnimator.SetBool("IsBonus", true);
            }
            if (m_bonusLightningAnimator)
            {
                m_bonusLightningAnimator.SetBool("IsBonus", true);
            }
        }
        else
        {
            if (m_bonusMaterAnimator)
            {
                m_bonusMaterAnimator.SetBool("IsBonus", false);
            }
            if (m_bonusLightningAnimator)
            {
                m_bonusLightningAnimator.SetBool("IsBonus", false);
            }
        }
    }
}
