using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// ステージ進行状況をテストするための操作を提供する。
/// </summary>
public class StageProgressTestTool : MonoBehaviour
{
    [Header("参照")]
    [SerializeField]
    private StageSelectController stageSelectController;

    private void Update()
    {
        // キーボードのLキーが押された瞬間を検知する。
        if (Keyboard.current != null &&
            Keyboard.current.lKey.wasPressedThisFrame)
        {
            ToggleProgress();
        }
    }

    /// <summary>
    /// ロック状態に応じて全開放または進行状況の初期化を行う。
    /// </summary>
    private void ToggleProgress()
    {
        if (!Application.isPlaying)
            return;

        if (stageSelectController == null)
        {
            Debug.LogError("StageSelectControllerが設定されていません。");
            return;
        }

        // StageDatabaseからシーン名を取得する。
        string[] sceneNames = stageSelectController.GetStageSceneNames();

        if (sceneNames == null || sceneNames.Length == 0)
            return;

        bool hasLockedArea = false;

        // 1つでもロックされているエリアがあるか確認する。
        for (int i = 0; i < sceneNames.Length; i++)
        {
            if (!StageProgressManager.IsAreaUnlocked(i, sceneNames))
            {
                hasLockedArea = true;
                break;
            }
        }

        if (hasLockedArea)
        {
            StageProgressManager.SetTestUnlockAll(true);
            Debug.Log("テスト：すべてのエリアを開放しました。");
        }
        else
        {
            StageProgressManager.ResetProgress();
            Debug.Log("テスト：進行状況を初期化しました。");
        }

        RefreshDisplay();
    }

    /// <summary>
    /// テスト用にすべてのエリアを開放する。
    /// </summary>
    [ContextMenu("テスト/すべてのエリアを開放")]
    private void TestUnlockAll()
    {
        if (!Application.isPlaying)
            return;

        StageProgressManager.SetTestUnlockAll(true);
        RefreshDisplay();

        Debug.Log("テスト：すべてのエリアを開放しました。");
    }

    /// <summary>
    /// 保存された進行状況を初期状態に戻す。
    /// </summary>
    [ContextMenu("テスト/進行状況を初期化（全エリアをロック）")]
    private void TestResetProgress()
    {
        if (!Application.isPlaying)
            return;

        StageProgressManager.ResetProgress();
        RefreshDisplay();

        Debug.Log("テスト：進行状況を初期化しました。");
    }

    private void RefreshDisplay()
    {
        if (stageSelectController != null)
            stageSelectController.RefreshProgressDisplay();
    }
}
