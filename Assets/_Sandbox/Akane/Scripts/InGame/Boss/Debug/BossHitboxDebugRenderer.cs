using System.Collections.Generic;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// ボスの攻撃判定をワイヤーフレームで表示する。
    /// SceneビューはGizmos、GameビューはGUI上へ描画する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BossHitboxDebugRenderer : MonoBehaviour
    {
        private static readonly int[,] BOX_EDGES =
        {
            { 0, 1 }, { 0, 2 }, { 0, 4 },
            { 1, 3 }, { 1, 5 },
            { 2, 3 }, { 2, 6 },
            { 3, 7 },
            { 4, 5 }, { 4, 6 },
            { 5, 7 }, { 6, 7 }
        };

        [SerializeField] private BossHitboxDebugSettings settings;
        [SerializeField] private BossVerticalSlashRange slashPreview;
        [SerializeField] private BossController boss;
        [SerializeField] private Camera gameCamera;

        private readonly List<BossAttackHitbox> hitboxes = new();

        private void Awake()
        {
            settings ??= GetComponent<BossHitboxDebugSettings>();
            boss ??= GetComponent<BossController>();
            gameCamera ??= Camera.main;
            RefreshHitboxes();
        }

        /// <summary>
        /// 現在の階層から攻撃判定を再取得する。
        /// </summary>
        public void RefreshHitboxes()
        {
            hitboxes.Clear();
            GetComponentsInChildren(true, hitboxes);
        }

        /// <summary>
        /// 途中で生成された判定を登録する。
        /// </summary>
        public void RegisterHitbox(BossAttackHitbox hitbox)
        {
            if (hitbox != null && !hitboxes.Contains(hitbox))
                hitboxes.Add(hitbox);
        }

        public void UnregisterHitbox(BossAttackHitbox hitbox)
        {
            hitboxes.Remove(hitbox);
        }


#if UNITY_EDITOR
        private readonly BossScreenSpaceOverlap laserProjection = new();
        private readonly List<(float Time, BossLaserDebugShape Shape)> recentLaserHits = new();
        private BossLaserController laserController;

        /// <summary>
        /// 表示範囲と表示タイミングに応じてHitboxの表示を判定する。
        /// </summary>
        private bool IsVisible(BossAttackHitbox hitbox)
        {
            if (settings == null || hitbox == null ||
                settings.Scope == BossHitboxDebugScope.None)
            {
                return false;
            }

            bool activeOnly =
                settings.Scope == BossHitboxDebugScope.ActiveOnly;

            bool anyActive = false;
            float latestOpen = -1f;
            float latestHit = -1f;

            if (!activeOnly)
            {
                foreach (BossAttackHitbox candidate in hitboxes)
                {
                    if (candidate == null)
                        continue;

                    anyActive |= HasLiveDisplay(candidate);
                    latestOpen = Mathf.Max(
                        latestOpen, candidate.LastOpenedAt);
                    latestHit = Mathf.Max(
                        latestHit, candidate.LastHitAt);
                }
            }

            float openedAt = activeOnly
                ? hitbox.LastOpenedAt
                : latestOpen;

            float hitAt = activeOnly
                ? hitbox.LastHitAt
                : latestHit;

            float now = Time.realtimeSinceStartup;
            float duration = settings.MomentDuration;

            return settings.Timing switch
            {
                BossHitboxDebugTiming.Always =>
                    !activeOnly || HasLiveDisplay(hitbox),

                BossHitboxDebugTiming.DuringAttackWindow =>
                    activeOnly ? HasLiveDisplay(hitbox) : anyActive,

                BossHitboxDebugTiming.OnActivation =>
                    openedAt >= 0f &&
                    now - openedAt <= duration,

                BossHitboxDebugTiming.OnActualHit =>
                    hitAt >= 0f &&
                    now - hitAt <= duration,

                _ => false
            };
        }

        private bool IsPreviewVisible()
        {
            if (settings == null || settings.Content == BossHitboxDebugContent.ActualOnly)
                return false;

            if (settings == null || slashPreview == null ||
                !settings.ShowVerticalSlashPreview ||
                settings.Scope == BossHitboxDebugScope.None)
                return false;

            if (settings.Scope == BossHitboxDebugScope.All &&
                settings.Timing == BossHitboxDebugTiming.Always)
                return true;

            bool slashSelected = boss != null &&
                boss.SelectedAttack?.Definition.Type ==
                    BossAttackType.VerticalSlash &&
                boss.StateMachine?.CurrentType == BossStateType.Attack;

            if (!slashSelected) { return false; }

            foreach (BossAttackHitbox hitbox in hitboxes)
            {
                if (IsVisible(hitbox)) { return true; }
            }

            return false;
        }

        private bool HasLiveDisplay(BossAttackHitbox hitbox) =>
            hitbox.IsWindowOpen || (hitbox.LastInstantCheckAt >= 0f &&
                Time.realtimeSinceStartup - hitbox.LastInstantCheckAt <= settings.MomentDuration);

        private static Vector3 GetBoxCorner(BossAttackBox box, int index)
        {
            Vector3 half = box.HalfExtents;
            var offset = new Vector3(
                (index & 1) == 0 ? -half.x : half.x,
                (index & 2) == 0 ? -half.y : half.y,
                (index & 4) == 0 ? -half.z : half.z);
            return box.Center + box.Rotation * offset;
        }

        private void OnDrawGizmos()
        {
            if (settings == null)
                settings = GetComponent<BossHitboxDebugSettings>();

            if (settings == null || !settings.ShowInSceneView || settings.Scope == BossHitboxDebugScope.None)
                return;

            // 編集中は階層の追加・削除を反映する。
            if (!Application.isPlaying)
                RefreshHitboxes();

            if (settings.Content != BossHitboxDebugContent.PreviewOnly)
                DrawActualHitboxes(null, drawGizmos: true);

            if (IsPreviewVisible())
            {
                Gizmos.color = settings.PreviewColor;
                DrawPreviewGizmos();
            }
        }

        private void DrawPreviewGizmos()
        {
            const int SEGMENTS = 32;

            for (int i = 0; i < SEGMENTS; i++)
            {
                Vector3 a = slashPreview.transform.TransformPoint(
                    slashPreview.GetArcPoint((float)i / SEGMENTS));

                Vector3 b = slashPreview.transform.TransformPoint(
                    slashPreview.GetArcPoint((float)(i + 1) / SEGMENTS));

                Gizmos.DrawLine(a, b);
            }

            foreach ((Vector3 a, Vector3 b) in GetPreviewEdges())
            {
                Gizmos.DrawLine(
                    slashPreview.transform.TransformPoint(a),
                    slashPreview.transform.TransformPoint(b));
            }
        }


        private void OnGUI()
        {
            if (!Application.isPlaying ||
                settings == null ||
                !settings.ShowInGameView ||
                settings.Scope == BossHitboxDebugScope.None ||
                Event.current.type != EventType.Repaint)
            {
                return;
            }

            Camera camera = gameCamera != null ? gameCamera : Camera.main;

            int previousDepth = GUI.depth;
            GUI.depth = -1000;

            try
            {
                if (settings.Content != BossHitboxDebugContent.PreviewOnly)
                    DrawActualHitboxes(camera, drawGizmos: false);

                // 予定範囲はIsPreviewVisible内でもContentを判定する。
                if (camera != null && IsPreviewVisible())
                {
                    DrawPreviewGUI(camera);
                }
            }
            finally
            {
                GUI.depth = previousDepth;
            }
        }

        private void DrawActualHitboxes(Camera camera, bool drawGizmos)
        {
            foreach (BossAttackHitbox hitbox in hitboxes)
            {
                if (!IsVisible(hitbox) || !TryGetActualGeometry(hitbox, out var sweep, out var box))
                    continue;

                bool triggeredDisplay = settings.Timing == BossHitboxDebugTiming.OnActivation
                    ? IsRecent(hitbox.LastOpenedAt)
                    : settings.Timing == BossHitboxDebugTiming.OnActualHit && IsRecent(hitbox.LastHitAt);
                Color color = HasLiveDisplay(hitbox) || triggeredDisplay ? settings.ActiveColor : settings.InactiveColor;
                if (sweep == null)
                {
                    DrawBox(camera, box, color, drawGizmos);
                    continue;
                }

                foreach (BossAttackBox sample in sweep.Boxes)
                    DrawBox(camera, sample, color, drawGizmos);

                if (sweep.Camera == null)
                    continue;

                foreach ((Vector3 from, Vector3 to) in sweep.ViewportEdges)
                {
                    if (drawGizmos)
                    {
                        Gizmos.color = color;
                        Gizmos.DrawLine(sweep.Camera.ViewportToWorldPoint(from), sweep.Camera.ViewportToWorldPoint(to));
                    }
                    else
                    {
                        DrawViewportLine(sweep.Camera, from, to, color);
                    }
                }
            }

            DrawLaserHitboxes(camera, drawGizmos);
        }

        internal void CaptureLaserHit(BossLaserDebugShape shape)
        {
            if (settings == null || settings.Timing != BossHitboxDebugTiming.OnActualHit)
                return;

            recentLaserHits.RemoveAll(hit => !IsRecent(hit.Time));
            recentLaserHits.Add((Time.realtimeSinceStartup, shape));
        }

        private void DrawLaserHitboxes(Camera camera, bool drawGizmos)
        {
            if (settings.Timing == BossHitboxDebugTiming.OnActualHit)
            {
                foreach (var hit in recentLaserHits)
                {
                    if (IsRecent(hit.Time))
                        DrawLaserShape(camera, hit.Shape, drawGizmos);
                }
                return;
            }

            laserController ??= GetComponent<BossLaserController>();
            if (laserController == null)
                return;

            foreach (BossLaserProjectile projectile in laserController.DebugProjectiles)
            {
                if (projectile == null || !projectile.DebugIsActive)
                    continue;

                if (settings.Timing == BossHitboxDebugTiming.OnActivation)
                {
                    if (IsRecent(projectile.DebugOpenedAt) && projectile.DebugOpenedBox is BossAttackBox openedBox)
                        DrawBox(camera, openedBox, settings.ActiveColor, drawGizmos);
                }
                else
                {
                    DrawLaserShape(camera, projectile.ReadDebugShape(), drawGizmos);
                }
            }
        }

        private void DrawLaserShape(Camera camera, BossLaserDebugShape shape, bool drawGizmos)
        {
            Color color = settings.ActiveColor;
            if (shape.Box is BossAttackBox box)
                DrawBox(camera, box, color, drawGizmos);
            if (!shape.SphereCast.HasValue)
                return;

            var (start, end, radius) = shape.SphereCast.Value;
            if (drawGizmos)
            {
                Gizmos.color = color;
                Gizmos.DrawWireSphere(start, radius);
                Gizmos.DrawWireSphere(end, radius);
                if ((end - start).sqrMagnitude <= Mathf.Epsilon)
                    return;

                Quaternion axes = Quaternion.LookRotation(end - start);
                Vector3 a = axes * Vector3.right * radius;
                Vector3 b = axes * Vector3.up * radius;
                Gizmos.DrawLine(start + a, end + a);
                Gizmos.DrawLine(start - a, end - a);
                Gizmos.DrawLine(start + b, end + b);
                Gizmos.DrawLine(start - b, end - b);
                return;
            }

            if (camera != null && laserProjection.SetSweepCapsule(camera, start, end, radius))
            {
                IReadOnlyList<Vector2> outline = laserProjection.BladeOutline;
                for (int i = 0; i < outline.Count; i++)
                    DrawViewportLine(camera, outline[i], outline[(i + 1) % outline.Count], color);
            }
        }

        private bool IsRecent(float time) => time >= 0f &&
            Time.realtimeSinceStartup - time <= settings.MomentDuration;

        private bool TryGetActualGeometry(
            BossAttackHitbox hitbox, out BossWeaponSweepSnapshot sweep, out BossAttackBox box)
        {
            sweep = null;
            box = default;
            if (hitbox.HitCollider == null)
                return false;

            hitbox.TryGetComponent(out BossWeaponSweepProbe probe);
            switch (settings.Timing)
            {
                case BossHitboxDebugTiming.OnActualHit when IsRecent(hitbox.LastHitAt):
                    if (probe != null && probe.DebugSweepHitAt == hitbox.LastHitAt)
                        sweep = probe.DebugHitSweep;
                    box = hitbox.HitBoxAtContact;
                    return true;
                case BossHitboxDebugTiming.OnActivation when IsRecent(hitbox.LastOpenedAt):
                    if (hitbox.LastWindowUsedScreenSpace && probe != null)
                    {
                        if (probe.DebugOpeningSweep.OpenedAt != hitbox.LastOpenedAt)
                            return false;
                        sweep = probe.DebugOpeningSweep;
                    }
                    box = hitbox.OpenedBox;
                    return true;
            }

            if (hitbox.IsWindowOpen && probe != null && probe.DebugSweep.OpenedAt == hitbox.LastOpenedAt)
            {
                sweep = probe.DebugSweep;
                return true;
            }
            if (hitbox.UsesScreenSpace && probe != null)
                return false;

            box = IsRecent(hitbox.LastInstantCheckAt) ? hitbox.OpenedBox : new BossAttackBox(hitbox.HitCollider);
            return true;
        }

        private void DrawBox(Camera camera, BossAttackBox box, Color color, bool drawGizmos)
        {
            if (drawGizmos)
            {
                Gizmos.color = color;
                Matrix4x4 previousMatrix = Gizmos.matrix;
                Gizmos.matrix = Matrix4x4.TRS(box.Center, box.Rotation, Vector3.one);
                Gizmos.DrawWireCube(Vector3.zero, box.HalfExtents * 2f);
                Gizmos.matrix = previousMatrix;
                return;
            }

            if (camera != null)
            {
                for (int i = 0; i < BOX_EDGES.GetLength(0); i++)
                    DrawScreenLine(camera, GetBoxCorner(box, BOX_EDGES[i, 0]), GetBoxCorner(box, BOX_EDGES[i, 1]), color);
            }
        }

        private void DrawPreviewGUI(Camera camera)
        {
            const int SEGMENTS = 32;

            for (int i = 0; i < SEGMENTS; i++)
            {
                Vector3 a = slashPreview.transform.TransformPoint(
                    slashPreview.GetArcPoint((float)i / SEGMENTS));

                Vector3 b = slashPreview.transform.TransformPoint(
                    slashPreview.GetArcPoint((float)(i + 1) / SEGMENTS));

                DrawScreenLine(camera, a, b, settings.PreviewColor);
            }

            foreach ((Vector3 a, Vector3 b) in GetPreviewEdges())
            {
                DrawScreenLine(
                    camera,
                    slashPreview.transform.TransformPoint(a),
                    slashPreview.transform.TransformPoint(b),
                    settings.PreviewColor);
            }
        }

        private void DrawScreenLine(
            Camera camera,
            Vector3 worldA,
            Vector3 worldB,
            Color color)
        {
            Vector3 projectedA = camera.WorldToScreenPoint(worldA);
            Vector3 projectedB = camera.WorldToScreenPoint(worldB);

            if (projectedA.z <= 0f || projectedB.z <= 0f)
                return;

            Vector2 a = new Vector2(
                projectedA.x, Screen.height - projectedA.y);
            Vector2 b = new Vector2(
                projectedB.x, Screen.height - projectedB.y);

            DrawGuiLine(a, b, color);
        }

        private void DrawViewportLine(Camera camera, Vector3 from, Vector3 to, Color color)
        {
            Vector3 a = camera.ViewportToScreenPoint(from);
            Vector3 b = camera.ViewportToScreenPoint(to);
            DrawGuiLine(new Vector2(a.x, Screen.height - a.y), new Vector2(b.x, Screen.height - b.y), color);
        }

        private void DrawGuiLine(Vector2 a, Vector2 b, Color color)
        {
            Vector2 delta = b - a;
            float length = delta.magnitude;
            if (length <= 0.01f)
                return;

            Matrix4x4 previousMatrix = GUI.matrix;
            Color previousColor = GUI.color;

            GUI.color = color;
            GUIUtility.RotateAroundPivot(
                Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg, a);

            GUI.DrawTexture(
                new Rect(
                    a.x,
                    a.y - settings.LineWidth * 0.5f,
                    length,
                    settings.LineWidth),
                Texture2D.whiteTexture);

            GUI.matrix = previousMatrix;
            GUI.color = previousColor;
        }
#endif


        /// <summary>
        /// 半円の中心から真下へ続く切り下ろし範囲を取得する。
        /// </summary>
        private IEnumerable<(Vector3, Vector3)> GetPreviewEdges()
        {
            if (slashPreview == null)
                yield break;

            Vector3 forward = slashPreview.LocalForward;

            // 左右の幅は中心線からの距離。
            float halfWidth = slashPreview.RectangleWidthPadding;

            // 半円の半径分を切り下ろした後、さらに下へ移動する。
            float totalDepth = slashPreview.Radius + slashPreview.DropDistance;

            Vector3 topLeft = forward * halfWidth;
            Vector3 topRight = -forward * halfWidth;
            Vector3 bottomLeft = topLeft + Vector3.down * totalDepth;
            Vector3 bottomRight = topRight + Vector3.down * totalDepth;

            yield return (topLeft, topRight);
            yield return (topRight, bottomRight);
            yield return (bottomRight, bottomLeft);
            yield return (bottomLeft, topLeft);
        }
    }
}
