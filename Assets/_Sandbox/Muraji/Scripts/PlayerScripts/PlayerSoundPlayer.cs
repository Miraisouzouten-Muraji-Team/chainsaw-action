using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Audio;

[DisallowMultipleComponent]
public sealed class PlayerSoundPlayer : MonoBehaviour
{
    [Tooltip("プレイヤーのSE素材・音量・再生間隔を設定するアセットです。")]
    [SerializeField] private PlayerSoundData soundData;
    [Tooltip("このシーンで扉・ダメージ床・ゴールに使用するギミックSE設定です。Projectから設定アセットを指定してください。")]
    [SerializeField] private GimmickSoundData gimmickSoundData;
    [Tooltip("プレイヤーの音を流すSEミキサーグループです。")]
    [SerializeField] private AudioMixerGroup outputMixerGroup;

    private SensorPlayerController controller;
    private SensorChainsawDigging digging;
    private PlayerAnimator playerAnimator;
    private ChainsawAccelerator accelerator;
    private AudioSource oneShotSource;
    private AudioSource autoHealSource;
    private PlayerSoundTransitionFilter autoHealFilter;
    private PlayerSoundTransitionFilter.Ramp autoHealFade;
    private const float AUTO_HEAL_FADE_OUT_SECONDS = 0.25f;
    private AudioSource idleEngineSource;
    private AudioSource revEngineSource;
    private DiggingVoice[] diggingVoices;
    private AudioSource biteBonusSource;
    private PlayerSoundTransitionFilter biteBonusFilter;
    private PlayerSoundTransitionFilter.Ramp biteBonusRamp;
    private const float BITE_BONUS_FADE_IN_SECONDS = 0.02f;
    private DiggingVoice[] terrainApproachVoices;
    private AudioSource enemyDiggingStartSource;
    private DiggingVoice[] surfaceLayerVoices;
    private DiggingVoice[] enemyDamageVoices;

    // 素材の切り替え時は短いクロスフェードでつなぎ、解除時は既存設定の余韻を残す。
    private const float DIGGING_SWITCH_FADE_SECONDS = 0.06f;
    private const float DIGGING_FADE_IN_SECONDS = 0.02f;
    private PlayerHealth health;
    private int weakHitIndex;
    private int enemyDamageIndex;
    private uint? enemyDamageEntry;
    private PlayerSoundData.Cue activeEnemyDamageLoop;
    private double nextFootstepTime;
    private double nextDamageTime;
    private double nextFloorDamageTime;
    private uint? lastPlayedTerrainContactEntry;
    private uint? lastEnemyDiggingEntry;
    private bool goalReached;
    private readonly List<PlayerHasJoinedCondition> battleAreaEntries = new();
    private GimmickConditionBase pendingBattleAreaEntry;
    private bool sawBattleAreaLock;

    private readonly Dictionary<AudioSource, float> sourceVolumes = new();
    private readonly List<PlayerSoundTransitionFilter> transitionFilters = new();
    private CancellationToken destructionToken;
    private bool transitionTargetsSilence;
    private bool transitionSourcesStopped;
    private bool advancingWhileDisabled;
    private PlayerSoundTransitionFilter.Ramp transitionRamp;
    private float transitionGain = 1f;

    private float TransitionFadeOutSeconds => soundData != null
        ? soundData.TransitionFadeOutSeconds : PlayerSoundData.DEFAULT_TRANSITION_FADE_OUT_SECONDS;

    private float BattleAreaFadeInSeconds => soundData != null
        ? soundData.BattleAreaFadeInSeconds : PlayerSoundData.DEFAULT_BATTLE_AREA_FADE_IN_SECONDS;

    private bool IsGameplaySoundHeld => goalReached || GameplaySequenceLock.IsSequenceLocked;
    private bool IsGameplaySoundSuppressed => IsGameplaySoundHeld || transitionTargetsSilence;

    // 各素材を切り替えても、前の音が消えるまで独立した音源で再生する。
    private sealed class DiggingVoice
    {
        public AudioSource Source;
        public PlayerSoundTransitionFilter Filter;
        public PlayerSoundTransitionFilter.Ramp Ramp;
    }

    // 一回再生・エンジンの2レイヤー・食い込み用に、独立した再生元を用意する。
    private void Awake()
    {
        destructionToken = destroyCancellationToken;
        GimmickSoundPlayer.RegisterForScene(gameObject.scene, gimmickSoundData);
        health = GetComponentInChildren<PlayerHealth>(true);
        // 床・壁・天井の3種類、敵の与ダメージ音4種類を同時に退避できる固定数の音源。
        surfaceLayerVoices = CreateDiggingVoices(3, "SurfaceLoop");
        enemyDamageVoices = CreateDiggingVoices(4, "EnemyDamageSE");
        controller = GetComponent<SensorPlayerController>();
        digging = GetComponent<SensorChainsawDigging>();
        playerAnimator = GetComponent<PlayerAnimator>();
        accelerator = GetComponentInChildren<ChainsawAccelerator>(true);
        oneShotSource = CreateSource(false, "oneShotSE");
        autoHealSource = CreateSource(false, "AutoHealthSE");
        autoHealFilter = autoHealSource.GetComponent<PlayerSoundTransitionFilter>();
        idleEngineSource = CreateSource(true, "IdleEngineSE");
        revEngineSource = CreateSource(true, "RevEngineSE");
        diggingVoices = CreateDiggingVoices(2, "DiggingLoopSE");
        biteBonusSource = CreateSource(true, "BonusSE");
        biteBonusFilter = biteBonusSource.GetComponent<PlayerSoundTransitionFilter>();
        terrainApproachVoices = CreateDiggingVoices(1, "TerrainSE");
        enemyDiggingStartSource = CreateSource(false, "EnemyDiggingSE");
        SubscribeToBattleAreaEntries();
    }

    // 場面切り替えの音量を進めてから、操作再開後の突入音とループ音を処理する。
    private void LateUpdate()
    {
        UpdateAutoHealSound();
        UpdateTransitionFade();
        UpdateBattleAreaEntrySound();
        if (IsGameplaySoundSuppressed)
        {
            UpdateBiteBonusLoop(false);
            return;
        }

        if (soundData == null || controller == null || !controller.isActiveAndEnabled || (health != null && health.IsDead))
        {
            StopContinuousSounds();
            nextFootstepTime = 0d;
            return;
        }

        float power = ReadAcceleratorPower();
        float pitch = Mathf.Lerp(soundData.IdleEnginePitch, soundData.MaxEnginePitch, power);
        PlayerSoundData.Cue idle = soundData.IdleEngine;
        PlayerSoundData.Cue rev = soundData.RevEngine;
        SetPlayback(idleEngineSource, idle, rev.Clip != null ? 1f - power : 1f, pitch);
        SetPlayback(revEngineSource, rev, idle.Clip != null ? power : 1f, pitch);

        UpdateDiggingSound();
        UpdateBiteBonusLoop(true);
    }

    // 同じシーンのバトルエリアに属する進入条件だけを登録する。
    private void SubscribeToBattleAreaEntries()
    {
        foreach (PlayerHasJoinedCondition entry in FindObjectsByType<PlayerHasJoinedCondition>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (entry.gameObject.scene != gameObject.scene || entry.IsCompleted) continue;

            Transform areaRoot = entry.transform.parent;
            if (areaRoot == null ||
                areaRoot.GetComponentInChildren<BattleAreaEnemiesCondition>(true) == null) continue;

            battleAreaEntries.Add(entry);
            entry.Completed += QueueBattleAreaEntrySound;
        }
    }

    // 進入が確定したら、扉とカメラの演出を待つ。
    private void QueueBattleAreaEntrySound(GimmickConditionBase entry)
    {
        pendingBattleAreaEntry = entry;
        sawBattleAreaLock = GameplaySequenceLock.IsSequenceLocked;
    }

    // 扉の操作ロックが解除されたら、ギミックの再生元から進入音を一度だけ鳴らす。
    private void UpdateBattleAreaEntrySound()
    {
        if (pendingBattleAreaEntry == null) return;
        if (!pendingBattleAreaEntry.isActiveAndEnabled || goalReached ||
            (health != null && health.IsDead))
        {
            pendingBattleAreaEntry = null;
            return;
        }

        if (GameplaySequenceLock.IsSequenceLocked)
        {
            sawBattleAreaLock = true;
            return;
        }

        if (IsGameplaySoundSuppressed) return;

        var battleScene = pendingBattleAreaEntry.gameObject.scene;
        pendingBattleAreaEntry = null;
        if (sawBattleAreaLock)
            GimmickSoundPlayer.Play(GimmickSoundData.Event.BattleAreaEntry, battleScene);
    }

    // エンジン音と食い込み音で、現在のアクセルの割合を共通にする。
    private float ReadAcceleratorPower()
    {
        return accelerator != null && accelerator.isActiveAndEnabled ? accelerator.PowerRatio : 0f;
    }

    // 地形への振り始めから接触までは振り音、接触後は食い込みの継続音を鳴らす。
    private void UpdateDiggingSound()
    {
        PlayerSoundData.Cue cue = default;
        PlayerSoundData.Cue approach = default;
        PlayerSoundData.Cue surfaceLayer = default;
        if (digging != null && digging.isActiveAndEnabled)
        {
            if (digging.Surface == ChainsawSurface.Enemy && !digging.IsWeakEnemyAttack)
            {
                OnEnemyBiteConnected();
                return;
            }

            if (digging.IsWeakEnemyAttack)
            {
                cue = soundData.TerrainDigging;
            }
            else if (digging.IsMovementDigging && digging.IsRequested && playerAnimator != null)
            {
                if (playerAnimator.IsTerrainDiggingSwingActive)
                    approach = soundData.TerrainDiggingApproach;
                else if (playerAnimator.IsDiggingPoseHeld)
                {
                    cue = soundData.TerrainDigging;
                    surfaceLayer = digging.Surface switch
                    {
                        ChainsawSurface.Floor => soundData.FloorBiteLoop,
                        ChainsawSurface.Wall => soundData.WallBiteLoop,
                        ChainsawSurface.Ceiling => soundData.CeilingBiteLoop,
                        _ => default
                    };
                }
            }
        }
        float pitch = soundData.EvaluateDiggingPitch(ReadAcceleratorPower());
        float release = soundData.BiteReleaseFadeSeconds;
        SetDiggingLoop(terrainApproachVoices, approach, 1f, DIGGING_SWITCH_FADE_SECONDS);
        SetDiggingLoop(diggingVoices, cue, pitch, release);
        SetDiggingLoop(surfaceLayerVoices, surfaceLayer, pitch, release);
        SetDiggingLoop(enemyDamageVoices, default, pitch, release);
    }

    // 敵への接続時に食い込み音を切り替える。場面切り替え中は現在の音の余韻を優先する。
    internal void OnEnemyBiteConnected()
    {
        if (IsGameplaySoundSuppressed || !isActiveAndEnabled ||
            soundData == null || digging == null || diggingVoices == null) return;
        SetDiggingLoop(terrainApproachVoices, default, 1f, DIGGING_SWITCH_FADE_SECONDS);
        SetDiggingLoop(surfaceLayerVoices, default,
            soundData.EvaluateDiggingPitch(ReadAcceleratorPower()), soundData.BiteReleaseFadeSeconds);
        UpdateEnemyDiggingSound();
    }

    // 新しく敵に食い込んだフレームで開始音とループ音の両方を再生する。
    private void UpdateEnemyDiggingSound()
    {
        uint entry = digging.EnemyDiggingEntryVersion;
        float pitch = soundData.EvaluateDiggingPitch(ReadAcceleratorPower());
        float release = soundData.BiteReleaseFadeSeconds;
        SetDiggingLoop(enemyDamageVoices, enemyDamageEntry == entry ? activeEnemyDamageLoop : default, pitch, release);
        if (lastEnemyDiggingEntry != entry)
        {
            lastEnemyDiggingEntry = entry;
            // 開始音は単発として最後まで鳴らし、再接続時にも前の開始音を切断しない。
            PlayerSoundData.Cue start = soundData.EnemyDiggingStart;
            if (enemyDiggingStartSource != null && start.Clip != null && start.Volume > 0f)
                enemyDiggingStartSource.PlayOneShot(start.Clip, start.Volume);
        }

        SetDiggingLoop(diggingVoices, soundData.EnemyDigging, pitch, release);
    }

    // アニメーションイベントで指定した位置で、移動食い込み一回につき一度だけ鳴らす。
    internal void PlayTerrainTipContact()
    {
        if (IsGameplaySoundSuppressed || !isActiveAndEnabled || soundData == null ||
            digging == null || !digging.IsMovementDigging) return;

        // Animatorが姿勢を止めたので、単発音と同じフレームで接触後のループに切り替える。
        if (controller != null && controller.isActiveAndEnabled) UpdateDiggingSound();

        uint entry = digging.TerrainDiggingEntryVersion;
        if (lastPlayedTerrainContactEntry == entry) return;

        bool playedPrimary = TryPlayOneShot(soundData.TerrainTipContact);
        bool playedSecondary = TryPlayOneShot(soundData.TerrainTipContactSecondary);
        if (playedPrimary || playedSecondary)
            lastPlayedTerrainContactEntry = entry;
    }

    // 接地して実際に歩いたときだけ足音を刻み、停止後の一歩目はすぐ鳴らす。
    public void TickFootstep(bool isWalking)
    {
        if (!isWalking)
        {
            nextFootstepTime = 0d;
            return;
        }

        if (soundData == null || Time.timeAsDouble < nextFootstepTime) return;
        if (TryPlayOneShot(soundData.Walk))
            nextFootstepTime = Time.timeAsDouble + soundData.WalkInterval;
    }

    // 確定した初段・空中ジャンプに対応する音を一度だけ鳴らす。
    public void PlayJump(bool inAir)
    {
        if (soundData != null) TryPlayOneShot(inAir ? soundData.DoubleJump : soundData.Jump);
    }

    internal void PlayWeakAttackDiggingHit()
    {
        if (soundData != null) TryPlayOneShot(soundData.NextWeakHit(ref weakHitIndex));
    }

    internal void PlayWeakAttackFinisher()
    {
        if (soundData != null) TryPlayOneShot(soundData.WeakAttackFinisher);
    }

    internal void PlayImpactFrameStart()
    {
        if (soundData != null) TryPlayOneShot(soundData.ImpactFrameStart);
    }

    // 敵などからの被ダメージ音を専用の再生間隔で鳴らす。
    public void PlayDamage()
    {
        if (soundData == null || Time.timeAsDouble < nextDamageTime) return;
        if (TryPlayOneShot(soundData.Damage))
            nextDamageTime = Time.timeAsDouble + soundData.DamageInterval;
    }

    // ダメージ床の連続ダメージ音を敵からの被弾音と独立した間隔で鳴らす。
    internal void PlayFloorDamage()
    {
        double now = Time.timeAsDouble;
        if (soundData == null || now < nextFloorDamageTime) return;
        if (TryPlayOneShot(soundData.FloorDamage))
            nextFloorDamageTime = now + soundData.FloorDamageInterval;
    }

    // 食い込み中に壁や天井へ強く衝突したときの音を鳴らす。
    public void PlayCollision()
    {
        if (soundData != null) TryPlayOneShot(soundData.Collision);
    }

    // 一度の接続につき最初の与ダメージで一種類を選び、解除まで途切れず流す。
    internal void BeginEnemyDamageLoop(uint entry)
    {
        if (soundData == null || !isActiveAndEnabled || enemyDamageEntry == entry) return;
        enemyDamageEntry = entry;
        activeEnemyDamageLoop = soundData.NextEnemyDamageLoop(ref enemyDamageIndex);
        if (!IsGameplaySoundSuppressed)
            SetDiggingLoop(enemyDamageVoices, activeEnemyDamageLoop,
                soundData.EvaluateDiggingPitch(ReadAcceleratorPower()), soundData.BiteReleaseFadeSeconds);
    }

    internal void CheckLowHealth(float previous, float current, float maximum)
    {
        if (soundData == null || maximum <= 0f || current <= 0f) return;
        float threshold = maximum * soundData.LowHealthRatio;
        if (previous > threshold && current <= threshold) TryPlayOneShot(soundData.LowHP);
    }

    internal void PlayWallKick()
    {
        if (soundData != null)
            TryPlayOneShot(soundData.WallKick.Clip != null ? soundData.WallKick : soundData.Jump);
    }

    internal void PlayImpact(ChainsawSurface origin)
    {
        if (soundData == null) return;
        var cue = origin == ChainsawSurface.Wall ? soundData.WallTopCeilingHit :
            origin == ChainsawSurface.Floor ? soundData.FloorBiteWallCrash : default;
        TryPlayOneShot(cue.Clip != null ? cue : soundData.Collision);
    }

    internal void PlayLand()
    {
        if (soundData != null) TryPlayOneShot(soundData.Land);
    }

    internal void PlayEnemyBiteSwing()
    {
        if (soundData != null) TryPlayOneShot(soundData.EnemyBiteSwing);
    }

    internal void PlayBiteRelease()
    {
        if (soundData != null && (health == null || !health.IsDead)) TryPlayOneShot(soundData.BiteRelease);
    }

    // アクセルがボーナス閾値に届いた瞬間の単発SEを再生する。
    internal void PlayBiteBonusStart()
    {
        if (soundData == null || (health != null && health.IsDead)) return;
        TryPlayOneShot(soundData.BiteBonusStart);
    }

    // アクセル閾値・有効時間・食い込み状態に合わせて、ボーナスSEだけを開始または減衰させる。
    private void UpdateBiteBonusLoop(bool allowStart)
    {
        if (!biteBonusSource || !biteBonusFilter) return;

        var cue = soundData != null ? soundData.BiteBonus : default;
        bool hasBonus = digging != null && digging.HasBonus &&
            (health == null || !health.IsDead) && cue.Clip != null && cue.Volume > 0f;

        if (hasBonus && allowStart)
        {
            if (biteBonusSource.clip != cue.Clip || biteBonusRamp?.To == 0f)
            {
                double now = AudioSettings.dspTime;
                float from = biteBonusSource.clip == cue.Clip ? biteBonusRamp?.Evaluate(now) ?? 0f : 0f;
                SetBiteBonusRamp(new PlayerSoundTransitionFilter.Ramp(now, BITE_BONUS_FADE_IN_SECONDS, from, 1f));
            }
            SetPlayback(biteBonusSource, cue, 1f, 1f);
            return;
        }

        if (!biteBonusSource.clip) return;
        // 扉やゴールの抑制だけなら、有効なボーナス音には共通フェードを適用する。
        if (hasBonus && biteBonusRamp?.To != 0f) return;

        double dsp = AudioSettings.dspTime;
        if (biteBonusRamp?.To != 0f)
        {
            float from = biteBonusRamp?.Evaluate(dsp) ?? 1f;
            float duration = soundData != null ? soundData.BiteBonusFadeOutSeconds : 0f;
            SetBiteBonusRamp(new PlayerSoundTransitionFilter.Ramp(dsp, duration, from, 0f));
        }

        if (biteBonusRamp.Evaluate(dsp) <= 0f)
            StopBiteBonusLoop();
    }

    // フェード状態を保存し、専用音源の波形へ反映する。
    private void SetBiteBonusRamp(PlayerSoundTransitionFilter.Ramp ramp)
    {
        biteBonusRamp = ramp;
        biteBonusFilter.SetCueRamp(ramp);
    }

    // ボーナスSE専用の音源を止め、次回の発動に備える。
    private void StopBiteBonusLoop()
    {
        SetPlayback(biteBonusSource, default, 0f, 1f);
        biteBonusRamp = null;
    }

    internal void PlayLightAttackSwing()
    {
        if (soundData != null) TryPlayOneShot(soundData.LightAttackSwing);
    }

    // HPの回復開始時に、途中で停止できる専用音源から一度だけ再生する。
    internal void PlayAutoHealStart()
    {
        if (soundData == null || !isActiveAndEnabled || IsGameplaySoundSuppressed ||
            health == null || !health.IsAutoRecovering) return;

        // フェード途中で次の回復が始まっても、前回の減衰を新しい再生に引き継がない。
        StopAutoHealSound();
        SetPlayback(autoHealSource, soundData.AutoHealStart, 1f, 1f);
    }

    // 回復が終わった時点の再生位置から、専用音源の音量を下げる。
    internal void FadeOutAutoHealSound()
    {
        if (autoHealFade != null || autoHealSource == null || !autoHealSource.isPlaying) return;

        autoHealFade = new PlayerSoundTransitionFilter.Ramp(
            AudioSettings.dspTime, AUTO_HEAL_FADE_OUT_SECONDS, 1f, 0f);
        autoHealFilter.SetCueRamp(autoHealFade);
    }

    // フェードが完了したら止める。音源が先に終わった場合も片付ける。
    private void UpdateAutoHealSound()
    {
        if (autoHealSource == null || autoHealSource.clip == null) return;
        if (!autoHealSource.isPlaying ||
            (autoHealFade != null && AudioSettings.dspTime >= autoHealFade.EndsAt))
        {
            StopAutoHealSound();
            return;
        }

        if (health == null || !health.IsAutoRecovering || controller == null || !controller.isActiveAndEnabled)
            FadeOutAutoHealSound();
    }

    // 自動回復SEと専用フェードを解除する。
    private void StopAutoHealSound()
    {
        SetPlayback(autoHealSource, default, 0f, 1f);
        autoHealFade = null;
        if (autoHealFilter != null) autoHealFilter.SetCueRamp(null);
    }

    // 死亡時は突入音の予約を解除し、通常プレイ中だけ死亡音へ切り替える。
    internal void PlayDeath()
    {
        pendingBattleAreaEntry = null;
        if (IsGameplaySoundSuppressed) return;
        StopContinuousSounds();
        if (soundData != null) TryPlayOneShot(soundData.Death);
    }

    internal void PlayRespawn()
    {
        if (soundData != null) TryPlayOneShot(soundData.Respawn);
    }

    // 設定されたクリップと音量を単発再生に渡す。
    private bool TryPlayOneShot(PlayerSoundData.Cue cue)
    {
        return TryPlayOneShot(cue.Clip, cue.Volume);
    }

    // 有効な素材だけを、既存のループ音に重ねて単発再生する。
    private bool TryPlayOneShot(AudioClip clip, float volume)
    {
        if (IsGameplaySoundSuppressed || !isActiveAndEnabled || oneShotSource == null ||
            clip == null || volume <= 0f) return false;
        oneShotSource.PlayOneShot(clip, volume);
        return true;
    }

    // 音源ごとにDSPフィルターを掛けられるよう、専用の子オブジェクトで2D再生する。
    private AudioSource CreateSource(bool loop, string label)
    {
        var sourceObject = new GameObject(label);
        sourceObject.transform.SetParent(transform, false);
        AudioSource source = sourceObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.outputAudioMixerGroup = outputMixerGroup;
        source.spatialBlend = 0f;
        source.loop = loop;
        sourceVolumes.Add(source, source.volume);
        transitionFilters.Add(sourceObject.AddComponent<PlayerSoundTransitionFilter>());
        return source;
    }

    // 素材が切り替わったときに再生を切り替える。
    private void SetPlayback(AudioSource source, PlayerSoundData.Cue cue, float gain, float pitch)
    {
        if (source == null) return;
        AudioClip clip = cue.Volume > 0f ? cue.Clip : null;
        if (source.clip != clip)
        {
            source.Stop();
            source.clip = clip;
        }

        if (clip == null) return;
        SetSourceVolume(source, cue.Volume * gain);
        source.pitch = pitch;
        if (!source.isPlaying) source.Play();
    }

    // 初期化時に必要数の音源とDSPフィルターを作成し、プレイ中は再利用する。
    private DiggingVoice[] CreateDiggingVoices(int count, string label)
    {
        var voices = new DiggingVoice[count];
        for (int i = 0; i < count; i++)
        {
            AudioSource source = CreateSource(true, i == 0 ? label : $"{label}_{i + 1}");
            voices[i] = new DiggingVoice
            {
                Source = source,
                Filter = source.GetComponent<PlayerSoundTransitionFilter>()
            };
        }
        return voices;
    }

    // 現在の波形上の音量を始点にして、途中で反転しても音が跳ねないようにする。
    private void SetDiggingVoiceRamp(DiggingVoice voice, double now, float duration, float target)
    {
        float from = voice.Ramp?.Evaluate(now) ?? 1f;
        voice.Ramp = new PlayerSoundTransitionFilter.Ramp(now, duration, from, target);
        voice.Filter.SetCueRamp(voice.Ramp);
    }

    // 無音になった音源だけを停止し、次回の素材の再生に備える。
    private void StopDiggingVoice(DiggingVoice voice)
    {
        SetPlayback(voice.Source, default, 0f, 1f);
        voice.Ramp = null;
        voice.Filter.SetCueRamp(null);
    }

    // 同じ素材なら再生位置を維持し、異なる素材なら前の音を残したまま新しい音を再生する。
    private void SetDiggingLoop(DiggingVoice[] voices, PlayerSoundData.Cue cue, float pitch, float releaseSeconds)
    {
        if (voices == null) return;
        AudioClip requested = cue.Volume > 0f ? cue.Clip : null;
        double now = AudioSettings.dspTime;
        DiggingVoice selected = null;
        DiggingVoice available = null;
        bool hasOtherVoice = false;

        // フェードが終わった音源を回収し、同じクリップの再生位置を優先して使う。
        foreach (DiggingVoice voice in voices)
        {
            if (voice.Source.clip != null &&
                (!voice.Source.isPlaying || (voice.Ramp?.To == 0f && now >= voice.Ramp.EndsAt)))
                StopDiggingVoice(voice);

            if (voice.Source.clip == null)
            {
                available ??= voice;
            }
            else if (voice.Source.clip == requested)
            {
                selected = voice;
            }
            else
            {
                hasOtherVoice = true;
            }
        }

        // 切り替えならクロスフェード、解除なら既存の解除フェード時間を使用する。
        float duration = requested != null ? DIGGING_SWITCH_FADE_SECONDS : releaseSeconds;
        foreach (DiggingVoice voice in voices)
        {
            if (voice == selected || voice.Source.clip == null) continue;
            if (voice.Ramp?.To != 0f)
            {
                if (duration <= 0f)
                    StopDiggingVoice(voice);
                else
                    SetDiggingVoiceRamp(voice, now, duration, 0f);
            }
        }

        if (requested == null) return;

        if (selected != null)
        {
            // 同じ素材をフェード中に再開するときは、音量だけ滑らかに元へ戻す。
            if (selected.Ramp?.To == 0f)
                SetDiggingVoiceRamp(selected, now,
                    hasOtherVoice ? DIGGING_SWITCH_FADE_SECONDS : DIGGING_FADE_IN_SECONDS, 1f);
            SetPlayback(selected.Source, cue, 1f, pitch);
            return;
        }

        // 固定音源が全て使用中なら、前の音を切断せず次の更新で再試行する。
        if (available == null) return;
        available.Ramp = new PlayerSoundTransitionFilter.Ramp(now,
            hasOtherVoice ? DIGGING_SWITCH_FADE_SECONDS : DIGGING_FADE_IN_SECONDS, 0f, 1f);
        available.Filter.SetCueRamp(available.Ramp);
        SetPlayback(available.Source, cue, 1f, pitch);
    }

    // 死亡・シーン終了など既存の全停止経路で、余韻用の音源もまとめて解放する。
    private void StopDiggingVoices(DiggingVoice[] voices)
    {
        if (voices == null) return;
        foreach (DiggingVoice voice in voices)
            StopDiggingVoice(voice);
    }

    // 退場や操作停止に合わせ、食い込みの開始音と継続音を停止する。
    private void StopContinuousSounds()
    {
        StopBiteBonusLoop();
        StopDiggingVoices(terrainApproachVoices);
        StopDiggingVoices(surfaceLayerVoices);
        StopDiggingVoices(enemyDamageVoices);
        StopDiggingVoices(diggingVoices);
        SetPlayback(idleEngineSource, default, 0f, 1f);
        SetPlayback(revEngineSource, default, 0f, 1f);
        if (enemyDiggingStartSource != null && enemyDiggingStartSource.isPlaying)
            enemyDiggingStartSource.Stop();
    }

    // ゴール時は画面フェードの時間内にプレイヤーSEの減衰を完了させる。
    internal void FadeOutForGoal(float screenFadeSeconds)
    {
        goalReached = true;
        pendingBattleAreaEntry = null;
        double now = AudioSettings.dspTime;
        float duration = Mathf.Min(TransitionFadeOutSeconds, Mathf.Max(0f, screenFadeSeconds));
        if (transitionTargetsSilence && transitionRamp != null)
            duration = Mathf.Min(duration, Mathf.Max(0f, (float)(transitionRamp.EndsAt - now)));
        SetTransitionTarget(true, duration, now);
    }

    // 操作ロックに合わせ、ゲーム時間に依存しないDSP時刻でフェードを進める。
    private void UpdateTransitionFade()
    {
        bool silent = IsGameplaySoundHeld;
        double now = AudioSettings.dspTime;
        if (silent != transitionTargetsSilence)
            SetTransitionTarget(silent, silent ? TransitionFadeOutSeconds : BattleAreaFadeInSeconds, now);
        else
            AdvanceTransitionFade(now);
    }

    // 現在の出力から新しいフェードを始め、全音源へ同じ開始時刻を渡す。
    private void SetTransitionTarget(bool silent, float duration, double now)
    {
        float from = transitionRamp?.Evaluate(now) ?? 1f;
        transitionTargetsSilence = silent;
        transitionRamp = new PlayerSoundTransitionFilter.Ramp(now, duration, from, silent ? 0f : 1f);
        if (!silent) transitionSourcesStopped = false;
        foreach (var filter in transitionFilters)
            if (filter != null) filter.SetRamp(transitionRamp);
        AdvanceTransitionFade(now);
    }

    // 出力側の減衰が終了してからループと単発SEを停止する。
    private void AdvanceTransitionFade(double now)
    {
        if (transitionRamp == null) return;
        transitionGain = transitionRamp.Evaluate(now);
        if (transitionTargetsSilence && transitionGain == 0f && !transitionSourcesStopped)
        {
            StopGameplaySounds();
            transitionSourcesStopped = true;
        }
    }

    // 素材ごとの元の音量を設定する。演出の減衰は波形処理側で行う。
    private void SetSourceVolume(AudioSource source, float volume)
    {
        sourceVolumes[source] = volume;
        source.volume = volume;
    }

    // 操作停止・ゴール・無効化で、再生中の単発音とループ音をすべて停止する。
    private void StopGameplaySounds()
    {
        StopContinuousSounds();
        StopAutoHealSound();
        if (oneShotSource != null && oneShotSource.isPlaying) oneShotSource.Stop();
        nextFootstepTime = 0d;
        nextDamageTime = 0d;
        nextFloorDamageTime = 0d;
    }

    // 操作ロックでこのBehaviourだけが無効になっても、再生中の音を先にフェードさせる。
    private void OnDisable()
    {
        if (Application.isPlaying && gameObject.activeInHierarchy && IsGameplaySoundHeld)
        {
            if (pendingBattleAreaEntry != null && GameplaySequenceLock.IsSequenceLocked)
                sawBattleAreaLock = true;
            UpdateTransitionFade();
            UpdateBiteBonusLoop(false);
            if (!transitionSourcesStopped && !advancingWhileDisabled)
                AdvanceFadeWhileDisabled().Forget();
            return;
        }

        StopGameplaySounds();
    }

    // Behaviourが止められている間だけプレイヤーループから減衰を進める。再有効化後はLateUpdateへ戻す。
    private async UniTask AdvanceFadeWhileDisabled()
    {
        advancingWhileDisabled = true;
        try
        {
            while (!transitionSourcesStopped)
            {
                bool canceled = await UniTask.Yield(PlayerLoopTiming.LastPostLateUpdate, destructionToken)
                    .SuppressCancellationThrow();
                if (canceled || this == null || isActiveAndEnabled) return;
                if (!gameObject.activeInHierarchy)
                {
                    StopGameplaySounds();
                    return;
                }
                AdvanceTransitionFade(AudioSettings.dspTime);
                UpdateBiteBonusLoop(false);
            }
        }
        finally
        {
            advancingWhileDisabled = false;
        }
    }

    // 後から作成した音源と、進入条件への購読を解放する。
    private void OnDestroy()
    {
        foreach (PlayerHasJoinedCondition entry in battleAreaEntries)
            if (entry != null) entry.Completed -= QueueBattleAreaEntrySound;
        foreach (var filter in transitionFilters)
            if (filter != null) Destroy(filter.gameObject);
    }
}
