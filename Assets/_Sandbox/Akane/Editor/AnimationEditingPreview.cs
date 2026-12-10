using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace Project.EditorTools
{
    internal sealed class AnimationPlannerPreview : IDisposable
    {
        private Animator source;
        private AnimationClip currentClip;
        private PreviewRenderUtility preview;
        private GameObject model;
        private AnimationClipPlayable playable;
        private PlayableGraph graph;
        private Bounds framing;
        private bool empty;

        public bool Draw(Rect area, Animator animator, AnimationClip clip, float seconds, float angle)
        {
            if (Event.current.type != EventType.Repaint)
                return true;
            if (source != animator || currentClip != clip || preview == null)
                Bind(animator, clip);
            if (empty)
                return false;

            playable.SetTime(PreviewTime(clip, seconds));
            graph.Evaluate(0);

            var camera = preview.camera;
            var eye = Quaternion.Euler(8f, angle, 0f);
            float radius = Mathf.Max(framing.extents.magnitude, 0.1f);
            camera.transform.SetPositionAndRotation(framing.center + eye * (Vector3.back * radius * 3.5f), eye);
            float width = Mathf.Max(.1f, area.width / area.height);
            camera.orthographicSize = Mathf.Max(framing.extents.y, radius / width) * 1.22f;
            camera.nearClipPlane = radius * .01f;
            camera.farClipPlane = radius * 8f;

            preview.BeginPreview(area, GUIStyle.none);
            Texture texture = null;
            try
            {
                preview.Render(allowScriptableRenderPipeline: true, updatefov: false);
            }
            finally
            {
                texture = preview.EndPreview();
            }
            if (texture != null)
                GUI.DrawTexture(area, texture, ScaleMode.StretchToFill, false);
            return true;
        }

        private void Bind(Animator animator, AnimationClip clip)
        {
            Dispose();
            source = animator;
            currentClip = clip;
            preview = new PreviewRenderUtility();
            preview.camera.orthographic = true;
            preview.camera.clearFlags = CameraClearFlags.Color;
            preview.camera.backgroundColor = new Color(.075f, .095f, .115f);
            preview.ambientColor = new Color(.53f, .56f, .61f);
            preview.lights[0].intensity = 1.35f;
            preview.lights[0].transform.rotation = Quaternion.Euler(42f, 30f, 0f);
            preview.lights[1].intensity = .8f;
            preview.lights[1].transform.rotation = Quaternion.Euler(18f, 210f, 0f);

            model = (GameObject)Object.Instantiate(animator.gameObject, preview.camera.gameObject.scene);
            model.hideFlags = HideFlags.HideAndDontSave;
            model.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            model.transform.localScale = Vector3.one;
            foreach (var behaviour in model.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (behaviour != null)
                    behaviour.enabled = false;
            }
            foreach (var trail in model.GetComponentsInChildren<TrailRenderer>(true))
                trail.enabled = false;
            foreach (var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                skin.updateWhenOffscreen = true;
            foreach (var view in model.GetComponentsInChildren<Camera>(true))
                view.enabled = false;

            var rig = model.GetComponent<Animator>();
            rig.runtimeAnimatorController = null;
            rig.applyRootMotion = false;
            rig.fireEvents = false;
            rig.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            rig.enabled = true;
            model.SetActive(true);
            rig.Rebind();

            graph = PlayableGraph.Create("Animation Planner Preview");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            playable = AnimationClipPlayable.Create(graph, clip);
            playable.SetApplyFootIK(false);
            playable.SetApplyPlayableIK(false);
            var output = AnimationPlayableOutput.Create(graph, "Preview", rig);
            output.SetSourcePlayable(playable);
            graph.Play();
            graph.Evaluate(0);

            empty = true;
            foreach (var renderer in model.GetComponentsInChildren<Renderer>())
            {
                if (!renderer.enabled || renderer is not (SkinnedMeshRenderer or MeshRenderer or SpriteRenderer))
                    continue;
                if (empty)
                    framing = renderer.bounds;
                else
                    framing.Encapsulate(renderer.bounds);
                empty = false;
            }
        }

        private static float PreviewTime(AnimationClip clip, float time) =>
            clip.isLooping && time >= clip.length ? Mathf.Max(0f, clip.length - .0001f) : time;

        public void Dispose()
        {
            if (graph.IsValid())
                graph.Destroy();
            preview?.Cleanup();
            preview = null;
            model = null;
            source = null;
            currentClip = null;
        }
    }
}
