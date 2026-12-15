using System;
using Project.InGame.Boss;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Project.EditorTools
{
    internal sealed partial class AnimationEditingPreview
        : IDisposable
    {
        private Animator source;
        private Animator rig;

        private AnimationClip currentClip;

        private PreviewRenderUtility preview;

        private GameObject presentationRoot;
        private GameObject model;

        private AnimationClipPlayable playable;
        private PlayableGraph graph;

        private Bounds framing;

        private bool empty;

        private float sampledTime;

        internal bool IsBound =>
            preview != null &&
            model != null &&
            graph.IsValid();

        /// <summary>
        /// アニメーションをサンプリングしてプレビューを表示する。
        /// </summary>
        public bool Draw(
            Rect area,
            Animator animator,
            AnimationClip clip,
            float seconds,
            float angle,
            bool allowEdit,
            AnimationEvent effectMarker,
            bool allowEffectEdit,
            Action repaint)
        {
            if (source != animator ||
                currentClip != clip ||
                preview == null)
            {
                Bind(animator, clip);
            }

            if (empty)
            {
                return false;
            }

            SelectEffect(effectMarker, allowEffectEdit);

            UpdatePresetAngle(angle);

            float nextTime = allowEdit
                ? AnimationClipEditing.TimeAt(
                    clip,
                    AnimationClipEditing.FrameAt(
                        clip,
                        seconds))
                : seconds;

            if (Mathf.Abs(
                    sampledTime - nextTime) > 0.00001f)
            {
                ClearPoseOverride();
            }

            sampledTime = nextTime;

            if (!allowEdit)
            {
                ClearPoseOverride();
            }

            HandlePreviewInput(
                area,
                allowEdit,
                repaint);

            if (Event.current.type != EventType.Repaint)
            {
                return true;
            }

            SamplePose();

            UpdateCamera(area);
            RevealSelectedEffect(area);

            preview.BeginPreview(
                area,
                GUIStyle.none);

            Texture texture = null;

            try
            {
                preview.Render(
                    allowScriptableRenderPipeline: true,
                    updatefov: false);
            }
            finally
            {
                texture = preview.EndPreview();
            }

            if (texture != null)
            {
                GUI.DrawTexture(
                    area,
                    texture,
                    ScaleMode.StretchToFill,
                    false);
            }

            DrawBoneOverlay(area, allowEdit);
            DrawEffectHandle(area);

            return true;
        }

        /// <summary>
        /// プレビュー専用モデルを生成する。
        /// </summary>
        private void Bind(
            Animator animator,
            AnimationClip clip)
        {
            Dispose();

            source = animator;
            currentClip = clip;

            preview = new PreviewRenderUtility();

            preview.camera.orthographic = true;
            preview.camera.clearFlags =
                CameraClearFlags.Color;

            preview.camera.backgroundColor =
                new Color(.075f, .095f, .115f);

            preview.ambientColor =
                new Color(.53f, .56f, .61f);

            preview.lights[0].intensity = 1.35f;

            preview.lights[0].transform.rotation =
                Quaternion.Euler(42f, 30f, 0f);

            preview.lights[1].intensity = .8f;

            preview.lights[1].transform.rotation =
                Quaternion.Euler(18f, 210f, 0f);

            presentationRoot =
                new GameObject("Animation Preview Root");

            presentationRoot.hideFlags =
                HideFlags.HideAndDontSave;

            presentationRoot.SetActive(false);
            preview.AddSingleGO(presentationRoot);

            var boss = animator.GetComponentInParent<BossController>(true);
            bool isBoss = boss != null && boss.Animator == animator;
            model = Object.Instantiate(
                isBoss ? boss.gameObject : animator.gameObject,
                presentationRoot.transform);

            model.hideFlags =
                HideFlags.HideAndDontSave;

            model.transform.localPosition =
                Vector3.zero;

            model.transform.localRotation =
                Quaternion.identity;

            model.transform.localScale =
                isBoss ? boss.transform.lossyScale : Vector3.one;

            foreach (var behaviour in
                model.GetComponentsInChildren
                    <MonoBehaviour>(true))
            {
                if (behaviour != null)
                {
                    behaviour.enabled = false;
                }
            }

            foreach (var trail in
                model.GetComponentsInChildren
                    <TrailRenderer>(true))
            {
                trail.enabled = false;
            }

            foreach (var skin in
                model.GetComponentsInChildren
                    <SkinnedMeshRenderer>(true))
            {
                skin.updateWhenOffscreen = true;
            }

            foreach (var view in
                model.GetComponentsInChildren<Camera>(true))
            {
                view.enabled = false;
            }

            previewBoss = isBoss ? model.GetComponent<BossController>() : null;
            rig = previewBoss != null ? previewBoss.Animator : model.GetComponent<Animator>();

            rig.runtimeAnimatorController = null;
            rig.applyRootMotion = false;
            rig.fireEvents = false;

            rig.cullingMode =
                AnimatorCullingMode.AlwaysAnimate;

            rig.enabled = true;

            model.SetActive(true);
            presentationRoot.SetActive(true);

            rig.Rebind();
            previewBoss?.PrepareAnimationPreview();

            graph =
                PlayableGraph.Create("Animation Editor Preview");

            graph.SetTimeUpdateMode(
                DirectorUpdateMode.Manual);

            playable =
                AnimationClipPlayable.Create(graph, clip);

            playable.SetApplyFootIK(false);
            playable.SetApplyPlayableIK(false);

            var output =
                AnimationPlayableOutput.Create(
                    graph,
                    "Preview",
                    rig);

            output.SetSourcePlayable(playable);

            graph.Play();
            graph.Evaluate(0f);

            empty = true;

            foreach (var renderer in
                model.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled ||
                    renderer is not (
                        SkinnedMeshRenderer or
                        MeshRenderer or
                        SpriteRenderer))
                {
                    continue;
                }

                if (empty)
                {
                    framing = renderer.bounds;
                }
                else
                {
                    framing.Encapsulate(
                        renderer.bounds);
                }

                empty = false;
            }

            BuildBoneList();
        }

        /// <summary>
        /// 選択したフレームの姿勢を再現する。
        /// </summary>
        private void SamplePose()
        {
            presentationRoot.transform.rotation =
                Quaternion.identity;
            previewBoss?.SetAnimationPreviewFacing(FacingLeft);

            float time = PreviewTime(
                currentClip,
                sampledTime);

            playable.SetTime(time);

            graph.Evaluate(0f);

            ApplyPoseOverride();

            // 表示用の回転は最後に適用する。
            presentationRoot.transform.rotation =
                modelRotation;

            SampleEffectPreview();
        }

        private static float PreviewTime(
            AnimationClip clip,
            float time)
        {
            if (clip.isLooping &&
                time >= clip.length)
            {
                return Mathf.Max(
                    0f,
                    clip.length - .0001f);
            }

            return Mathf.Clamp(
                time,
                0f,
                clip.length);
        }

        public void Dispose()
        {
            ReleasePreviewControl();
            StopEffectPreview();
            selectedEffect = null;
            previewBoss = null;

            if (graph.IsValid())
            {
                graph.Destroy();
            }

            preview?.Cleanup();

            preview = null;
            presentationRoot = null;
            model = null;
            rig = null;

            source = null;
            currentClip = null;

            ClearBoneList();
        }
    }
}
