using UnityEngine;
using UnityEngine.Audio;

namespace Project.InGame.Boss
{
    /// <summary>ボスのSEを攻撃・命中・移動のタイミングに合わせて再生する。</summary>
    [DisallowMultipleComponent]
    public sealed class BossSoundPlayer : MonoBehaviour
    {
        [SerializeField] private AudioMixerGroup outputMixerGroup;
        [SerializeField, Range(0f, 1f)] private float volume = 0.8f;

        [Header("本体・盾")]
        [SerializeField] private AudioClip footstep;
        [SerializeField] private AudioClip bodyHit;
        [SerializeField] private AudioClip defeat;
        [SerializeField] private AudioClip shieldHit;
        [SerializeField] private AudioClip shieldBreak;
        [SerializeField] private AudioClip shieldRegenerate;

        [Header("突き・縦切り・レーザー")]
        [SerializeField] private AudioClip thrustWindup;
        [SerializeField] private AudioClip thrust;
        [SerializeField] private AudioClip verticalSlashWindup;
        [SerializeField] private AudioClip verticalSlash;
        [SerializeField] private AudioClip laserCharge;
        [SerializeField] private AudioClip laserShot;

        [Header("盾叩きつけ")]
        [SerializeField] private AudioClip shieldSlamWindup;
        [SerializeField] private AudioClip shieldSlamDrop;
        [SerializeField] private AudioClip shieldSlamImpact;

        [Header("盾投げ・帰還")]
        [Tooltip("溜め・投擲・着地の個別SEを、タイミング収録済みの通しSEで置き換えます。")]
        [SerializeField] private bool useFullShieldThrowSound;
        [SerializeField] private AudioClip shieldThrowFull;
        [SerializeField] private AudioClip shieldThrowWindup;
        [SerializeField] private AudioClip shieldThrow;
        [SerializeField] private AudioClip shieldThrowImpact;
        [SerializeField] private AudioClip shieldRecallCue;
        [SerializeField] private AudioClip shieldRecallLoop;
        [SerializeField] private AudioClip shieldCatch;

        private AudioSource oneShots;
        private AudioSource windupSource;
        private AudioSource recallSource;
        private bool playingFullThrow;

        private void Awake()
        {
            oneShots = CreateSource(loop: false);
            windupSource = CreateSource(loop: false);
            recallSource = CreateSource(loop: true);
        }

        internal void BeginAttack(BossAttackType type)
        {
            playingFullThrow = type == BossAttackType.ShieldThrow && useFullShieldThrowSound && shieldThrowFull != null;
            AudioClip clip = type switch
            {
                BossAttackType.Thrust => thrustWindup,
                BossAttackType.VerticalSlash => verticalSlashWindup,
                BossAttackType.ShieldBash => shieldSlamWindup,
                BossAttackType.ShieldThrow => playingFullThrow ? shieldThrowFull : shieldThrowWindup,
                BossAttackType.Laser => laserCharge,
                _ => null
            };
            PlayOnSource(windupSource, clip);
        }

        internal void PlayAttackAction(BossAttackType type)
        {
            if (type == BossAttackType.ShieldThrow && playingFullThrow)
                return;

            windupSource?.Stop();
            PlayOneShot(type switch
            {
                BossAttackType.Thrust => thrust,
                BossAttackType.VerticalSlash => verticalSlash,
                BossAttackType.ShieldBash => shieldSlamDrop,
                BossAttackType.ShieldThrow => shieldThrow,
                BossAttackType.Laser => laserShot,
                _ => null
            });
        }

        internal void EndAttack()
        {
            windupSource?.Stop();
            playingFullThrow = false;
        }

        internal void PlayShieldThrowImpact()
        {
            if (!playingFullThrow)
                PlayOneShot(shieldThrowImpact);
        }

        internal void PlayFootstep() => PlayOneShot(footstep);
        internal void PlayBodyHit() => PlayOneShot(bodyHit);
        internal void PlayShieldHit() => PlayOneShot(shieldHit);
        internal void PlayShieldBreak() => PlayOneShot(shieldBreak);
        internal void PlayShieldRegenerate() => PlayOneShot(shieldRegenerate);
        internal void PlayShieldSlamImpact() => PlayOneShot(shieldSlamImpact);
        internal void PlayShieldRecallCue() => PlayOneShot(shieldRecallCue);
        internal void StartShieldRecall() => PlayOnSource(recallSource, shieldRecallLoop);
        internal void StopShieldRecall() => recallSource?.Stop();
        internal void PlayShieldCatch() => PlayOneShot(shieldCatch);

        internal void PlayDefeat()
        {
            // 本体が非表示・無効になった後も、既存の死亡SE再生処理で音を最後まで鳴らす。
            if (isActiveAndEnabled && defeat != null)
                EnemyDeathSoundPlayback.Play(gameObject.scene, defeat, outputMixerGroup, 1f, volume);
        }

        private void PlayOneShot(AudioClip clip)
        {
            if (isActiveAndEnabled && oneShots != null && clip != null && volume > 0f)
                oneShots.PlayOneShot(clip, volume);
        }

        private void PlayOnSource(AudioSource source, AudioClip clip)
        {
            if (!isActiveAndEnabled || source == null || clip == null || volume <= 0f)
                return;

            source.clip = clip;
            source.volume = volume;
            source.Play();
        }

        private AudioSource CreateSource(bool loop)
        {
            AudioSource source = gameObject.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 0f;
            source.outputAudioMixerGroup = outputMixerGroup;
            source.loop = loop;
            return source;
        }

        private void OnDisable()
        {
            EndAttack();
            StopShieldRecall();
            oneShots?.Stop();
        }
    }
}
