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
        private readonly BossScreenSpaceOverlap inactiveProjection = new();
        private readonly BossHitboxSnapshot inactiveSnapshot = new();
        private readonly List<(float Time, BossHitboxSnapshot Shape)> recentLaserHits = new();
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
                DrawActualHitboxes(gameCamera != null ? gameCamera : Camera.main, drawGizmos: true);

            if (IsPreviewVisible())
            {
                Gizmos.color = settings.PreviewColor;
                DrawPreviewGizmos();
            }
        }

        private void DrawPreviewGizmos()
        {
            foreach ((Vector3 a, Vector3 b) in GetPreviewEdges())
                Gizmos.DrawLine(a, b);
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
                    if (camera != null && !triggeredDisplay && !hitbox.IsWindowOpen)
                    {
                        if (inactiveProjection.SetBlade(camera, box.Center, box.HalfExtents, box.Rotation))
                        {
                            inactiveSnapshot.Begin(camera, -1f);
                            inactiveSnapshot.AddOutline(inactiveProjection.BladeOutline, camera.WorldToViewportPoint(box.Center).z);
                            DrawSnapshot(camera, inactiveSnapshot, color, drawGizmos);
                        }
                    }
                    else
                    {
                        DrawBox(camera, box, color, drawGizmos);
                    }
                    continue;
                }

                DrawSnapshot(camera, sweep, color, drawGizmos);
            }

            DrawLaserHitboxes(camera, drawGizmos);
        }

        private void DrawSnapshot(Camera fallbackCamera, BossHitboxSnapshot snapshot, Color color, bool drawGizmos)
        {
            foreach (BossAttackBox sample in snapshot.Boxes)
                DrawBox(fallbackCamera, sample, color, drawGizmos);

            Camera camera = snapshot.Camera;
            if (camera == null)
                return;

            foreach ((Vector3 from, Vector3 to) in snapshot.ViewportEdges)
            {
                if (drawGizmos)
                {
                    Gizmos.color = color;
                    Gizmos.DrawLine(camera.ViewportToWorldPoint(from), camera.ViewportToWorldPoint(to));
                }
                else
                {
                    DrawViewportLine(camera, from, to, color);
                }
            }
        }

        internal void CaptureLaserHit(BossHitboxSnapshot shape)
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
                        DrawSnapshot(camera, hit.Shape, settings.ActiveColor, drawGizmos);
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
                    if (IsRecent(projectile.DebugOpenedAt))
                        DrawSnapshot(camera, projectile.DebugOpeningProjection, settings.ActiveColor, drawGizmos);
                }
                else
                {
                    DrawSnapshot(camera, projectile.DebugProjection, settings.ActiveColor, drawGizmos);
                }
            }
        }

        private bool IsRecent(float time) => time >= 0f &&
            Time.realtimeSinceStartup - time <= settings.MomentDuration;

        private bool TryGetActualGeometry(
            BossAttackHitbox hitbox, out BossHitboxSnapshot sweep, out BossAttackBox box)
        {
            sweep = null;
            box = default;
            if (hitbox.HitCollider == null)
                return false;

            hitbox.TryGetComponent(out BossWeaponSweepProbe probe);
            if (probe != null && !probe.isActiveAndEnabled)
                probe = null;
            switch (settings.Timing)
            {
                case BossHitboxDebugTiming.OnActualHit when IsRecent(hitbox.LastHitAt):
                    if (probe != null && probe.DebugSweepHitAt == hitbox.LastHitAt)
                        sweep = probe.DebugHitSweep;
                    else if (hitbox.LastWindowUsedScreenSpace && probe == null)
                        sweep = hitbox.DebugHitProjection;
                    box = hitbox.HitBoxAtContact;
                    return true;
                case BossHitboxDebugTiming.OnActivation when IsRecent(hitbox.LastOpenedAt):
                    if (hitbox.LastWindowUsedScreenSpace)
                    {
                        sweep = probe != null ? probe.DebugOpeningSweep : hitbox.DebugOpeningProjection;
                        return sweep.OpenedAt == hitbox.LastOpenedAt;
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
            if (hitbox.UsesScreenSpace || IsRecent(hitbox.LastInstantCheckAt))
            {
                sweep = hitbox.UsesScreenSpace ? hitbox.DebugProjection : hitbox.DebugOpeningProjection;
                return true;
            }
            if (probe != null && probe.HasAuthoredShapes)
                return false;

            box = new BossAttackBox(hitbox.HitCollider);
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
            if (camera == null)
                return;
            foreach ((Vector3 a, Vector3 b) in GetPreviewEdges())
            {
                Vector3 from = camera.WorldToViewportPoint(a);
                Vector3 to = camera.WorldToViewportPoint(b);
                if (ClipViewportLine(camera, ref from, ref to))
                    DrawViewportLine(camera, from, to, settings.PreviewColor);
            }
        }

        internal static bool ClipViewportLine(Camera camera, ref Vector3 a, ref Vector3 b)
        {
            if (a.z < camera.nearClipPlane || b.z < camera.nearClipPlane ||
                a.z > camera.farClipPlane || b.z > camera.farClipPlane)
                return false;

            for (int axis = 0; axis < 2; axis++)
            {
                if ((a[axis] < 0f && b[axis] < 0f) || (a[axis] > 1f && b[axis] > 1f))
                    return false;
                if (a[axis] < 0f || a[axis] > 1f)
                    a = Vector3.Lerp(a, b, (Mathf.Clamp01(a[axis]) - a[axis]) / (b[axis] - a[axis]));
                if (b[axis] < 0f || b[axis] > 1f)
                    b = Vector3.Lerp(b, a, (Mathf.Clamp01(b[axis]) - b[axis]) / (a[axis] - b[axis]));
            }
            return true;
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
        private IEnumerable<(Vector3, Vector3)> GetPreviewEdges()
        {
            // 実行前のプレビューも攻撃アセットの値を使用する。
            boss ??= GetComponent<BossController>();
            if (boss != null)
            {
                BossAttackDefinition selected = Application.isPlaying ? boss.SelectedAttack?.Definition : null;
                if (selected != null && selected.Type == BossAttackType.VerticalSlash && selected.IsConfigured)
                    slashPreview.Configure(selected);
                else foreach (BossAttackDefinition definition in boss.AttackDefinitions)
                {
                    if (definition == null || definition.Type != BossAttackType.VerticalSlash || !definition.IsConfigured) continue;
                    slashPreview.Configure(definition);
                    break;
                }
            }
            slashPreview.UpdateShape();
            Vector3[] outline = slashPreview.Outline;
            for (int i = 0; i < outline.Length; i++)
                yield return (slashPreview.transform.TransformPoint(outline[i]),
                    slashPreview.transform.TransformPoint(outline[(i + 1) % outline.Length]));
        }
#endif
    }
}
