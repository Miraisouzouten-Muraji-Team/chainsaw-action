using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
public sealed class PlayerDiggingRumble : MonoBehaviour
{
    [Tooltip("食い込み状態を参照するコンポーネントです。空欄なら、同じオブジェクトとその子から探します。")]
    [SerializeField] private SensorChainsawDigging chainsawDigging;

    [Tooltip("アクセル値を参照するコンポーネントです。空欄なら、プレイヤー本体とその子から探します。見つからない場合は最低の強さで振動します。")]
    [SerializeField] private ChainsawAccelerator chainsawAccelerator;

    [Tooltip("食い込み中に使うゲームパッドの振動設定です。左右のモーターの強さを変更できます。")]
    [SerializeField] private PlayerDiggingRumbleParameter rumbleParameter;

    private SensorPlayerController playerController;
    private Gamepad vibratingGamepad;
    private float appliedLowFrequency;
    private float appliedHighFrequency;
    private bool applicationPaused;

    // プレイヤー本体、食い込み状態、アクセルを取得する。
    private void Awake()
    {
        playerController = GetComponent<SensorPlayerController>();
        if (chainsawDigging == null)
            chainsawDigging = GetComponentInChildren<SensorChainsawDigging>(true);
        if (chainsawAccelerator == null)
            chainsawAccelerator = GetComponentInChildren<ChainsawAccelerator>(true);
    }

    // 食い込み中はアクセル値に応じて振動させ、ポーズ中は物理更新を待たずに止める。
    private void Update()
    {
        if (applicationPaused || !Application.isFocused || Time.timeScale <= 0f ||
            (playerController != null && !playerController.isActiveAndEnabled) ||
            chainsawDigging == null || !chainsawDigging.isActiveAndEnabled || !chainsawDigging.IsDigging ||
            rumbleParameter == null)
        {
            StopRumble();
            return;
        }

        Gamepad gamepad = Gamepad.current;
        float speedRatio = chainsawAccelerator != null ? chainsawAccelerator.SpeedRatio : 0f;
        rumbleParameter.GetMotorSpeeds(speedRatio, out float lowFrequency, out float highFrequency);
        if (gamepad == null || !gamepad.added || !gamepad.enabled ||
            (lowFrequency == 0f && highFrequency == 0f))
        {
            StopRumble();
            return;
        }

        // パッドを切り替えるときは、先に振動を開始した方を停止する。
        if (vibratingGamepad != gamepad)
            StopRumble();
        else if (appliedLowFrequency == lowFrequency && appliedHighFrequency == highFrequency)
            return;

        gamepad.SetMotorSpeeds(lowFrequency, highFrequency);
        vibratingGamepad = gamepad;
        appliedLowFrequency = lowFrequency;
        appliedHighFrequency = highFrequency;
    }

    // ゲーム画面からフォーカスが外れた瞬間に停止する。
    private void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus)
            StopRumble();
    }

    // アプリの中断中は再開通知が来るまで停止する。
    private void OnApplicationPause(bool isPaused)
    {
        applicationPaused = isPaused;
        if (isPaused)
            StopRumble();
    }

    // 無効化やシーン退出で振動を残さない。
    private void OnDisable()
    {
        StopRumble();
    }

    // このコンポーネントが振動させたパッドだけを停止する。
    private void StopRumble()
    {
        if (vibratingGamepad == null)
            return;

        Gamepad gamepad = vibratingGamepad;
        vibratingGamepad = null;
        if (gamepad.added)
            gamepad.ResetHaptics();
    }
}
