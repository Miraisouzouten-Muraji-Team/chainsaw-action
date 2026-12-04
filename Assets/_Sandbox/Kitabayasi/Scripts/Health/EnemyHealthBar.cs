using System.Collections;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 指定されたEnemyHealthの状態を1本のHPバーとして表示する。
/// </summary>
/// <remarks>
/// 共通Canvas上で生成され、Bindで指定されたEnemyHealthを購読して
/// 現在HPと直前のダメージ量を表示する。
/// HPの保持・変更、対象Enemyの探索、画面上の追従位置管理は担当しない。
/// </remarks>
public class EnemyHealthBar : MonoBehaviour
{
    [Header("参照")]
    [Tooltip("現在HPの緑ゲージを表示するSlider。Fill RectにはCurrentGreenを設定する。")]
    [SerializeField]
    private Slider currentHealthSlider;

    [Tooltip("直前のダメージ量を表示する赤色のImage。")]
    [SerializeField]
    private Image damageHealthImage;

    [Header("ダメージ表示")]
    [Tooltip("直前に受けたダメージを赤色で表示しておく時間。")]
    [SerializeField, Min(0f)]
    private float damageDisplayDuration = 0.5f;

    // Slider全体の寸法を死亡演出に引き継ぐ。残HPで縮むFill Rectは使わない。
    public RectTransform SplitDisplayRect => currentHealthSlider != null
        ? (RectTransform)currentHealthSlider.transform
        : (RectTransform)transform;

    private EnemyHealth enemyHealth;
    private Coroutine damageDisplayCoroutine;
    private bool isInitialized;
    private bool isSubscribed;

    private void Awake()
    {
        if (currentHealthSlider == null || damageHealthImage == null)
        {
            Debug.LogError(
                $"{nameof(EnemyHealthBar)}: HPバー用のSliderまたはImageが設定されていません。",
                this);

            enabled = false;
            return;
        }

        if (currentHealthSlider.fillRect == null)
        {
            Debug.LogError(
                $"{nameof(EnemyHealthBar)}: SliderのFill Rectが設定されていません。",
                this);

            enabled = false;
            return;
        }

        isInitialized = true;
    }

    private void OnEnable()
    {
        if (!isInitialized || enemyHealth == null)
        {
            return;
        }

        SubscribeToHealth();
        SetHealthImmediately();
    }

    private void OnDisable()
    {
        UnsubscribeFromHealth();
        StopDamageDisplayCoroutine();
    }

    /// <summary>
    /// このHPバーに表示するEnemyHealthを設定する。
    /// </summary>
    /// <remarks>
    /// 共通Canvasから生成直後に呼び出す。
    /// HPバーは対象EnemyのTransform階層からEnemyHealthを探索しない。
    /// </remarks>
    public void Bind(EnemyHealth targetHealth)
    {
        if (targetHealth == null)
        {
            Debug.LogError(
                $"{nameof(EnemyHealthBar)}: " +
                $"{nameof(EnemyHealth)} が指定されていません。",
                this);
            return;
        }

        if (ReferenceEquals(enemyHealth, targetHealth))
        {
            if (isActiveAndEnabled && isInitialized)
            {
                SubscribeToHealth();
                SetHealthImmediately();
            }

            return;
        }

        UnsubscribeFromHealth();
        StopDamageDisplayCoroutine();

        enemyHealth = targetHealth;

        if (!isActiveAndEnabled || !isInitialized)
        {
            return;
        }

        SubscribeToHealth();
        SetHealthImmediately();
    }

    private void SubscribeToHealth()
    {
        if (isSubscribed || enemyHealth == null)
        {
            return;
        }

        enemyHealth.HealthChanged += HandleHealthChanged;
        isSubscribed = true;
    }

    private void UnsubscribeFromHealth()
    {
        if (!isSubscribed || enemyHealth == null)
        {
            return;
        }

        enemyHealth.HealthChanged -= HandleHealthChanged;
        isSubscribed = false;
    }

    private void HandleHealthChanged(
        int previousHealth,
        int currentHealth)
    {
        float previousHealthRatio =
            CalculateHealthRatio(previousHealth);

        float currentHealthRatio =
            CalculateHealthRatio(currentHealth);

        currentHealthSlider.normalizedValue = currentHealthRatio;

        // 赤ゲージをダメージ前のHPまで残し、
        // 緑ゲージとの差分を今回失ったHPとして表示する。
        SetDamageHealthRatio(previousHealthRatio);

        StopDamageDisplayCoroutine();

        damageDisplayCoroutine = StartCoroutine(
            HideDamageAfterDelay(currentHealthRatio));
    }

    private IEnumerator HideDamageAfterDelay(
        float currentHealthRatio)
    {
        yield return new WaitForSeconds(damageDisplayDuration);

        SetDamageHealthRatio(currentHealthRatio);
        damageDisplayCoroutine = null;
    }

    private void SetHealthImmediately()
    {
        if (enemyHealth == null)
        {
            return;
        }

        float currentHealthRatio =
            CalculateHealthRatio(enemyHealth.CurrentHealth);

        currentHealthSlider.normalizedValue = currentHealthRatio;
        SetDamageHealthRatio(currentHealthRatio);
    }

    private void SetDamageHealthRatio(float healthRatio)
    {
        // Spriteの有無やImage Typeに依存せず、親の幅に対する割合で表示する。
        // DamageRedは左端固定、横方向のオフセット0を前提とする。
        RectTransform rectTransform = damageHealthImage.rectTransform;
        Vector2 anchorMax = rectTransform.anchorMax;
        anchorMax.x = Mathf.Clamp01(healthRatio);
        rectTransform.anchorMax = anchorMax;
    }

    private float CalculateHealthRatio(int health)
    {
        return Mathf.Clamp01(
            (float)health / enemyHealth.MaxHealth);
    }

    private void StopDamageDisplayCoroutine()
    {
        if (damageDisplayCoroutine == null)
        {
            return;
        }

        StopCoroutine(damageDisplayCoroutine);
        damageDisplayCoroutine = null;
    }
}
