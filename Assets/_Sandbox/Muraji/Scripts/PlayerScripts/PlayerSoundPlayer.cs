using UnityEngine;
using UnityEngine.Audio;

[DisallowMultipleComponent]
public sealed class PlayerSoundPlayer : MonoBehaviour
{
    [Tooltip("プレイヤーのSE素材・音量・再生間隔を設定するアセットです。")]
    [SerializeField] private PlayerSoundData soundData;
    [Tooltip("プレイヤーの音を流すSEミキサーグループです。")]
    [SerializeField] private AudioMixerGroup outputMixerGroup;

    private SensorPlayerController controller;
    private SensorChainsawDigging digging;
    private PlayerAnimator playerAnimator;
    private ChainsawAccelerator accelerator;
    private AudioSource oneShotSource;
    private AudioSource idleEngineSource;
    private AudioSource revEngineSource;
    private AudioSource diggingSource;
    private AudioSource terrainApproachSource;
    private AudioSource enemyDiggingStartSource;
    private AudioSource surfaceLayerSource;
    private AudioSource enemyDamageSource;
    private LoopFade diggingFade;
    private LoopFade surfaceLayerFade;
    private LoopFade enemyDamageFade;
    private PlayerHealth health;
    private int weakHitIndex;
    private int enemyDamageIndex;
    private uint? enemyDamageEntry;
    private PlayerSoundData.Cue activeEnemyDamageLoop;
    private double nextFootstepTime;
    private double nextDamageTime;
    private uint? lastPlayedTerrainContactEntry;
    private uint? lastEnemyDiggingEntry;
    private bool goalReached;

    private bool IsGameplaySoundSuppressed => goalReached || GameplaySequenceLock.IsSequenceLocked;

    private struct LoopFade
    {
        public double StartedAt;
        public float Duration;
        public float StartVolume;
    }

    // 一回再生・エンジンの2レイヤー・食い込み用に、独立した再生元を用意する。
    private void Awake()
    {
        health = GetComponentInChildren<PlayerHealth>(true);
        surfaceLayerSource = CreateSource(true);
        enemyDamageSource = CreateSource(true);
        controller = GetComponent<SensorPlayerController>();
        digging = GetComponent<SensorChainsawDigging>();
        playerAnimator = GetComponent<PlayerAnimator>();
        accelerator = GetComponentInChildren<ChainsawAccelerator>(true);
        oneShotSource = CreateSource(false);
        idleEngineSource = CreateSource(true);
        revEngineSource = CreateSource(true);
        diggingSource = CreateSource(true);
        terrainApproachSource = CreateSource(true);
        enemyDiggingStartSource = CreateSource(false);
    }

    // アクセル値と食い込み面に合わせて各ループ音を更新する。
    private void LateUpdate()
    {
        if (IsGameplaySoundSuppressed)
        {
            StopGameplaySounds();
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
        SetPlayback(terrainApproachSource, approach, 1f, 1f);
        SetPlayback(enemyDiggingStartSource, default, 0f, 1f);
        SetDiggingLoop(diggingSource, cue, ref diggingFade);
        SetDiggingLoop(surfaceLayerSource, surfaceLayer, ref surfaceLayerFade);
        SetDiggingLoop(enemyDamageSource, default, ref enemyDamageFade);
    }

    internal void OnEnemyBiteConnected()
    {
        if (!isActiveAndEnabled || soundData == null || diggingSource == null) return;
        SetPlayback(terrainApproachSource, default, 0f, 1f);
        SetDiggingLoop(surfaceLayerSource, default, ref surfaceLayerFade);
        UpdateEnemyDiggingSound();
    }

    // 新しく敵に食い込んだフレームで開始音とループ音の両方を再生する。
    private void UpdateEnemyDiggingSound()
    {
        uint entry = digging.EnemyDiggingEntryVersion;
        SetDiggingLoop(enemyDamageSource, enemyDamageEntry == entry ? activeEnemyDamageLoop : default, ref enemyDamageFade);
        if (lastEnemyDiggingEntry != entry)
        {
            lastEnemyDiggingEntry = entry;
            enemyDiggingStartSource.Stop();
            diggingSource.Stop();
            SetPlayback(enemyDiggingStartSource, soundData.EnemyDiggingStart, 1f, 1f);
        }

        SetDiggingLoop(diggingSource, soundData.EnemyDigging, ref diggingFade);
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

    // 実際にHPが減ったとき、短時間の連続ダメージを間引いて音を鳴らす。
    public void PlayDamage()
    {
        if (soundData == null || Time.timeAsDouble < nextDamageTime) return;
        if (TryPlayOneShot(soundData.Damage))
            nextDamageTime = Time.timeAsDouble + soundData.DamageInterval;
    }

    // 壁や天井への強衝突が成立したときに音を鳴らす。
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
        SetDiggingLoop(enemyDamageSource, activeEnemyDamageLoop, ref enemyDamageFade);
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

    internal void PlayBiteBonus()
    {
        if (soundData != null) TryPlayOneShot(soundData.BiteBonus);
    }

    internal void PlayLightAttackSwing()
    {
        if (soundData != null) TryPlayOneShot(soundData.LightAttackSwing);
    }

    internal void PlayAutoHealStart()
    {
        if (soundData != null) TryPlayOneShot(soundData.AutoHealStart);
    }

    internal void PlayDeath()
    {
        StopContinuousSounds();
        if (soundData != null) TryPlayOneShot(soundData.Death);
    }

    internal void PlayRespawn()
    {
        if (soundData != null) TryPlayOneShot(soundData.Respawn);
    }

    // 無効な素材は無視し、他のループ音を止めずに単発音を重ねる。
    private bool TryPlayOneShot(PlayerSoundData.Cue cue)
    {
        if (IsGameplaySoundSuppressed || !isActiveAndEnabled || oneShotSource == null ||
            cue.Clip == null || cue.Volume <= 0f) return false;
        oneShotSource.PlayOneShot(cue.Clip, cue.Volume);
        return true;
    }

    // 既存のSEミキサーを通すプレイヤー用の2D再生元を作る。
    private AudioSource CreateSource(bool loop)
    {
        AudioSource source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.outputAudioMixerGroup = outputMixerGroup;
        source.spatialBlend = 0f;
        source.loop = loop;
        return source;
    }

    // 素材が切り替わったときに再生を切り替える。
    private static void SetPlayback(AudioSource source, PlayerSoundData.Cue cue, float gain, float pitch)
    {
        if (source == null) return;
        AudioClip clip = cue.Volume > 0f ? cue.Clip : null;
        if (source.clip != clip)
        {
            source.Stop();
            source.clip = clip;
        }

        if (clip == null) return;
        source.volume = cue.Volume * gain;
        source.pitch = pitch;
        if (!source.isPlaying) source.Play();
    }

    // 接続中は再生位置を保ってピッチを更新し、解除後は最後のピッチのまま音量を下げる。
    private void SetDiggingLoop(AudioSource source, PlayerSoundData.Cue cue, ref LoopFade fade)
    {
        if (source == null) return;
        if (cue.Clip != null && cue.Volume > 0f)
        {
            // フェード中に食い込み直したときは、その場で通常の再生に戻す。
            fade = default;
            float pitch = soundData.EvaluateDiggingPitch(ReadAcceleratorPower());
            SetPlayback(source, cue, 1f, pitch);
            return;
        }

        float duration = soundData.BiteReleaseFadeSeconds;
        if (duration > 0f && source.isPlaying && source.clip != null)
        {
            double now = Time.unscaledTimeAsDouble;
            if (fade.Duration == 0f)
            {
                fade.StartedAt = now;
                fade.Duration = duration;
                fade.StartVolume = source.volume;
            }

            // ヒットストップ中も余韻を進め、残り時間が短いほど滑らかに消す。
            float remaining = 1f - Mathf.Clamp01((float)((now - fade.StartedAt) / fade.Duration));
            if (remaining > 0f)
            {
                source.volume = fade.StartVolume * remaining * remaining;
                return;
            }
        }

        fade = default;
        SetPlayback(source, default, 0f, 1f);
    }

    // 退場や操作停止に合わせ、食い込みの開始音と継続音を停止する。
    private void StopContinuousSounds()
    {
        diggingFade = default;
        surfaceLayerFade = default;
        enemyDamageFade = default;
        SetPlayback(terrainApproachSource, default, 0f, 1f);
        SetPlayback(surfaceLayerSource, default, 0f, 1f);
        SetPlayback(enemyDamageSource, default, 0f, 1f);
        SetPlayback(idleEngineSource, default, 0f, 1f);
        SetPlayback(revEngineSource, default, 0f, 1f);
        SetPlayback(diggingSource, default, 0f, 1f);
        SetPlayback(enemyDiggingStartSource, default, 0f, 1f);
    }

    // ゴール後にフェードやシーン遷移を待つ間、プレイヤーSEを止めた状態にする。
    internal void StopForGoal()
    {
        goalReached = true;
        StopGameplaySounds();
    }

    // 操作停止・ゴール・無効化で、再生中の単発音とループ音をすべて停止する。
    private void StopGameplaySounds()
    {
        StopContinuousSounds();
        if (oneShotSource != null && oneShotSource.isPlaying) oneShotSource.Stop();
        nextFootstepTime = 0d;
        nextDamageTime = 0d;
    }

    // コンポーネントを無効にしたとき、音と再生間隔を初期化する。
    private void OnDisable()
    {
        StopGameplaySounds();
    }
}
