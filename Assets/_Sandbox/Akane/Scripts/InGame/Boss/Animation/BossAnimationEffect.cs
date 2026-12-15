using UnityEngine;

namespace Project.InGame.Boss
{
    [CreateAssetMenu(fileName = "Boss Animation Effect", menuName = "Project/Boss/Animation Effect")]
    public sealed class BossAnimationEffect : ScriptableObject
    {
        private enum Anchor
        {
            BossRoot,
            Weapon,
            Shield,
            LaserMuzzle
        }

        [SerializeField] private Anchor anchor;
        [Tooltip("有効時は右向きのエフェクトをボスの向きに合わせて左右反転します。無効時はアンカーの回転を使います。")]
        [SerializeField] private bool mirrorWithFacing = true;
        [SerializeField] private BossAttackEffect effect = new();

        public GameObject Prefab => effect?.Prefab;
        public Vector3 PositionOffset => effect?.PositionOffset ?? Vector3.zero;
        public float Lifetime => effect?.Lifetime ?? 0f;

        internal void Play(BossController boss)
        {
            if (!TryGetAnchor(boss, boss.FacingDirection < 0, Quaternion.identity, out Pose pose, out bool mirrored))
            {
                Debug.LogWarning($"{name}: エフェクトの発生位置 {anchor} が未設定です。", boss);
                return;
            }

            effect?.Play(pose.position, pose.rotation, mirrored);
        }

        public bool TryGetAnchor(BossController boss, bool facingLeft, Quaternion sceneRotation,
            out Pose pose, out bool mirrored)
        {
            Transform target = anchor switch
            {
                Anchor.Weapon => boss.AttackHitboxes?.WeaponRangeSource,
                Anchor.Shield => boss.ShieldMotion?.ShieldRoot,
                Anchor.LaserMuzzle => boss.LaserController?.FirePoint,
                _ => boss.transform
            };

            mirrored = mirrorWithFacing && facingLeft;
            pose = target != null
                ? new Pose(target.position, mirrorWithFacing ? sceneRotation : target.rotation)
                : Pose.identity;
            return target != null;
        }
    }
}
