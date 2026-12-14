using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>反転を含む盾・本体の向きに合わせ、壁食い込みの外向きが一致する判定を有効にする。</summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-100)]
    internal sealed class BossWallDiggingDirection : MonoBehaviour
    {
        [SerializeField] private Vector3 localOutward = Vector3.right;
        [SerializeField] private Collider negativeX;
        [SerializeField] private Collider positiveX;

        private const float MIN_HORIZONTAL_NORMAL = 0.001f;
        private bool available = true;

        private void OnEnable() => UpdateWallDirection();

        private void FixedUpdate() => UpdateWallDirection();

        internal void SetAvailable(bool value)
        {
            available = value;
            UpdateWallDirection();
        }

        private void UpdateWallDirection()
        {
            float normalX = transform.TransformVector(localOutward).x;
            if (negativeX != null)
                negativeX.enabled = available && normalX <= -MIN_HORIZONTAL_NORMAL;
            if (positiveX != null)
                positiveX.enabled = available && normalX >= MIN_HORIZONTAL_NORMAL;
        }
    }
}
