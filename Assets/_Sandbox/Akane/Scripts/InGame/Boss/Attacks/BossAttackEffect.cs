using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Project.InGame.Boss
{
    [Serializable]
    public sealed class BossAttackEffect
    {
        [SerializeField] private GameObject prefab;
        [SerializeField] private Vector3 positionOffset;
        [SerializeField, Min(0.01f)] private float lifetime = 3f;

        internal GameObject Prefab => prefab;
        internal Vector3 PositionOffset => positionOffset;
        internal float Lifetime => Mathf.Max(0.01f, lifetime);

        /// <summary>
        /// 指定した地点にワンショットのエフェクトを生成する。
        /// </summary>
        internal GameObject Play(Vector3 position, Quaternion rotation, bool mirrorHorizontally = false,
            bool useLifetime = true)
        {
            if (prefab == null)
                return null;

            Vector3 offset = positionOffset;
            if (mirrorHorizontally)
                offset.x = -offset.x;

            GameObject effect = Object.Instantiate(prefab, position + rotation * offset, rotation);
            if (mirrorHorizontally)
                MirrorInstance(effect);

            if (useLifetime)
                Object.Destroy(effect, Lifetime);
            return effect;
        }

        public static void MirrorInstance(GameObject effect)
        {
            Vector3 scale = effect.transform.localScale;
            scale.x = -scale.x;
            effect.transform.localScale = scale;

            // ビルボードはカメラを向くため、子の配置に加えてUVとピボットを反転する。
            foreach (var renderer in effect.GetComponentsInChildren<ParticleSystemRenderer>(true))
            {
                Vector3 flip = renderer.flip;
                flip.x = 1f - flip.x;
                renderer.flip = flip;

                Vector3 pivot = renderer.pivot;
                pivot.x = -pivot.x;
                renderer.pivot = pivot;
            }
        }
    }
}
