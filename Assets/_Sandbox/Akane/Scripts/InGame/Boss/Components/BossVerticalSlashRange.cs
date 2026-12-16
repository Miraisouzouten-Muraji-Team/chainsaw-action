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

        [Header("半円部分")]
        [SerializeField, Min(0.01f)] private float radius = 4f;
        [SerializeField] private Vector3 localForward = Vector3.left;

        [Header("真下への切り下ろし部分")]
        [SerializeField, Min(0f)] private float dropDistance = 2f;
        [SerializeField, Min(0f)] private float rectangleWidthPadding = 0.5f;
        [SerializeField] private Transform dropEndAnchor;

        internal Vector3[] Arc { get; } = new Vector3[ArcSegments + 1];
        internal Vector3[] Drop { get; } = new Vector3[4];
        internal Vector3[] Outline { get; } = new Vector3[ArcSegments + 4];

        public float Radius => radius;
        public float DropDistance => dropDistance;

        public Vector3 LocalForward
        {
            get
            {
                Vector3 forward = localForward;
                forward.y = 0f;
                return forward.sqrMagnitude > 0.0001f
                    ? forward.normalized
                    : Vector3.left;
            }
        }

        /// <summary>
        /// 射程を半円の直径として設定する。
        /// </summary>
        public void SetDiameter(float diameter)
        {
            radius = Mathf.Max(0.01f, diameter * 0.5f);
        }


        internal void UpdateShape()
        {
            Vector3 forward = LocalForward;
            for (int i = 0; i <= ArcSegments; i++)
            {
                float angle = Mathf.PI * i / ArcSegments;
                Arc[i] = forward * (Mathf.Cos(angle) * radius) +
                    Vector3.up * (Mathf.Sin(angle) * radius);
            }
            // 半円の直径と長方形の上辺を正確にそろえる。
            Arc[0] = forward * radius;
            Arc[^1] = -Arc[0];

            float dropY = dropEndAnchor != null
                ? Mathf.Min(0f, transform.InverseTransformPoint(dropEndAnchor.position).y)
                : -dropDistance;
            Drop[0] = -forward * Mathf.Min(rectangleWidthPadding, radius);
            Drop[1] = Drop[0] + Vector3.up * dropY;
            Drop[2] = Arc[0] + Vector3.up * dropY;
            Drop[3] = Arc[0];

            Arc.CopyTo(Outline, 0);
            Outline[^3] = Drop[0];
            Outline[^2] = Drop[1];
            Outline[^1] = Drop[2];
        }
    }
}
