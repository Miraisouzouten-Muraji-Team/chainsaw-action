using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public enum PauseMenuState
{
    Closed,
    Main,
    Settings,
    Confirm
}

public class PauseMenuController : MonoBehaviour
{
    [Header("Pause UI")]
    [SerializeField]
    private GameObject pauseVisualRoot;

    [SerializeField] private GameObject gameServicesPrefab;

    [SerializeField]
    private GameObject commandPanel;

    [SerializeField]
    private GameObject confirmPanel;

    [Header("Confirmation")]
    [SerializeField]
    private TMP_Text confirmMessageText;

    [SerializeField]
    private Button yesButton;

    [SerializeField]
    private Button noButton;

    [Header("Main Menu Buttons")]
    [SerializeField]
    private Button retryButton;

    [SerializeField]
    private Button settingsButton;

    [SerializeField]
    private Button selectButton;

    [SerializeField]
    private Button titleButton;

    [SerializeField]
    private Button closeButton;

    [Header("Options Menu")]
    [SerializeField]
    private OptionsMenuController optionsMenu;

    [Header("Player")]
    [SerializeField] private PlayerInputHandler playerInput;
    [SerializeField] private PlayerHealth playerHealth;
    [SerializeField] private PlayerRespawn playerRespawn;

    private PauseManager pauseOwner;
    private Scene pausedScene;
    private CursorLockMode previousCursorLock;
    private bool previousCursorVisible;
    private bool restorePlayerInput;
    private int resumeInputAfterFrame;

    [Header("Scene Destinations")]
    [SerializeField]
    private string retrySceneName;

    [SerializeField]
    private string selectSceneName;

    [SerializeField]
    private string titleSceneName;

    public PauseMenuState State { get; private set; }
        = PauseMenuState.Closed;

    public bool IsPaused =>
        State != PauseMenuState.Closed;

    private string pendingSceneName;

    private GameObject lastSelectedMainButton;

    private void Start()
    {
        pauseVisualRoot.SetActive(false);
        confirmPanel.SetActive(false);

        // ステージを直接開始した場合は、タイトルと同じサービスを起動する。
        if (PauseManager.Instance == null && gameServicesPrefab != null)
            Instantiate(gameServicesPrefab);
    }

    // -------------------------
    // ポーズ画面
    // -------------------------

    public void OpenPauseMenu()
    {
        PauseManager manager = PauseManager.Instance;
        if (!isActiveAndEnabled || IsPaused || manager == null || manager.IsPaused ||
            Time.timeScale <= 0f || GameplaySequenceLock.IsSequenceLocked ||
            (playerInput != null && !playerInput.isActiveAndEnabled) ||
            (playerHealth != null && playerHealth.IsDead) ||
            (playerRespawn != null && playerRespawn.IsRespawning))
        {
            return;
        }

        pauseOwner = manager;
        pauseOwner.RequestPause(this);

        restorePlayerInput = playerInput != null && playerInput.enabled;
        if (restorePlayerInput)
        {
            playerInput.enabled = false;
        }

        pausedScene = SceneManager.GetActiveScene();
        previousCursorLock = Cursor.lockState;
        previousCursorVisible = Cursor.visible;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        if (EventSystem.current == null)
        {
            var eventSystem = new GameObject("Pause Menu EventSystem");
            eventSystem.transform.SetParent(transform, false);
            eventSystem.AddComponent<EventSystem>();
            eventSystem.AddComponent<InputSystemUIInputModule>();
        }

        State = PauseMenuState.Main;
        pauseVisualRoot.SetActive(true);
        commandPanel.SetActive(true);
        confirmPanel.SetActive(false);

        Button firstButton = retryButton.isActiveAndEnabled && retryButton.IsInteractable()
            ? retryButton
            : settingsButton;
        Select(firstButton.gameObject);
    }

    public void ClosePauseMenu()
    {
        if (!IsPaused)
            return;

        if (optionsMenu != null)
        {
            optionsMenu.CloseFromPause();
        }

        State = PauseMenuState.Closed;
        pauseVisualRoot.SetActive(false);

        if (pauseOwner != null)
        {
            pauseOwner.ReleasePause(this);
        }
        pauseOwner = null;

        if (SceneManager.GetActiveScene() == pausedScene)
        {
            Cursor.lockState = previousCursorLock;
            Cursor.visible = previousCursorVisible;
        }

        // A UI submit or back press can also be bound to Jump.
        resumeInputAfterFrame = Time.frameCount;
    }

    private void LateUpdate()
    {
        if (IsPaused || !restorePlayerInput || Time.frameCount <= resumeInputAfterFrame ||
            Keyboard.current?.spaceKey.isPressed == true)
        {
            return;
        }

        foreach (Gamepad gamepad in Gamepad.all)
        {
            if (gamepad.buttonSouth.isPressed || gamepad.buttonEast.isPressed)
                return;
        }

        RestorePlayerInput();
    }

    private void RestorePlayerInput()
    {
        if (!restorePlayerInput)
            return;

        restorePlayerInput = false;
        if (playerInput != null)
        {
            playerInput.ResetInput();
            playerInput.enabled = true;
        }
    }

    public void HandleMenuButton()
    {
        if (IsPaused)
            ClosePauseMenu();
        else
            OpenPauseMenu();
    }

    // ○ボタン用
    public void HandleBackButton()
    {
        switch (State)
        {
            case PauseMenuState.Main:
                ClosePauseMenu();
                break;

            case PauseMenuState.Settings:
                ReturnFromSettings();
                break;

            case PauseMenuState.Confirm:
                CancelConfirmation();
                break;
        }
    }

    // -------------------------
    // 設定
    // -------------------------

    public void OpenSettings()
    {
        Debug.Log(
            $"設定ボタン押下 State={State}"
        );

        if (State != PauseMenuState.Main)
        {
            Debug.LogWarning(
                "StateがMainではないので設定画面を開けません"
            );

            return;
        }

        Debug.Log("設定画面を開きます");

        lastSelectedMainButton =
            settingsButton.gameObject;

        commandPanel.SetActive(false);
        pauseVisualRoot.SetActive(false);

        State = PauseMenuState.Settings;

        optionsMenu.OpenFromPause();
    }

    public void ReturnFromSettings()
    {
        if (State != PauseMenuState.Settings)
            return;

        optionsMenu.CloseFromPause();

        State = PauseMenuState.Main;

        pauseVisualRoot.SetActive(true);
        commandPanel.SetActive(true);
        confirmPanel.SetActive(false);

        Select(settingsButton.gameObject);
    }

    // -------------------------
    // リトライ
    // -------------------------

    public void OnRetryPressed()
    {
        OpenConfirmation(
            string.IsNullOrWhiteSpace(retrySceneName) ? gameObject.scene.name : retrySceneName,
            "本当にリトライしますか？",
            retryButton.gameObject
        );
    }

    // -------------------------
    // セレクト
    // -------------------------

    public void OnSelectPressed()
    {
        OpenConfirmation(
            selectSceneName,
            "セレクト画面に戻りますか？",
            selectButton.gameObject
        );
    }

    // -------------------------
    // タイトル
    // -------------------------

    public void OnTitlePressed()
    {
        OpenConfirmation(
            titleSceneName,
            "タイトル画面に戻りますか？",
            titleButton.gameObject
        );
    }

    // -------------------------
    // とじる
    // -------------------------

    public void OnClosePressed()
    {
        ClosePauseMenu();
    }

    // -------------------------
    // 確認画面
    // -------------------------

    private void OpenConfirmation(
        string sceneName,
        string message,
        GameObject returnButton)
    {
        pendingSceneName = sceneName;

        lastSelectedMainButton =
            returnButton;

        State = PauseMenuState.Confirm;

        commandPanel.SetActive(false);
        confirmPanel.SetActive(true);

        confirmMessageText.text = message;

        // ★ 最初は「いいえ」を選択
        Select(noButton.gameObject);
    }

    public void ConfirmYes()
    {
        if (string.IsNullOrWhiteSpace(
                pendingSceneName))
        {
            Debug.LogError(
                "遷移先のScene名が設定されていません。"
            );

            return;
        }

        if (!Application.CanStreamedLevelBeLoaded(
                pendingSceneName))
        {
            Debug.LogError(
                $"Scene '{pendingSceneName}' を読み込めません。" +
                "Build Settings / Build Profile に追加されているか確認してください。"
            );

            return;
        }

        ClosePauseMenu();

        SceneManager.LoadScene(
            pendingSceneName
        );
    }

    public void CancelConfirmation()
    {
        if (State != PauseMenuState.Confirm)
            return;

        State = PauseMenuState.Main;

        confirmPanel.SetActive(false);
        commandPanel.SetActive(true);

        if (lastSelectedMainButton != null)
        {
            Select(lastSelectedMainButton);
        }
    }

    private void Select(GameObject target)
    {
        if (EventSystem.current == null ||
            target == null)
        {
            return;
        }

        EventSystem.current
            .SetSelectedGameObject(null);

        EventSystem.current
            .SetSelectedGameObject(target);
    }

    private void OnDisable()
    {
        ClosePauseMenu();
        RestorePlayerInput();
    }
}
