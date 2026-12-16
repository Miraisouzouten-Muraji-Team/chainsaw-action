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
        private readonly List<Collider> playerColliders = new();
        private readonly BossScreenSpaceOverlap screenOverlap = new();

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
            // Playerへの命中は投影で確定する。物理接触は地形に限定する。
            body.excludeLayers = ~stageMask.value;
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
                return;

            float distance = speed * Time.fixedDeltaTime;
            Vector3 start = body.position;
            bool hitsStage = TryFindStageHit(start, distance, out RaycastHit stageHit);
            // 地形で止まる位置までをプレイヤー判定に使う。
            Vector3 end = start + direction * (hitsStage ? stageHit.distance : distance);
#if UNITY_EDITOR
            lastSphereCast = (start, end, sweepRadius);
#endif
            if (!TryHitProjectedPlayer(start, end) && hitsStage)
                FinishHit(stageHit.point);
        }

        private bool TryFindStageHit(Vector3 start, float distance, out RaycastHit nearestHit)
        {
            int hitCount = Physics.SphereCastNonAlloc(
                start, sweepRadius, direction, hitBuffer, distance,
                stageMask.value, QueryTriggerInteraction.Ignore);

            nearestHit = default;
            float nearestDistance = float.PositiveInfinity;
            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = hitBuffer[i];
                if (!IsStageCollider(hit.collider) || hit.distance >= nearestDistance)
                    continue;

                nearestDistance = hit.distance;
                nearestHit = hit;
            }
            return nearestHit.collider != null;
        }

        private bool TryHitProjectedPlayer(Vector3 start, Vector3 end)
        {
            Camera camera = Camera.main;
            if (camera == null || !screenOverlap.SetSweepCapsule(camera, start, end, sweepRadius) ||
                !playerReference.TryGetPlayerColliders(playerColliders))
                return false;

            foreach (Collider target in playerColliders)
            {
                if (target == null || target.isTrigger || !target.enabled || !target.gameObject.activeInHierarchy ||
                    !screenOverlap.Overlaps(camera, target))
                    continue;

                if (!playerReference.TryGetAttackHitReceiver(
                    requireActiveAndEnabled: true, out IAttackHitReceiver receiver, out _))
                    return false;

                Vector3 point = target is MeshCollider { convex: false }
                    ? target.bounds.center : target.ClosestPoint((start + end) * 0.5f);
                FinishHit(point);
#if UNITY_EDITOR
                DebugRenderer?.CaptureLaserHit(ReadDebugShape());
#endif
                receiver.ReceiveAttackHit(new EnemyAttackHitData(definition, damage));
                return true;
            }
            return false;
        }

        private void OnTriggerEnter(Collider other)
        {
            if (!initialized || hitResolved || !IsStageCollider(other))
                return;

            Vector3 point = other is MeshCollider { convex: false } ? body.position : other.ClosestPoint(body.position);
            FinishHit(point);
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (!initialized || hitResolved || !IsStageCollider(collision.collider))
                return;

            Vector3 point = collision.contactCount > 0 ? collision.GetContact(0).point : body.position;
            FinishHit(point);
        }

        private bool IsStageCollider(Collider other) =>
            other != null && other.attachedRigidbody != body &&
            (stageMask.value & (1 << other.gameObject.layer)) != 0 &&
            !ownerColliders.Contains(other);

        private void FinishHit(Vector3 point)
        {
            hitResolved = true;
            definition.LaserImpactEffect?.Play(point, Quaternion.LookRotation(direction));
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
