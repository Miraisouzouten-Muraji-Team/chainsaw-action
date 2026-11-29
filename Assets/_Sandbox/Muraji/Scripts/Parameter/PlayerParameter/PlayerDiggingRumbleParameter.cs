using UnityEngine;

[CreateAssetMenu(fileName = "PlayerDiggingRumbleParameter", menuName = "Muraji/Player/食い込み振動の設定")]
public sealed class PlayerDiggingRumbleParameter : ScriptableObject
{
    [Header("アクセル値が5のとき")]
    [Tooltip("アクセル値が5のときの低周波モーターの強さです。0で停止、1で最大です。")]
    [SerializeField, Range(0f, 1f)] private float lowFrequency = 0.2f;

    [Tooltip("アクセル値が5のときの高周波モーターの強さです。0で停止、1で最大です。")]
    [SerializeField, Range(0f, 1f)] private float highFrequency = 0.35f;

    [Header("アクセル値が上限のとき")]
    [Tooltip("アクセル値が上限に達したときの低周波モーターの強さです。アクセル値0のときの強さ以上に設定してください。")]
    [SerializeField, Range(0f, 1f)] private float maximumLowFrequency = 0.7f;

    [Tooltip("アクセル値が上限に達したときの高周波モーターの強さです。アクセル値0のときの強さ以上に設定してください。")]
    [SerializeField, Range(0f, 1f)] private float maximumHighFrequency = 0.85f;

    public float LowFrequency => Mathf.Clamp01(lowFrequency);
    public float HighFrequency => Mathf.Clamp01(highFrequency);

    // 現在のアクセル割合に応じて、両モーターの強さを最低値と最高値の間で変える。
    public void GetMotorSpeeds(float speedRatio, out float lowMotorSpeed, out float highMotorSpeed)
    {
        float minimumLow = LowFrequency;
        float minimumHigh = HighFrequency;
        lowMotorSpeed = Mathf.Lerp(minimumLow, Mathf.Clamp(maximumLowFrequency, minimumLow, 1f), speedRatio);
        highMotorSpeed = Mathf.Lerp(minimumHigh, Mathf.Clamp(maximumHighFrequency, minimumHigh, 1f), speedRatio);
    }
}
