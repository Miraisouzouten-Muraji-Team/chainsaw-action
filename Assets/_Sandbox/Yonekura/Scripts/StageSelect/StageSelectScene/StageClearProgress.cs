using UnityEngine;

/// <summary>
/// ゴール到達時にステージのクリア状況を保存する。
/// </summary>
public class StageClearProgress : MonoBehaviour
{
    private bool isSaved;

    private void OnTriggerEnter(Collider other)
    {
        if (isSaved)
            return;

        if (!other.CompareTag("Player"))
            return;

        // 現在のシーン名をクリア済みとして保存する。
        string sceneName = gameObject.scene.name;
        StageProgressManager.MarkAreaCleared(sceneName);

        isSaved = true;

        Debug.Log($"エリアをクリアしました：{sceneName}");
    }
}
