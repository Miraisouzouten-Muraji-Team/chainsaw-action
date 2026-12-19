using UnityEngine;
using UnityEngine.InputSystem;

public class PlayerInputHandler : MonoBehaviour
{
    private PlayerInputSystem inputSystem;
    private PlayerCamera stageArrivalCamera;
    private CameraSpawnController stageArrivalController;
    private bool stageArrivalInputLocked;

    public InputActionAsset SharedInputActions => inputSystem?.asset;

    // 到着演出中だけチュートリアル等の表示を保留するため、既存の入力ロックを公開する。
    internal bool IsStageArrivalInputLocked => stageArrivalInputLocked;

    public float MoveInput { get; private set; }
    public bool JumpInput { get; private set; }
    public bool AttackInput { get; private set; }
    public bool SlashInput { get; private set; }
    public bool WedgieInput { get; private set; }

    public bool WedgieHeld =>
        inputSystem != null && inputSystem.Player.Wedgie.IsPressed();

    private void Awake()
    {
        inputSystem = new PlayerInputSystem();

        inputSystem.Player.Move.performed += ctx =>
            MoveInput = ctx.ReadValue<float>();

        inputSystem.Player.Move.canceled += ctx =>
            MoveInput = 0f;

        inputSystem.Player.Jump.performed += ctx =>
            JumpInput = true;

        inputSystem.Player.Attack.performed += ctx =>
            AttackInput = true;

        inputSystem.Player.Slash.performed += ctx =>
            SlashInput = true;

        inputSystem.Player.Wedgie.performed += ctx =>
            WedgieInput = true;
    }

    private void OnEnable()
    {
        // ポーズなどから先に戻っても、到着演出中は補助操作だけを有効にする。
        if (stageArrivalInputLocked)
            inputSystem.Tutorial.Enable();
        else
            inputSystem.Enable();
    }

    private void OnDisable()
    {
        // チュートリアルの操作はプレイヤー操作の停止中も受け付ける。
        DisablePlayerActions();
    }

    // 到着演出が中断された場合も、対象がなくなったら入力を解放する。
    private void Update()
    {
        if (stageArrivalInputLocked &&
            (stageArrivalCamera == null || !stageArrivalCamera.gameObject.activeInHierarchy ||
             stageArrivalController == null || !stageArrivalController.isActiveAndEnabled))
            EndStageArrivalInputLock();
    }

    // カメラ演出中はPlayerマップだけを停止し、既に入った操作も破棄する。
    internal void LockStageArrivalInput(PlayerCamera camera, CameraSpawnController controller)
    {
        stageArrivalCamera = camera;
        stageArrivalController = controller;
        stageArrivalInputLocked = true;
        DisablePlayerActions();
    }

    // 同じカメラが通常の追従へ戻ったときに入力を解放する。
    internal void ReleaseStageArrivalInput(PlayerCamera camera)
    {
        if (stageArrivalInputLocked && stageArrivalCamera == camera)
            EndStageArrivalInputLock();
    }

    // ポーズやチュートリアルで無効化されていたら、そちらが有効に戻すまで待つ。
    private void EndStageArrivalInputLock()
    {
        stageArrivalCamera = null;
        stageArrivalController = null;
        stageArrivalInputLocked = false;
        MoveInput = 0f;
        ResetInput();
        if (isActiveAndEnabled) inputSystem.Player.Enable();
    }

    // 入力マップを止めてから、前の更新に残った移動と押下を消す。
    private void DisablePlayerActions()
    {
        inputSystem.Player.Disable();
        MoveInput = 0f;
        ResetInput();
    }

    private void OnDestroy()
    {
        inputSystem?.Dispose();
    }

    public void ResetInput()
    {
        JumpInput = false;
        AttackInput = false;
        SlashInput = false;
        WedgieInput = false;

        // 長押し状態はIsPressedで取得するので、
        // ここではリセットしない。
    }
}
