using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 突進エネミーの接地と、崖を避けるための進行方向の地面を検査する。
/// 実際の移動量と壁の接触は本体カプセルを扱うMotorと共有する。
/// </summary>
public sealed class ChargeEnemyGroundChecker : IEnemyDebugRayProvider
{
    private const float DIRECTION_EPSILON = 0.001f;
    private const float PATH_SAMPLE_SPACING = 0.1f;
    private const int MAX_PATH_SAMPLE_COUNT = 512;
    private const float PROBE_SKIN = 0.025f;
    private const float PATH_DISTANCE_EPSILON = 0.001f;
    private const float GAP_SEARCH_SPACING = 0.025f;
    private const float STANDING_HEIGHT_TOLERANCE = 0.12f;

    private readonly ChargeEnemyData enemyData;
    private readonly Rigidbody enemyRigidbody;
    private readonly Collider enemyCollider;
    private readonly EnemyTriggerMovementMotor movementMotor;
    private readonly int stageMask;
    private readonly RaycastHit[] raycastHitBuffer = new RaycastHit[16];
    private readonly EnemyDebugRay[] debugRays = new EnemyDebugRay[3];
    private int debugRayCount;
    private string lastPathStepFailureReason = string.Empty;

    public string LastFailureReason { get; private set; } = string.Empty;
    public string LastSupportFailureReason { get; private set; } = string.Empty;
    public string LastPathScanFailureReason { get; private set; } = string.Empty;

    internal ChargeEnemyGroundChecker(ChargeEnemyData enemyData, Rigidbody enemyRigidbody,
        CapsuleCollider enemyCollider, EnemyTriggerMovementMotor movementMotor)
    {
        this.enemyData = enemyData;
        this.enemyRigidbody = enemyRigidbody;
        this.enemyCollider = enemyCollider;
        this.movementMotor = movementMotor;
        stageMask = movementMotor.ChargeGroundMask;
    }

    public bool IsStandingOnStageGround()
    {
        bool supported = movementMotor.TryGetChargeGroundSupport(enemyRigidbody.position, out _);
        LastSupportFailureReason = supported ? string.Empty : "本体カプセルの直下に支持面がありません。";
        return supported;
    }

    public bool IsAtGroundHeight(float targetBodyY)
    {
        return IsStandingOnStageGround() &&
               Mathf.Abs(targetBodyY - enemyRigidbody.position.y) <=
               Mathf.Max(enemyData.MaxGroundHeightDifference, STANDING_HEIGHT_TOLERANCE);
    }

    internal bool TryMoveOnGround(float directionSign, float speed, float remainingDistance,
        out Vector3 movement, out Vector3 supportNormal, out EnemyContactInfo obstacle)
    {
        ClearDebugRays();
        LastFailureReason = string.Empty;
        movement = Vector3.zero;
        supportNormal = Vector3.zero;
        obstacle = default;

        Vector3 origin = enemyRigidbody.position;
        if (!movementMotor.TryGetChargeGroundSupport(origin, out RaycastHit support))
        {
            LastFailureReason = "本体カプセルの直下に支持面がありません。";
            return false;
        }

        supportNormal = support.normal;
        float horizontalSpeedRatio = new Vector2(support.normal.x, support.normal.y).normalized.y;
        float distance = Mathf.Min(remainingDistance, speed * horizontalSpeedRatio * Time.fixedDeltaTime);
        if (distance <= 0f || directionSign == 0f)
        {
            return true;
        }

        float stepX = Mathf.Sign(directionSign) * distance;
        if (!movementMotor.TryPlanChargeGroundStep(origin, support, stepX, out movement, out obstacle))
        {
            LastFailureReason = obstacle.IsValid
                ? $"進行経路がStageに遮られています: {obstacle.OtherCollider.name}"
                : "進行先に通行可能な支持面がありません。";
            return false;
        }

        if (!TryCheckFrontGround(support, movement.x, out _))
        {
            return false;
        }

        movementMotor.QueueChargeGroundStep(movement);
        return true;
    }

    // 空中での突進は重力を維持し、近くに連続した地面がある場合だけ水平移動する。
    internal bool HasGroundAheadInAir(float stepX)
    {
        ClearDebugRays();
        LastFailureReason = string.Empty;
        Bounds bounds = enemyCollider.bounds;
        if (!TryGetNearestGroundHit(bounds.center,
                bounds.extents.y + enemyData.GroundCheckDownDistance, out RaycastHit ground) ||
            !IsSlopeAllowed(ground.normal))
        {
            LastFailureReason = "空中から進行方向の地面を確認できません。";
            return false;
        }

        return TryCheckFrontGround(ground, stepX, out _);
    }

    private bool TryCheckFrontGround(RaycastHit ground, float stepX, out RaycastHit frontGround)
    {
        Bounds bounds = enemyCollider.bounds;
        float frontX = bounds.center.x + Mathf.Sign(stepX) * (bounds.extents.x +
            Mathf.Max(enemyData.GroundCheckForwardOffset, Mathf.Abs(stepX)));
        return TryTraceGroundPath(ground, frontX, bounds.center.z, out frontGround);
    }

    internal bool TryGetGroundHeightChange(float targetX, out float heightChange)
    {
        heightChange = 0f;
        Bounds bounds = enemyCollider.bounds;
        if (!movementMotor.TryGetChargeGroundSupport(enemyRigidbody.position, out RaycastHit support) ||
            !TryTraceGroundPath(support, bounds.center.x, bounds.center.z, out RaycastHit current) ||
            !TryTraceGroundPath(current, targetX, bounds.center.z, out RaycastHit target))
        {
            return false;
        }

        heightChange = target.point.y - current.point.y;
        return Mathf.Abs(heightChange) > PROBE_SKIN;
    }

    public float MeasureSafeHorizontalDistance(float directionSign, float maximumDistance)
    {
        LastPathScanFailureReason = string.Empty;
        Vector3 position = enemyRigidbody.position;
        if (Mathf.Abs(directionSign) <= DIRECTION_EPSILON ||
            !movementMotor.TryGetChargeGroundSupport(position, out RaycastHit support))
        {
            LastPathScanFailureReason = "巡回経路の開始点に支持面がありません。";
            return 0f;
        }

        Bounds bounds = enemyCollider.bounds;
        float sign = Mathf.Sign(directionSign);
        if (!TryCheckFrontGround(support, sign * PATH_DISTANCE_EPSILON, out RaycastHit frontGround))
        {
            LastPathScanFailureReason = LastFailureReason;
            return 0f;
        }

        float measured = 0f;
        for (int i = 0; i < MAX_PATH_SAMPLE_COUNT && measured < maximumDistance; i++)
        {
            float stepX = sign * Mathf.Min(PATH_SAMPLE_SPACING, maximumDistance - measured);
            if (!movementMotor.TryPlanChargeGroundStep(position, support, stepX,
                    out Vector3 step, out EnemyContactInfo obstacle) ||
                !movementMotor.TryGetChargeGroundSupport(position + step, out support))
            {
                LastPathScanFailureReason = obstacle.IsValid
                    ? $"巡回経路がStageに遮られています: {obstacle.OtherCollider.name}"
                    : "巡回経路に通行可能な支持面がありません。";
                break;
            }

            float nextDistance = measured + Mathf.Abs(step.x);
            float frontX = bounds.center.x + sign *
                (nextDistance + bounds.extents.x + enemyData.GroundCheckForwardOffset);
            if (nextDistance <= measured ||
                !TryTraceGroundPath(frontGround, frontX, bounds.center.z, out frontGround))
            {
                LastPathScanFailureReason = LastFailureReason;
                break;
            }

            position += step;
            measured = nextDistance;
        }

        return measured;
    }

    internal bool IsSlopeAllowed(Vector3 normal) => movementMotor.IsWalkableGround(normal);

    internal void StopMovement() => movementMotor.StopChargeMovement();

    internal bool TryGetImpactPoint(EnemyContactInfo contact, float directionSign, out Vector3 point)
        => movementMotor.TryGetChargeImpactPoint(contact, directionSign, out point);

    private bool TryTraceGroundPath(
        RaycastHit startGround,
        float targetX,
        float targetZ,
        out RaycastHit lastGround)
    {
        lastGround = startGround;
        float totalDistance = Mathf.Abs(targetX - startGround.point.x);
        if (totalDistance <= PATH_DISTANCE_EPSILON)
        {
            return true;
        }

        int sampleCount = Mathf.CeilToInt(totalDistance / PATH_SAMPLE_SPACING);
        if (sampleCount > MAX_PATH_SAMPLE_COUNT)
        {
            LastFailureReason = "地面検査距離が一度に検証可能な上限を超えています。";
            lastGround = default;
            return false;
        }

        float startX = startGround.point.x;
        float traversalSign = Mathf.Sign(targetX - startX);
        for (int i = 1; i <= sampleCount; i++)
        {
            float nextX = Mathf.Lerp(startX, targetX, (float)i / sampleCount);
            // 隙間を越えて先の支持面を見つけた場合、次サンプルで後退しない。
            if ((nextX - lastGround.point.x) * traversalSign < -PATH_DISTANCE_EPSILON)
            {
                continue;
            }
            if (!TryGetNextGroundHit(lastGround, nextX, targetZ, out RaycastHit nextGround))
            {
                LastFailureReason =
                    $"進行経路の地面が未検出・許容角超過・高さ不連続です。 " +
                    $"sampleX={nextX:F3}, lastGroundY={lastGround.point.y:F3}, " +
                    $"maxSlope={enemyData.MaxGroundSlopeAngle:F2}, " +
                    $"maxHeightDifference={enemyData.MaxGroundHeightDifference:F3}, " +
                    $"detail={lastPathStepFailureReason}";
                lastGround = default;
                return false;
            }

            lastGround = nextGround;
        }

        return true;
    }

    private bool TryGetNextGroundHit(
        RaycastHit previousGround,
        float nextX,
        float nextZ,
        out RaycastHit nextGround)
    {
        nextGround = default;
        lastPathStepFailureReason = string.Empty;
        float deltaX = nextX - previousGround.point.x;
        if (Mathf.Abs(deltaX) <= PATH_DISTANCE_EPSILON)
        {
            nextGround = previousGround;
            return true;
        }

        // 欠けた地面Rayを無条件に崖とはみなさず、ごく短い範囲だけ次の上面を探す。
        // 検索に失敗した場合、未確認の空間を通行可能とは扱わない。
        float directionSign = Mathf.Sign(deltaX);
        float gapLimit = Mathf.Max(0f, enemyData.GroundConnectionGapTolerance);
        int gapSamples = Mathf.CeilToInt(gapLimit / GAP_SEARCH_SPACING);
        for (int sample = 0; sample <= gapSamples; sample++)
        {
            float extraDistance = sample == 0 ? 0f :
                Mathf.Min(sample * GAP_SEARCH_SPACING, gapLimit);
            float sampleX = nextX + directionSign * extraDistance;
            if (!TryGetGroundAtPathSample(previousGround, sampleX, nextZ,
                    out RaycastHit hit))
            {
                // 斜面上面が見つかっても、許容外の高さ/角度ならその先を探さない。
                // 隣接する別の安全な地面を探して本物の壁を飛ばさないため。
                if (!string.IsNullOrEmpty(lastPathStepFailureReason) &&
                    !lastPathStepFailureReason.StartsWith("地面Ray未Hit"))
                {
                    return false;
                }
                continue;
            }

            if (sample > 0 &&
                Mathf.Abs(hit.point.x - previousGround.point.x) >
                    gapLimit + PATH_SAMPLE_SPACING + PATH_DISTANCE_EPSILON)
            {
                lastPathStepFailureReason =
                    $"隙間の長さが許容外: fromX={previousGround.point.x:F3}, " +
                    $"toX={hit.point.x:F3}, maxGap={gapLimit:F3}";
                return false;
            }

            nextGround = hit;
            return true;
        }

        return false;
    }

    private bool TryGetGroundAtPathSample(
        RaycastHit previousGround,
        float sampleX,
        float sampleZ,
        out RaycastHit nextGround)
    {
        nextGround = default;
        float horizontalDistance = Mathf.Abs(sampleX - previousGround.point.x);
        float slopeHeightAllowance = GetSlopeHeightAllowance(horizontalDistance);
        float connectionAllowance = Mathf.Min(
            enemyData.MaxGroundHeightDifference,
            enemyData.GroundConnectionHeightTolerance);
        float lowerReach = Mathf.Max(enemyData.GroundCheckDownDistance,
            slopeHeightAllowance + connectionAllowance) + PROBE_SKIN;
        float expectedRise = -previousGround.normal.x * (sampleX - previousGround.point.x) /
            previousGround.normal.y;
        float localRise = Mathf.Min(slopeHeightAllowance, Mathf.Max(0f, expectedRise)) +
            connectionAllowance + PROBE_SKIN;
        float rayRise = slopeHeightAllowance + connectionAllowance + PROBE_SKIN;
        Vector3 rayOrigin = new Vector3(sampleX, previousGround.point.y + rayRise, sampleZ);
        bool hitGround = TryGetNearestGroundHit(rayOrigin, rayRise + lowerReach, out RaycastHit hit);
        if (hitGround && IsContinuousGround(previousGround, hit, horizontalDistance, connectionAllowance))
        {
            nextGround = hit;
            return true;
        }

        // 広い照会範囲で別の高さの床を拾った場合は、現在の面と連続する高さを調べる。
        rayOrigin.y = previousGround.point.y + localRise;
        if (localRise < rayRise - PATH_DISTANCE_EPSILON &&
            TryGetNearestGroundHit(rayOrigin, localRise + lowerReach, out RaycastHit localHit))
        {
            hitGround = true;
            if (IsContinuousGround(previousGround, localHit, horizontalDistance, connectionAllowance))
            {
                nextGround = localHit;
                return true;
            }
        }

        lastPathStepFailureReason = hitGround
            ? $"角度または高さ差が許容外: from={previousGround.point}, x={sampleX:F3}"
            : $"地面Ray未Hit: from={previousGround.point}, x={sampleX:F3}";
        return false;
    }

    private bool IsContinuousGround(RaycastHit previous, RaycastHit next,
        float horizontalDistance, float connectionAllowance)
    {
        if (!IsSlopeAllowed(next.normal))
        {
            return false;
        }

        float allowedHeight = GetGroundTangentRiseLimit(previous.normal, next.normal, horizontalDistance) +
            PROBE_SKIN + (previous.collider != next.collider ? connectionAllowance : 0f);
        return Mathf.Abs(next.point.y - previous.point.y) <= allowedHeight + PATH_DISTANCE_EPSILON;
    }

    private float GetSlopeHeightAllowance(float horizontalDistance)
    {
        // 90度指定時にtan(90°)が発散しないよう、1区間で探索する高さを
        // Colliderの高さに制限する。垂直面自体はIsSlopeAllowedで拒否する。
        float slopeRadians = enemyData.MaxGroundSlopeAngle * Mathf.Deg2Rad;
        float maximumGrade = Mathf.Sin(slopeRadians) /
            Mathf.Max(Mathf.Cos(slopeRadians), DIRECTION_EPSILON);
        float maximumProbeRise = enemyCollider.bounds.size.y +
            enemyData.GroundCheckDownDistance;
        return Mathf.Min(horizontalDistance * maximumGrade, maximumProbeRise);
    }

    private float GetGroundTangentRiseLimit(
        Vector3 previousNormal,
        Vector3 nextNormal,
        float horizontalDistance)
    {
        // 同じ高さにある離れた足場や段差の垂直側面を、
        // 設定上限角だけを理由に滑らかな斜面とはみなさない。
        float previousGrade = Mathf.Abs(previousNormal.x) /
            Mathf.Max(previousNormal.y, DIRECTION_EPSILON);
        float nextGrade = Mathf.Abs(nextNormal.x) /
            Mathf.Max(nextNormal.y, DIRECTION_EPSILON);
        return Mathf.Max(previousGrade, nextGrade) * horizontalDistance;
    }

    private bool TryGetNearestGroundHit(
        Vector3 rayOrigin,
        float rayDistance,
        out RaycastHit nearestGroundHit)
    {
        RecordDebugRay(
            rayOrigin,
            Vector3.down,
            rayDistance);

        int hitCount =
            Physics.RaycastNonAlloc(
                rayOrigin,
                Vector3.down,
                raycastHitBuffer,
                rayDistance,
                stageMask,
                QueryTriggerInteraction.Ignore);

        RaycastHit[] hits = raycastHitBuffer;
        if (hitCount == hits.Length)
        {
            hits = Physics.RaycastAll(rayOrigin, Vector3.down, rayDistance, stageMask,
                QueryTriggerInteraction.Ignore);
            hitCount = hits.Length;
        }

        float nearestDistance =
            float.PositiveInfinity;

        nearestGroundHit = default;

        bool hasGroundHit = false;

        for (int i = 0;
             i < hitCount;
             i++)
        {
            RaycastHit hit =
                hits[i];

            Collider hitCollider =
                hit.collider;

            if (hitCollider == null ||
                hit.distance >= nearestDistance)
            {
                continue;
            }

            nearestDistance =
                hit.distance;

            nearestGroundHit =
                hit;

            hasGroundHit = true;
        }

        return hasGroundHit;
    }

    public void ClearDebugRays()
    {
        debugRayCount = 0;
    }

    public void CollectDebugRays(
        List<EnemyDebugRay> targetDebugRays)
    {
        if (targetDebugRays == null)
        {
            throw new ArgumentNullException(
                nameof(targetDebugRays));
        }

        for (int i = 0;
             i < debugRayCount;
             i++)
        {
            targetDebugRays.Add(
                debugRays[i]);
        }
    }

    private void RecordDebugRay(
        Vector3 origin,
        Vector3 direction,
        float distance)
    {
        // サンプル増加時も表示用メモリを増やさず、最後のRayを確認できるようにする。
        int recordIndex = Mathf.Min(debugRayCount, debugRays.Length - 1);
        debugRays[recordIndex] = new EnemyDebugRay(
            origin,
            direction,
            distance,
            EnemyDebugRayKind.GroundCheck);
        if (debugRayCount < debugRays.Length)
        {
            debugRayCount++;
        }
    }
}
