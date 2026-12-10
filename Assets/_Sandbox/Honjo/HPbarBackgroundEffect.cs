using UnityEngine;
using UnityEngine.UI;

public class HPbarBackgroundEffect : MonoBehaviour
{
    [SerializeField] private Image timerBar;
    [SerializeField] private Image targetImage; // Inspectorで割り当てるか、AwakeでGetComponentする

    // 文字列より高速でタイポを防げるプロパティID
    private static readonly int RegenAmountId = Shader.PropertyToID("_RegenAmount");
    private Material _runtimeMaterial;

    [SerializeField][Min(0.01f)] private float durationToFull = 1.0f; // n秒かけて 0 → 1
    [SerializeField][Min(0.01f)] private float durationToZero = 0.5f; // M秒かけて 1 → 0
    private float _currentRegenAmount;

    private void Awake()
    {
        if (targetImage == null)
        {
            targetImage = GetComponent<Image>();
        }

        if (targetImage != null)
        {
            // 共有マテリアルを直接汚さないよう、インスタンス化された material を保持
            _runtimeMaterial = targetImage.material;
        }
    }

    private void Start()
    {
        // 標準では値を0にしてエフェクトを消す
        _currentRegenAmount = 0f;
        SetRegenAmount(_currentRegenAmount);
    }

    void Update()
    {
        if (timerBar == null) return;

        // 浮動小数の誤差を考慮して 1f 付近も満タン扱いにする
        if (Mathf.Approximately(timerBar.fillAmount, 1f))
        {
            // M秒かけて 0 → 1 にする
            _currentRegenAmount = Mathf.MoveTowards(
                _currentRegenAmount,
                1f,
                Time.deltaTime / durationToFull
            );
            SetRegenAmount(_currentRegenAmount);
            return;
        }

        // n秒かけて 1 → 0 にする（1秒あたりの増加量は 1f / durationToFull）
        _currentRegenAmount = Mathf.MoveTowards(
            _currentRegenAmount,
            0f,
            Time.deltaTime / durationToZero
        );

        SetRegenAmount(_currentRegenAmount);
    }

    public void SetRegenAmount(float value)
    {
        if (_runtimeMaterial == null) return;
        _runtimeMaterial.SetFloat(RegenAmountId, Mathf.Clamp01(value));
    }
}
