using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;
using UnityEngine.Serialization;

public enum EnemyCutPieceBurstMode
{
    Standard = 0,
    UpperBodyLaunch = 1,
    OppositeDirectionLaunch = 2
}

/// <summary>
/// 通常攻撃死亡で生成された物理Pieceの飛散と初期回転を設定する。
/// </summary>
[DisallowMultipleComponent]
public sealed class EnemyCutPieceBurst : MonoBehaviour
{
    private const float DIRECTION_EPSILON_SQR = 0.000001f;
    private const float SIDE_DIRECTION_EPSILON = 0.001f;
    private const float CENTER_EPSILON = 0.01f;
    private const float MIN_BURST_DECAY_DURATION = 0.01f;

    [SerializeField]
    private EnemyCutPieceBurstMode burstMode;

    [Tooltip("既存モデルの分離方向と減衰を使い、通常攻撃時に目標角速度とランダム幅を適用する。")]
    [SerializeField]
    private bool enhanceStandardBurst;

    [Tooltip("従来方式で与えるImpulse。各Pieceの質量に応じて初速が変わる。")]
    [SerializeField, Min(0f), FormerlySerializedAs("burstSpeed")]
    private float burstImpulse = 8f;

    [Tooltip("従来方式の飛散Impulse由来の速度を弱める時間（秒）。")]
    [SerializeField, Min(MIN_BURST_DECAY_DURATION)]
    private float burstVelocityDecayDuration = 0.8f;

    [Tooltip("横軸は減衰時間の割合、縦軸は初期飛散速度の残量。")]
    [SerializeField]
    private AnimationCurve burstVelocityDecayCurve = AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);

    [Tooltip("従来方式で回転率0のときに与える回転Impulse。")]
    [SerializeField, Min(0f)]
    private float minimumTorqueImpulse = 0.1f;

    [Tooltip("従来方式で回転率1のときに与える回転Impulse。")]
    [SerializeField, Min(0f)]
    private float maximumTorqueImpulse = 0.4f;

    [Tooltip("上半身またはドローンのPieceへ与える基準Impulse。")]
    [SerializeField, Min(0f)]
    private float launchImpulse = 8f;

    [Tooltip("水平から上への基準角度（度）。")]
    [SerializeField, Range(0f, 80f)]
    private float launchAngle = 30f;

    [Tooltip("基準の飛散Impulseに加える上向きのImpulse。")]
    [SerializeField, Min(0f)]
    private float upwardImpulse = 0.5f;

    [Tooltip("軽い小片への過大な加速を抑える飛散初速の上限（m/s）。")]
    [SerializeField, Min(0f)]
    private float maximumLaunchSpeed = 16f;

    [Tooltip("下半身がその場で倒れ始めるための弱い初期角速度（rad/s）。")]
    [SerializeField, Range(0f, 3f)]
    private float toppleAngularSpeed = 1f;

    [Tooltip("左右の位置差がほぼないドローンのPieceを振り分ける際に使う正面（ローカル+Z）。")]
    [SerializeField]
    private Transform facingRoot;

    [Tooltip("回転率0のときの基準角速度（rad/s）。")]
    [SerializeField, Min(0f)]
    private float minimumAngularSpeed = 3f;

    [Tooltip("回転率1のときの基準角速度（rad/s）。")]
    [SerializeField, Min(0f)]
    private float maximumAngularSpeed = 12f;

    [Tooltip("ランダム幅を反映した後の角速度上限（rad/s）。切断PieceのRigidbodyにのみ適用する。")]
    [SerializeField, Min(0.1f)]
    private float angularSpeedLimit = 15f;

    [Tooltip("Pieceごとの飛散角度の増減幅（±度）。")]
    [SerializeField, Range(0f, 30f)]
    private float launchAngleVariation = 10f;

    [Tooltip("Pieceごとの飛散Impulseの増減幅。0.15なら±15%。")]
    [SerializeField, Range(0f, 0.5f)]
    private float launchImpulseVariation = 0.15f;

    [Tooltip("Pieceごとの基準角速度の増減幅。0.2なら±20%。")]
    [SerializeField, Range(0f, 0.5f)]
    private float angularSpeedVariation = 0.2f;

    [Tooltip("ゲームプレイ平面に垂直なZ軸を起点にした軸の最大傾き（度）。")]
    [SerializeField, Range(0f, 30f)]
    private float spinAxisVariation = 10f;

    // 最初の飛散Impulse由来の速度だけを追跡する。重力・衝突による速度は直接スケールしない。
    private readonly List<Rigidbody> decayingPieceRigidbodies = new List<Rigidbody>();
    private readonly List<Vector3> initialBurstVelocityChanges = new List<Vector3>();
    private float burstDecayElapsedTime;
    private float previousBurstVelocityMultiplier = 1f;
    private bool isBurstDecayActive;

    private void FixedUpdate()
    {
        UpdateBurstVelocityDecay();
    }

    public bool BeginBurst(
        IReadOnlyList<Transform> cutPieces,
        Vector2 resolvedKnockbackVelocity,
        float hitSourceDirectionSign,
        float chainsawRotationRatio,
        int meshPieceCount = -1,
        bool useLegacyBurst = false)
    {
        ResetBurstVelocityDecayState();
        if (cutPieces == null || cutPieces.Count == 0)
        {
            Debug.LogWarning($"{nameof(EnemyCutPieceBurst)}: 吹き飛ばす切断片がありません。", this);
            return false;
        }

        float rotationRatio = float.IsNaN(chainsawRotationRatio)
            ? 0f
            : Mathf.Clamp01(chainsawRotationRatio);
        bool launchMeshPieces = !useLegacyBurst &&
            (burstMode == EnemyCutPieceBurstMode.UpperBodyLaunch ||
             burstMode == EnemyCutPieceBurstMode.OppositeDirectionLaunch);
        bool enhanceStandard = !useLegacyBurst &&
            burstMode == EnemyCutPieceBurstMode.Standard && enhanceStandardBurst;

        // 追加死亡Piece（盾など）を上下・前後の判定に含めない。
        int launchCount = launchMeshPieces
            ? meshPieceCount < 0 ? cutPieces.Count : Mathf.Min(meshPieceCount, cutPieces.Count)
            : 0;
        int appliedCount = 0;
        if (launchCount > 0)
        {
            appliedCount = LaunchMeshPieces(cutPieces, launchCount, resolvedKnockbackVelocity,
                hitSourceDirectionSign, rotationRatio);
        }

        Vector3 knockbackDirection = new Vector3(resolvedKnockbackVelocity.x, resolvedKnockbackVelocity.y, 0f);
        if (knockbackDirection.sqrMagnitude > DIRECTION_EPSILON_SQR || enhanceStandard)
        {
            knockbackDirection.Normalize();
            for (int i = launchCount; i < cutPieces.Count; i++)
            {
                Rigidbody body = GetDynamicBody(cutPieces[i]);
                if (body == null)
                {
                    continue;
                }

                ApplyStandardBurst(body, knockbackDirection, hitSourceDirectionSign, rotationRatio,
                    enhanceStandard);
                appliedCount++;
            }
        }

        isBurstDecayActive = decayingPieceRigidbodies.Count > 0;
        if (appliedCount == 0)
        {
            Debug.LogWarning($"{nameof(EnemyCutPieceBurst)}: 吹き飛ばしを適用できる切断片がありません。", this);
        }

        return appliedCount > 0;
    }

    private int LaunchMeshPieces(
        IReadOnlyList<Transform> cutPieces,
        int pieceCount,
        Vector2 knockbackVelocity,
        float hitSourceSign,
        float rotationRatio)
    {
        using var pooledPieces = ListPool<(Rigidbody body, Vector2 center)>.Get(out var pieces);
        Vector2 minimumCenter = Vector2.positiveInfinity;
        Vector2 maximumCenter = Vector2.negativeInfinity;
        for (int i = 0; i < pieceCount; i++)
        {
            Transform piece = cutPieces[i];
            Rigidbody body = GetDynamicBody(piece);
            if (body == null)
            {
                continue;
            }

            // 分割直後は元モデルと同じ原点にあるPieceもあるため、各MeshのBounds中心を使う。
            Vector2 center = piece.TryGetComponent(out MeshFilter meshFilter) && meshFilter.sharedMesh != null
                ? piece.TransformPoint(meshFilter.sharedMesh.bounds.center)
                : body.worldCenterOfMass;
            pieces.Add((body, center));
            minimumCenter = Vector2.Min(minimumCenter, center);
            maximumCenter = Vector2.Max(maximumCenter, center);
        }

        if (pieces.Count == 0)
        {
            return 0;
        }

        Vector2 middle = minimumCenter + (maximumCenter - minimumCenter) * 0.5f;
        float attackSign = Mathf.Abs(knockbackVelocity.x) > SIDE_DIRECTION_EPSILON
            ? Mathf.Sign(knockbackVelocity.x)
            : hitSourceSign > 0f ? -1f : 1f;
        float facingX = facingRoot != null ? facingRoot.forward.x : 0f;
        float forwardSign = Mathf.Abs(facingX) > SIDE_DIRECTION_EPSILON ? Mathf.Sign(facingX) : attackSign;

        foreach ((Rigidbody body, Vector2 center) in pieces)
        {
            Vector2 offset = center - middle;
            if (burstMode == EnemyCutPieceBurstMode.UpperBodyLaunch)
            {
                if (offset.y > CENTER_EPSILON)
                {
                    ApplyLaunchImpulse(body, attackSign, offset);
                    ApplySpin(body, -attackSign, rotationRatio);
                }
                else
                {
                    // 下側は位置を押さず、重力と接触で倒れ始める分だけ回転を与える。
                    body.angularVelocity = Vector3.forward * (-attackSign * toppleAngularSpeed);
                }

                continue;
            }

            // 左右差を優先し、ほぼ上下に重なるPieceは上側を機体の正面へ逃がす。
            // XYの位置差が両方とも小さいPieceには水平方向のImpulseを与えない。
            float separation = Mathf.Abs(offset.x) > CENTER_EPSILON ? offset.x : offset.y * forwardSign;
            if (Mathf.Abs(separation) > CENTER_EPSILON)
            {
                float separationSign = Mathf.Sign(separation);
                ApplyLaunchImpulse(body, separationSign);
                ApplySpin(body, separationSign, rotationRatio);
            }
            else
            {
                ApplySpin(body, -attackSign, rotationRatio);
            }
        }

        return pieces.Count;
    }

    private void ApplyLaunchImpulse(Rigidbody body, float horizontalSign, Vector2 upperOffset = default)
    {
        // 角度に幅を持たせても、上向き・分離方向の成分は維持する。
        float angle = Mathf.Clamp(launchAngle + Random.Range(-launchAngleVariation, launchAngleVariation),
            0f, 85f) * Mathf.Deg2Rad;
        Vector3 impulse = new Vector3(horizontalSign * Mathf.Cos(angle), Mathf.Sin(angle), 0f) * launchImpulse;
        impulse.y += upwardImpulse;
        // 斜め切断で上側が攻撃元寄りにある場合は、下側へ近づかないよう水平方向を弱める。
        float towardLowerPieces = -horizontalSign * upperOffset.x;
        if (towardLowerPieces > CENTER_EPSILON)
        {
            impulse.x = horizontalSign * Mathf.Min(Mathf.Abs(impulse.x),
                impulse.y * upperOffset.y / towardLowerPieces);
        }

        impulse *= Random.Range(1f - launchImpulseVariation, 1f + launchImpulseVariation);
        body.AddForce(Vector3.ClampMagnitude(impulse, body.mass * maximumLaunchSpeed), ForceMode.Impulse);
    }

    private void ApplySpin(Rigidbody body, float sign, float rotationRatio)
    {
        float speed = Mathf.Lerp(minimumAngularSpeed, Mathf.Max(minimumAngularSpeed, maximumAngularSpeed),
            rotationRatio);
        speed *= Random.Range(1f - angularSpeedVariation, 1f + angularSpeedVariation);
        Vector3 tiltAxis = Quaternion.AngleAxis(Random.Range(0f, 360f), Vector3.forward) * Vector3.right;
        Vector3 spinAxis = Quaternion.AngleAxis(Random.Range(0f, spinAxisVariation), tiltAxis) * Vector3.forward;
        body.maxAngularVelocity = angularSpeedLimit;
        body.angularVelocity = spinAxis * (sign * Mathf.Min(speed, angularSpeedLimit));
    }

    private void ApplyStandardBurst(
        Rigidbody body, Vector3 direction, float hitSourceSign, float rotationRatio, bool enhance)
    {
        Vector3 impulse = direction * burstImpulse;
        if (enhance)
        {
            impulse = Quaternion.AngleAxis(Random.Range(-launchAngleVariation, launchAngleVariation), Vector3.forward)
                * impulse * Random.Range(1f - launchImpulseVariation, 1f + launchImpulseVariation);
            ApplySpin(body, hitSourceSign < 0f ? -1f : 1f, rotationRatio);
        }
        else if (Mathf.Abs(hitSourceSign) > SIDE_DIRECTION_EPSILON)
        {
            float torque = Mathf.Lerp(minimumTorqueImpulse, maximumTorqueImpulse, rotationRatio);
            body.AddTorque(Vector3.forward * (Mathf.Sign(hitSourceSign) * torque), ForceMode.Impulse);
        }

        if (impulse.sqrMagnitude > 0f)
        {
            body.AddForce(impulse, ForceMode.Impulse);
            decayingPieceRigidbodies.Add(body);
            initialBurstVelocityChanges.Add(impulse / body.mass);
        }
    }

    private Rigidbody GetDynamicBody(Transform piece)
    {
        if (piece == null)
        {
            return null;
        }

        if (piece.TryGetComponent(out Rigidbody body) && !body.isKinematic)
        {
            return body;
        }

        Debug.LogWarning($"{nameof(EnemyCutPieceBurst)}: 切断片に有効なRigidbodyがありません。", piece);
        return null;
    }

    /// <summary>
    /// 最初のImpulseが作った速度成分だけを、物理更新ごとに減衰カーブへ近づける。
    /// </summary>
    /// <remarks>
    /// Rigidbody全体のlinearVelocityを倍率変更すると、Physics.gravityやCollider衝突によって
    /// 生じた速度まで弱めてしまう。そこでImpulse / Massで求めた初期飛散速度成分を別管理し、
    /// 前回倍率との差分を減速量として使用する。現在速度を初期飛散方向へ射影し、
    /// 今回の減速で残速を使い切る場合は適用せずPhysicsへ任せることで、衝突後の停止や反射と競合しない。
    /// </remarks>
    private void UpdateBurstVelocityDecay()
    {
        if (!isBurstDecayActive)
        {
            return;
        }

        float decayDuration =
            Mathf.Max(
                MIN_BURST_DECAY_DURATION,
                burstVelocityDecayDuration);

        burstDecayElapsedTime =
            Mathf.Min(
                burstDecayElapsedTime +
                Time.fixedDeltaTime,
                decayDuration);

        float normalizedTime =
            Mathf.Clamp01(
                burstDecayElapsedTime /
                decayDuration);

        float evaluatedMultiplier =
            burstVelocityDecayCurve != null &&
            burstVelocityDecayCurve.length > 0
                ? burstVelocityDecayCurve.Evaluate(
                    normalizedTime)
                : 1f - normalizedTime;

        float nextMultiplier =
            Mathf.Clamp01(
                evaluatedMultiplier);

        // 「時間経過で弱くなる」という責務から外れないよう、
        // Curveが途中で上昇していても飛散速度を再加速させない。
        nextMultiplier =
            Mathf.Min(
                previousBurstVelocityMultiplier,
                nextMultiplier);

        if (normalizedTime >= 1f)
        {
            nextMultiplier = 0f;
        }

        float multiplierDelta =
            nextMultiplier -
            previousBurstVelocityMultiplier;

        if (!Mathf.Approximately(
                multiplierDelta,
                0f))
        {
            for (int i = decayingPieceRigidbodies.Count - 1;
                 i >= 0;
                 i--)
            {
                Rigidbody pieceRigidbody =
                    decayingPieceRigidbodies[i];

                if (pieceRigidbody == null ||
                    pieceRigidbody.isKinematic)
                {
                    continue;
                }

                Vector3 initialBurstVelocityChange =
                    initialBurstVelocityChanges[i];

                if (initialBurstVelocityChange.sqrMagnitude <=
                    DIRECTION_EPSILON_SQR)
                {
                    decayingPieceRigidbodies.RemoveAt(i);
                    initialBurstVelocityChanges.RemoveAt(i);
                    continue;
                }

                float initialBurstSpeed =
                    initialBurstVelocityChange.magnitude;

                Vector3 initialBurstDirection =
                    initialBurstVelocityChange /
                    initialBurstSpeed;

                float currentBurstDirectionSpeed =
                    Vector3.Dot(
                        pieceRigidbody.linearVelocity,
                        initialBurstDirection);

                // 衝突などですでに停止・反転しているPieceへ減速を追加すると、
                // 飛散処理自身が逆向き速度を作るため、この時点で減衰対象から外す。
                if (currentBurstDirectionSpeed <= 0f)
                {
                    decayingPieceRigidbodies.RemoveAt(i);
                    initialBurstVelocityChanges.RemoveAt(i);
                    continue;
                }

                float requestedDecelerationSpeed =
                    initialBurstSpeed *
                    -multiplierDelta;

                if (requestedDecelerationSpeed <= 0f)
                {
                    continue;
                }

                // 現在残っている飛散方向速度を今回の減衰だけで使い切る状況では、
                // VelocityChangeを適用しない。衝突・摩擦などでPhysics側がすでに
                // 速度を落としている可能性があるため、以降は通常のPhysicsへ任せる。
                if (requestedDecelerationSpeed >=
                    currentBurstDirectionSpeed)
                {
                    decayingPieceRigidbodies.RemoveAt(i);
                    initialBurstVelocityChanges.RemoveAt(i);
                    continue;
                }

                Vector3 burstVelocityChange =
                    -initialBurstDirection *
                    requestedDecelerationSpeed;

                pieceRigidbody.AddForce(
                    burstVelocityChange,
                    ForceMode.VelocityChange);
            }
        }

        if (decayingPieceRigidbodies.Count == 0)
        {
            ResetBurstVelocityDecayState();
            return;
        }

        previousBurstVelocityMultiplier =
            nextMultiplier;

        if (normalizedTime >= 1f)
        {
            ResetBurstVelocityDecayState();
        }
    }

    internal void StopBurst() => ResetBurstVelocityDecayState();

    private void ResetBurstVelocityDecayState()
    {
        decayingPieceRigidbodies.Clear();
        initialBurstVelocityChanges.Clear();
        burstDecayElapsedTime = 0f;
        previousBurstVelocityMultiplier = 1f;
        isBurstDecayActive = false;
    }

#if UNITY_EDITOR
    private void OnValidate()
    {
        burstImpulse =
            Mathf.Max(
                0f,
                burstImpulse);

        burstVelocityDecayDuration =
            Mathf.Max(
                MIN_BURST_DECAY_DURATION,
                burstVelocityDecayDuration);

        if (burstVelocityDecayCurve == null ||
            burstVelocityDecayCurve.length == 0)
        {
            burstVelocityDecayCurve =
                AnimationCurve.EaseInOut(
                    0f,
                    1f,
                    1f,
                    0f);
        }

        minimumTorqueImpulse =
            Mathf.Max(
                0f,
                minimumTorqueImpulse);

        maximumTorqueImpulse =
            Mathf.Max(
                minimumTorqueImpulse,
                maximumTorqueImpulse);
    }
#endif
}
