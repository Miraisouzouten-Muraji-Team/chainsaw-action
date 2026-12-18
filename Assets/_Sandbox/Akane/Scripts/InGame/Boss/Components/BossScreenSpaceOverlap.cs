using System.Collections.Generic;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 攻撃とプレイヤーの判定形状をゲームカメラへ投影して重なりを調べる。
    /// </summary>
    internal sealed class BossScreenSpaceOverlap
    {
        private const int CircleSamples = 16;

        private readonly List<Vector2> points = new(2 * CircleSamples);
        private readonly List<Vector2> blade = new(12);
        private readonly List<Vector2> body = new(2 * CircleSamples);
        private readonly List<Vector2> clipped = new(12);

        internal IReadOnlyList<Vector2> BladeOutline => blade;

        public bool SetBlade(Camera camera, Vector3 center, Vector3 halfExtents, Quaternion rotation)
        {
            return ProjectBox(camera, center, halfExtents, rotation) && SetClippedOutline();
        }

        internal bool SetSweptBox(Camera camera, BossAttackBox start, BossAttackBox end)
        {
            points.Clear();
            // 始点と終点の箱を含む投影形状で移動区間を判定する。
            return AppendBox(camera, start.Center, start.HalfExtents, start.Rotation) &&
                AppendBox(camera, end.Center, end.HalfExtents, end.Rotation) && SetClippedOutline();
        }

        internal bool SetSweepCapsule(Camera camera, Vector3 start, Vector3 end, Vector3 halfAxis, float radius)
        {
            points.Clear();
            return AppendCapsule(start) && AppendCapsule(end) && SetClippedOutline();

            bool AppendCapsule(Vector3 center) =>
                ProjectCircle(camera, center - halfAxis, radius) &&
                (halfAxis == Vector3.zero || ProjectCircle(camera, center + halfAxis, radius));
        }

        internal bool SetPolygon(Camera camera, IReadOnlyList<Vector3> vertices, Matrix4x4 pose)
        {
            points.Clear();
            return AppendPolygon(camera, vertices, pose) && SetClippedOutline();
        }

        internal bool SetSweptPolygon(Camera camera, IReadOnlyList<Vector3> vertices, Matrix4x4 start, Matrix4x4 end)
        {
            points.Clear();
            return (AppendPolygon(camera, vertices, start) && AppendPolygon(camera, vertices, end) && SetClippedOutline()) ||
                SetPolygon(camera, vertices, end) || SetPolygon(camera, vertices, start);
        }

        private bool AppendPolygon(Camera camera, IReadOnlyList<Vector3> vertices, Matrix4x4 pose)
        {
            for (int i = 0; i < vertices.Count; i++)
            {
                Vector3 point = camera.WorldToViewportPoint(pose.MultiplyPoint3x4(vertices[i]));
                if (!HasVisibleDepth(camera, point))
                    return false;
                points.Add(point);
            }
            return true;
        }

        private bool SetClippedOutline()
        {
            BuildHull(blade);
            for (int edge = 0; edge < 4 && blade.Count >= 3; edge++)
                ClipBladeToScreen(edge);

            return blade.Count >= 3;
        }

        public bool Overlaps(Camera camera, Collider target)
        {
            bool projected;
            if (target is CapsuleCollider capsule)
            {
                projected = ProjectCapsule(camera, capsule);
            }
            else if (target is BoxCollider box)
            {
                projected = ProjectBox(camera, box.transform.TransformPoint(box.center),
                    Vector3.Scale(box.size * 0.5f, AbsoluteScale(box.transform)), box.transform.rotation);
            }
            else
            {
                Bounds bounds = target.bounds;
                projected = ProjectBox(camera, bounds.center, bounds.extents, Quaternion.identity);
            }

            if (!projected)
                return false;

            BuildHull(body);
            return body.Count >= 3 && !HasSeparatingAxis(blade, body) && !HasSeparatingAxis(body, blade);
        }

        private bool ProjectBox(Camera camera, Vector3 center, Vector3 halfExtents, Quaternion rotation)
        {
            points.Clear();
            return AppendBox(camera, center, halfExtents, rotation);
        }

        private bool AppendBox(Camera camera, Vector3 center, Vector3 halfExtents, Quaternion rotation)
        {
            for (int i = 0; i < 8; i++)
            {
                var offset = new Vector3(
                    (i & 1) == 0 ? -halfExtents.x : halfExtents.x,
                    (i & 2) == 0 ? -halfExtents.y : halfExtents.y,
                    (i & 4) == 0 ? -halfExtents.z : halfExtents.z);
                Vector3 point = camera.WorldToViewportPoint(center + rotation * offset);
                if (!HasVisibleDepth(camera, point))
                    return false;
                points.Add(point);
            }
            return true;
        }

        private bool ProjectCapsule(Camera camera, CapsuleCollider capsule)
        {
            points.Clear();
            Transform target = capsule.transform;
            Vector3 scale = AbsoluteScale(target);
            int axis = capsule.direction;
            float radius = capsule.radius * Mathf.Max(scale[(axis + 1) % 3], scale[(axis + 2) % 3]);
            float halfSegment = Mathf.Max(0f, capsule.height * scale[axis] * 0.5f - radius);
            Vector3 localAxis = Vector3.zero;
            localAxis[axis] = 1f;
            Vector3 offset = target.TransformDirection(localAxis) * halfSegment;
            Vector3 center = target.TransformPoint(capsule.center);
            return ProjectCircle(camera, center - offset, radius) &&
                ProjectCircle(camera, center + offset, radius);
        }

        private bool ProjectCircle(Camera camera, Vector3 center, float radius)
        {
            Vector3 projected = camera.WorldToViewportPoint(center);
            if (!HasVisibleDepth(camera, projected))
                return false;

            // 平行投影のカメラでは、カプセル両端の球は画面上で円になる。
            Vector2 horizontal = camera.WorldToViewportPoint(center + camera.transform.right * radius) - projected;
            Vector2 vertical = camera.WorldToViewportPoint(center + camera.transform.up * radius) - projected;
            for (int i = 0; i < CircleSamples; i++)
            {
                float angle = i * (2f * Mathf.PI / CircleSamples);
                points.Add((Vector2)projected + Mathf.Cos(angle) * horizontal + Mathf.Sin(angle) * vertical);
            }
            return true;
        }

        private static Vector3 AbsoluteScale(Transform target)
        {
            Vector3 scale = target.lossyScale;
            return new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        }

        private static bool HasVisibleDepth(Camera camera, Vector3 point) =>
            point.z >= camera.nearClipPlane && point.z <= camera.farClipPlane;

        private void BuildHull(List<Vector2> hull)
        {
            points.Sort(ComparePoints);
            hull.Clear();
            foreach (Vector2 point in points)
                AppendHullPoint(hull, point, 0);

            int lowerEnd = hull.Count - 1;
            for (int i = points.Count - 2; i >= 0; i--)
                AppendHullPoint(hull, points[i], lowerEnd);

            if (hull.Count > 1)
                hull.RemoveAt(hull.Count - 1);
        }

        private static int ComparePoints(Vector2 a, Vector2 b)
        {
            int compareX = a.x.CompareTo(b.x);
            return compareX != 0 ? compareX : a.y.CompareTo(b.y);
        }

        private static void AppendHullPoint(List<Vector2> hull, Vector2 point, int start)
        {
            while (hull.Count >= start + 2)
            {
                Vector2 edge = hull[^1] - hull[^2];
                Vector2 delta = point - hull[^1];
                if (edge.x * delta.y - edge.y * delta.x > 0f)
                    break;
                hull.RemoveAt(hull.Count - 1);
            }
            hull.Add(point);
        }

        private void ClipBladeToScreen(int edge)
        {
            clipped.Clear();
            Vector2 previous = blade[^1];
            float previousDistance = DistanceToEdge(previous, edge);
            foreach (Vector2 current in blade)
            {
                float distance = DistanceToEdge(current, edge);
                if ((previousDistance >= 0f) != (distance >= 0f))
                    clipped.Add(Vector2.Lerp(previous, current, previousDistance / (previousDistance - distance)));
                if (distance >= 0f)
                    clipped.Add(current);
                previous = current;
                previousDistance = distance;
            }
            blade.Clear();
            blade.AddRange(clipped);
        }

        private static float DistanceToEdge(Vector2 point, int edge) => edge switch
        {
            0 => point.x,
            1 => 1f - point.x,
            2 => point.y,
            _ => 1f - point.y
        };

        private static bool HasSeparatingAxis(List<Vector2> source, List<Vector2> target)
        {
            for (int i = 0; i < source.Count; i++)
            {
                Vector2 edge = source[(i + 1) % source.Count] - source[i];
                var axis = new Vector2(-edge.y, edge.x);
                ProjectRange(source, axis, out float sourceMin, out float sourceMax);
                ProjectRange(target, axis, out float targetMin, out float targetMax);
                if (sourceMax < targetMin || targetMax < sourceMin)
                    return true;
            }
            return false;
        }

        private static void ProjectRange(List<Vector2> outline, Vector2 axis, out float min, out float max)
        {
            min = max = Vector2.Dot(outline[0], axis);
            for (int i = 1; i < outline.Count; i++)
            {
                float coordinate = Vector2.Dot(outline[i], axis);
                min = Mathf.Min(min, coordinate);
                max = Mathf.Max(max, coordinate);
            }
        }
    }
}
