using System.Collections.Generic;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// ボスのレーザー弾を移動させ、Playerまたは地形への命中を検出する。
    /// </summary>
    [RequireComponent(typeof(Rigidbody), typeof(Collider))]
    public sealed class BossLaserProjectile : MonoBehaviour
    {
        private const int HIT_BUFFER_SIZE = 32;

        [Header("高速移動の判定")]
        [SerializeField, Min(0.01f)] private float sweepRadius = 0.075f;

        private readonly RaycastHit[] hitBuffer =
            new RaycastHit[HIT_BUFFER_SIZE];

        private readonly HashSet<Collider> ownerColliders = new();

        private Rigidbody body;
        private EnemyPlayerReference playerReference;
        private BossAttackDefinition definition;
        private LayerMask stageMask;
        private Vector3 direction;
        private float speed;
        private float damage;
        private bool initialized;
        private bool hitResolved;

#if UNITY_EDITOR
        internal BossHitboxDebugRenderer DebugRenderer { get; set; }
        internal float DebugOpenedAt { get; private set; }
        internal BossAttackBox? DebugOpenedBox { get; private set; }
        internal bool DebugIsActive => initialized && !hitResolved;
        private (Vector3 Start, Vector3 End, float Radius)? lastSphereCast;

        internal BossLaserDebugShape ReadDebugShape()
        {
            var box = GetComponent<BoxCollider>();
            return new BossLaserDebugShape(box != null ? new BossAttackBox(box) : null, lastSphereCast);
        }
#endif

        private void Awake()
        {
            body = GetComponent<Rigidbody>();
        }

        /// <summary>
        /// 発射方向・速度・ダメージと衝突対象を設定する。
        /// </summary>
        public void Initialize(
            Vector3 shotDirection,
            BossAttackDefinition attackDefinition,
            float attackDamage,
            float shotSpeed,
            float lifeTime,
            LayerMask collisionStageMask,
            Collider[] ignoredOwnerColliders)
        {
            definition = attackDefinition;
            damage = Mathf.Max(0f, attackDamage);
            stageMask = collisionStageMask;
            playerReference = new EnemyPlayerReference();

            direction = shotDirection.normalized;
            speed = Mathf.Max(0f, shotSpeed);
            ownerColliders.Clear();

            Collider projectileCollider = GetComponent<Collider>();

            if (ignoredOwnerColliders != null)
            {
                foreach (Collider ownerCollider in ignoredOwnerColliders)
                {
                    if (ownerCollider == null) { continue; }

                    ownerColliders.Add(ownerCollider);

                    Physics.IgnoreCollision(
                        projectileCollider,
                        ownerCollider,
                        true);
                }
            }

            body.isKinematic = false;
            body.useGravity = false;
            body.collisionDetectionMode =
                CollisionDetectionMode.ContinuousDynamic;
            body.linearVelocity = direction * speed;

            initialized = true;
            hitResolved = false;
#if UNITY_EDITOR
            DebugOpenedAt = Time.realtimeSinceStartup;
            lastSphereCast = null;
            DebugOpenedBox = projectileCollider is BoxCollider box ? new BossAttackBox(box) : null;
#endif

            Destroy(gameObject, Mathf.Max(0.1f, lifeTime));
        }

        private void FixedUpdate()
        {
            if (!initialized || hitResolved || speed <= 0f)
            {
                return;
            }

            // 次の物理更新までに通過する範囲を調べる。
            float distance = speed * Time.fixedDeltaTime;

            int playerBodyLayer = LayerMask.NameToLayer("PlayerBody");

            int queryMask = stageMask.value;

            if (playerBodyLayer >= 0)
            {
                queryMask |= 1 << playerBodyLayer;
            }

            Vector3 start = body.position;
#if UNITY_EDITOR
            lastSphereCast = (start, start + direction * distance, sweepRadius);
#endif
            int hitCount = Physics.SphereCastNonAlloc(
                start,
                sweepRadius,
                direction,
                hitBuffer,
                distance,
                queryMask,
                QueryTriggerInteraction.Ignore);

            RaycastHit nearestHit = default;
            float nearestDistance = float.PositiveInfinity;

            for (int i = 0; i < hitCount; i++)
            {
                Collider candidate = hitBuffer[i].collider;

                if (candidate == null ||
                    candidate == GetComponent<Collider>() ||
                    ownerColliders.Contains(candidate))
                {
                    continue;
                }

                if (!IsValidTarget(candidate))
                {
                    continue;
                }

                if (hitBuffer[i].distance < nearestDistance)
                {
                    nearestDistance = hitBuffer[i].distance;
                    nearestHit = hitBuffer[i];
                }
            }

            if (nearestHit.collider != null)
            {
                ResolveHit(nearestHit.collider, nearestHit.point);
            }
        }

        private void OnTriggerEnter(Collider other)
        {
            if (other == null)
                return;

            Vector3 point = other is MeshCollider { convex: false } ? body.position : other.ClosestPoint(body.position);
            ResolveHit(other, point);
        }

        private void OnCollisionEnter(Collision collision)
        {
            Vector3 point = collision.contactCount > 0 ? collision.GetContact(0).point : body.position;
            ResolveHit(collision.collider, point);
        }

        /// <summary>
        /// Playerか地形のColliderだけを命中対象にする。
        /// </summary>
        private bool IsValidTarget(Collider other)
        {
            if (other == null || ownerColliders.Contains(other))
            {
                return false;
            }

            bool stageHit =
                (stageMask.value & (1 << other.gameObject.layer)) != 0;

            bool playerHit =
                !other.isTrigger &&
                playerReference.IsPlayerCollider(other);

            return stageHit || playerHit;
        }

        private void ResolveHit(Collider other, Vector3 point)
        {
            if (!initialized || hitResolved ||
                !IsValidTarget(other))
            {
                return;
            }

            hitResolved = true;
            definition.LaserImpactEffect?.Play(point, Quaternion.LookRotation(direction));

            bool playerHit = playerReference.IsPlayerCollider(other);

            if (playerHit &&
                playerReference.TryGetAttackHitReceiver(
                    requireActiveAndEnabled: true,
                    out IAttackHitReceiver receiver,
                    out _))
            {
#if UNITY_EDITOR
                DebugRenderer?.CaptureLaserHit(ReadDebugShape());
#endif
                receiver.ReceiveAttackHit(
                    new EnemyAttackHitData(definition, damage));
            }

            body.linearVelocity = Vector3.zero;
            Destroy(gameObject);
        }
    }

#if UNITY_EDITOR
    internal readonly struct BossLaserDebugShape
    {
        public readonly BossAttackBox? Box;
        public readonly (Vector3 Start, Vector3 End, float Radius)? SphereCast;

        public BossLaserDebugShape(BossAttackBox? box, (Vector3, Vector3, float)? sphereCast)
        {
            Box = box;
            SphereCast = sphereCast;
        }
    }
#endif
}
