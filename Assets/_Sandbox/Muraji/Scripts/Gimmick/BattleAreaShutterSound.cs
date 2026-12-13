using UnityEngine;
using UnityEngine.SceneManagement;

// 扉本体が上下に動き始めたときに開閉音を鳴らす。
[DisallowMultipleComponent]
[RequireComponent(typeof(ShutterDoorGimmick))]
public sealed class BattleAreaShutterSound : MonoBehaviour
{
    private const float MOVE_THRESHOLD = 0.0005f;
    private const string SHUTTER_NAME = "ShutterObj";
    private const string OPEN_GATE_NAME = "Open_ShutterGate";
    private const string CLOSE_GATE_NAME = "Close_ShutterGate";

    [Tooltip("上下するシャッター本体です。未指定の場合は直下のShutterObjを探します。")]
    [SerializeField] private Transform movingShutter;

    private float initialHeight;

    // 既存バトルエリアの扉を読み込み時に登録する。
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void RegisterSceneCallback()
    {
        SceneManager.sceneLoaded -= InstallInScene;
        SceneManager.sceneLoaded += InstallInScene;
    }

    // 既存Prefabの2種類の扉に監視を追加する。
    private static void InstallInScene(Scene scene, LoadSceneMode mode)
    {
        foreach (var root in scene.GetRootGameObjects())
        {
            foreach (var door in root.GetComponentsInChildren<ShutterDoorGimmick>(true))
            {
                if ((door.name != OPEN_GATE_NAME && door.name != CLOSE_GATE_NAME) ||
                    door.GetComponent<BattleAreaShutterSound>() != null ||
                    door.transform.Find(SHUTTER_NAME) == null)
                    continue;

                door.gameObject.AddComponent<BattleAreaShutterSound>();
            }
        }
    }

    // 扉演出が始まる前の高さを記録する。
    private void Awake()
    {
        if (!movingShutter) movingShutter = transform.Find(SHUTTER_NAME);
        if (movingShutter)
            initialHeight = movingShutter.localPosition.y;
        else
            enabled = false;
    }

    // 横揺れを除き、上下動が始まったフレームに一度だけ鳴らす。
    private void LateUpdate()
    {
        if (!movingShutter)
        {
            enabled = false;
            return;
        }

        float heightChange = movingShutter.localPosition.y - initialHeight;
        if (Mathf.Abs(heightChange) < MOVE_THRESHOLD) return;

        var soundEvent = heightChange > 0f ? GimmickSoundData.Event.DoorOpen : GimmickSoundData.Event.DoorClose;
        GimmickSoundPlayer.Play(soundEvent, gameObject.scene);
        // 現行の扉は1つの扉オブジェクトにつき一度だけ作動する。
        enabled = false;
    }
}
