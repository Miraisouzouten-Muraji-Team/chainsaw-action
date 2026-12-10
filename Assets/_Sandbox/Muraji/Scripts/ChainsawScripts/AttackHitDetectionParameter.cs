using System;
using UnityEngine;

[CreateAssetMenu(menuName = "Player/Weak Attack Hit Detection")]
public sealed class AttackHitDetectionParameter : ScriptableObject
{
    [Tooltip("軌跡を取得するプレイヤーPrefabです。")] public GameObject playerPrefab;
    [Tooltip("攻撃ステートのフルパスです。")] public string statePath = "Base Layer.Slash2";
    [Tooltip("軌跡による弱攻撃判定を使います。")] public bool useTrajectory = true;
    [Tooltip("1秒あたりに保存する姿勢数です。")] [Min(1)] public int sampleRate = 120;
    [Tooltip("前方の敵1体への補助を使います。")] public bool useAssist = true;
    [Tooltip("補助中の仮想半径の倍率です。")] [Min(1)] public float expansion = 1.2f;
    [Tooltip("仮想半径の倍率の上限です。")] [Min(1)] public float maxExpansion = 1.5f;
    [Tooltip("高速移動時に速度に応じた追加拡張を行います。")] public bool speedExpansion;
    [Tooltip("追加拡張が上限に達する移動速度です。")] [Min(0.01f)] public float fullExpansionSpeed = 20f;
    [Tooltip("入力直前の移動経路を調べる秒数です。")] [Min(0)] public float beforeInput = 0.05f;
    [Tooltip("センサーから外れた対象を保持できる秒数です。")] [Min(0)] public float afterInput = 0.1f;
    [Tooltip("実際に命中したステート時刻へ表示姿勢を合わせます。")] public bool correctPose = true;
    [Tooltip("地形の向こうの敵への補助を禁止します。")] public bool blockThroughWalls = true;
    [Tooltip("敵の被攻撃判定があるレイヤーです。")] public LayerMask enemyLayers;
    [Tooltip("壁・床など攻撃補助を遮るレイヤーです。")] public LayerMask obstacleLayers;
    [Tooltip("選択中のギズモと実行時の判定情報を表示します。")] public bool debug = true;
    [HideInInspector] public AnimationClip clip;
    [HideInInspector] public RuntimeAnimatorController controller;
    [HideInInspector] public string bakedPath;
    [HideInInspector] public PoseSample[] samples;
    [HideInInspector] public Vector2[] windows;

    [Serializable]
    public struct PoseSample
    {
        public Vector3 position, center, a, b;
        public Quaternion rotation;
        public float radius, seconds, normalized;
    }

    // スケールと軸方向を反映した実際のCapsuleのワールド座標を取得する。
    public static void ReadCapsule(CapsuleCollider capsule, out Vector3 a, out Vector3 b, out float radius)
    {
        Transform t = capsule.transform;
        int axis = capsule.direction;
        Vector3 scale = t.lossyScale;
        Vector3 direction = axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward;
        radius = capsule.radius * Mathf.Max(Mathf.Abs(scale[(axis + 1) % 3]), Mathf.Abs(scale[(axis + 2) % 3]));
        Vector3 center = t.TransformPoint(capsule.center);
        Vector3 offset = t.TransformDirection(direction) * Mathf.Max(0f, capsule.height * Mathf.Abs(scale[axis]) * 0.5f - radius);
        a = center - offset;
        b = center + offset;
    }
}
