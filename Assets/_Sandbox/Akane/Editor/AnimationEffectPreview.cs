using System;
using System.Linq;
using Project.InGame.Boss;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Project.EditorTools
{
    internal sealed partial class AnimationEditingPreview
    {
        private const float EffectAxisLength = 54f;
        private const float EffectPickRadius = 8f;

        private BossController previewBoss;
        private BossAnimationEffect selectedEffect;
        private float? selectedEffectMarkerTime;
        private bool revealEffect;
        private bool canMoveEffect;
        private Vector3? effectOffsetDraft;
        private Vector3 dragOffset;
        private Vector2 dragOrigin;
        private Vector3 offsetPerPointX;
        private Vector3 offsetPerPointY;

        private bool playEffectRequested;
        private GameObject effectPreviewRoot;
        private GameObject effectPreviewInstance;
        private ParticleSystem[] effectParticleRoots;
        private BossSlashEffect[] slashPreviews;
        private double effectStartedAt;
        private float effectTime;
        private Pose lastEffectPose;

        internal bool FacingLeft { get; private set; } = true;
        internal bool IsEffectPlaying => playEffectRequested || effectPreviewRoot != null;
        internal bool HasEffectAnchor => TryGetEffectBasis(out _, out _);

        private void SelectEffect(AnimationEvent marker, bool allowEdit)
        {
            var effect = marker?.objectReferenceParameter as BossAnimationEffect;
            if (selectedEffect != effect || selectedEffectMarkerTime != marker?.time)
            {
                StopEffectPreview();
                if (dragMode == DragMode.Effect)
                    ReleasePreviewControl();

                selectedEffect = effect;
                selectedEffectMarkerTime = marker?.time;
                revealEffect = effect != null;
            }

            canMoveEffect = allowEdit && selectedEffect != null && AssetDatabase.IsOpenForEdit(selectedEffect);
            if (!canMoveEffect && dragMode == DragMode.Effect)
                ReleasePreviewControl();
        }

        internal void SetEffectFacing(bool facingLeft)
        {
            if (FacingLeft == facingLeft)
                return;

            FacingLeft = facingLeft;
            revealEffect = true;
            bool replay = IsEffectPlaying;
            StopEffectPreview();
            playEffectRequested = replay;
        }

        private bool TryGetEffectBasis(out Pose basis, out bool mirrored)
        {
            if (previewBoss != null && selectedEffect != null)
            {
                return selectedEffect.TryGetAnchor(previewBoss, FacingLeft,
                    presentationRoot.transform.rotation, out basis, out mirrored);
            }

            basis = Pose.identity;
            mirrored = false;
            return false;
        }

        private Pose EffectPose(Pose basis, bool mirrored)
        {
            Vector3 offset = effectOffsetDraft ?? selectedEffect.PositionOffset;
            return new Pose(basis.position + basis.rotation * ReflectOffset(offset, mirrored), basis.rotation);
        }

        private static Vector3 ReflectOffset(Vector3 offset, bool mirrored)
        {
            if (mirrored)
                offset.x = -offset.x;

            return offset;
        }

        internal void CenterEffect()
        {
            if (TryGetEffectBasis(out Pose basis, out bool mirrored))
            {
                Vector3 modelCenter = presentationRoot.transform.TransformPoint(framing.center);
                pan = EffectPose(basis, mirrored).position - modelCenter;
            }
        }

        private void RevealSelectedEffect(Rect area)
        {
            if (!revealEffect)
                return;

            revealEffect = false;
            if (!TryGetEffectBasis(out Pose basis, out bool mirrored))
                return;

            if (!TryProject(area, EffectPose(basis, mirrored).position, out Vector2 point))
            {
                CenterEffect();
                UpdateCamera(area);
                return;
            }

            float margin = Mathf.Min(EffectAxisLength + EffectPickRadius, Mathf.Min(area.width, area.height) * .25f);
            var visible = new Vector2(Mathf.Clamp(point.x, area.xMin + margin, area.xMax - margin),
                Mathf.Clamp(point.y, area.yMin + margin, area.yMax - margin));
            if (visible != point)
            {
                PanCamera(area, visible - point);
                UpdateCamera(area);
            }
        }

        private float EffectWorldUnitsPerPoint(Rect area) =>
            preview.camera.orthographicSize * 2f / Mathf.Max(1f, area.height);

        private bool TryProjectEffectAxis(Rect area, Pose basis, bool mirrored, Vector3 origin, int index, out Vector2 end)
        {
            Vector3 axis = basis.rotation * ReflectOffset(Axes[index], mirrored);
            return TryProject(area, origin + axis * (EffectAxisLength * EffectWorldUnitsPerPoint(area)), out end);
        }

        private bool TryBeginEffectDrag(Rect area, Vector2 mouse)
        {
            if (!canMoveEffect || !TryGetEffectBasis(out Pose basis, out bool mirrored))
                return false;

            Vector3 position = EffectPose(basis, mirrored).position;
            if (!TryProject(area, position, out Vector2 origin) || !area.Contains(origin))
                return false;

            float worldUnits = EffectWorldUnitsPerPoint(area);
            if ((mouse - origin).sqrMagnitude <= EffectPickRadius * EffectPickRadius)
            {
                Quaternion inverse = Quaternion.Inverse(basis.rotation);
                Transform camera = preview.camera.transform;
                offsetPerPointX = ReflectOffset(inverse * camera.right, mirrored) * worldUnits;
                offsetPerPointY = ReflectOffset(inverse * -camera.up, mirrored) * worldUnits;
            }
            else
            {
                float nearest = EffectPickRadius;
                int picked = -1;
                Vector2 projectedAxis = default;
                for (int i = 0; i < 3; i++)
                {
                    if (!TryProjectEffectAxis(area, basis, mirrored, position, i, out Vector2 end) || !area.Contains(end))
                        continue;

                    Vector2 axis = end - origin;
                    if (axis.sqrMagnitude < 12f * 12f)
                        continue;

                    float t = Mathf.Clamp01(Vector2.Dot(mouse - origin, axis) / axis.sqrMagnitude);
                    float distance = Vector2.Distance(mouse, origin + t * axis);
                    if (distance >= nearest)
                        continue;

                    nearest = distance;
                    projectedAxis = axis;
                    picked = i;
                }

                if (picked < 0)
                    return false;

                activeAxis = picked;
                float scale = EffectAxisLength * worldUnits / projectedAxis.sqrMagnitude;
                offsetPerPointX = Axes[picked] * (scale * projectedAxis.x);
                offsetPerPointY = Axes[picked] * (scale * projectedAxis.y);
            }

            dragOrigin = mouse;
            dragOffset = selectedEffect.PositionOffset;
            return true;
        }

        private void DragEffect(Vector2 mouse)
        {
            Vector2 delta = mouse - dragOrigin;
            effectOffsetDraft = dragOffset + offsetPerPointX * delta.x + offsetPerPointY * delta.y;
        }

        private void SaveEffectOffset()
        {
            if (!canMoveEffect || effectOffsetDraft is not Vector3 offset || offset == selectedEffect.PositionOffset)
                return;

            var settings = new SerializedObject(selectedEffect);
            settings.FindProperty("effect").FindPropertyRelative("positionOffset").vector3Value = offset;
            Undo.SetCurrentGroupName("Move Boss Effect");
            if (settings.ApplyModifiedProperties())
                AssetDatabase.SaveAssetIfDirty(selectedEffect);
        }

        private void DrawEffectHandle(Rect area)
        {
            if (!TryGetEffectBasis(out Pose basis, out bool mirrored))
                return;

            Vector3 position = EffectPose(basis, mirrored).position;
            if (!TryProject(area, position, out Vector2 point) || !area.Contains(point))
                return;

            Handles.BeginGUI();
            Color oldColor = Handles.color;
            try
            {
                Handles.color = new Color(1f, 1f, 1f, .55f);
                if (TryProject(area, basis.position, out Vector2 anchor) && area.Contains(anchor))
                    Handles.DrawDottedLine(anchor, point, 4f);

                if (canMoveEffect)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (!TryProjectEffectAxis(area, basis, mirrored, position, i, out Vector2 end) ||
                            !area.Contains(end) || (end - point).sqrMagnitude < 12f * 12f)
                            continue;

                        Handles.color = dragMode == DragMode.Effect && activeAxis == i ? Color.yellow : AxisColors[i];
                        Vector2 direction = (end - point).normalized;
                        Vector2 wing = new Vector2(-direction.y, direction.x) * 4f;
                        Color axisColor = Handles.color;
                        Handles.color = new Color(0f, 0f, 0f, .8f);
                        Handles.DrawAAPolyLine(5f, point + direction * 5f, end);
                        Handles.color = axisColor;
                        Handles.DrawAAPolyLine(3f, point + direction * 5f, end);
                        Handles.DrawAAConvexPolygon(end, end - direction * 9f + wing, end - direction * 9f - wing);
                    }
                }

                EditorGUI.DrawRect(new Rect(point.x - 5f, point.y - 5f, 10f, 10f), Color.black);
                EditorGUI.DrawRect(new Rect(point.x - 4f, point.y - 4f, 8f, 8f),
                    dragMode == DragMode.Effect && activeAxis < 0 ? Color.yellow : Color.white);
            }
            finally
            {
                Handles.color = oldColor;
                Handles.EndGUI();
            }
        }

        internal void RequestEffectPreview()
        {
            StopEffectPreview();
            playEffectRequested = selectedEffect != null && selectedEffect.Prefab != null;
        }

        private void SampleEffectPreview()
        {
            if (!IsEffectPlaying)
                return;

            if (!TryGetEffectBasis(out Pose basis, out bool mirrored) || selectedEffect.Prefab == null)
            {
                StopEffectPreview();
                return;
            }

            Pose pose = EffectPose(basis, mirrored);
            double now = EditorApplication.timeSinceStartup;
            if (playEffectRequested)
            {
                playEffectRequested = false;
                CreateEffectPreview(pose, mirrored);
                effectStartedAt = now;
                effectTime = 0f;
                RestartEffectParticles();
            }

            float elapsed = (float)(now - effectStartedAt);
            if (elapsed >= selectedEffect.Lifetime)
            {
                StopEffectPreview();
                return;
            }

            if (pose.position != lastEffectPose.position || Quaternion.Angle(pose.rotation, lastEffectPose.rotation) > .01f)
            {
                // World Spaceのパーティクルも調整後の位置に表示する。
                effectPreviewInstance.transform.SetPositionAndRotation(pose.position, pose.rotation);
                lastEffectPose = pose;
                effectTime = 0f;
                RestartEffectParticles();
            }

            foreach (var particles in effectParticleRoots)
                particles.Simulate(elapsed - effectTime, withChildren: true, restart: false, fixedTimeStep: false);

            foreach (var slash in slashPreviews)
                slash.SamplePreview(elapsed, restart: false);

            effectTime = elapsed;
        }

        private void CreateEffectPreview(Pose pose, bool mirrored)
        {
            effectPreviewRoot = new GameObject("Boss Effect Preview") { hideFlags = HideFlags.HideAndDontSave };
            effectPreviewRoot.SetActive(false);
            effectPreviewRoot.transform.SetParent(presentationRoot.transform, false);

            effectPreviewInstance = Object.Instantiate(selectedEffect.Prefab, pose.position, pose.rotation,
                effectPreviewRoot.transform);
            effectPreviewInstance.hideFlags = HideFlags.HideAndDontSave;
            foreach (var behaviour in effectPreviewInstance.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (behaviour != null)
                    behaviour.enabled = false;
            }

            foreach (var sound in effectPreviewInstance.GetComponentsInChildren<AudioSource>(true))
                sound.enabled = false;

            if (mirrored)
                BossAttackEffect.MirrorInstance(effectPreviewInstance);

            var particles = effectPreviewInstance.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i].useAutoRandomSeed)
                    particles[i].randomSeed = (uint)(i + 1);
            }

            effectPreviewRoot.SetActive(true);
            particles = particles.Where(system => system.gameObject.activeInHierarchy).ToArray();
            effectParticleRoots = particles.Where(system =>
                Array.IndexOf(particles, system.transform.parent.GetComponentInParent<ParticleSystem>()) < 0).ToArray();
            slashPreviews = effectPreviewInstance.GetComponentsInChildren<BossSlashEffect>();
            lastEffectPose = pose;
        }

        private void RestartEffectParticles()
        {
            foreach (var particles in effectParticleRoots)
                particles.Simulate(0f, withChildren: true, restart: true, fixedTimeStep: false);

            foreach (var slash in slashPreviews)
                slash.SamplePreview(0f, restart: true);
        }

        internal void StopEffectPreview()
        {
            playEffectRequested = false;
            if (effectPreviewRoot != null)
                Object.DestroyImmediate(effectPreviewRoot);

            effectPreviewRoot = null;
            effectPreviewInstance = null;
            effectParticleRoots = null;
            slashPreviews = null;
        }
    }
}
