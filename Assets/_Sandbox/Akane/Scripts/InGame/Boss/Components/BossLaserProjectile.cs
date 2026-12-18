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
        [SerializeField] private CapsuleCollider projectileShape;
        [SerializeField, Tooltip("設定すると判定の中心をこの弾の見た目の中心にそろえます。")]
        private MeshFilter projectileVisual;
        [Tooltip("CapsuleColliderが未設定の弾の判定半径です。")]
        [SerializeField, HideInInspector] private float sweepRadius = 0.075f;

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
        private float activeSweepRadius;
        private bool hitResolved;

#if UNITY_EDITOR
        internal BossHitboxDebugRenderer DebugRenderer { get; set; }
        internal float DebugOpenedAt { get; private set; }
        internal bool DebugIsActive => initialized && !hitResolved;
        internal readonly BossHitboxSnapshot DebugProjection = new();
        internal readonly BossHitboxSnapshot DebugOpeningProjection = new();
#endif

        private void Awake()
        {
            body = GetComponent<Rigidbody>();
            projectileShape ??= GetComponent<CapsuleCollider>();
            if (projectileShape != null && projectileVisual != null && projectileVisual.sharedMesh != null)
            {
                Vector3 visualCenter = projectileVisual.transform.TransformPoint(projectileVisual.sharedMesh.bounds.center);
                projectileShape.center = projectileShape.transform.InverseTransformPoint(visualCenter);
            }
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
            BossLaserParameters settings = definition.GetParameters<BossLaserParameters>();
            activeSweepRadius = settings.HasMigratedTuning ? settings.SweepRadius : sweepRadius;
            if (settings.HasMigratedTuning && projectileShape != null)
            {
                projectileShape.radius = settings.CapsuleRadius;
                projectileShape.height = settings.CapsuleHeight;
            }
            damage = Mathf.Max(0f, attackDamage);
            stageMask = collisionStageMask;
            playerReference = new EnemyPlayerReference();

            direction = shotDirection.normalized;
            speed = Mathf.Max(0f, shotSpeed);
            ownerColliders.Clear();

            Collider projectileCollider = projectileShape != null ? projectileShape : GetComponent<Collider>();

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
            ReadSweepShape(out Vector3 center, out Vector3 halfAxis, out float radius);
            ProjectSweep(center, center, halfAxis, radius, Camera.main);
            DebugOpeningProjection.CopyFrom(DebugProjection);
#endif

            Destroy(gameObject, Mathf.Max(0.1f, lifeTime));
        }

        private void FixedUpdate()
        {
            if (!initialized || hitResolved || speed <= 0f)
                return;

            float distance = speed * Time.fixedDeltaTime;
            ReadSweepShape(out Vector3 start, out Vector3 halfAxis, out float radius);
            bool hitsStage = TryFindStageHit(start, halfAxis, radius, distance, out RaycastHit stageHit);
            // 地形で止まる位置までをプレイヤー判定に使う。
            Vector3 end = start + direction * (hitsStage ? stageHit.distance : distance);
            Camera camera = Camera.main;
            bool hitsPlayer = ProjectSweep(start, end, halfAxis, radius, camera) &&
                TryHitProjectedPlayer(start, end, camera);
            if (!hitsPlayer && hitsStage)
                FinishHit(stageHit.point);
        }

        private void ReadSweepShape(out Vector3 center, out Vector3 halfAxis, out float radius)
        {
            center = body.position;
            halfAxis = Vector3.zero;
            radius = activeSweepRadius;
            if (projectileShape == null)
                return;

            Transform shape = projectileShape.transform;
            int axis = projectileShape.direction;
            Vector3 localAxis = Vector3.zero;
            localAxis[axis] = 1f;
            Vector3 scale = shape.lossyScale;
            radius = projectileShape.radius * Mathf.Max(Mathf.Abs(scale[(axis + 1) % 3]), Mathf.Abs(scale[(axis + 2) % 3]));
            float halfSegment = Mathf.Max(0f, 0.5f * projectileShape.height * Mathf.Abs(scale[axis]) - radius);
            halfAxis = shape.TransformDirection(localAxis) * halfSegment;
            center += shape.TransformPoint(projectileShape.center) - body.transform.position;
        }

        private bool ProjectSweep(Vector3 start, Vector3 end, Vector3 halfAxis, float radius, Camera camera)
        {
#if UNITY_EDITOR
            DebugProjection.Begin(camera, DebugOpenedAt);
#endif
            if (camera == null || !screenOverlap.SetSweepCapsule(camera, start, end, halfAxis, radius))
                return false;
#if UNITY_EDITOR
            DebugProjection.AddOutline(screenOverlap.BladeOutline, camera.WorldToViewportPoint(end).z);
#endif
            return true;
        }

        private bool TryFindStageHit(Vector3 start, Vector3 halfAxis, float radius, float distance, out RaycastHit nearestHit)
        {
            int hitCount = halfAxis == Vector3.zero
                ? Physics.SphereCastNonAlloc(start, radius, direction, hitBuffer, distance, stageMask, QueryTriggerInteraction.Ignore)
                : Physics.CapsuleCastNonAlloc(start - halfAxis, start + halfAxis, radius, direction, hitBuffer, distance,
                    stageMask, QueryTriggerInteraction.Ignore);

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

        private bool TryHitProjectedPlayer(Vector3 start, Vector3 end, Camera camera)
        {
            if (!playerReference.TryGetPlayerColliders(playerColliders))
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
                DebugRenderer?.CaptureLaserHit(DebugProjection);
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

}
