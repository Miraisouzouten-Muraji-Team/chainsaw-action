using UnityEngine;

/// <summary>
/// カメラを一定速度で前進させる。
/// </summary>
public class CameraForwardController : MonoBehaviour
{
    [Header("移動設定")]
    [Tooltip("カメラが前進する速度です。単位はUnityのワールド単位/秒です。")]
    [SerializeField, Min(0f)]
    private float moveSpeed = 10f;

    private bool isMoving;

    private void Update()
    {
        if (!isMoving)
            return;

        // カメラの向いている方向へ一定速度で移動する。
        transform.position +=
            transform.forward * moveSpeed * Time.deltaTime;
    }

    /// <summary>
    /// カメラの前進を開始する。
    /// </summary>
    public void StartMovingForward()
    {
        if (isMoving)
            return;

        isMoving = true;
    }
}
