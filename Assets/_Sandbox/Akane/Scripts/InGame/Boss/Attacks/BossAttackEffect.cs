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

        /// <summary>
        /// 指定した地点にワンショットのエフェクトを生成する。
        /// </summary>
        internal void Play(Vector3 position, Quaternion rotation)
        {
            if (prefab == null)
                return;

            GameObject effect = Object.Instantiate(prefab, position + rotation * positionOffset, rotation);
            Object.Destroy(effect, Mathf.Max(0.01f, lifetime));
        }
    }
}
