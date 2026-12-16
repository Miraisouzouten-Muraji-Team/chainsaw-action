
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.Events;
using Cysharp.Threading.Tasks;
using R3;

/// <summary>
/// ボタンの設定に応じて、シーン遷移またはゲーム終了確認を行う。
/// </summary>
public class ChangeSceneButton : MonoBehaviour
{
    /// <summary>
    /// ボタンを押したときの動作。
    /// </summary>
    public enum ButtonAction
    {
        ChangeScene,
        QuitGame
    }

    [Header("ボタン設定")]
    [Tooltip("ボタンを押したときの処理設定。")]
    [SerializeField] private ButtonAction action;

    [Header("シーン遷移設定")]
    [Tooltip("遷移先のシーン名を設定してください。")]
    [SerializeField] private string targetSceneName;

    [Tooltip("シーン遷移時に使用するTransitionManagerを設定してください。")]
    [SerializeField] private TransitionManager transitionManager;

    [Tooltip("シーン遷移時に使用するトランジションを設定してください。")]
    [SerializeField] private TransitionManager.TransitionType transitionType;

    [Header("終了確認パネル設定")]
    [Space(-8)]
    [Header("(ボタン設定がシーン遷移の場合は設定不要)")]
    [Tooltip("終了確認パネルを開くボタンを設定してください。")]
    [SerializeField] private Button closeButton;

    [Tooltip("ゲーム終了時に表示する確認パネルを設定してください。")]
    [SerializeField] private GameObject confirmPanel;

    [Tooltip("終了確認パネルの「いいえ」ボタンを設定してください。")]
    [SerializeField] private Button noButton;

    [Tooltip("終了確認パネルの「はい」ボタンを設定してください。")]
    [SerializeField] private Button yesButton;

    [Header("イベント設定")]
    [Tooltip("メインボタンが押されたときに実行するイベント。")]
    [SerializeField] private UnityEvent onButtonPressed;

    [Tooltip("「いいえ」ボタンが押されたときに実行するイベント。")]
    [SerializeField] private UnityEvent onNoButtonPressed;

    [Tooltip("「はい」ボタンが押されたときに実行するイベント。")]
    [SerializeField] private UnityEvent onYesButtonPressed;

    // ボタン
    private Button button;

    // 初期化
    private void Awake()
    {
        button = GetComponent<Button>();
    }

    private void Start()
    {
        // メインボタンのクリックイベント
        button
            .OnClickAsObservable()
            .Subscribe(_ => ChangeScene())
            .AddTo(this);

        // 「いいえ」ボタンが押された時の処理
        if (noButton != null)
        {
            noButton
                .OnClickAsObservable()
                .Subscribe(_ => NoButton().Forget())
                .AddTo(this);
        }

        // 「はい」ボタンが押された時の処理
        if (yesButton != null)
        {
            yesButton
                .OnClickAsObservable()
                .Subscribe(_ => QuitGame())
                .AddTo(this);
        }
    }

    // メインボタンが押されたときの処理
    private void ChangeScene()
    {
        // ボタン押下イベントを実行
        onButtonPressed?.Invoke();

        // シーン変更の場合
        if (action == ButtonAction.ChangeScene)
        {
            ChangeToScene();
        }
        // ゲーム終了の場合
        else if (action == ButtonAction.QuitGame)
        {
            OpenConfirmPanel().Forget();
        }
    }

    // シーン切り替え
    private void ChangeToScene()
    {
        if (string.IsNullOrEmpty(targetSceneName))
        {
            Debug.LogError("遷移先のシーンが設定されていません！");
            return;
        }

        if (transitionManager == null)
        {
            Debug.LogError("TransitionManagerが設定されていません！");
            return;
        }

        transitionManager.TransitionToScene(
            targetSceneName,
            transitionType
        );
    }

    // 終了確認パネルを開く
    private async UniTask OpenConfirmPanel()
    {
        if (confirmPanel == null)
        {
            Debug.LogError("ConfirmPanelが設定されていません！");
            return;
        }

        if (noButton == null)
        {
            Debug.LogError("NoButtonが設定されていません！");
            return;
        }

        confirmPanel.SetActive(true);

        await UniTask.Yield();

        // 「いいえ」を選択状態にする
        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(noButton.gameObject);
        }
    }

    // 「いいえ」を押したとき
    private async UniTask NoButton()
    {
        // ボタン押下イベントを実行
        onNoButtonPressed?.Invoke();

        if (confirmPanel == null)
            return;

        confirmPanel.SetActive(false);

        await UniTask.Yield();

        // 「閉じる」を選択状態にする
        if (closeButton != null && EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(closeButton.gameObject);
        }
    }

    // 「はい」を押したとき
    public void QuitGame()
    {
        // ボタン押下イベントを実行
        onYesButtonPressed?.Invoke();

        Debug.Log("ゲームを終了します");

#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }
}
