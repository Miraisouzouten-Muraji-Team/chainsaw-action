
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;

/// <summary>
/// マウスカーソルの表示・非表示を管理するクラス。
/// Cキーで表示状態を切り替える。
/// </summary>
public static class GameplayCursor
{
    // 現在のカーソル表示状態
    private static bool m_isCursorVisible = false;

    // 最初のシーンに表示状態を適用し、入力監視と終了処理を登録する。
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Initialize()
    {
        SceneManager.activeSceneChanged -= OnActiveSceneChanged;
        SceneManager.activeSceneChanged += OnActiveSceneChanged;

        Application.quitting -= RestoreCursorOnQuit;
        Application.quitting += RestoreCursorOnQuit;

        InputSystem.onAfterUpdate -= CheckCursorInput;
        InputSystem.onAfterUpdate += CheckCursorInput;

        // ゲーム開始時はカーソルを非表示にする。
        SetCursorVisible(false);
    }

    // Cキーの入力を監視する。
    private static void CheckCursorInput()
    {
        if (Keyboard.current == null)
            return;

        // Cキーが押された瞬間に表示状態を切り替える。
        if (Keyboard.current.cKey.wasPressedThisFrame)
        {
            SetCursorVisible(!m_isCursorVisible);
        }
    }

    // カーソルの表示状態を変更する。
    private static void SetCursorVisible(bool isVisible)
    {
        m_isCursorVisible = isVisible;

        Cursor.visible = m_isCursorVisible;

        // 表示中はロック解除、非表示中は画面中央にロックする。
        Cursor.lockState = m_isCursorVisible
            ? CursorLockMode.None
            : CursorLockMode.Locked;
    }

    // シーン切り替え時はカーソルの状態を維持する。
    private static void OnActiveSceneChanged(Scene previousScene, Scene nextScene)
    {
        SetCursorVisible(m_isCursorVisible);
    }

    // ゲーム終了時にカーソルを再表示する。
    private static void RestoreCursorOnQuit()
    {
        InputSystem.onAfterUpdate -= CheckCursorInput;
        SceneManager.activeSceneChanged -= OnActiveSceneChanged;
        Application.quitting -= RestoreCursorOnQuit;

        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }
}
