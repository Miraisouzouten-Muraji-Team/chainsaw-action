
using UnityEngine;

/// <summary>
/// ChainsawAcceleratorの速度を取得し、タコメーターの針を制御する。
/// </summary>
public class TachometerController : MonoBehaviour
{
    [Header("針の参照")]
    [Tooltip("針全体を回転させる親オブジェクト")]
    [SerializeField] private RectTransform needlePivot;

    [Header("速度管理")]
    [Tooltip("チェーンソーの速度を管理するコンポーネント")]
    [SerializeField] private ChainsawAccelerator accelerator;

    [Header("回転設定")]
    [Tooltip("速度0のときの針の角度")]
    [SerializeField] private float minAngle = 120f;
    [Tooltip("最大速度のときの針の角度")]
    [SerializeField] private float maxAngle = -120f;

    [Header("振動設定")]
    [Tooltip("針のランダムな振れ幅")]
    [SerializeField] private float vibration = 1f;

    private float lateSpeedRatio = -1f;

    private void Update()
    {
        if (accelerator == null || needlePivot == null)
        {
            return;
        }

        float speedRatio = accelerator.SpeedRatio;

        // 前フレームと速度が同じならランダムに振動させる
        if (Mathf.Approximately(speedRatio, lateSpeedRatio))
        {
            float randomVibration = Random.Range(-vibration, vibration);

            SetSpeedRatio(speedRatio, randomVibration);
        }
        else
        {
            SetSpeedRatio(speedRatio, 0f);
        }

        lateSpeedRatio = speedRatio;
    }

    /// <summary>
    /// 速度の割合に応じて針の角度を更新する。
    /// </summary>
    private void SetSpeedRatio(float speedRatio, float offset)
    {
        float normalizedSpeed = Mathf.Clamp01(speedRatio);
        float angle = Mathf.Lerp(minAngle, maxAngle, normalizedSpeed);

        // 振動分の角度を加算
        angle += offset;

        needlePivot.localRotation = Quaternion.Euler(0f, 0f, angle);
    }
}
