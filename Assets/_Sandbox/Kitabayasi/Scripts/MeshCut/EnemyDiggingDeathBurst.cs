using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 食い込み攻撃で死亡したEnemyの分割Pieceに、ゲームプレイ平面内の飛散初速と個別の初期回転を与える。
/// </summary>
/// <remarks>
/// 分割・Piece生成・死亡判定は担当しない。
/// ステージへ向けた初速で再び地面に潜ることを避けるため、初期飛散方向は水平から上向きの範囲に限定する。
/// </remarks>
public sealed class EnemyDiggingDeathBurst : MonoBehaviour
{
    [Header("吹き飛ばし")]
    [Tooltip("全Pieceへ与える飛散初速度の大きさ（m/s）。左右・上方向へランダムに飛ばす。")]
    [SerializeField]
    [Min(0f)]
    private float burstSpeed = 8f;

    [Header("初期回転")]
    [Tooltip("Pieceごとに与える初期角速度の最小値（rad/s）。")]
    [SerializeField, Min(0f)]
    private float minimumAngularSpeed = 3f;

    [Tooltip("Pieceごとに与える初期角速度の最大値（rad/s）。最小値とともに0にすると初期回転を付与しない。")]
    [SerializeField, Min(0f)]
    private float maximumAngularSpeed = 12f;

    /// <summary>
    /// 今回の食い込み死亡で生成した各Pieceへ、ランダムな飛散初速度と初期角速度を与える。
    /// </summary>
    public bool BeginBurst(IReadOnlyList<Transform> pieces)
    {
        if (pieces == null || pieces.Count == 0)
        {
            Debug.LogWarning(
                $"{nameof(EnemyDiggingDeathBurst)}: 飛散対象Pieceがありません。",
                this);
            return false;
        }

        float resolvedBurstSpeed = Mathf.Max(0f, burstSpeed);
        ResolveAngularSpeedRange(out float resolvedMinimumAngularSpeed, out float resolvedMaximumAngularSpeed);
        int appliedPieceCount = 0;

        for (int pieceIndex = 0; pieceIndex < pieces.Count; pieceIndex++)
        {
            Transform piece = pieces[pieceIndex];
            if (piece == null)
            {
                continue;
            }

            Rigidbody pieceRigidbody = piece.GetComponent<Rigidbody>();
            if (pieceRigidbody == null || pieceRigidbody.isKinematic)
            {
                Debug.LogWarning(
                    $"{nameof(EnemyDiggingDeathBurst)}: " +
                    $"Piece '{piece.name}' に有効なRigidbodyがないため飛散できません。",
                    piece);
                continue;
            }

            // 現在の分割PieceはXY平面を移動し、Z方向を固定する。
            // 下向きの初速を避けながら、左右どちらへ飛ぶかはPieceごとにランダムに決める。
            float randomAngle = Random.Range(0f, Mathf.PI);
            Vector3 burstDirection = new Vector3(
                Mathf.Cos(randomAngle),
                Mathf.Sin(randomAngle),
                0f);

            // 質量差で飛散量が大きく変わらないよう、Impulseではなく速度変化を与える。
            if (resolvedBurstSpeed > 0f)
            {
                pieceRigidbody.AddForce(
                    burstDirection * resolvedBurstSpeed,
                    ForceMode.VelocityChange);
            }

            if (resolvedMaximumAngularSpeed > 0f)
            {
                // 3Dの回転軸をPieceごとに選ぶ。飛散方向と独立させ、断面の見え方にばらつきを出す。
                Vector3 spinAxis = Random.onUnitSphere;
                float angularSpeed = Random.Range(resolvedMinimumAngularSpeed, resolvedMaximumAngularSpeed);

                // Rigidbodyの既定の角速度上限で、設定した初期角速度が切り詰められないようにする。
                pieceRigidbody.maxAngularVelocity = Mathf.Max(
                    pieceRigidbody.maxAngularVelocity, resolvedMaximumAngularSpeed);
                pieceRigidbody.angularVelocity = spinAxis * angularSpeed;
                pieceRigidbody.WakeUp();
            }

            appliedPieceCount++;
        }

        if (appliedPieceCount > 0)
        {
            return true;
        }

        Debug.LogWarning(
            $"{nameof(EnemyDiggingDeathBurst)}: 飛散できるPieceがありませんでした。",
            this);
        return false;
    }

    private void ResolveAngularSpeedRange(out float minimum, out float maximum)
    {
        minimum = float.IsFinite(minimumAngularSpeed) ? Mathf.Max(0f, minimumAngularSpeed) : 0f;
        maximum = float.IsFinite(maximumAngularSpeed) ? Mathf.Max(minimum, maximumAngularSpeed) : minimum;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        burstSpeed = Mathf.Max(0f, burstSpeed);
        ResolveAngularSpeedRange(out minimumAngularSpeed, out maximumAngularSpeed);
    }
#endif
}
