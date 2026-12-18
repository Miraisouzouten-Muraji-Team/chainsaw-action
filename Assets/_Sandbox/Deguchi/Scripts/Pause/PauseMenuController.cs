using Cysharp.Threading.Tasks;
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
    Confirm,
    Loading
}

[RequireComponent(typeof(LoadScene))]
public class PauseMenuController : MonoBehaviour
{
    [Header("Pause UI")]
    [SerializeField]
    private GameObject pauseVisualRoot;

    [SerializeField] private Image pauseDimmer;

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

    private bool OwnsPauseCursor => IsPaused && SceneManager.GetActiveScene() == pausedScene;

    private LoadScene sceneTransition;
    private string pendingSceneName;
    private Color previousDimmerColor;

    private GameObject lastSelectedMainButton;

    private void Awake()
    {
        sceneTransition = GetComponent<LoadScene>();
        sceneTransition.enabled = false;
    }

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
        HidePauseCursor();
        InputSystem.onAfterUpdate += OnPauseCursorInput;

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

        InputSystem.onAfterUpdate -= OnPauseCursorInput;

        if (optionsMenu != null)
        {
            optionsMenu.CloseFromPause();
        }

        pauseVisualRoot.SetActive(false);
        if (State == PauseMenuState.Loading)
        {
            sceneTransition.enabled = false;
            pauseDimmer.color = previousDimmerColor;
        }
        State = PauseMenuState.Closed;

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

    private void OnPauseCursorInput()
    {
        if (!Application.isFocused || !OwnsPauseCursor)
            return;

        CursorLockMode requestedLock = Cursor.lockState;
        bool requestedVisibility = Cursor.visible;
        if (requestedLock == CursorLockMode.None && !requestedVisibility)
            return;

        // ゲーム側のカーソル切り替えは、ポーズ解除時に反映する。
        previousCursorLock = requestedLock;
        previousCursorVisible = requestedVisibility;
        HidePauseCursor();
    }

    private void OnApplicationFocus(bool hasFocus)
    {
        if (hasFocus && OwnsPauseCursor)
            HidePauseCursor();
    }

    private static void HidePauseCursor()
    {
        if (Cursor.lockState != CursorLockMode.None)
            Cursor.lockState = CursorLockMode.None;
        if (Cursor.visible)
            Cursor.visible = false;
    }

    private async UniTask DispatchSceneTransition(string sceneName)
    {
        var cancellationToken = destroyCancellationToken;
        do
        {
            // 表示を1フレーム描画し、次のフレームのUpdateより先にLoadSceneを有効にする。
            await UniTask.NextFrame(PlayerLoopTiming.LastPreUpdate, cancellationToken: cancellationToken);
            if (State != PauseMenuState.Loading)
                return;

            // LoadScene自身がR/T入力で遷移先を上書きするフレームは避ける。
        } while (Keyboard.current is Keyboard keyboard &&
                 (keyboard.rKey.wasPressedThisFrame || keyboard.tKey.wasPressedThisFrame));

        Scene source = gameObject.scene;
        if (sceneName == source.name || sceneName == source.path)
            RestoreRetryBgmAfterLoad(source.path);

        sceneTransition.LoadSceneNext(sceneName);
        sceneTransition.enabled = true;
    }

    private void LateUpdate()
    {
        if (Application.isFocused && OwnsPauseCursor)
            HidePauseCursor();

        // 待機時間0のLoadSceneはUpdateを1回だけ実行する。
        if (sceneTransition.enabled)
            sceneTransition.enabled = false;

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
        if (State == PauseMenuState.Loading)
            return;

        if (IsPaused)
            ClosePauseMenu();
        else
            OpenPauseMenu();
    }

    // ○ボタン用
    public void HandleBackButton()
    {
        if (State == PauseMenuState.Loading)
            return;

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
        if (State == PauseMenuState.Loading)
            return;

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
        if (State != PauseMenuState.Confirm)
            return;

        if (string.IsNullOrWhiteSpace(pendingSceneName) || !Application.CanStreamedLevelBeLoaded(pendingSceneName))
        {
            Debug.LogError($"遷移先シーン '{pendingSceneName}' を読み込めません。", this);
            return;
        }

        // ポーズを維持したまま表示を切り替え、描画後に既存のローダーへ渡す。
        State = PauseMenuState.Loading;
        previousDimmerColor = pauseDimmer.color;
        pauseDimmer.color = Color.black;
        confirmPanel.SetActive(false);
        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(null);
        DispatchSceneTransition(pendingSceneName).Forget();
    }

    private static void RestoreRetryBgmAfterLoad(string sourcePath)
    {
        SceneManager.sceneLoaded += OnSceneLoaded;

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single || scene.name == "LoadScene")
                return;

            SceneManager.sceneLoaded -= OnSceneLoaded;
            BGMManager bgm = BGMManager.instance;
            // 同じ曲の判定で切り替えが省かれた場合は、ロード中のフェードを終了する。
            if (scene.path == sourcePath && bgm != null &&
                bgm.TryGetComponent(out AudioSource audioSource) && audioSource.volume < 1f)
            {
                bgm.ResumeBGM();
            }
        }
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
