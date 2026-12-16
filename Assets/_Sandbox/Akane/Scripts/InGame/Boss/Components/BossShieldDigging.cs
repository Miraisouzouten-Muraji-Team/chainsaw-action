using UnityEngine;

namespace Project.InGame.Boss
{
    [DefaultExecutionOrder(50)] // プレイヤーの食い込み判定と移動速度の更新後に盾へ追従する。
    [DisallowMultipleComponent]
    internal sealed class BossShieldDigging : MonoBehaviour
    {
        private BossController boss;
        private Transform player;
        private SensorPlayerController playerController;
        private SensorChainsawDigging digging;
        private SensorChainsawContactDetector detector;
        private Rigidbody playerBody;

        private void Awake() => boss = GetComponent<BossController>();

        private void Update() => UpdateAirDiggingCollider();

        private void FixedUpdate()
        {
            if (!UpdateAirDiggingCollider() || digging.Surface != ChainsawSurface.Wall ||
                detector == null || playerBody == null)
                return;

            if (!detector.TryGetContact(null, out SensorChainsawContact contact, ChainsawSurface.Wall,
                    playerController.FacingDirection, allowEnemyDigging: false) ||
                contact.Surface != ChainsawSurface.Wall ||
                !contact.Collider.transform.IsChildOf(boss.ShieldMotion.ShieldRoot))
                return;

            // 盾のTriggerの外側に本体を置き、登る速度を保ったまま食い込む方向の速度を止める。
            detector.ApplyWallEntryPosition(contact.Collider);
            Vector3 velocity = playerBody.linearVelocity;
            if (velocity.x * contact.Normal.x < 0f)
            {
                velocity.x = 0f;
                playerBody.linearVelocity = velocity;
            }
        }

        private bool UpdateAirDiggingCollider()
        {
            if (boss == null || boss.ShieldMotion == null || boss.ShieldMotion.AirDiggingCollider == null)
                return false;

            if (player != boss.Player)
            {
                player = boss.Player;
                playerController = player != null ? player.GetComponent<SensorPlayerController>() : null;
                digging = player != null ? player.GetComponent<SensorChainsawDigging>() : null;
                detector = player != null ? player.GetComponentInChildren<SensorChainsawContactDetector>() : null;
                playerBody = player != null ? player.GetComponent<Rigidbody>() : null;
            }

            bool active = boss.Shield != null && boss.Shield.IsActive &&
                playerController != null && playerController.isActiveAndEnabled &&
                digging != null && digging.isActiveAndEnabled;
            // 接続中は敵食い込みの判定を保持する。床・壁からの移動には壁判定を使う。
            bool allowAirDigging = active && (digging.Surface == ChainsawSurface.Enemy ||
                (digging.Surface == ChainsawSurface.None && !playerController.IsGroundedForCamera));
            BoxCollider airCollider = boss.ShieldMotion.AirDiggingCollider;
            if (airCollider.enabled != allowAirDigging)
                airCollider.enabled = allowAirDigging;
            return active;
        }

        private void OnDisable()
        {
            if (boss != null && boss.ShieldMotion != null && boss.ShieldMotion.AirDiggingCollider != null)
                boss.ShieldMotion.AirDiggingCollider.enabled = false;
        }
    }
}
