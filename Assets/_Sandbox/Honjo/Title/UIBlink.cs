
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// UIのImageをフェードイン・フェードアウトで点滅させる。
/// </summary>
public class UIBlink : MonoBehaviour
{
    [Header("参照")]
    [SerializeField] private Image m_image = null;

    [Header("点滅設定")]
    [SerializeField, Min(0.01f)]
    private float m_fadeDuration = 1.0f;

    private Coroutine m_blinkCoroutine;

    private void OnEnable()
    {
        m_blinkCoroutine = StartCoroutine(BlinkCoroutine());
    }

    private void OnDisable()
    {
        if (m_blinkCoroutine != null)
        {
            StopCoroutine(m_blinkCoroutine);
            m_blinkCoroutine = null;
        }
    }

    /// <summary>
    /// フェードイン・フェードアウトを繰り返す。
    /// </summary>
    private IEnumerator BlinkCoroutine()
    {
        while (true)
        {
            yield return FadeAlpha(0f, 1f);
            yield return FadeAlpha(1f, 0f);
        }
    }

    /// <summary>
    /// 指定したα値まで滑らかに変化させる。
    /// </summary>
    private IEnumerator FadeAlpha(float startAlpha, float endAlpha)
    {
        float elapsedTime = 0f;
        Color color = m_image.color;

        while (elapsedTime < m_fadeDuration)
        {
            elapsedTime += Time.deltaTime;

            float t = Mathf.Clamp01(elapsedTime / m_fadeDuration);

            color.a = Mathf.Lerp(startAlpha, endAlpha, t);
            m_image.color = color;

            yield return null;
        }

        color.a = endAlpha;
        m_image.color = color;
    }
}
