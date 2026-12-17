using System;
using UnityEngine;

/// <summary>
/// Enemyが発射する共通の直進弾。Player・Stage命中時と寿命切れでプールへ戻る。
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public sealed class EnemyProjectile : MonoBehaviour
{
    private const float DIRECTION_EPSILON = 0.001f;

    [Header("移動")]
    [Tooltip("Projectileの直進速度。ワールド単位/秒。")]
    [SerializeField]
    [Min(0f)]
    private float movementSpeed = 12f;

    [Tooltip("何にも命中しなかったProjectileを自動消滅させる秒数。")]
    [SerializeField]
    [Min(0f)]
    private float lifeTime = 5f;

    [Header("衝突")]
    [Tooltip("命中時に弾を消滅させるステージのLayer。StageColliderを選択してください。")]
    [SerializeField]
    private LayerMask stageCollisionMask;

    public LayerMask StageCollisionMask => stageCollisionMask;
    internal float LifeTime => lifeTime;

    private Rigidbody projectileRigidbody;
    private Collider[] projectileColliders;
    private TrailRenderer[] trails;
    private bool[] trailEmission;
    private Collider[] ownerColliders;
    private EnemyPlayerReference playerReference;
    private ScriptableObject attackData;
    private double expirationTime;
    private float damage;
    private bool isInFlight;
    private bool hasResolvedHit;

    internal void CacheComponents()
    {
        if (projectileRigidbody != null)
            return;

        projectileRigidbody = GetComponent<Rigidbody>();
        projectileColliders = GetComponentsInChildren<Collider>(true);
        if (projectileColliders.Length == 0)
            throw new InvalidOperationException($"{nameof(EnemyProjectile)}には{nameof(Collider)}が必要です。");

        trails = GetComponentsInChildren<TrailRenderer>(true);
        trailEmission = new bool[trails.Length];
        for (int i = 0; i < trails.Length; i++)
        {
            trailEmission[i] = trails[i].emitting;
            trails[i].emitting = false;
        }
    }

    internal void Launch(Vector3 position, Quaternion rotation, Vector3 direction,
        ScriptableObject data, float shotDamage, EnemyPlayerReference targetReference, Collider[] ignoredOwnerColliders)
    {
        if (direction.sqrMagnitude <= DIRECTION_EPSILON * DIRECTION_EPSILON)
            throw new ArgumentException("Projectileの発射方向が0です。", nameof(direction));

        attackData = data ? data : throw new ArgumentNullException(nameof(data));
        playerReference = targetReference ?? throw new ArgumentNullException(nameof(targetReference));
        damage = Mathf.Max(0f, shotDamage);
        ownerColliders = ignoredOwnerColliders;
        hasResolvedHit = false;
        expirationTime = Time.timeAsDouble + Mathf.Max(0f, lifeTime);

        transform.SetPositionAndRotation(position, rotation);
        gameObject.SetActive(true);
        SetOwnerCollisionIgnored(true);

        projectileRigidbody.isKinematic = false;
        projectileRigidbody.useGravity = false;
        projectileRigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        projectileRigidbody.angularVelocity = Vector3.zero;
        projectileRigidbody.linearVelocity = direction.normalized * movementSpeed;
        projectileRigidbody.WakeUp();

        for (int i = 0; i < trails.Length; i++)
        {
            trails[i].Clear();
            trails[i].emitting = trailEmission[i];
        }

        isInFlight = true;
    }

    internal bool IsReadyToReturn(double now) => !isInFlight || hasResolvedHit || now >= expirationTime;

    internal void ResetForPool()
    {
        isInFlight = false;
        hasResolvedHit = false;
        expirationTime = 0;
        if (gameObject.activeSelf)
        {
            SetOwnerCollisionIgnored(false);
            projectileRigidbody.linearVelocity = Vector3.zero;
            projectileRigidbody.angularVelocity = Vector3.zero;
            for (int i = 0; i < trails.Length; i++)
            {
                trails[i].emitting = false;
                trails[i].Clear();
            }

            gameObject.SetActive(false);
        }

        ownerColliders = null;
        playerReference = null;
        attackData = null;
        damage = 0;
    }

    private void OnTriggerEnter(Collider other) => ResolveHit(other);

    private void OnCollisionEnter(Collision collision) => ResolveHit(collision?.collider);

    private void ResolveHit(Collider hitCollider)
    {
        if (!isInFlight || hasResolvedHit || hitCollider == null)
            return;

        bool isPlayerHit = playerReference.IsPlayerCollider(hitCollider);
        bool isStageHit = (stageCollisionMask.value & (1 << hitCollider.gameObject.layer)) != 0;
        if (!isPlayerHit && !isStageHit)
            return;

        // Keep the lease until the pool's LateUpdate, after collision callbacks for this frame.
        hasResolvedHit = true;

        if (isPlayerHit && playerReference.TryGetAttackHitReceiver(requireActiveAndEnabled: true,
                out IAttackHitReceiver receiver, out _))
        {
            receiver.ReceiveAttackHit(new EnemyAttackHitData(attackData, damage));
        }
    }

    private void SetOwnerCollisionIgnored(bool ignore)
    {
        if (ownerColliders == null)
            return;

        foreach (Collider projectileCollider in projectileColliders)
        {
            if (projectileCollider == null)
                continue;

            foreach (Collider ownerCollider in ownerColliders)
            {
                if (ownerCollider != null)
                    Physics.IgnoreCollision(projectileCollider, ownerCollider, ignore);
            }
        }
    }
}
