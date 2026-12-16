using System.Collections.Generic;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 前回と今回の刃の位置・回転の間を補間し、
    /// 高速回転中の命中漏れを減らす。
    /// </summary>
    [DefaultExecutionOrder(110)] // PlayerCameraのLateUpdate後に投影する。
    [DisallowMultipleComponent]
    [RequireComponent(typeof(BossAttackHitbox))]
    [RequireComponent(typeof(BoxCollider))]
    public sealed class BossWeaponSweepProbe : MonoBehaviour
    {
        private const int HIT_BUFFER_SIZE = 64;

        [Header("判定対象")]
        [SerializeField] private LayerMask playerLayers;
        [SerializeField] private Camera projectionCamera;

        [Header("投影する形状")]
        [SerializeField] private MeshFilter thrustMesh;
        [SerializeField] private Transform thrustOrigin;
        [SerializeField] private BossVerticalSlashRange slashShape;

        [Header("補間精度")]
        [SerializeField, Range(2, 12)]
        private int sampleCount = 6;

        private readonly Collider[] hitBuffer =
            new Collider[HIT_BUFFER_SIZE];
        private readonly List<Collider> playerColliders = new();
        private readonly EnemyPlayerReference playerReference = new();
        private readonly BossScreenSpaceOverlap screenOverlap = new();

        private BossAttackHitbox hitbox;
        private BoxCollider bladeCollider;

        private BossAttackBox previousBox;
        private bool hasPreviousPose;
        private BossAttackType activeAttack;
        private readonly List<Vector3> thrustVertices = new();
        private Renderer thrustRenderer;
        private Vector3 thrustOffset;
        private Matrix4x4 previousThrustPose;

#if UNITY_EDITOR
        internal readonly BossWeaponSweepSnapshot DebugSweep = new();
        internal readonly BossWeaponSweepSnapshot DebugOpeningSweep = new();
        internal readonly BossWeaponSweepSnapshot DebugHitSweep = new();
        internal float DebugSweepHitAt { get; private set; } = -1f;
        internal bool HasAuthoredShapes => thrustMesh != null || slashShape != null;
#endif

        private void Awake()
        {
            hitbox = GetComponent<BossAttackHitbox>();
            bladeCollider = GetComponent<BoxCollider>();
            if (thrustMesh != null)
            {
                thrustRenderer = thrustMesh.GetComponent<Renderer>();
                thrustOffset = thrustMesh.transform.localPosition;
                if (thrustMesh.sharedMesh is { isReadable: true } mesh)
                    mesh.GetVertices(thrustVertices);
            }
            EndWindow();
        }

        /// <summary>
        /// 攻撃開始時点の刃の姿勢を記録する。
        /// </summary>
        internal void BeginWindow(BossAttackType attackType)
        {
            activeAttack = attackType;
            previousBox = new BossAttackBox(bladeCollider);
            hasPreviousPose = true;
            if (activeAttack == BossAttackType.Thrust && thrustVertices.Count > 0)
            {
                previousThrustPose = UpdateThrustPose();
                if (thrustRenderer != null)
                    thrustRenderer.enabled = true;
            }
        }

        internal void EndWindow()
        {
            hasPreviousPose = false;
            if (thrustRenderer != null)
                thrustRenderer.enabled = false;
        }

        private Matrix4x4 UpdateThrustPose()
        {
            Transform mesh = thrustMesh.transform;
            // 手の移動を追従し、細い先端の向きはVisualRootと一緒に反転する。
            if (thrustOrigin != null)
                mesh.position = thrustOrigin.position + mesh.parent.TransformVector(thrustOffset);
            return mesh.localToWorldMatrix;
        }

        private void FixedUpdate()
        {
            if (hitbox != null && !hitbox.UsesScreenSpace)
                Sweep(null);
        }

        private void LateUpdate()
        {
            if (hitbox == null || !hitbox.UsesScreenSpace)
                return;

            // Animatorが手と刃を更新した後の姿勢を、描画カメラと同じ方向から判定する。
            Camera camera = projectionCamera != null ? projectionCamera : Camera.main;
            if (camera == null)
            {
                hasPreviousPose = false;
#if UNITY_EDITOR
                DebugSweep.Begin(null, -1f);
#endif
                return;
            }

            playerReference.TryGetPlayerColliders(playerColliders);
            Sweep(camera);
        }

        private void Sweep(Camera camera)
        {
            if (hitbox == null || bladeCollider == null ||
                !hitbox.IsWindowOpen || playerLayers.value == 0)
            {
                hasPreviousPose = false;
                return;
            }

#if UNITY_EDITOR
            float hitBeforeSweep = hitbox.LastHitAt;
            DebugSweep.Begin(camera, hitbox.LastOpenedAt);
#endif
            if (camera != null && activeAttack == BossAttackType.Thrust && thrustVertices.Count > 0)
                SweepThrust(camera);
            else if (camera != null && activeAttack == BossAttackType.VerticalSlash && slashShape != null)
                HitVerticalSlash(camera);
            else
                SweepBlade(camera);

#if UNITY_EDITOR
            if (DebugOpeningSweep.OpenedAt != DebugSweep.OpenedAt)
                DebugOpeningSweep.CopyFrom(DebugSweep);
            if (hitbox.LastHitAt != hitBeforeSweep)
            {
                DebugSweepHitAt = hitbox.LastHitAt;
                DebugHitSweep.CopyFrom(DebugSweep);
            }
#endif
        }

        private void SweepBlade(Camera camera)
        {
            var current = new BossAttackBox(bladeCollider);
            if (!hasPreviousPose)
                previousBox = current;

            // 直前の姿勢から現在の姿勢までの中間形状を調べる。
            for (int i = 0; i <= sampleCount; i++)
            {
                float t = (float)i / sampleCount;

                var sample = new BossAttackBox(
                    Vector3.Lerp(previousBox.Center, current.Center, t),
                    Vector3.Lerp(previousBox.HalfExtents, current.HalfExtents, t),
                    Quaternion.Slerp(previousBox.Rotation, current.Rotation, t));

                if (camera != null)
                    HitInScreenSpace(camera, sample);
                else
                    HitInWorldSpace(sample);
            }

            previousBox = current;
            hasPreviousPose = true;
        }

        private void SweepThrust(Camera camera)
        {
            Matrix4x4 current = UpdateThrustPose();
            if (!hasPreviousPose)
                previousThrustPose = current;

            if (screenOverlap.SetSweptPolygon(camera, thrustVertices, previousThrustPose, current))
            {
#if UNITY_EDITOR
                DebugSweep.AddOutline(screenOverlap.BladeOutline,
                    camera.WorldToViewportPoint(thrustMesh.transform.position).z);
#endif
                HitProjectedPlayers(camera);
            }

            previousThrustPose = current;
            hasPreviousPose = true;
        }

        private void HitVerticalSlash(Camera camera)
        {
            slashShape.UpdateShape();
            Matrix4x4 pose = slashShape.transform.localToWorldMatrix;
            // 半円と長方形を別々に判定し、切り下ろしの外側にある凹みを保つ。
            if (screenOverlap.SetPolygon(camera, slashShape.Arc, pose))
                HitProjectedPlayers(camera);
            if (screenOverlap.SetPolygon(camera, slashShape.Drop, pose))
                HitProjectedPlayers(camera);

#if UNITY_EDITOR
            Vector3[] outline = slashShape.Outline;
            for (int i = 0; i < outline.Length; i++)
            {
                Vector3 a = camera.WorldToViewportPoint(pose.MultiplyPoint3x4(outline[i]));
                Vector3 b = camera.WorldToViewportPoint(pose.MultiplyPoint3x4(outline[(i + 1) % outline.Length]));
                if (BossHitboxDebugRenderer.ClipViewportLine(camera, ref a, ref b))
                    DebugSweep.ViewportEdges.Add((a, b));
            }
#endif
        }

        private void HitInScreenSpace(Camera camera, BossAttackBox sample)
        {
            if (!screenOverlap.SetBlade(camera, sample.Center, sample.HalfExtents, sample.Rotation))
                return;

#if UNITY_EDITOR
            DebugSweep.AddOutline(screenOverlap.BladeOutline, camera.WorldToViewportPoint(sample.Center).z);
#endif
            HitProjectedPlayers(camera);
        }

        private void HitProjectedPlayers(Camera camera)
        {
            foreach (Collider target in playerColliders)
            {
                if (target == null || target.isTrigger || !target.enabled || !target.gameObject.activeInHierarchy ||
                    (playerLayers.value & (1 << target.gameObject.layer)) == 0)
                    continue;

                if (screenOverlap.Overlaps(camera, target))
                    hitbox.TryHitCollider(target);
            }
        }

        private void HitInWorldSpace(BossAttackBox sample)
        {
#if UNITY_EDITOR
            DebugSweep.Boxes.Add(sample);
#endif
            int hitCount = Physics.OverlapBoxNonAlloc(
                sample.Center, sample.HalfExtents, hitBuffer, sample.Rotation, playerLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hitCount; i++)
            {
                Collider other = hitBuffer[i];
                if (other != null)
                    hitbox.TryHitCollider(other);
                hitBuffer[i] = null;
            }

            if (hitCount == HIT_BUFFER_SIZE)
                Debug.LogWarning("BossWeaponSweepProbe: 判定配列が満杯です。", this);
        }

        private void OnDisable()
        {
            EndWindow();
        }
    }

#if UNITY_EDITOR
    internal sealed class BossWeaponSweepSnapshot
    {
        public readonly List<BossAttackBox> Boxes = new();
        public readonly List<(Vector3 From, Vector3 To)> ViewportEdges = new();
        public Camera Camera { get; private set; }
        public float OpenedAt { get; private set; } = -1f;

        public void Begin(Camera camera, float openedAt)
        {
            Camera = camera;
            OpenedAt = openedAt;
            Boxes.Clear();
            ViewportEdges.Clear();
        }

        public void AddOutline(IReadOnlyList<Vector2> outline, float depth)
        {
            for (int i = 0; i < outline.Count; i++)
            {
                Vector2 a = outline[i];
                Vector2 b = outline[(i + 1) % outline.Count];
                ViewportEdges.Add((new Vector3(a.x, a.y, depth), new Vector3(b.x, b.y, depth)));
            }
        }

        public void CopyFrom(BossWeaponSweepSnapshot source)
        {
            Begin(source.Camera, source.OpenedAt);
            Boxes.AddRange(source.Boxes);
            ViewportEdges.AddRange(source.ViewportEdges);
        }
    }
#endif
}
