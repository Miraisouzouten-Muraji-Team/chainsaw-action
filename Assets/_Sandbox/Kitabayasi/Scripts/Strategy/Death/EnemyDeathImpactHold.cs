using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;

// エリアの再生確定と表示側の終了処理が済んだ後、同じフレームの描画前に再開する。
[DefaultExecutionOrder(32000)]
[AddComponentMenu("")]
internal sealed class EnemyDeathImpactHold : MonoBehaviour
{
    // 表示側に再生状態の公開APIがないため、既存の所有エリアを読み取る。
    // ownerは撮影予約時に設定され、通常画面への復帰やキャンセルに伴い解除される。
    private static readonly FieldInfo DisplayOwner = typeof(LastEnemyImpactDisplay)
        .GetField("owner", BindingFlags.Instance | BindingFlags.NonPublic);

    private LastEnemyImpactDisplay[] displays;
    private Scene hitScene;
    private Action continuation;
    private Func<bool> prepareDuringHold;
    private int captureFrame;
    private Vector3 positionAtHit;
    private Quaternion rotationAtHit;
    private (Transform target, Vector3 position, Quaternion rotation, Vector3 scale)[] localPose;
    private (Animator animator, float speed)[] animatorSpeeds;
    private Rigidbody body;
    private bool wasKinematic;
    private RigidbodyInterpolation interpolation;
    private CollisionDetectionMode collisionMode;
    private Vector3 velocity;
    private Vector3 angularVelocity;

    internal bool IsHolding => displays != null;

    internal static EnemyDeathImpactHold TryCapture(EnemyHealth enemy)
    {
        Scene scene = enemy.gameObject.scene;
        LastEnemyImpactDisplay[] coveringDisplays = Array.FindAll(
            FindObjectsByType<LastEnemyImpactDisplay>(FindObjectsSortMode.None),
            display => IsCoveringScene(display, scene));
        if (coveringDisplays.Length == 0)
            return null;

        var hold = enemy.gameObject.AddComponent<EnemyDeathImpactHold>();
        hold.displays = coveringDisplays;
        hold.hitScene = scene;
        hold.captureFrame = Time.frameCount;
        hold.positionAtHit = enemy.transform.position;
        hold.rotationAtHit = enemy.transform.rotation;

        // Damage/Attack Stateの終了時に巻き戻る傾きや盾の位置も、致死打時点で保存する。
        Transform[] hierarchy = enemy.GetComponentsInChildren<Transform>(true);
        hold.localPose = new (Transform, Vector3, Quaternion, Vector3)[hierarchy.Length];
        for (int i = 0; i < hierarchy.Length; i++)
        {
            Transform target = hierarchy[i];
            hold.localPose[i] = (target, target.localPosition, target.localRotation, target.localScale);
        }

        return hold;
    }

    private static bool IsCoveringScene(LastEnemyImpactDisplay display, Scene scene) =>
        display != null && display.isActiveAndEnabled &&
        DisplayOwner?.GetValue(display) is LastEnemyImpactArea owner && owner != null &&
        owner.gameObject.scene == scene;

    internal void FreezePose()
    {
        body = GetComponent<Rigidbody>();
        if (body != null)
        {
            wasKinematic = body.isKinematic;
            interpolation = body.interpolation;
            collisionMode = body.collisionDetectionMode;
            if (!wasKinematic)
            {
                velocity = body.linearVelocity;
                angularVelocity = body.angularVelocity;
            }
            body.collisionDetectionMode = CollisionDetectionMode.Discrete;
            body.isKinematic = true;
            body.interpolation = RigidbodyInterpolation.None;
        }

        Animator[] animators = GetComponentsInChildren<Animator>(true);
        animatorSpeeds = new (Animator, float)[animators.Length];
        for (int i = 0; i < animators.Length; i++)
        {
            Animator animator = animators[i];
            animatorSpeeds[i] = (animator, animator.speed);
            animator.speed = 0f;
        }

        ApplyPose();
    }

    internal void ContinueWith(Action action, Func<bool> prepare = null)
    {
        continuation = action;
        prepareDuringHold = prepare;
    }

    private void ApplyPose()
    {
        foreach (var (target, position, rotation, scale) in localPose)
        {
            if (target == null)
                continue;
            if (target != transform && !target.IsChildOf(transform))
                continue;
            if (target != transform && (target.localPosition != position || target.localRotation != rotation))
                target.SetLocalPositionAndRotation(position, rotation);
            if (target.localScale != scale)
                target.localScale = scale;
        }

        if (body != null)
        {
            if (body.position != positionAtHit) body.position = positionAtHit;
            if (body.rotation != rotationAtHit) body.rotation = rotationAtHit;
        }
        if (transform.position != positionAtHit || transform.rotation != rotationAtHit)
            transform.SetPositionAndRotation(positionAtHit, rotationAtHit);
    }

    private void LateUpdate()
    {
        if (!IsHolding)
            return;

        ApplyPose();
        foreach (LastEnemyImpactDisplay display in displays)
        {
            if (IsCoveringScene(display, hitScene))
            {
                // 最初の撮影フレームを通過してから、表示を伴わない分割を進める。
                if (prepareDuringHold != null && Time.frameCount > captureFrame)
                {
                    try
                    {
                        if (prepareDuringHold()) prepareDuringHold = null;
                    }
                    catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
                    {
                        prepareDuringHold = null;
                        Debug.LogException(exception, this);
                    }
                }
                return;
            }
        }

        Action beginDeathEffect = continuation;
        Cancel();
        try
        {
            beginDeathEffect?.Invoke();
        }
        catch (Exception exception) when (EnemyDeathException.IsRecoverable(exception))
        {
            Debug.LogException(exception, this);
        }
    }

    internal void Cancel()
    {
        ReleasePose();
        Destroy(this);
    }

    private void OnDisable() => ReleasePose();

    private void ReleasePose()
    {
        displays = null;
        localPose = null;
        continuation = null;
        prepareDuringHold = null;

        if (body != null)
        {
            body.isKinematic = wasKinematic;
            body.collisionDetectionMode = collisionMode;
            body.interpolation = interpolation;
            if (!wasKinematic)
            {
                body.linearVelocity = velocity;
                body.angularVelocity = angularVelocity;
            }
        }
        body = null;

        if (animatorSpeeds == null)
            return;
        foreach (var (animator, speed) in animatorSpeeds)
        {
            if (animator != null)
                animator.speed = speed;
        }
        animatorSpeeds = null;
    }
}
