using UnityEngine;
using UnityEngine.Audio;

/// <summary>敵の死亡確定時に死亡SEを再生する。</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(EnemyHealth))]
public sealed class EnemyDeathSound : MonoBehaviour
{
    private const float MinPlaybackSpeed = 0.01f;
    private const float MaxPlaybackSpeed = 3f;

    [SerializeField] private AudioClip deathSoundClip = null;
    [SerializeField] private AudioMixerGroup outputMixerGroup = null;

    [SerializeField, Range(0f, 1f)] private float deathSoundVolume = 1f;

    [SerializeField, Range(MinPlaybackSpeed, MaxPlaybackSpeed)]
    private float deathSoundPlaybackSpeed = 1f;

    private EnemyHealth enemyHealth;

    private void Awake()
    {
        enemyHealth = GetComponent<EnemyHealth>();
        if (enemyHealth != null)
        {
            // 死亡通知中に本体が無効化されても受信できるよう、破棄時まで購読する。
            enemyHealth.Died += PlayDeathSound;
        }
    }

    private void OnDestroy()
    {
        if (enemyHealth != null)
        {
            enemyHealth.Died -= PlayDeathSound;
        }
    }

    private void PlayDeathSound()
    {
        if (this == null || !enabled || deathSoundClip == null)
            return;

        float speed = deathSoundPlaybackSpeed;
        if (!float.IsFinite(speed) || speed <= 0f)
            speed = 1f;

        float volume = float.IsFinite(deathSoundVolume) ? Mathf.Clamp01(deathSoundVolume) : 1f;

        EnemyDeathSoundPlayback.Play(
            gameObject.scene,
            deathSoundClip,
            outputMixerGroup,
            Mathf.Clamp(speed, MinPlaybackSpeed, MaxPlaybackSpeed),
            volume);
    }
}
