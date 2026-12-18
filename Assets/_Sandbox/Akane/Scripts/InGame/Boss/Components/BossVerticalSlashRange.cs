using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 縦切りの半円と、前方へ続く切り下ろし範囲を定義する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BossVerticalSlashRange : MonoBehaviour
    {
        private const int ArcSegments = 32;

        // 旧Prefabの値を保持する。実行時は攻撃定義から設定する。
        [SerializeField, HideInInspector] private float radius = 4f;
        [SerializeField, HideInInspector] private Vector3 localForward = Vector3.left;
        [SerializeField, HideInInspector] private float dropDistance = 2f;
        [SerializeField, HideInInspector] private float rectangleWidthPadding = 0.5f;
        [SerializeField] private Transform dropEndAnchor;

        internal Vector3[] Arc { get; } = new Vector3[ArcSegments + 1];
        internal Vector3[] Drop { get; } = new Vector3[4];
        internal Vector3[] Outline { get; } = new Vector3[ArcSegments + 4];

        private BossVerticalSlashParameters settings;
        private float legacyAttackRadius;
        public float Radius => settings != null && settings.HasMigratedTuning ? settings.HitboxRadius : (legacyAttackRadius > 0f ? legacyAttackRadius : radius);
        public float DropDistance => settings != null && settings.HasMigratedTuning ? settings.DropDistance : dropDistance;

        public Vector3 LocalForward
        {
            get
            {
                Vector3 forward = settings != null && settings.HasMigratedTuning ? settings.HitboxLocalForward : localForward;
                forward.y = 0f;
                return forward.sqrMagnitude > 0.0001f
                    ? forward.normalized
                    : Vector3.left;
            }
        }

        private Vector3 Offset => settings != null && settings.HasMigratedTuning ? settings.HitboxOffset : Vector3.zero;
        private float WidthPadding => settings != null && settings.HasMigratedTuning ? settings.RectangleWidthPadding : rectangleWidthPadding;
        public bool UsesDropAnchor => settings == null || !settings.HasMigratedTuning || settings.DropMode == VerticalSlashDropMode.Anchor;

        public void Configure(BossAttackDefinition definition)
        {
            if (definition == null || definition.Type != BossAttackType.VerticalSlash || !definition.IsConfigured) return;
            settings = definition.GetParameters<BossVerticalSlashParameters>();
            legacyAttackRadius = Mathf.Max(0.01f, definition.Range * 0.5f);
        }

        internal void UpdateShape()
        {
            Vector3 forward = LocalForward;
            float activeRadius = Radius;
            Vector3 offset = Offset;
            for (int i = 0; i <= ArcSegments; i++)
            {
                float angle = Mathf.PI * i / ArcSegments;
                Arc[i] = forward * (Mathf.Cos(angle) * activeRadius) +
                    Vector3.up * (Mathf.Sin(angle) * activeRadius);
            }
            // 半円の直径と長方形の上辺を正確にそろえる。
            Arc[0] = forward * activeRadius;
            Arc[^1] = -Arc[0];

            float dropY = UsesDropAnchor && dropEndAnchor != null
                ? Mathf.Min(0f, transform.InverseTransformPoint(dropEndAnchor.position).y - offset.y)
                : -DropDistance;
            Drop[0] = -forward * Mathf.Min(WidthPadding, activeRadius);
            Drop[1] = Drop[0] + Vector3.up * dropY;
            Drop[2] = Arc[0] + Vector3.up * dropY;
            Drop[3] = Arc[0];

            for (int i = 0; i < Arc.Length; i++) Arc[i] += offset;
            for (int i = 0; i < Drop.Length; i++) Drop[i] += offset;

            Arc.CopyTo(Outline, 0);
            Outline[^3] = Drop[0];
            Outline[^2] = Drop[1];
            Outline[^1] = Drop[2];
        }
    }
}
