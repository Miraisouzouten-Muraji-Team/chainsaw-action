using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Timeline;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Project.EditorTools
{
    public sealed class TimelineClipExporter : EditorWindow
    {
        [SerializeField] private TimelineAsset timeline;
        [SerializeField] private PlayableDirector director;
        [SerializeField] private AnimationTrack track;
        [SerializeField] private GameObject targetOverride;
        [SerializeField] private AnimationClip replaceClip;
        [SerializeField] private int framesPerSecond = 60;
        [SerializeField] private bool loop;

        [MenuItem("Tools/Animation/Timeline to Animation Clip")]
        [MenuItem("Assets/Export Timeline to Animation Clip", false, 2000)]
        private static void Open()
        {
            var window = GetWindow<TimelineClipExporter>("Timeline to Clip");
            window.minSize = new Vector2(390, 270);
            window.UseSelection();
        }

        [MenuItem("Assets/Export Timeline to Animation Clip", true)]
        private static bool CanOpenFromProject() => Selection.activeObject is TimelineAsset;

        private void UseSelection()
        {
            director = Selection.activeGameObject?.GetComponent<PlayableDirector>() ?? TimelineEditor.inspectedDirector;
            timeline = Selection.activeObject as TimelineAsset
                ?? director?.playableAsset as TimelineAsset
                ?? TimelineEditor.inspectedAsset;
            track = Selection.activeObject as AnimationTrack
                ?? TimelineEditor.selectedClip?.GetParentTrack() as AnimationTrack;
            if (track != null)
            {
                timeline = track.timelineAsset;
                while (track.parent is AnimationTrack parent)
                    track = parent;
            }
            targetOverride = null;
        }

        private void OnGUI()
        {
            if (GUILayout.Button("現在の選択から読み込む"))
                UseSelection();

            var selectedDirector = (PlayableDirector)EditorGUILayout.ObjectField("Playable Director", director, typeof(PlayableDirector), true);
            if (selectedDirector != director)
            {
                director = selectedDirector;
                if (director != null)
                    timeline = director.playableAsset as TimelineAsset;
                targetOverride = null;
            }
            timeline = (TimelineAsset)EditorGUILayout.ObjectField("Timeline", timeline, typeof(TimelineAsset), false);
            var asset = timeline != null ? timeline : director != null ? director.playableAsset as TimelineAsset : null;
            if (asset == null)
            {
                EditorGUILayout.HelpBox("Timeline で作業中の Director、または Project の .playable を指定してください。", MessageType.Info);
                return;
            }

            var tracks = GetTracks(asset);
            if (tracks.Length == 0)
            {
                EditorGUILayout.HelpBox("有効な Animation Track がありません。", MessageType.Warning);
                return;
            }

            int index = Mathf.Max(0, Array.IndexOf(tracks, track));
            track = tracks[EditorGUILayout.Popup("Animation Track", index, tracks
                .Select((item, i) => $"{i + 1}. {TrackName(item)}").ToArray())];
            var boundActor = ResolveActor(director != null ? director.GetGenericBinding(track) : null);
            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("Timeline Binding", boundActor, typeof(GameObject), true);
            targetOverride = (GameObject)EditorGUILayout.ObjectField("Target Override", targetOverride, typeof(GameObject), true);
            var actor = targetOverride != null ? ResolveActor(targetOverride) : boundActor;

            framesPerSecond = EditorGUILayout.IntPopup("Sample Rate", framesPerSecond,
                new[] { "24 fps", "30 fps", "60 fps", "120 fps" }, new[] { 24, 30, 60, 120 });
            loop = EditorGUILayout.Toggle("Loop Time", loop);
            var previous = replaceClip;
            replaceClip = (AnimationClip)EditorGUILayout.ObjectField("Replace Existing Clip", replaceClip, typeof(AnimationClip), false);
            if (replaceClip != null && replaceClip != previous)
                loop = AnimationUtility.GetAnimationClipSettings(replaceClip).loopTime;

            if (actor == null)
                EditorGUILayout.HelpBox("トラックをバインドするか、Target Override を指定してください。Prefab に Animator が複数ある場合は、対象の子オブジェクトを指定してください。", MessageType.Info);
            else
                EditorGUILayout.LabelField($"書き出し範囲  0 ～ {asset.duration:0.###} 秒");

            using (new EditorGUI.DisabledScope(actor == null || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button(replaceClip ? "既存クリップを更新" : ".anim を保存", GUILayout.Height(30)))
                    Export(asset, actor);
            }
        }

        private static string TrackName(TrackAsset value) =>
            value.parent is TrackAsset parent ? TrackName(parent) + "/" + value.name : value.name;

        private void Export(TimelineAsset asset, GameObject actor)
        {
            try
            {
                string path = replaceClip != null
                    ? AssetDatabase.GetAssetPath(replaceClip)
                    : EditorUtility.SaveFilePanelInProject("Save Animation Clip", asset.name, "anim", "保存先を選んでください。");
                if (string.IsNullOrEmpty(path))
                    return;

                var current = AssetDatabase.LoadMainAssetAtPath(path);
                if (current != null && current != replaceClip)
                    throw new InvalidOperationException("上書きする場合は Replace Existing Clip に対象を指定してください。");

                var saved = BakeToAsset(asset, track, actor, framesPerSecond, loop, path, replaceClip);
                EditorGUIUtility.PingObject(saved);
                Debug.Log($"[Timeline to Clip] {path} ({saved.length:F3}s, {saved.frameRate} fps)", saved);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                EditorUtility.DisplayDialog("Timeline to Clip", exception.Message, "OK");
            }
        }

        internal static GameObject ResolveActor(Object binding)
        {
            if (binding is Animator animator)
                return animator.gameObject;
            if (binding is not GameObject actor)
                return null;
            if (actor.TryGetComponent<Animator>(out _))
                return actor;

            var children = actor.GetComponentsInChildren<Animator>(true);
            return children.Length == 1 ? children[0].gameObject : null;
        }

        internal static AnimationTrack[] GetTracks(TimelineAsset asset) => asset.GetOutputTracks()
            .OfType<AnimationTrack>()
            .Where(item => !item.isSubTrack && !item.mutedInHierarchy && SourceClips(item).Any())
            .ToArray();

        private static IEnumerable<AnimationClip> SourceClips(AnimationTrack track)
        {
            if (track.mutedInHierarchy)
                yield break;
            if (!track.inClipMode && track.infiniteClip != null)
                yield return track.infiniteClip;
            foreach (var item in track.GetClips())
            {
                if (item.asset is AnimationPlayableAsset motion && motion.clip != null)
                    yield return motion.clip;
            }
            foreach (var child in track.GetChildTracks().OfType<AnimationTrack>())
            {
                foreach (var clip in SourceClips(child))
                    yield return clip;
            }
        }

        internal static AnimationClip BakeToAsset(TimelineAsset asset, AnimationTrack track, GameObject actor,
            int fps, bool loopTime, string path, AnimationClip existing)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Play モードを停止してから書き出してください。");
            if (!path.StartsWith("Assets/", StringComparison.Ordinal) ||
                !string.Equals(Path.GetExtension(path), ".anim", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Assets 内の .anim を指定してください。");
            if (existing != null && (AssetDatabase.GetAssetPath(existing) != path ||
                AssetDatabase.LoadMainAssetAtPath(path) != existing || !AssetDatabase.IsOpenForEdit(existing)))
                throw new InvalidOperationException("更新できる独立した .anim を指定してください。");
            if (existing == null && AssetDatabase.LoadMainAssetAtPath(path) != null)
                throw new InvalidOperationException("保存先にアセットが存在します。");
            if (existing != null && SourceClips(track).Contains(existing))
                throw new InvalidOperationException("Timeline の素材クリップと同じファイルには書き出せません。");

            var baked = Bake(asset, track, actor, fps, loopTime);
            try
            {
                baked.name = Path.GetFileNameWithoutExtension(path);
                if (existing == null)
                {
                    AssetDatabase.CreateAsset(baked, path);
                    return baked;
                }

                Undo.RegisterCompleteObjectUndo(existing, "Export Timeline Animation Clip");
                baked.name = existing.name;
                var settings = AnimationUtility.GetAnimationClipSettings(existing);
                settings.startTime = 0f;
                settings.stopTime = baked.length;
                settings.loopTime = loopTime;
                AnimationUtility.SetAnimationClipSettings(baked, settings);
                AnimationUtility.SetAnimationEvents(baked, AnimationUtility.GetAnimationEvents(existing));
                EditorUtility.CopySerialized(baked, existing);
                EditorUtility.SetDirty(existing);
                AssetDatabase.SaveAssetIfDirty(existing);
                return existing;
            }
            finally
            {
                if (!EditorUtility.IsPersistent(baked))
                    DestroyImmediate(baked);
            }
        }

        internal static AnimationClip Bake(TimelineAsset asset, AnimationTrack track, GameObject actor, int fps, bool loopTime)
        {
            if (!GetTracks(asset).Contains(track))
                throw new InvalidOperationException("Timeline に属する有効な Animation Track を選んでください。");
            if (!actor.TryGetComponent<Animator>(out var sourceAnimator))
                throw new InvalidOperationException("対象オブジェクトに Animator が必要です。");

            double duration = asset.duration;
            float[] times = SampleTimes(duration, fps);
            var sources = SourceClips(track).Distinct().ToArray();
            bool humanoid = sources.Any(clip => clip.humanMotion);
            if (humanoid && (sourceAnimator.avatar == null || !sourceAnimator.avatar.isValid || !sourceAnimator.avatar.isHuman))
                throw new InvalidOperationException("Humanoid の素材には有効な Humanoid Avatar が必要です。");

            var scene = EditorSceneManager.NewPreviewScene();
            var extras = new CurveCapture(sources, humanoid, times.Length);
            var playback = CreateInstance<TrackPlayback>();
            playback.track = track;
            playback.length = duration;
            AnimationClip baked = null;
            try
            {
                var model = (GameObject)Instantiate(actor, scene);
                var animator = model.GetComponent<Animator>();
                // Keep the binding's local basis for scene-offset tracks. A detached
                // Humanoid is sampled in Animator space so scene placement is excluded.
                if (humanoid)
                {
                    model.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    model.transform.localScale = Vector3.one;
                }
                else
                {
                    model.transform.SetLocalPositionAndRotation(actor.transform.localPosition, actor.transform.localRotation);
                    model.transform.localScale = actor.transform.localScale;
                }
                animator.runtimeAnimatorController = null;
                animator.applyRootMotion = !humanoid;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.fireEvents = false;
                animator.enabled = true;
                model.SetActive(true);
                animator.Rebind();

                foreach (var component in model.GetComponents<PlayableDirector>())
                    DestroyImmediate(component);
                var previewDirector = model.AddComponent<PlayableDirector>();
                previewDirector.playOnAwake = false;
                previewDirector.timeUpdateMode = DirectorUpdateMode.Manual;
                previewDirector.extrapolationMode = DirectorWrapMode.Hold;
                previewDirector.playableAsset = playback;
                previewDirector.SetGenericBinding(track, animator);
                previewDirector.RebuildGraph();
                if (!previewDirector.playableGraph.IsValid() || previewDirector.playableGraph.GetOutputCount() == 0)
                    throw new InvalidOperationException("選択したトラックを Animation Clip として評価できません。");

                using var poseHandler = humanoid ? new HumanPoseHandler(animator.avatar, animator.transform) : null;
                var poses = humanoid ? new HumanPose[times.Length] : null;
                for (int i = 0; i < times.Length; i++)
                {
                    previewDirector.time = i == times.Length - 1 ? duration : times[i];
                    previewDirector.Evaluate();
                    if (humanoid)
                        poseHandler.GetHumanPose(ref poses[i]);
                    extras.Read(model, i);
                }

                baked = humanoid
                    ? TimelineHumanoidCurveWriter.BuildClip(poses, times, loopTime, fps)
                    : new AnimationClip { frameRate = fps };
                extras.Write(baked, times);
                if (baked.empty || Mathf.Abs(baked.length - (float)duration) > 0.0001f)
                    throw new InvalidOperationException("Timeline と書き出したクリップの長さが一致しません。");

                var settings = AnimationUtility.GetAnimationClipSettings(baked);
                settings.loopTime = loopTime;
                settings.loopBlend = false;
                settings.loopBlendOrientation = humanoid;
                settings.loopBlendPositionY = humanoid;
                settings.loopBlendPositionXZ = humanoid;
                settings.keepOriginalOrientation = true;
                settings.keepOriginalPositionY = true;
                settings.keepOriginalPositionXZ = true;
                AnimationUtility.SetAnimationClipSettings(baked, settings);
                return baked;
            }
            catch
            {
                if (baked != null)
                    DestroyImmediate(baked);
                throw;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                DestroyImmediate(playback);
            }
        }

        private sealed class TrackPlayback : PlayableAsset
        {
            public AnimationTrack track;
            public double length;
            public override double duration => length;
            public override IEnumerable<PlayableBinding> outputs => track.outputs;

            public override Playable CreatePlayable(PlayableGraph graph, GameObject owner)
            {
                var timeline = TimelinePlayable.Create(graph, new[] { track }, owner, true, graph.GetPlayableCount() == 0);
                timeline.SetDuration(length);
                timeline.SetPropagateSetTime(true);
                return timeline;
            }
        }

        private static float[] SampleTimes(double duration, int fps)
        {
            if (!(duration > 0) || double.IsInfinity(duration) || fps <= 0)
                throw new InvalidOperationException("Timeline の長さとサンプルレートを確認してください。");
            float end = (float)duration;
            var times = new List<float> { 0f };
            for (int frame = 1; (float)((double)frame / fps) < end; frame++)
                times.Add((float)((double)frame / fps));
            times.Add(end);
            return times.ToArray();
        }

        private sealed class CurveCapture
        {
            private readonly (EditorCurveBinding binding, float[] values)[] floats;
            private readonly (EditorCurveBinding binding, Object[] values)[] objects;

            public CurveCapture(AnimationClip[] clips, bool humanoid, int frameCount)
            {
                var bindings = clips.SelectMany(AnimationUtility.GetCurveBindings).Distinct().ToArray();
                var channels = bindings
                    .Where(binding => !IsAnimatorMotion(binding, humanoid) && !IsRotation(binding))
                    .ToList();
                foreach (string path in bindings.Where(IsRotation).Select(binding => binding.path).Distinct())
                    AddRotation(channels, path);
                if (!humanoid && bindings.Any(binding => IsAnimatorMotion(binding, false)))
                {
                    foreach (char axis in "xyz")
                        channels.Add(EditorCurveBinding.FloatCurve("", typeof(Transform), "m_LocalPosition." + axis));
                    AddRotation(channels, "");
                }
                floats = channels.Distinct().Select(binding => (binding, new float[frameCount])).ToArray();
                objects = clips.SelectMany(AnimationUtility.GetObjectReferenceCurveBindings).Distinct()
                    .Select(binding => (binding, new Object[frameCount])).ToArray();
            }

            private static bool IsAnimatorMotion(EditorCurveBinding binding, bool humanoid) =>
                binding.type == typeof(Animator) && string.IsNullOrEmpty(binding.path) &&
                (humanoid || binding.propertyName.StartsWith("RootT.", StringComparison.Ordinal) ||
                 binding.propertyName.StartsWith("RootQ.", StringComparison.Ordinal) ||
                 binding.propertyName.StartsWith("MotionT.", StringComparison.Ordinal) ||
                 binding.propertyName.StartsWith("MotionQ.", StringComparison.Ordinal));

            private static bool IsRotation(EditorCurveBinding binding) => binding.type == typeof(Transform) &&
                (binding.propertyName.Contains("EulerAngles") ||
                 binding.propertyName.StartsWith("m_LocalRotation.", StringComparison.Ordinal));

            private static void AddRotation(List<EditorCurveBinding> channels, string path)
            {
                foreach (char axis in "xyzw")
                    channels.Add(EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalRotation." + axis));
            }

            public void Read(GameObject model, int frame)
            {
                foreach (var (binding, values) in floats)
                {
                    if (!AnimationUtility.GetFloatValue(model, binding, out values[frame]) || !float.IsFinite(values[frame]))
                        throw MissingChannel(binding);
                }
                foreach (var (binding, values) in objects)
                {
                    if (!AnimationUtility.GetObjectReferenceValue(model, binding, out values[frame]))
                        throw MissingChannel(binding);
                    if (values[frame] != null && !EditorUtility.IsPersistent(values[frame]))
                        throw new InvalidOperationException($"シーン内の参照は .anim に保存できません。 {binding.path}/{binding.propertyName}");
                }
            }

            private static InvalidOperationException MissingChannel(EditorCurveBinding binding) =>
                new InvalidOperationException($"対象からアニメーションの値を読めません。 {binding.path}/{binding.propertyName}");

            public void Write(AnimationClip clip, float[] times)
            {
                var bindings = floats.Select(channel => channel.binding).ToArray();
                var curves = floats.Select(channel => FloatCurve(channel.binding, channel.values, times)).ToArray();
                if (bindings.Length > 0)
                    AnimationUtility.SetEditorCurves(clip, bindings, curves);
                foreach (var (binding, values) in objects)
                {
                    var keys = new List<ObjectReferenceKeyframe>();
                    for (int i = 0; i < times.Length; i++)
                    {
                        if (i == 0 || i == times.Length - 1 || values[i] != values[i - 1])
                            keys.Add(new ObjectReferenceKeyframe { time = times[i], value = values[i] });
                    }
                    AnimationUtility.SetObjectReferenceCurve(clip, binding, keys.ToArray());
                }
                clip.EnsureQuaternionContinuity();
            }

            private static AnimationCurve FloatCurve(EditorCurveBinding binding, float[] values, float[] times)
            {
                var keys = new List<Keyframe> { new Keyframe(times[0], values[0]) };
                for (int i = 1; i < times.Length - 1; i++)
                {
                    if (values[i] != values[i - 1] || values[i] != values[i + 1])
                        keys.Add(new Keyframe(times[i], values[i]));
                }
                keys.Add(new Keyframe(times[^1], values[^1]));

                var curve = new AnimationCurve(keys.ToArray());
                var mode = binding.isDiscreteCurve
                    ? AnimationUtility.TangentMode.Constant
                    : AnimationUtility.TangentMode.Linear;
                for (int i = 0; i < curve.length; i++)
                {
                    AnimationUtility.SetKeyLeftTangentMode(curve, i, mode);
                    AnimationUtility.SetKeyRightTangentMode(curve, i, mode);
                }
                return curve;
            }
        }
    }
}
