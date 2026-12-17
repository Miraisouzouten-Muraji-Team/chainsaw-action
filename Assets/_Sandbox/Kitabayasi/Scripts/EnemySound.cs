using System;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Serialization;

/// <summary>各敵のワンショットSEを管理する。</summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(EnemyStateMachine))]
public sealed class EnemySound : MonoBehaviour
{
    private const float MIN_DRONE_TURN_SPEED = 0.5f;
    private const float DRONE_REVERSAL_DOT = -0.5f; // 120度以上の切り返し。
    private const double DRONE_TURN_DIRECTION_MEMORY = 0.25;
    private const double DRONE_TURN_COOLDOWN = 0.35;

    [Serializable]
    private struct Cue
    {
        public AudioClip clip;
        [Range(0f, 1f)] public float volume;
    }

    [SerializeField] private AudioMixerGroup outputMixerGroup;
    [SerializeField] private Cue alert;

    [Header("突進エネミー")]
    [SerializeField] private Cue footstepRight;
    [SerializeField] private Cue footstepLeft;
    [SerializeField] private Cue chargeWindup;
    [SerializeField] private Cue charge;
    [SerializeField] private Cue crash;

    [Header("ドローン")]
    [FormerlySerializedAs("hoverLoop")]
    [SerializeField] private Cue droneTurn;
    [SerializeField] private Cue diveWindup;
    [SerializeField] private Cue dive;

    [Header("射撃エネミー")]
    [SerializeField] private Cue aimWindup;
    [SerializeField] private Cue shotWindup;
    [SerializeField] private Cue shot;

    private EnemyStateMachine stateMachine;
    private AudioSource oneShotSource;
    private AudioSource droneTurnSource;
    private Vector2 lastDroneMoveDirection;
    private double lastDroneMoveTime = double.NegativeInfinity;
    private double nextDroneTurnTime = double.NegativeInfinity;
    private int lastRightFootstepFrame = -1;
    private int lastLeftFootstepFrame = -1;
    private float lastCrashFixedTime = float.NegativeInfinity;

    private bool CanTrackDroneTurn => droneTurnSource != null && isActiveAndEnabled && stateMachine.CanPlaySound;

    private void Awake()
    {
        stateMachine = GetComponent<EnemyStateMachine>();
        oneShotSource = CreateSource();

        if (droneTurn.clip != null)
        {
            droneTurnSource = CreateSource();
            droneTurnSource.spatialBlend = 1f;
            droneTurnSource.dopplerLevel = 0f;
            droneTurnSource.rolloffMode = AudioRolloffMode.Linear;
            droneTurnSource.minDistance = 5f;
            droneTurnSource.maxDistance = 25f;
        }
    }

    private void OnDisable() => StopPlayback();

    internal void ObserveDroneMovement(Vector2 velocity)
    {
        if (!CanTrackDroneTurn || velocity.sqrMagnitude < MIN_DRONE_TURN_SPEED * MIN_DRONE_TURN_SPEED)
        {
            return;
        }

        Vector2 direction = velocity.normalized;
        double now = Time.fixedTimeAsDouble;
        TryPlayDroneTurn(direction, now);
        lastDroneMoveDirection = direction;
        lastDroneMoveTime = now;
    }

    internal void PlayDronePatrolTurn(Vector2 nextDirection)
    {
        if (!CanTrackDroneTurn)
        {
            return;
        }

        TryPlayDroneTurn(nextDirection, Time.fixedTimeAsDouble);
        // 回転後に逆向きの移動を始めても、同じ折り返しでは鳴らさない。
        lastDroneMoveTime = double.NegativeInfinity;
    }

    private void TryPlayDroneTurn(Vector2 direction, double now)
    {
        if (now - lastDroneMoveTime > DRONE_TURN_DIRECTION_MEMORY ||
            Vector2.Dot(lastDroneMoveDirection, direction) > DRONE_REVERSAL_DOT ||
            now < nextDroneTurnTime || droneTurnSource.isPlaying ||
            droneTurn.clip == null || droneTurn.volume <= 0f)
        {
            return;
        }

        nextDroneTurnTime = now + DRONE_TURN_COOLDOWN;
        droneTurnSource.PlayOneShot(droneTurn.clip, droneTurn.volume);
    }

    internal void PlayAlert() => Play(alert);
    internal void PlayChargeWindup() => Play(chargeWindup);
    internal void PlayCharge() => Play(charge);
    internal void PlayDiveWindup() => Play(diveWindup);
    internal void PlayDive() => Play(dive);
    internal void PlayAimWindup() => Play(aimWindup);
    internal void PlayShotWindup() => Play(shotWindup);
    internal void PlayShot() => Play(shot);
    internal void PlayRightFootstep() => PlayFootstep(footstepRight, ref lastRightFootstepFrame);
    internal void PlayLeftFootstep() => PlayFootstep(footstepLeft, ref lastLeftFootstepFrame);

    internal void PlayCrash()
    {
        // Sweepと接触通知が同じ物理ステップで重なった場合は1回だけ鳴らす。
        if (lastCrashFixedTime == Time.fixedTime)
        {
            return;
        }

        lastCrashFixedTime = Time.fixedTime;
        Play(crash);
    }

    private void PlayFootstep(Cue cue, ref int lastFrame)
    {
        if (lastFrame == Time.frameCount || stateMachine == null || !stateMachine.CanPlayPatrolFootstep)
        {
            return;
        }

        lastFrame = Time.frameCount;
        Play(cue);
    }

    private void Play(Cue cue)
    {
        if (isActiveAndEnabled && oneShotSource != null && stateMachine.CanPlaySound &&
            cue.clip != null && cue.volume > 0f)
        {
            oneShotSource.PlayOneShot(cue.clip, cue.volume);
        }
    }

    private AudioSource CreateSource()
    {
        AudioSource source = gameObject.AddComponent<AudioSource>();
        source.playOnAwake = false;
        source.spatialBlend = 0f;
        source.outputAudioMixerGroup = outputMixerGroup;
        return source;
    }

    internal void StopPlayback()
    {
        if (oneShotSource != null)
        {
            oneShotSource.Stop();
        }

        if (droneTurnSource != null)
        {
            droneTurnSource.Stop();
            lastDroneMoveTime = double.NegativeInfinity;
        }
    }
}

