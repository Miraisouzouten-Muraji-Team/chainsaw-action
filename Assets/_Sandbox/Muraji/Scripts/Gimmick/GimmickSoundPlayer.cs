using System.Collections.Generic;
#if UNITY_EDITOR
using Cysharp.Threading.Tasks;
#endif
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

// ギミックの音をシーン単位でまとめて再生する。
public sealed class GimmickSoundPlayer : MonoBehaviour
{
    private static readonly Dictionary<int, GimmickSoundData> sceneSettings = new();
    private static readonly Dictionary<int, GimmickSoundPlayer> scenePlayers = new();
    private static readonly HashSet<int> warnedScenes = new();
    private static AudioSource stageAmbienceSource;

#if UNITY_EDITOR
    private static readonly HashSet<GimmickSoundData.Event> reportedEvents = new();
#endif
    private AudioSource source;
    private int sceneHandle;

    // ドメインの再読み込みを省略しても再生セッションごとに状態を初期化する。
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetState()
    {
        sceneSettings.Clear();
        scenePlayers.Clear();
        warnedScenes.Clear();
        stageAmbienceSource = null;
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
        SceneManager.activeSceneChanged -= OnActiveSceneChanged;
        SceneManager.activeSceneChanged += OnActiveSceneChanged;
        SceneManager.sceneUnloaded -= ForgetScene;
        SceneManager.sceneUnloaded += ForgetScene;
#if UNITY_EDITOR
        reportedEvents.Clear();
#endif
    }

    // プレイヤーPrefabから参照された設定をシーンに登録する。
    internal static void RegisterForScene(Scene scene, GimmickSoundData data)
    {
        if (!scene.IsValid() || !data) return;
        if (sceneSettings.TryGetValue(scene.handle, out var existing) && existing && existing != data)
        {
            Debug.LogWarning($"[GimmickSE] {scene.name} のプレイヤーに異なる設定が指定されています。先に登録された設定を使用します。", existing);
            return;
        }
        sceneSettings[scene.handle] = data;
        warnedScenes.Remove(scene.handle);
        RefreshStageAmbience(SceneManager.GetActiveScene());
    }

    // シーン内のAwakeが揃った後で、環境音に使うステージと設定を確認する。
    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        RefreshStageAmbience(mode == LoadSceneMode.Single ? scene : SceneManager.GetActiveScene());
    }

    // 加算ロードしたシーンをアクティブにした場合も、環境音を切り替える。
    private static void OnActiveSceneChanged(Scene previous, Scene current)
    {
        RefreshStageAmbience(current);
    }

    // 対象ステージにループ専用音源を一つ置き、重複した登録では再生位置を維持する。
    private static void RefreshStageAmbience(Scene scene)
    {
        if (stageAmbienceSource != null && stageAmbienceSource.gameObject.scene != scene)
            StopStageAmbience();

        if (!scene.isLoaded || scene.name is not ("Stage1" or "Stage2" or "BossStage") ||
            !TryGetData(scene, out var data, warnOnMissing: false))
        {
            StopStageAmbience();
            return;
        }

        var cue = data.StageAmbienceLoop;
        if (cue.Clip == null || cue.Volume <= 0f)
        {
            StopStageAmbience();
            return;
        }

        if (stageAmbienceSource == null)
        {
            stageAmbienceSource = CreateSourceForScene(scene, data.OutputMixerGroup, "Stage Ambience SE");
            stageAmbienceSource.loop = true;
        }

        stageAmbienceSource.volume = cue.Volume;
        stageAmbienceSource.outputAudioMixerGroup = data.OutputMixerGroup;
        if (stageAmbienceSource.clip == cue.Clip) return;

        stageAmbienceSource.Stop();
        stageAmbienceSource.clip = cue.Clip;
        stageAmbienceSource.Play();
    }

    // ステージを離れたら音を止め、シーンに置いた環境音源を片付ける。
    private static void StopStageAmbience()
    {
        if (stageAmbienceSource == null) return;
        stageAmbienceSource.Stop();
        Destroy(stageAmbienceSource.gameObject);
        stageAmbienceSource = null;
    }

    // プレイヤーを破棄しても設定はシーンのアンロードまで保持する。
    private static void ForgetScene(Scene scene)
    {
        sceneSettings.Remove(scene.handle);
        scenePlayers.Remove(scene.handle);
        warnedScenes.Remove(scene.handle);
    }

    // 設定に音源がある場合だけ、対象シーンの共用AudioSourceで鳴らす。
    internal static void Play(GimmickSoundData.Event soundEvent, Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded) return;
        if (!TryGetData(scene, out var data)) return;
        var cue = data.GetCue(soundEvent);
#if UNITY_EDITOR
        // 同じ種類のイベントを連打しても、再生の経路をConsoleに一度だけ表示する。
        if (reportedEvents.Add(soundEvent))
            ReportRoute(soundEvent, cue, data.OutputMixerGroup, data);
#endif
        if (!cue.Clip || cue.Volume <= 0f) return;
        if (!scenePlayers.TryGetValue(scene.handle, out var player) || !player)
        {
            player = CreateForScene(scene, data.OutputMixerGroup);
            scenePlayers[scene.handle] = player;
        }
        player.source.PlayOneShot(cue.Clip, cue.Volume);
    }

    // 対象シーンを優先し、加算ロードでは全プレイヤーが同一設定の場合に共有する。
    internal static bool TryGetData(Scene scene, out GimmickSoundData data, bool warnOnMissing = true)
    {
        if (sceneSettings.TryGetValue(scene.handle, out data) && data) return true;
        data = null;
        foreach (var candidate in sceneSettings.Values)
        {
            if (!candidate) continue;
            if (data && data != candidate)
            {
                data = null;
                break;
            }
            data = candidate;
        }

        if (data) return true;
        if (warnOnMissing && warnedScenes.Add(scene.handle))
            Debug.LogWarning($"[GimmickSE] {scene.name} の設定を取得できません。使用中のプレイヤーのPlayerSoundPlayerでGimmick Sound Dataを確認してください。");
        return false;
    }

    // ギミックの単発音を鳴らすシーン共用の再生元を作る。
    private static GimmickSoundPlayer CreateForScene(Scene scene, AudioMixerGroup group)
    {
        var audioSource = CreateSourceForScene(scene, group, "Gimmick SE");
        var player = audioSource.gameObject.AddComponent<GimmickSoundPlayer>();
        player.sceneHandle = scene.handle;
        player.source = audioSource;
        return player;
    }

    // シーンに所属する2D音源を作る。プレイヤーのフェードから独立させる。
    private static AudioSource CreateSourceForScene(Scene scene, AudioMixerGroup group, string objectName)
    {
        var owner = new GameObject(objectName);
        SceneManager.MoveGameObjectToScene(owner, scene);
        var audioSource = owner.AddComponent<AudioSource>();
        audioSource.playOnAwake = false;
        audioSource.spatialBlend = 0f;
        audioSource.outputAudioMixerGroup = group;
        return audioSource;
    }

#if UNITY_EDITOR
    // Play中の出力先と、聞こえない原因になる設定値を記録する。
    private static void ReportRoute(GimmickSoundData.Event soundEvent, GimmickSoundData.Cue cue, AudioMixerGroup group, GimmickSoundData data)
    {
        string settings = "";
        if (group)
        {
            var mixer = group.audioMixer;
            if (mixer.GetFloat("MasterVolume", out float master))
                settings += $" Master={master:F1}dB";
            if (mixer.GetFloat("SEVolume", out float se))
                settings += $" SE={se:F1}dB";
        }
        string clip = cue.Clip ? cue.Clip.name : "未設定";
        string route = group ? $"{group.audioMixer.name}/{group.name}" : "直接出力";
        Debug.Log($"[GimmickSE] {soundEvent} 音源={clip} 音量={cue.Volume:F2} 出力={route}{settings} ListenerPause={AudioListener.pause} ListenerVolume={AudioListener.volume:F2}", data);
    }

    // ギミックを起動せず、設定されている出力先で音が聞こえるか試す。
    [UnityEditor.MenuItem("Tools/Muraji/SE/ギミックSEを試聴")]
    private static void PreviewConfigured()
    {
        Preview(false);
    }

    // 設定を保存し直さず、同じクリップをミキサーを通さずに試す。
    [UnityEditor.MenuItem("Tools/Muraji/SE/ギミックSEを試聴（直接出力）")]
    private static void PreviewDirect()
    {
        Preview(true);
    }

    // 登録済みの仮音源から一つ選び、実行中だけ使う確認用音源で鳴らす。
    private static void Preview(bool direct)
    {
        if (!UnityEditor.EditorApplication.isPlaying)
        {
            Debug.LogWarning("[GimmickSE] ステージを再生してから試聴してください。");
            return;
        }
        if (!TryGetData(SceneManager.GetActiveScene(), out var data)) return;

        foreach (GimmickSoundData.Event soundEvent in System.Enum.GetValues(typeof(GimmickSoundData.Event)))
        {
            var cue = data.GetCue(soundEvent);
            if (!cue.Clip || cue.Volume <= 0f) continue;

            var group = direct ? null : data.OutputMixerGroup;
            ReportRoute(soundEvent, cue, group, data);
            var owner = new GameObject("Gimmick SE Preview");
            var preview = owner.AddComponent<AudioSource>();
            preview.playOnAwake = false;
            preview.spatialBlend = 0f;
            preview.outputAudioMixerGroup = group;
            preview.clip = cue.Clip;
            preview.volume = cue.Volume;
            preview.Play();
            // ゲーム時間が停止している演出中でも、試聴終了後に再生元を片付ける。
            DisposePreview(preview).Forget();
            return;
        }
        Debug.LogWarning("[GimmickSE] 音量が設定され、試聴できるClipがありません。", data);
    }

    // 試聴用の再生元だけを、シーン切り替えや停止時にも安全に片付ける。
    private static async UniTask DisposePreview(AudioSource preview)
    {
        bool cancelled = await UniTask.Delay(
            System.TimeSpan.FromSeconds(preview.clip.length + 0.25f),
            ignoreTimeScale: true,
            cancellationToken: preview.gameObject.GetCancellationTokenOnDestroy()).SuppressCancellationThrow();
        if (!cancelled && preview) Destroy(preview.gameObject);
    }
#endif

    // シーンのアンロード時に再生元の参照を外す。
    private void OnDestroy()
    {
        if (scenePlayers.TryGetValue(sceneHandle, out var player) && player == this)
            scenePlayers.Remove(sceneHandle);
    }
}
