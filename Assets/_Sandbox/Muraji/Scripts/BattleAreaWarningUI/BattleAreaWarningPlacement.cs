using System.Collections.Generic;
using UnityEngine;

internal static class BattleAreaWarningPlacement
{
    private const int EDGE_LANES = 3;
    private const float DIRECTION_EPSILON = 0.0001f;

    // 矢印の大きさを考慮し、敵に近い画面端からHUDと他の矢印を避けて配置する。
    public static bool TryPlace(Rect display, Vector2 origin, Vector2 target, Vector2 size,
        IReadOnlyList<Rect> obstacles, float padding, Vector2 pivotOffset, bool rotatesAtRoot,
        out Rect footprint, out float angle)
    {
        Vector2 maximumExtents = rotatesAtRoot ? Vector2.one * (size.magnitude * 0.5f) : size * 0.5f;
        float step = Mathf.Max(4f, Mathf.Min(size.x, size.y) * 0.25f);
        Vector2 direction = target - origin;
        if (direction.sqrMagnitude < DIRECTION_EPSILON) direction = Vector2.right;
        direction.Normalize();

        for (int lane = 0; lane < EDGE_LANES; lane++)
        {
            float inset = padding + lane * (Mathf.Min(size.x, size.y) + padding);
            Rect edge = Rect.MinMaxRect(display.xMin + maximumExtents.x + inset, display.yMin + maximumExtents.y + inset,
                display.xMax - maximumExtents.x - inset, display.yMax - maximumExtents.y - inset);
            if (edge.width <= 0f || edge.height <= 0f) break;

            Vector2 center = new Vector2(Mathf.Clamp(origin.x, edge.xMin, edge.xMax),
                Mathf.Clamp(origin.y, edge.yMin, edge.yMax));
            float horizontalDistance = Mathf.Abs(direction.x) < DIRECTION_EPSILON ? float.PositiveInfinity :
                ((direction.x > 0f ? edge.xMax : edge.xMin) - center.x) / direction.x;
            float verticalDistance = Mathf.Abs(direction.y) < DIRECTION_EPSILON ? float.PositiveInfinity :
                ((direction.y > 0f ? edge.yMax : edge.yMin) - center.y) / direction.y;
            bool sideEdge = horizontalDistance <= verticalDistance;
            Vector2 hit = center + direction * Mathf.Min(horizontalDistance, verticalDistance);
            float start = ToPerimeterDistance(edge, hit, sideEdge, direction);
            float perimeter = 2f * (edge.width + edge.height);
            int samples = Mathf.CeilToInt(perimeter / (2f * step));

            for (int sample = 0; sample <= samples; sample++)
            {
                float distance = sample * step;
                if (TryPosition(edge, start + distance, target, size, obstacles, padding, pivotOffset, rotatesAtRoot,
                        out footprint, out angle) ||
                    (sample > 0 && TryPosition(edge, start - distance, target, size, obstacles, padding, pivotOffset, rotatesAtRoot,
                        out footprint, out angle)))
                    return true;
            }
        }

        footprint = default;
        angle = 0f;
        return false;
    }

    // 左下から反時計回りに進んだ距離として、最初に当たった辺の位置を表す。
    private static float ToPerimeterDistance(Rect edge, Vector2 hit, bool sideEdge, Vector2 direction)
    {
        if (!sideEdge && direction.y < 0f) return hit.x - edge.xMin;
        if (sideEdge && direction.x > 0f) return edge.width + hit.y - edge.yMin;
        if (!sideEdge) return edge.width + edge.height + edge.xMax - hit.x;
        return 2f * edge.width + edge.height + edge.yMax - hit.y;
    }

    // Pivotから敵を向く角度を求め、表示全体が他のUIと重なるか確かめる。
    private static bool TryPosition(Rect edge, float distance, Vector2 target, Vector2 size,
        IReadOnlyList<Rect> obstacles, float padding, Vector2 pivotOffset, bool rotatesAtRoot,
        out Rect footprint, out float angle)
    {
        Vector2 position = PointOnPerimeter(edge, distance);
        Vector2 direction = target - (position + pivotOffset);
        if (direction.sqrMagnitude < DIRECTION_EPSILON) direction = Vector2.right;
        direction.Normalize();
        angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg;

        float x = Mathf.Abs(direction.x);
        float y = Mathf.Abs(direction.y);
        Vector2 extents = rotatesAtRoot
            ? new Vector2(x * size.x + y * size.y, y * size.x + x * size.y) * 0.5f
            : size * 0.5f;
        footprint = new Rect(position - extents, extents * 2f);
        Rect clearance = Rect.MinMaxRect(footprint.xMin - padding, footprint.yMin - padding,
            footprint.xMax + padding, footprint.yMax + padding);
        for (int i = 0; i < obstacles.Count; i++)
        {
            if (clearance.Overlaps(obstacles[i])) return false;
        }

        return true;
    }

    // 外周を一周する距離を、Canvas上の座標に戻す。
    private static Vector2 PointOnPerimeter(Rect edge, float distance)
    {
        distance = Mathf.Repeat(distance, 2f * (edge.width + edge.height));
        if (distance <= edge.width) return new Vector2(edge.xMin + distance, edge.yMin);
        distance -= edge.width;
        if (distance <= edge.height) return new Vector2(edge.xMax, edge.yMin + distance);
        distance -= edge.height;
        if (distance <= edge.width) return new Vector2(edge.xMax - distance, edge.yMax);
        return new Vector2(edge.xMin, edge.yMax - (distance - edge.width));
    }
}
