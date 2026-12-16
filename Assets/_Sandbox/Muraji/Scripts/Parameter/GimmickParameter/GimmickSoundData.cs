using UnityEngine;
using UnityEngine.Audio;

[CreateAssetMenu(fileName = "GimmickSoundData", menuName = "Muraji/Gimmick Sound Data")]
public sealed class GimmickSoundData : ScriptableObject
{
    [System.Serializable]
    internal struct Cue
    {
        [Tooltip("再生する音源です。空欄にするとこの音を鳴らしません。")]
        [SerializeField] private AudioClip clip;
        [Tooltip("この音だけの音量です。")]
        [SerializeField, Range(0f, 1f)] private float volume;

        internal AudioClip Clip => clip;
        internal float Volume => volume;

        // クリップ未設定時の音量を初期化する。
        internal Cue(float volume)
        {
            clip = null;
            this.volume = volume;
        }
    }

    internal enum Event
    {
        BattleAreaEntry,
        DoorOpen,
        DoorClose,
        DamageFloorContact,
        Goal
    }

    [Tooltip("ギミックSEの出力先です。未指定なら直接出力します。")]
    [SerializeField] private AudioMixerGroup outputMixerGroup;

    [Header("バトルエリア")]
    [Tooltip("進入時の扉演出が終わり、操作が戻ったときの音です。")]
    [SerializeField] private Cue battleAreaEntry = new Cue(0.8f);
    [Tooltip("バトルエリアの扉が開き始めたときの音です。")]
    [SerializeField] private Cue doorOpen = new Cue(0.75f);
    [Tooltip("バトルエリアの扉が閉まり始めたときの音です。")]
    [SerializeField] private Cue doorClose = new Cue(0.8f);

    [Header("ステージ")]
    [Tooltip("Stage1・Stage2・BossStageで共通して繰り返し鳴らす環境SEです。")]
    [InspectorName("ステージ共通の環境ループ"), SerializeField] private Cue stageAmbienceLoop = new Cue(0.5f);
    [Tooltip("ダメージ床に触れた瞬間の音です。HPが実際に減ったときの声や被弾音はプレイヤーSEで調整します。")]
    [SerializeField] private Cue damageFloorContact = new Cue(0.65f);
    [Tooltip("ダメージ床の近くで繰り返し鳴る環境音です。空欄にすると環境音だけ鳴りません。")]
    [InspectorName("ダメージ床の環境ループ"), SerializeField] private Cue damageFloorLoop = new Cue(0.5f);
    [Tooltip("プレイヤーから床の判定範囲まで、この距離以内では設定した音量で鳴ります。")]
    [SerializeField, Min(0f)] private float damageFloorLoopNearDistance = 1.5f;
    [Tooltip("プレイヤーから床の判定範囲まで、この距離で環境音が聞こえなくなります。")]
    [SerializeField, Min(0.01f)] private float damageFloorLoopFarDistance = 12f;
    [Tooltip("ゴールに触れて画面が暗くなり始めるときの音です。")]
    [SerializeField] private Cue goal = new Cue(0.8f);

    internal AudioMixerGroup OutputMixerGroup => outputMixerGroup;
    internal Cue StageAmbienceLoop => stageAmbienceLoop;
    internal Cue DamageFloorLoop => damageFloorLoop;
    internal float DamageFloorLoopNearDistance => Mathf.Max(0f, damageFloorLoopNearDistance);
    internal float DamageFloorLoopFarDistance => Mathf.Max(DamageFloorLoopNearDistance + 0.01f, damageFloorLoopFarDistance);

    // 発生したギミックに登録された音を返す。
    internal Cue GetCue(Event soundEvent) => soundEvent switch
    {
        Event.BattleAreaEntry => battleAreaEntry,
        Event.DoorOpen => doorOpen,
        Event.DoorClose => doorClose,
        Event.DamageFloorContact => damageFloorContact,
        Event.Goal => goal,
        _ => default
    };
}
