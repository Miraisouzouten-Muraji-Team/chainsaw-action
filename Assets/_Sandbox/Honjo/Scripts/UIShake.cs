using System.Collections;
using UnityEngine;

public class UIShake : MonoBehaviour
{
    [SerializeField] float duration = 0.3f;
    [SerializeField] float strength = 20f;
    [SerializeField] int vibrato = 10;

    RectTransform rectTransform;
    Vector2 previousOffset;

    void Awake()
    {
        rectTransform = GetComponent<RectTransform>();
    }

    public void OneShake()
    {
        StopAllCoroutines();
        StartCoroutine(ShakeCoroutine());
    }

    public void Shake()
    {
        StartCoroutine(ShakeCoroutine());
    }

    IEnumerator ShakeCoroutine()
    {
        float timer = 0f;

        previousOffset = Vector2.zero;

        while (timer < duration)
        {
            timer += Time.unscaledDeltaTime;

            float rate = 1f - timer / duration;

            // メインの揺れ
            float sinOffset =
                Mathf.Sin(timer * 50f) *
                strength *
                rate;

            // ランダムな揺れ
            float randomX =
                Random.Range(-strength * 0.3f, strength * 0.3f) *
                rate;

            float randomY =
                Random.Range(-strength * 0.3f, strength * 0.3f) *
                rate;

            Vector2 newOffset =
                new Vector2(
                    sinOffset + randomX,
                    randomY);

            rectTransform.anchoredPosition +=
                newOffset - previousOffset;

            previousOffset = newOffset;

            yield return null;
        }

        rectTransform.anchoredPosition -= previousOffset;
    }
}
