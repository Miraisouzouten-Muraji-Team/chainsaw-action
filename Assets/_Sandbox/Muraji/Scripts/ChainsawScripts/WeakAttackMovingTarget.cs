using System.Collections.Generic;
using UnityEngine;

// 移動する敵の前回描画時の姿勢を保持し、攻撃側が相対移動を調べられるようにする。
[DefaultExecutionOrder(15000)]
public sealed class WeakAttackMovingTarget : MonoBehaviour
{
    internal static readonly List<WeakAttackMovingTarget> Active = new();
    internal Collider[] Shapes { get; private set; }
    internal Vector3 PreviousPosition { get; private set; }
    internal Quaternion PreviousRotation { get; private set; }
    internal double PreviousTime { get; private set; }

    // 出現時の本体姿勢と子Colliderを登録する。
    private void OnEnable()
    {
        Shapes = GetComponentsInChildren<Collider>(true);
        Record();
        Active.Add(this);
    }

    // 無効化された敵を検索から外す。
    private void OnDisable() => Active.Remove(this);

    // 武器の軌跡評価後に次の描画区間の起点を保存する。
    private void LateUpdate() => Record();

    // 相対移動の補間に使う時刻と姿勢を同時に保存する。
    private void Record()
    {
        PreviousPosition = transform.position;
        PreviousRotation = transform.rotation;
        PreviousTime = Time.timeAsDouble;
    }
}
