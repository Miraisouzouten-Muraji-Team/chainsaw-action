using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// A*で取得済みのXY平面経路の角を2次ベジェ曲線で丸める。
/// 曲線生成と通行可能性の検証のみを担当し、経路追従や再探索は行わない。
/// </summary>
public sealed class DroneEnemyPathSmoother
{
    private const float MAX_CORNER_TRIM_DISTANCE = 1f;
    private const float MAX_SEGMENT_TRIM_RATIO = 0.45f;
    private const float MIN_CORNER_TRIM_DISTANCE = 0.025f;
    private const float MIN_TURN_ANGLE = 5f;
    private const float MAX_TURN_ANGLE = 170f;
    private const int CURVE_SAMPLE_COUNT = 8;
    private const int MAX_TRIM_ATTEMPTS = 5;

    private readonly List<Vector3> smoothedPath = new List<Vector3>();
    private readonly List<Vector3> cornerSamples = new List<Vector3>(CURVE_SAMPLE_COUNT + 1);

    /// <summary>
    /// 安全に丸められた角がある場合のみ、元の経路を検証済みの折れ線近似に置換する。
    /// 終点およびSafety Marginからの脱出用Waypointは変更しない。
    /// </summary>
    public bool TrySmoothPath(
        Vector3 startPosition,
        List<Vector3> path,
        Vector3 boxCenterOffset,
        Vector3 navigationHalfExtents,
        Quaternion boxOrientation,
        LayerMask obstacleMask)
    {
        smoothedPath.Clear();
        cornerSamples.Clear();

        if (path.Count < 2)
        {
            return false;
        }

        bool requiresStartEscape = !PlanarAStarPathfinder.IsPositionClear(
            startPosition, boxCenterOffset, navigationHalfExtents, boxOrientation, obstacleMask);
        bool hasRoundedCorner = false;
        Vector3 lastOutputPosition = startPosition;

        for (int i = 0; i < path.Count - 1; i++)
        {
            Vector3 previous = i == 0 ? startPosition : path[i - 1];
            Vector3 corner = path[i];
            Vector3 next = path[i + 1];

            // 脱出区間は実Boxによる特別な通行条件を持つため短縮しない。
            if (!(i == 0 && requiresStartEscape) &&
                TryBuildRoundedCorner(previous, corner, next, lastOutputPosition,
                    boxCenterOffset, navigationHalfExtents, boxOrientation, obstacleMask))
            {
                smoothedPath.AddRange(cornerSamples);
                lastOutputPosition = cornerSamples[cornerSamples.Count - 1];
                hasRoundedCorner = true;
            }
            else
            {
                smoothedPath.Add(corner);
                lastOutputPosition = corner;
            }
        }

        if (!hasRoundedCorner)
        {
            return false;
        }

        smoothedPath.Add(path[path.Count - 1]);
        path.Clear();
        path.AddRange(smoothedPath);
        return true;
    }

    private bool TryBuildRoundedCorner(
        Vector3 previous,
        Vector3 corner,
        Vector3 next,
        Vector3 lastOutputPosition,
        Vector3 boxCenterOffset,
        Vector3 navigationHalfExtents,
        Quaternion boxOrientation,
        LayerMask obstacleMask)
    {
        Vector3 incoming = corner - previous;
        Vector3 outgoing = next - corner;
        incoming.z = 0f;
        outgoing.z = 0f;

        float incomingLength = incoming.magnitude;
        float outgoingLength = outgoing.magnitude;
        float trimDistance = Mathf.Min(MAX_CORNER_TRIM_DISTANCE,
            Mathf.Min(incomingLength, outgoingLength) * MAX_SEGMENT_TRIM_RATIO);

        if (trimDistance < MIN_CORNER_TRIM_DISTANCE)
        {
            return false;
        }

        Vector3 incomingDirection = incoming / incomingLength;
        Vector3 outgoingDirection = outgoing / outgoingLength;
        float turnAngle = Vector3.Angle(incomingDirection, outgoingDirection);
        if (turnAngle < MIN_TURN_ANGLE || turnAngle > MAX_TURN_ANGLE)
        {
            return false;
        }

        // 隣接する角の補間範囲が重ならないよう、各辺の半分未満だけを使用する。
        // 障害物に近い角では範囲を縮小し、安全な曲線が得られなければ元の角を残す。
        for (int attempt = 0; attempt < MAX_TRIM_ATTEMPTS &&
             trimDistance >= MIN_CORNER_TRIM_DISTANCE; attempt++, trimDistance *= 0.5f)
        {
            Vector3 entry = corner - incomingDirection * trimDistance;
            Vector3 exit = corner + outgoingDirection * trimDistance;
            cornerSamples.Clear();
            cornerSamples.Add(entry);

            for (int sampleIndex = 1; sampleIndex <= CURVE_SAMPLE_COUNT; sampleIndex++)
            {
                float t = (float)sampleIndex / CURVE_SAMPLE_COUNT;
                // de Casteljauによる2次ベジェ曲線の評価。
                Vector3 a = Vector3.Lerp(entry, corner, t);
                Vector3 b = Vector3.Lerp(corner, exit, t);
                cornerSamples.Add(Vector3.Lerp(a, b, t));
            }

            if (IsCornerClear(lastOutputPosition, next, boxCenterOffset,
                    navigationHalfExtents, boxOrientation, obstacleMask))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsCornerClear(
        Vector3 previous,
        Vector3 next,
        Vector3 boxCenterOffset,
        Vector3 navigationHalfExtents,
        Quaternion boxOrientation,
        LayerMask obstacleMask)
    {
        // 実際に追従する折れ線の全区間を、既存の配置判定とBox Sweepで検証する。
        // 曲線の点だけを検証しても、点と点の間を通過できる保証にはならない。
        if (!PlanarAStarPathfinder.IsPositionClear(previous, boxCenterOffset,
                navigationHalfExtents, boxOrientation, obstacleMask))
        {
            return false;
        }

        for (int i = 0; i <= cornerSamples.Count; i++)
        {
            Vector3 point = i == cornerSamples.Count ? next : cornerSamples[i];
            if (!PlanarAStarPathfinder.IsPositionClear(point, boxCenterOffset,
                    navigationHalfExtents, boxOrientation, obstacleMask) ||
                !PlanarAStarPathfinder.IsTraversalClear(previous, point, boxCenterOffset,
                    navigationHalfExtents, boxOrientation, obstacleMask))
            {
                return false;
            }

            previous = point;
        }

        return true;
    }
}
