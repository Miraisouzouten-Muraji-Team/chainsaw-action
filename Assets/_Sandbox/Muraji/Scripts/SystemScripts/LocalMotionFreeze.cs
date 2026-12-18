using System;
using System.Collections.Generic;
using UnityEngine;
using Project.InGame.Boss;

/// <summary>
/// Temporarily freezes motion on this GameObject (and optionally its descendants).
/// Never modifies Time.timeScale or components outside the selected hierarchy.
/// Unity 6 / 3D physics.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(10000)]
[AddComponentMenu("Muraji/Local Motion Freeze")]
public sealed class LocalMotionFreeze : MonoBehaviour
{
    [Header("Freeze")]
    [SerializeField, Min(0f)] private float freezeDuration = 2f;
    [SerializeField] private bool freezeOnEnable = true;
    [Tooltip("Stop the boss state machine without disabling the boss or its shield controllers.")]
    [SerializeField] private bool pauseBossActions = true;
    [SerializeField] private bool includeChildren = true;
    [Tooltip("If enabled, the duration counts real time even when the game is paused.")]
    [SerializeField] private bool useUnscaledTime = true;

    [Header("Motion")]
    [SerializeField] private bool freezeAnimators = true;
    [SerializeField] private bool freezeParticles = true;
    [Tooltip("Restore the pre-freeze linear and angular velocity of dynamic rigidbodies.")]
    [SerializeField] private bool resumePreviousVelocity = true;
    [Tooltip("Optional: movement scripts on this object or its children to disable during the freeze. Boss components are managed separately and will not be disabled.")]
    [SerializeField] private MonoBehaviour[] movementScripts = Array.Empty<MonoBehaviour>();

    private struct PoseState
    {
        public Transform Target;
        public Transform Parent;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 LocalScale;
    }

    private struct BodyState
    {
        public Rigidbody Target;
        public RigidbodyConstraints Constraints;
        public RigidbodyInterpolation Interpolation;
        public bool WasKinematic;
        public Vector3 Velocity;
        public Vector3 AngularVelocity;
        public bool WasSleeping;
    }

    private struct AnimatorState
    {
        public Animator Target;
        public float Speed;
    }

    private struct ParticleState
    {
        public ParticleSystem Target;
        public float Speed;
    }

    private sealed class BossPauseState
    {
        public BossController Target;
        public bool ResumeIdle;
    }

    private readonly List<BossPauseState> pausedBosses = new List<BossPauseState>();

    private readonly List<PoseState> poses = new List<PoseState>();
    private readonly List<BodyState> bodies = new List<BodyState>();
    private readonly List<AnimatorState> animators = new List<AnimatorState>();
    private readonly List<ParticleState> particles = new List<ParticleState>();
    private readonly List<MonoBehaviour> disabledScripts = new List<MonoBehaviour>();

    private bool frozen;
    private bool readyForCapture;
    private float pendingSeconds;
    private bool frozenIncludesChildren;
    private bool frozenUsesUnscaledTime;
    private bool frozenResumeVelocity;
    private double deadline;

    public bool IsFrozen => frozen || pendingSeconds > 0f;
    public float RemainingTime => frozen ? (float)Math.Max(0d, deadline - Clock) : pendingSeconds;
    private double Clock => frozenUsesUnscaledTime ? Time.unscaledTimeAsDouble : Time.timeAsDouble;

    private void OnEnable()
    {
        readyForCapture = false;
        // BossController.Start attaches ShieldSocket and the sword to their
        // humanoid bones. Do not capture their prefab-space poses in OnEnable.
        if (Application.isPlaying && freezeOnEnable)
            StartFreeze();
    }

    /// <summary>Freeze for the duration specified in the Inspector.</summary>
    public void StartFreeze()
    {
        FreezeFor(freezeDuration);
    }

    /// <summary>Freeze or restart the timer without recapturing an already frozen pose.</summary>
    public void FreezeFor(float seconds)
    {
        if (!Application.isPlaying || !isActiveAndEnabled || float.IsNaN(seconds) || float.IsInfinity(seconds))
            return;

        if (seconds <= 0f)
        {
            ReleaseFreeze();
            return;
        }

        if (frozen)
        {
            deadline = Clock + seconds;
            return;
        }

        // Wait for the first LateUpdate: Start and the first animation pose
        // have run, including the boss's runtime weapon/socket parenting.
        if (!readyForCapture)
        {
            pendingSeconds = seconds;
            return;
        }

        BeginFreeze(seconds);
    }

    private void BeginFreeze(float seconds)
    {
        frozenIncludesChildren = includeChildren;
        frozenUsesUnscaledTime = useUnscaledTime;
        frozenResumeVelocity = resumePreviousVelocity;
        deadline = Clock + seconds;
        frozen = true;

        // Stop boss AI without invoking BossController.OnDisable (which cancels
        // shield restoration and removes its health bar). Exit the old state
        // before recording poses, since exiting an attack may settle its shield.
        if (pauseBossActions)
        {
            foreach (BossController boss in GetTargets<BossController>())
            {
                if (!boss.isActiveAndEnabled || boss.Health == null || boss.Health.IsDead)
                    continue;
                pausedBosses.Add(new BossPauseState { Target = boss });
            }
            HoldBossActions();
        }

        // Disable only explicitly chosen, non-boss movement scripts. Take
        // snapshots after callbacks have settled their final starting poses.
        if (movementScripts != null)
        {
            foreach (MonoBehaviour script in movementScripts)
            {
                if (!frozen) return;
                if (script == null || script is LocalMotionFreeze || !script.enabled ||
                    !InScope(script.transform) || IsBossComponent(script))
                    continue;
                disabledScripts.Add(script);
                script.enabled = false;
            }
        }

        if (!frozen) return;

        foreach (Transform item in GetTargets<Transform>())
        {
            bool root = item == transform;
            poses.Add(new PoseState
            {
                Target = item,
                Parent = item.parent,
                Position = root ? item.position : item.localPosition,
                Rotation = root ? item.rotation : item.localRotation,
                LocalScale = item.localScale
            });
        }

        foreach (Rigidbody body in GetTargets<Rigidbody>())
        {
            bool kinematic = body.isKinematic;
            bodies.Add(new BodyState
            {
                Target = body,
                Constraints = body.constraints,
                Interpolation = body.interpolation,
                WasKinematic = kinematic,
                Velocity = kinematic ? Vector3.zero : body.linearVelocity,
                AngularVelocity = kinematic ? Vector3.zero : body.angularVelocity,
                WasSleeping = !kinematic && body.IsSleeping()
            });
        }

        if (freezeAnimators)
        {
            foreach (Animator animator in GetTargets<Animator>())
                animators.Add(new AnimatorState { Target = animator, Speed = animator.speed });
        }

        if (freezeParticles)
        {
            foreach (ParticleSystem particle in GetTargets<ParticleSystem>())
                particles.Add(new ParticleState { Target = particle, Speed = particle.main.simulationSpeed });
        }

        if (frozen)
            ApplyFreeze();
    }

    private T[] GetTargets<T>() where T : Component
    {
        return frozenIncludesChildren ? GetComponentsInChildren<T>(true) : GetComponents<T>();
    }

    private bool InScope(Transform item)
    {
        return item != null && (item == transform || (frozenIncludesChildren && item.IsChildOf(transform)));
    }

    private static bool IsBossComponent(MonoBehaviour script)
    {
        // The boss's component lifecycle is not a pause interface. In
        // particular ShieldController.OnDisable cancels regeneration,
        // and ShieldMotionController.OnDisable cancels and snaps the shield.
        return script.GetType().Namespace == typeof(BossController).Namespace;
    }

    private void HoldBossActions()
    {
        foreach (BossPauseState state in pausedBosses)
        {
            BossController boss = state.Target;
            if (boss == null || !boss.isActiveAndEnabled || !InScope(boss.transform) ||
                boss.Health == null || boss.Health.IsDead || boss.StateMachine == null)
                continue;

            // A null state means no state Tick is executed. BossController
            // remains enabled, so its HP, sockets and shield remain managed.
            // If a new player spawns during the freeze, it may enter Idle again.
            if (!boss.StateMachine.CurrentType.HasValue ||
                boss.StateMachine.CurrentType == BossStateType.Dead)
                continue;

            state.ResumeIdle = true;
            boss.StateMachine.Stop();
            boss.ClearSelectedAttack();
            boss.PhysicsMotor?.EndScriptedMotion();
        }
    }

    private bool HasDeadBoss()
    {
        foreach (BossPauseState state in pausedBosses)
        {
            if (state.Target != null && state.Target.Health != null && state.Target.Health.IsDead)
                return true;
        }
        return false;
    }

    private void FixedUpdate()
    {
        if (!frozen) return;
        if (HasDeadBoss())
        {
            ReleaseFreeze();
            return;
        }
        HoldBossActions();
        ApplyFreeze();
    }

    private void LateUpdate()
    {
        readyForCapture = true;
        if (!frozen && pendingSeconds > 0f)
        {
            float seconds = pendingSeconds;
            pendingSeconds = 0f;
            BeginFreeze(seconds);
        }

        if (!frozen) return;
        if (HasDeadBoss())
        {
            ReleaseFreeze();
            return;
        }

        // Runs after ordinary movement and animator updates.
        HoldBossActions();
        ApplyFreeze();
        if (Clock >= deadline)
            ReleaseFreeze();
    }

    private void ApplyFreeze()
    {
        foreach (AnimatorState state in animators)
        {
            if (state.Target != null && InScope(state.Target.transform))
                state.Target.speed = 0f;
        }

        foreach (ParticleState state in particles)
        {
            if (state.Target == null || !InScope(state.Target.transform)) continue;
            var main = state.Target.main;
            main.simulationSpeed = 0f;
        }

        foreach (BodyState state in bodies)
        {
            Rigidbody body = state.Target;
            if (body == null || !InScope(body.transform)) continue;

            // Keep the original kinematic setting: legacy controllers may still write velocity.
            body.constraints = RigidbodyConstraints.FreezeAll;
            body.interpolation = RigidbodyInterpolation.None;
            if (!body.isKinematic)
            {
                if (body.linearVelocity.sqrMagnitude > 0f)
                    body.linearVelocity = Vector3.zero;
                if (body.angularVelocity.sqrMagnitude > 0f)
                    body.angularVelocity = Vector3.zero;
            }
        }

        // Unity returns the root before its descendants. Preserve the root's world-space
        // pose; descendants retain their local pose relative to the frozen hierarchy.
        for (int i = 0; i < poses.Count; i++)
        {
            PoseState pose = poses[i];
            Transform item = pose.Target;
            if (!InScope(item)) continue;

            // A local position/scale only belongs to the captured parent.
            // Never apply an old socket pose in a different bone coordinate
            // system. Accept the new local pose when it is reparented.
            if (item != transform && item.parent != pose.Parent)
            {
                pose.Parent = item.parent;
                pose.Position = item.localPosition;
                pose.Rotation = item.localRotation;
                pose.LocalScale = item.localScale;
                poses[i] = pose;
                continue;
            }

            if (item == transform)
            {
                if (item.position != pose.Position || item.rotation != pose.Rotation)
                    item.SetPositionAndRotation(pose.Position, pose.Rotation);
            }
            else
            {
                if (item.localPosition != pose.Position) item.localPosition = pose.Position;
                if (item.localRotation != pose.Rotation) item.localRotation = pose.Rotation;
            }

            if (item.localScale != pose.LocalScale) item.localScale = pose.LocalScale;
        }

        // Also correct the physics pose if a script moved a rigidbody directly.
        foreach (BodyState state in bodies)
        {
            Rigidbody body = state.Target;
            if (body == null || !InScope(body.transform)) continue;
            Transform item = body.transform;
            if (body.position != item.position) body.position = item.position;
            if (body.rotation != item.rotation) body.rotation = item.rotation;
        }
    }

    /// <summary>Release early and restore the component settings captured at freeze start.</summary>
    public void ReleaseFreeze()
    {
        pendingSeconds = 0f;
        if (!frozen) return;

        bool bossDied = HasDeadBoss();
        frozen = false;

        foreach (BodyState state in bodies)
        {
            Rigidbody body = state.Target;
            if (body == null) continue;
            // Boss defeat freezes position itself. Do not undo that lock.
            BossController deadBoss = body.GetComponent<BossController>();
            body.constraints = deadBoss != null && deadBoss.Health != null && deadBoss.Health.IsDead
                ? state.Constraints | RigidbodyConstraints.FreezePosition
                : state.Constraints;
            body.interpolation = state.Interpolation;

            if (!body.isKinematic && !state.WasKinematic)
            {
                body.linearVelocity = frozenResumeVelocity && !bossDied ? state.Velocity : Vector3.zero;
                body.angularVelocity = frozenResumeVelocity && !bossDied ? state.AngularVelocity : Vector3.zero;
                if (state.WasSleeping) body.Sleep();
                else body.WakeUp();
            }
        }

        foreach (AnimatorState state in animators)
        {
            if (state.Target != null)
                state.Target.speed = state.Speed;
        }

        foreach (ParticleState state in particles)
        {
            if (state.Target == null) continue;
            var main = state.Target.main;
            main.simulationSpeed = state.Speed;
        }

        // Clear everything before enabling scripts; their OnEnable methods may invoke code.
        MonoBehaviour[] toEnable = disabledScripts.ToArray();
        BossPauseState[] toResume = pausedBosses.ToArray();
        pausedBosses.Clear();
        poses.Clear();
        bodies.Clear();
        animators.Clear();
        particles.Clear();
        disabledScripts.Clear();

        foreach (MonoBehaviour script in toEnable)
        {
            if (script != null && !script.enabled)
                script.enabled = true;
        }

        // Resume from the normal idle state instead of re-entering an
        // interrupted attack or rerunning the entire BossController lifecycle.
        foreach (BossPauseState state in toResume)
        {
            BossController boss = state.Target;
            if (!state.ResumeIdle || boss == null || !boss.isActiveAndEnabled ||
                boss.Health == null || boss.Health.IsDead || boss.StateMachine == null ||
                boss.StateMachine.CurrentType.HasValue || boss.Player == null ||
                !boss.Player.gameObject.activeInHierarchy)
                continue;

            PlayerHealth playerHealth = boss.Player.GetComponentInChildren<PlayerHealth>(true);
            SensorPlayerController playerController = boss.Player.GetComponent<SensorPlayerController>();
            if ((playerHealth != null && playerHealth.IsDead) ||
                (playerController != null && !playerController.isActiveAndEnabled))
                continue;

            boss.StateMachine.ChangeState(BossStateType.Idle);
        }
    }

    private void OnDisable()
    {
        readyForCapture = false;
        ReleaseFreeze();
    }
}
