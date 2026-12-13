#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

// 扉が閉まる前後の再生状態を確認するための診断。
public static class BattleSEProbe
{
    private const int HISTORY_CAPACITY = 256;
    private const double HISTORY_SECONDS = 0.65d;
    private const double AFTER_SECONDS = 1.35d;
    private const BindingFlags INSTANCE_FIELDS = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly FieldInfo GAIN_FIELD = typeof(PlayerSoundPlayer).GetField("transitionGain", INSTANCE_FIELDS);
    private static readonly FieldInfo VOLUMES_FIELD = typeof(PlayerSoundPlayer).GetField("sourceVolumes", INSTANCE_FIELDS);
    private static readonly List<PlayerHasJoinedCondition> entries = new();
    private static readonly Queue<Sample> history = new(HISTORY_CAPACITY);
    private static readonly List<Sample> captured = new();
    private static readonly float[] output = new float[256];
    private static readonly Dictionary<int, SourceState> previous = new();
    private static readonly HashSet<AudioSource> playerSources = new();
    private static PlayerSoundPlayer[] players;
    private static double startedAt, armedAt;
    private static int frame;
    private static bool recording, locked;
    private static string trigger;

    private struct SourceState
    {
        public string description;
        public AudioClip clip;
        public float volume;
        public bool muted;
    }

    private sealed class Sample
    {
        public double time;
        public int frame;
        public string audioState;
        public string playerState;
        public string listener;
        public bool locked;
        public float masterRms;
        public readonly Dictionary<int, SourceState> playing = new();
    }

    // 再生中に監視を有効にし、進入前の履歴を保持する。
    [MenuItem("Tools/Muraji/SE/バトル進入を1回診断")]
    private static void Arm()
    {
        Stop();
        if (!EditorApplication.isPlaying)
        {
            Debug.LogWarning("[BattleSE] ステージを再生してから診断してください。");
            return;
        }

        players = Object.FindObjectsByType<PlayerSoundPlayer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var entry in Object.FindObjectsByType<PlayerHasJoinedCondition>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            var parent = entry.transform.parent;
            if (entry.IsCompleted || parent == null || parent.GetComponentInChildren<BattleAreaEnemiesCondition>(true) == null)
                continue;
            entries.Add(entry);
            entry.Completed += OnEntry;
        }

        armedAt = Time.realtimeSinceStartupAsDouble;
        frame = -1;
        locked = GameplaySequenceLock.IsSequenceLocked;
        EditorApplication.update += Observe;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
        Debug.Log("[BattleSE] 進入前から記録しています。症状が出る入り方でバトルエリアに進んでください。");
    }

    // 扉を作動させる進入通知を基準時刻として記録する。
    private static void OnEntry(GimmickConditionBase entry)
    {
        Begin("進入通知 " + entry.gameObject.scene.name + "/" + entry.name);
    }

    // 通知が届かない扉では、操作ロックが入った瞬間を基準にする。
    private static void Begin(string reason)
    {
        if (recording) return;
        startedAt = Time.realtimeSinceStartupAsDouble;
        trigger = reason;
        recording = true;
        foreach (var sample in history)
            if (sample.time >= startedAt - HISTORY_SECONDS)
                captured.Add(sample);
        history.Clear();
    }

    // 各フレームの再生状態を保存し、進入後の記録が揃ったら結果を表示する。
    private static void Observe()
    {
        if (!EditorApplication.isPlaying) { Stop(); return; }
        if (EditorApplication.isPaused || frame == Time.frameCount) return;
        frame = Time.frameCount;
        double now = Time.realtimeSinceStartupAsDouble;
        bool nextLock = GameplaySequenceLock.IsSequenceLocked;
        if (!recording && !locked && nextLock) Begin("操作ロック開始");
        locked = nextLock;
        var sample = Capture(now);
        if (recording)
        {
            captured.Add(sample);
            if (now - startedAt >= AFTER_SECONDS) Report();
            return;
        }

        while (history.Count > 0 && (history.Count >= HISTORY_CAPACITY || now - history.Peek().time > HISTORY_SECONDS))
            history.Dequeue();
        history.Enqueue(sample);
        if (now - armedAt < 60d) return;
        Debug.Log("[BattleSE] 60秒間進入を検出しなかったため監視を終了しました。");
        Stop();
    }

    // 音量設定値とAudioListener出力の短いサンプルを同時に記録する。
    private static Sample Capture(double now)
    {
        var sample = new Sample { time = now, frame = frame, locked = locked, masterRms = -1f };
        var state = new StringBuilder();
        playerSources.Clear();
        foreach (var player in players)
        {
            if (!player) continue;
            var gain = GAIN_FIELD?.GetValue(player) is float value ? value.ToString("F3") : "未取得";
            state.Append($"{player.name} 有効={player.isActiveAndEnabled} gain={gain}　");
            if (VOLUMES_FIELD?.GetValue(player) is Dictionary<AudioSource, float> volumes)
                foreach (var source in volumes.Keys)
                    if (source) playerSources.Add(source);
        }
        sample.playerState = state.ToString();
        sample.audioState = $"lock={locked} timeScale={Time.timeScale:F2} listenerPause={AudioListener.pause} listenerVolume={AudioListener.volume:F3}";
        foreach (var source in Object.FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
        {
            if (!source.isPlaying) continue;
            string group = source.outputAudioMixerGroup ? source.outputAudioMixerGroup.name : "直接出力";
            string scope = playerSources.Contains(source) ? "プレイヤーSE" : "対象外";
            string clip = source.clip ? source.clip.name : "単発（クリップ名未取得）";
            sample.playing.Add(source.GetInstanceID(), new SourceState
            {
                clip = source.clip,
                volume = source.volume,
                muted = source.mute,
                description = $"{scope} {source.gameObject.scene.name}/{source.name} / {clip} 量={source.volume:F3} mute={source.mute} group={group}"
            });
        }

        AudioListener listener = null;
        foreach (var item in Object.FindObjectsByType<AudioListener>(FindObjectsSortMode.None))
        {
            if (!item.isActiveAndEnabled) continue;
            listener = item;
            break;
        }
        sample.listener = listener ? listener.name : "有効なListener未取得";
        if (listener)
        {
            AudioListener.GetOutputData(output, 0);
            double sum = 0d;
            foreach (float value in output) sum += value * value;
            sample.masterRms = (float)Math.Sqrt(sum / output.Length);
        }
        return sample;
    }

    // 再生の消失、追加、切り替えと、約0.1秒ごとの全体状態をまとめる。
    private static void Report()
    {
        var message = new StringBuilder("[BattleSE] 進入前後の記録\n");
        message.AppendLine(trigger);
        message.AppendLine("負の時刻は進入前。RMSはAudioListenerの第1チャンネル。");
        previous.Clear();
        double nextDetail = double.NegativeInfinity;
        bool isFirst = true;
        bool lastLocked = false;
        foreach (var sample in captured)
        {
            double t = sample.time - startedAt;
            string prefix = $"{t:+0.000;-0.000;0.000}秒 F{sample.frame}";
            if (t >= nextDetail || sample.locked != lastLocked)
            {
                message.AppendLine($"{prefix} {sample.audioState} {sample.playerState}Listener={sample.listener} RMS={sample.masterRms:F5}");
                foreach (var pair in sample.playing) message.AppendLine($"  #{pair.Key} {pair.Value.description}");
                nextDetail = t + 0.1d;
            }
            if (!isFirst)
            {
                foreach (var pair in previous)
                    if (!sample.playing.ContainsKey(pair.Key))
                        message.AppendLine($"{prefix} 再生が消失 #{pair.Key} {pair.Value.description}");
                foreach (var pair in sample.playing)
                {
                    if (!previous.TryGetValue(pair.Key, out SourceState before))
                        message.AppendLine($"{prefix} 再生を検出 #{pair.Key} {pair.Value.description}");
                    else if (before.clip != pair.Value.clip || before.muted != pair.Value.muted ||
                             (before.volume > 0.03f && pair.Value.volume <= 0.001f))
                        message.AppendLine($"{prefix} 再生状態が変化 #{pair.Key} {before.description} → {pair.Value.description}");
                }
            }
            previous.Clear();
            foreach (var pair in sample.playing) previous.Add(pair.Key, pair.Value);
            lastLocked = sample.locked;
            isFirst = false;
        }
        Debug.Log(message.ToString());
        Stop();
    }

    // 再生終了時は観測した範囲を出力し、監視を解除する。
    private static void OnPlayModeChanged(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.ExitingPlayMode) return;
        if (captured.Count > 0) Report();
        else Stop();
    }

    // 再診断や再生終了に備えて、購読と履歴を破棄する。
    private static void Stop()
    {
        EditorApplication.update -= Observe;
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        foreach (var entry in entries)
            if (entry) entry.Completed -= OnEntry;
        entries.Clear();
        captured.Clear();
        history.Clear();
        previous.Clear();
        playerSources.Clear();
        players = null;
        recording = false;
    }
}
#endif
