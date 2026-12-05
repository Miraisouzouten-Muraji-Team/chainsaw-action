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
    private AudioSource enemyDiggingStartSource;
    private double nextFootstepTime;
    private double nextDamageTime;
    private uint? lastPlayedTerrainContactEntry;
    private uint? lastEnemyDiggingEntry;

    // 一回再生・エンジンの2レイヤー・食い込み用に、独立した再生元を用意する。
    private void Awake()
    {
        controller = GetComponent<SensorPlayerController>();
        digging = GetComponent<SensorChainsawDigging>();
        playerAnimator = GetComponent<PlayerAnimator>();
        accelerator = GetComponentInChildren<ChainsawAccelerator>(true);
        oneShotSource = CreateSource(false);
        idleEngineSource = CreateSource(true);
        revEngineSource = CreateSource(true);
        diggingSource = CreateSource(true);
        enemyDiggingStartSource = CreateSource(false);
    }

    // アクセル値と食い込み面に合わせて各ループ音を更新する。
    private void LateUpdate()
    {
        if (soundData == null || controller == null || !controller.isActiveAndEnabled)
        {
            StopContinuousSounds();
            nextFootstepTime = 0d;
            return;
        }

        float power = accelerator != null && accelerator.isActiveAndEnabled ? accelerator.PowerRatio : 0f;
        float pitch = Mathf.Lerp(soundData.IdleEnginePitch, soundData.MaxEnginePitch, power);
        PlayerSoundData.Cue idle = soundData.IdleEngine;
        PlayerSoundData.Cue rev = soundData.RevEngine;
        SetPlayback(idleEngineSource, idle, rev.Clip != null ? 1f - power : 1f, pitch);
        SetPlayback(revEngineSource, rev, idle.Clip != null ? power : 1f, pitch);

        UpdateDiggingSound();
    }

    // 地形に接触するまでは、食い込み中のループ音を接触前SEに置き換える。
    private void UpdateDiggingSound()
    {
        PlayerSoundData.Cue cue = default;
        if (digging != null && digging.isActiveAndEnabled)
        {
            if (digging.Surface == ChainsawSurface.Enemy && !digging.IsWeakEnemyAttack)
            {
                UpdateEnemyDiggingSound();
                return;
            }

            PlayerSoundData.Cue approach = soundData.TerrainDiggingApproach;
            if (approach.Clip != null && approach.Volume > 0f && digging.IsRequested &&
                digging.Surface != ChainsawSurface.Enemy && playerAnimator != null &&
                playerAnimator.IsDiggingApproachActive(waitingForContact: !digging.IsDigging))
            {
                cue = approach;
            }
            else if (digging.IsDigging)
            {
                cue = soundData.TerrainDigging;
            }
        }
        SetPlayback(enemyDiggingStartSource, default, 0f, 1f);
        SetPlayback(diggingSource, cue, 1f, 1f);
    }

    // 新しく敵に食い込んだフレームで開始音とループ音の両方を再生する。
    private void UpdateEnemyDiggingSound()
    {
        uint entry = digging.EnemyDiggingEntryVersion;
        if (lastEnemyDiggingEntry != entry)
        {
            lastEnemyDiggingEntry = entry;
            enemyDiggingStartSource.Stop();
            diggingSource.Stop();
            SetPlayback(enemyDiggingStartSource, soundData.EnemyDiggingStart, 1f, 1f);
        }

        SetPlayback(diggingSource, soundData.EnemyDigging, 1f, 1f);
    }

    // アニメーションイベントで指定した位置で、移動食い込み一回につき一度だけ鳴らす。
    internal void PlayTerrainTipContact()
    {
        if (!isActiveAndEnabled || soundData == null || digging == null || !digging.IsMovementDigging) return;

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
        if (soundData != null) TryPlayOneShot(soundData.WeakAttackDiggingHit);
    }

    internal void PlayWeakAttackFinisher()
    {
        if (soundData != null) TryPlayOneShot(soundData.WeakAttackFinisher);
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

    // 無効な素材は無視し、他のループ音を止めずに単発音を重ねる。
    private bool TryPlayOneShot(PlayerSoundData.Cue cue)
    {
        if (!isActiveAndEnabled || oneShotSource == null || cue.Clip == null || cue.Volume <= 0f) return false;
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

    // 退場や操作停止に合わせ、食い込みの開始音と継続音を停止する。
    private void StopContinuousSounds()
    {
        SetPlayback(idleEngineSource, default, 0f, 1f);
        SetPlayback(revEngineSource, default, 0f, 1f);
        SetPlayback(diggingSource, default, 0f, 1f);
        SetPlayback(enemyDiggingStartSource, default, 0f, 1f);
    }

    // コンポーネントを無効にしたとき、音と間隔の状態を初期化する。
    private void OnDisable()
    {
        StopContinuousSounds();
        if (oneShotSource != null) oneShotSource.Stop();
        nextFootstepTime = 0d;
        nextDamageTime = 0d;
    }
}
