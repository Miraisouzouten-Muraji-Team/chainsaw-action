using System.Collections.Generic;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// ボスの攻撃判定を管理する。
    /// 判定表示はBossHitboxDebugViewへ委譲する。
    /// </summary>
    [DefaultExecutionOrder(110)] // PlayerCameraのLateUpdate後に投影する。
    [DisallowMultipleComponent]
    [RequireComponent(typeof(BoxCollider))]
    public sealed class BossAttackHitbox : MonoBehaviour
    {
        private readonly HashSet<SensorPlayerController> hitPlayers = new();
        private HashSet<SensorPlayerController> sharedHitPlayers;

        private BoxCollider hitCollider;
        private Vector3 originalBoxSize;
        private Vector3 originalBoxCenter;
        private EnemyPlayerReference playerReference;
        private BossAttackDefinition activeDefinition;
        private float activeDamage;
        private BossWeaponSweepProbe weaponSweep;
        private BossAttackBox previousScreenBox;
        private readonly List<Collider> playerColliders = new();
        private readonly BossScreenSpaceOverlap screenOverlap = new();
        private bool checksMirroredBox;
        private readonly Collider[] overlapResults = new Collider[24];

        public bool IsWindowOpen { get; private set; }
        internal bool UsesScreenSpace { get; private set; }
        public float LastOpenedAt { get; private set; } = -1f;
        public float LastHitAt { get; private set; } = -1f;
        public BoxCollider HitCollider => hitCollider != null
            ? hitCollider
            : GetComponent<BoxCollider>();

#if UNITY_EDITOR
        internal bool LastWindowUsedScreenSpace { get; private set; }
        internal float LastInstantCheckAt { get; private set; } = -1f;
        internal BossAttackBox OpenedBox { get; private set; }
        internal BossAttackBox HitBoxAtContact { get; private set; }
        internal readonly BossHitboxSnapshot DebugProjection = new();
        internal readonly BossHitboxSnapshot DebugOpeningProjection = new();
        internal readonly BossHitboxSnapshot DebugHitProjection = new();
#endif

        private void Awake()
        {
            hitCollider = GetComponent<BoxCollider>();
            originalBoxSize = hitCollider.size;
            originalBoxCenter = hitCollider.center;
            playerReference = new EnemyPlayerReference();
            weaponSweep = GetComponent<BossWeaponSweepProbe>();

            if (!hitCollider.isTrigger)
            {
                Debug.LogError(
                    "BossAttackHitbox: Is TriggerをONにしてください。",
                    this);
                enabled = false;
                return;
            }

            hitCollider.enabled = false;
        }

        /// <summary>
        /// 同一攻撃内の別Colliderと命中済み情報を共有する。
        /// </summary>
        internal void ConfigureAttackBox(BossAttackBoxParameters settings)
        {
            if (HitCollider == null) return;
            HitCollider.size = settings != null ? settings.Size : originalBoxSize;
            HitCollider.center = settings != null ? settings.Center : originalBoxCenter;
        }

        public void SetSharedHitHistory(
            HashSet<SensorPlayerController> sharedHits)
        {
            sharedHitPlayers = sharedHits;
        }

        /// <summary>
        /// 攻撃判定を開始し、開始時点で重なっている対象も確認する。
        /// </summary>
        public void OpenHitWindow(
            BossAttackDefinition definition,
            float damage,
            bool useScreenSpace = false)
        {
            if (!isActiveAndEnabled || hitCollider == null ||
                definition == null)
            {
                return;
            }

            CloseHitWindow();
            activeDefinition = definition;
            activeDamage = Mathf.Max(0f, damage);
            IsWindowOpen = true;
            UsesScreenSpace = useScreenSpace;
            LastOpenedAt = Time.realtimeSinceStartup;
#if UNITY_EDITOR
            LastWindowUsedScreenSpace = useScreenSpace;
            OpenedBox = new BossAttackBox(hitCollider);
            LastInstantCheckAt = -1f;
#endif
            if (UsesScreenSpace)
            {
                previousScreenBox = new BossAttackBox(hitCollider);
                if (weaponSweep != null && weaponSweep.isActiveAndEnabled)
                    weaponSweep.BeginWindow(definition);
                else
                {
                    CheckScreenOverlap(previousScreenBox, previousScreenBox);
#if UNITY_EDITOR
                    DebugOpeningProjection.CopyFrom(DebugProjection);
#endif
                }
                return;
            }

            // 反転したBoxColliderはPhysXが形状を補正するため、反転後の座標で重なりを調べる。
            checksMirroredBox = hitCollider.transform.localToWorldMatrix.determinant < 0f;
            hitCollider.enabled = !checksMirroredBox;
            Physics.SyncTransforms();
            CheckCurrentOverlaps();
        }

        /// <summary>
        /// 攻撃判定を停止する。
        /// </summary>
        public void CloseHitWindow()
        {
            IsWindowOpen = false;
            UsesScreenSpace = false;
            checksMirroredBox = false;
            activeDefinition = null;
            activeDamage = 0f;
            hitPlayers.Clear();
            weaponSweep?.EndWindow();

            if (hitCollider != null)
                hitCollider.enabled = false;
        }

        /// <summary>
        /// 同じ親のCubeとBoxColliderの位置・寸法を一致させる。
        /// </summary>
        public void SynchronizeWithCube(Transform sourceCube)
        {
            if (sourceCube == null || HitCollider == null)
                return;

            if (transform.parent != sourceCube.parent)
            {
                Debug.LogError(
                    "BossAttackHitbox: 刃とColliderは同じ親に配置してください。",
                    this);
                return;
            }

            transform.localPosition = sourceCube.localPosition;
            transform.localRotation = sourceCube.localRotation;
            transform.localScale = sourceCube.localScale;
            HitCollider.center = Vector3.zero;
            HitCollider.size = Vector3.one;
        }

        private void OnTriggerEnter(Collider other)
        {
            if (!UsesScreenSpace)
                TryHitPlayer(other);
        }

        private void OnTriggerStay(Collider other)
        {
            if (!UsesScreenSpace)
                TryHitPlayer(other);
        }

        private void FixedUpdate()
        {
            if (checksMirroredBox)
            {
                Physics.SyncTransforms();
                CheckCurrentOverlaps();
            }
        }

        private void LateUpdate()
        {
            if (!UsesScreenSpace || (weaponSweep != null && weaponSweep.isActiveAndEnabled))
                return;

            var current = new BossAttackBox(hitCollider);
            CheckScreenOverlap(previousScreenBox, current);
            if (UsesScreenSpace)
                previousScreenBox = current;
        }

        private void TryHitPlayer(Collider other, BossAttackBox? contactBox = null)
        {
            if (!IsWindowOpen || activeDefinition == null ||
                activeDamage <= 0f || other == null || other.isTrigger)
            {
                return;
            }

            if (!playerReference.IsPlayerCollider(other))
                return;

            SensorPlayerController player =
                other.GetComponentInParent<SensorPlayerController>();

            if (player == null || hitPlayers.Contains(player) ||
                (sharedHitPlayers != null &&
                 sharedHitPlayers.Contains(player)))
            {
                return;
            }

            if (!playerReference.TryGetAttackHitReceiver(
                true, out IAttackHitReceiver receiver, out _))
            {
                return;
            }

            hitPlayers.Add(player);
            sharedHitPlayers?.Add(player);
            LastHitAt = Time.realtimeSinceStartup;
#if UNITY_EDITOR
            HitBoxAtContact = contactBox ?? new BossAttackBox(hitCollider);
            if (UsesScreenSpace && contactBox.HasValue)
                DebugHitProjection.CopyFrom(DebugProjection);
#endif

            receiver.ReceiveAttackHit(
                new EnemyAttackHitData(activeDefinition, activeDamage));
        }

        /// <summary>
        /// 補間判定から検出したColliderを通常の命中処理へ渡す。
        /// </summary>
        public void TryHitCollider(Collider other)
        {
            TryHitPlayer(other);
        }

        /// <summary>
        /// 盾の物理移動を予約する前に、実座標から移動先までを画面へ投影する。
        /// </summary>
        internal void CheckSweptMovement(Rigidbody body, Vector3 destination)
        {
            if (!UsesScreenSpace || activeDamage <= 0f || hitPlayers.Count > 0)
                return;

            var box = new BossAttackBox(hitCollider);
            // 補間表示中でも物理上の始点を基準にする。
            Vector3 offset = box.Center - body.transform.position;
            var start = new BossAttackBox(body.position + offset, box.HalfExtents, box.Rotation);
            var end = new BossAttackBox(destination + offset, box.HalfExtents, box.Rotation);
            CheckScreenOverlap(start, end);
        }

        private void CheckScreenOverlap(BossAttackBox start, BossAttackBox end)
        {
            Camera camera = Camera.main;
#if UNITY_EDITOR
            DebugProjection.Begin(camera, LastOpenedAt);
#else
            if (activeDamage <= 0f || hitPlayers.Count > 0)
                return;
#endif
            if (camera == null)
                return;

            // 片端がカメラのクリップ面外でも、画面内にある端の判定は残す。
            if (!screenOverlap.SetSweptBox(camera, start, end) &&
                !screenOverlap.SetBlade(camera, end.Center, end.HalfExtents, end.Rotation) &&
                !screenOverlap.SetBlade(camera, start.Center, start.HalfExtents, start.Rotation))
                return;

#if UNITY_EDITOR
            DebugProjection.AddOutline(screenOverlap.BladeOutline, camera.WorldToViewportPoint(end.Center).z);
#endif
            if (activeDamage <= 0f || hitPlayers.Count > 0 || !playerReference.TryGetPlayerColliders(playerColliders))
                return;

            foreach (Collider target in playerColliders)
            {
                if (target != null && !target.isTrigger && target.enabled && target.gameObject.activeInHierarchy &&
                    screenOverlap.Overlaps(camera, target))
                    TryHitPlayer(target, end);
            }
        }

        /// <summary>
        /// 現在のBoxColliderと重なっているプレイヤーを調べる。
        /// </summary>
        private void CheckCurrentOverlaps()
        {
            BoxCollider boxCollider = HitCollider;
            if (boxCollider == null)
                return;

            var box = new BossAttackBox(boxCollider);
            int count = Physics.OverlapBoxNonAlloc(box.Center, box.HalfExtents, overlapResults,
                box.Rotation, Physics.AllLayers, QueryTriggerInteraction.Collide);
            if (count == overlapResults.Length)
            {
                foreach (Collider other in Physics.OverlapBox(box.Center, box.HalfExtents,
                             box.Rotation, Physics.AllLayers, QueryTriggerInteraction.Collide))
                    TryHitPlayer(other);
                return;
            }
            for (int i = 0; i < count; i++)
                TryHitPlayer(overlapResults[i]);
        }

        /// <summary>
        /// 現在の範囲で一度だけ攻撃する。衝撃波などに使用。
        /// </summary>
        public void HitOnce(BossAttackDefinition definition, float damage)
        {
            if (!isActiveAndEnabled || definition == null)
                return;

            OpenHitWindow(definition, damage, useScreenSpace: true);
#if UNITY_EDITOR
            if (IsWindowOpen)
                LastInstantCheckAt = LastOpenedAt;
#endif
            CloseHitWindow();
        }

        private void OnDisable()
        {
            CloseHitWindow();
        }
    }

    internal readonly struct BossAttackBox
    {
        public readonly Vector3 Center;
        public readonly Vector3 HalfExtents;
        public readonly Quaternion Rotation;

        public BossAttackBox(BoxCollider collider)
        {
            Transform target = collider.transform;
            Vector3 x = target.TransformVector(Vector3.right);
            Vector3 y = target.TransformVector(Vector3.up);
            Vector3 z = target.TransformVector(Vector3.forward);
            Center = target.TransformPoint(collider.center);
            HalfExtents = Vector3.Scale(collider.size * 0.5f,
                new Vector3(x.magnitude, y.magnitude, z.magnitude));
            Rotation = z.sqrMagnitude > 0f && y.sqrMagnitude > 0f
                ? Quaternion.LookRotation(z, y) : target.rotation;
        }

        public BossAttackBox(Vector3 center, Vector3 halfExtents, Quaternion rotation)
        {
            Center = center;
            HalfExtents = halfExtents;
            Rotation = rotation;
        }
    }
}
