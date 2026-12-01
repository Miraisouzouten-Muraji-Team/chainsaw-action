using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Recorder.Timeline;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Project.InGame.Boss
{
    public static class BossTimelineMotionBaker
    {
        private const int FrameRate = 60;
        private const string Sandbox = "Assets/_Sandbox/Akane/";
        private const string Samples = Sandbox + "Animations/FBX/TimelineMotionBlend/";
        private const string Timelines = Sandbox + "Animations/Timeline/";
        private const string Clips = Sandbox + "Animations/Clips/";
        private const string ControllerPath = Sandbox + "Animations/Controller/AC_Boss.controller";
        private const string PrefabPath = Sandbox + "Prefabs/InGame/TestBoss.prefab";
        private const string ModelPath = Sandbox + "Animations/FBX/Custom MotionBlend/boss_models.fbx";
        private const string ProductionScene = Sandbox + "Scenes/Boss-Animation.unity";
        private const string TestScene = Sandbox + "Scenes/Boss-Test.unity";
        private const string DirectorName = "BossAnimationTimeline";
        private const string Idle = "boss_idle_fb_1";
        private const string NoShieldIdle = "boss_noshield_idle_fb_1";

        private sealed class Recipe
        {
            public readonly string State;
            public readonly string TimelineName;
            public readonly string ClipName;
            public readonly bool Loop;
            public readonly (string source, double start, double end)[] Segments;

            public Recipe(string state, string timelineName, string clipName, bool loop,
                params (string, double, double)[] segments)
            {
                State = state;
                TimelineName = "TL_Boss_" + timelineName;
                ClipName = "Boss_" + clipName;
                Loop = loop;
                Segments = segments;
            }

            public double Duration => Segments[^1].end;
            public bool IsLaser => State == "Laser" || State == "Laser_NoShield";
        }

        private static readonly Recipe[] Recipes =
        {
            new("Idle", "Idle", "Idle", true,
                (Idle, 0, .9), ("boss_idle_fb_2", .3, 1.7), (Idle, 1.1, 2)),
            new("Idle_NoShield", "Idle_NoShield", "no_shield_Idle", true,
                (NoShieldIdle, 0, .9), ("boss_noshield_idle_fb_2", .3, 1.7), (NoShieldIdle, 1.1, 2)),
            new("Thrust", "Jab", "Jab", false,
                ("boss_jab_fb_1", 0, .95), ("boss_jab_fb_2", .45, 1.25),
                ("boss_jab_fb_3", 1, 2.2), ("boss_jab_fb_4", 1.95, 3.55), (Idle, 3, 4)),
            new("Thrust_NoShield", "Jab_NoShield", "no_shield_jab", false,
                ("boss_noshield_jab_fb_1", 0, .9), ("boss_noshield_jab_fb_2", .4, 1.15),
                ("boss_noshield_jab_fb_3", .9, 1.65), ("boss_noshield_jab_fb_4", 1.45, 2.4),
                (NoShieldIdle, 1.9, 2.9)),
            new("VerticalSlash", "VerticalSlash", "sword", false,
                ("boss_sowrd_fb_1", 0, .75), ("boss_sowrd_fb_2", .35, .95),
                ("boss_sowrd_fb_3", .75, 1.4), ("boss_sword_fb_4", 1.2, 2.25), (Idle, 1.75, 2.75)),
            new("VerticalSlash_NoShield", "VerticalSlash_NoShield", "no_shield_sword", false,
                ("boss_noshield_sword_fb_1", 0, 1), ("boss_noshield_sword_fb_2", .5, 1.2),
                ("boss_noshield_sword_fb_3", 1, 1.65), ("boss_noshield_sword_fb_4", 1.45, 2.5),
                (NoShieldIdle, 2, 3)),
            new("ShieldBash", "ShieldBash", "put_up_shield", false,
                ("boss_put_up_shield_fb_1", 0, .5), ("boss_put_up_shield_fb_2", .15, 1.7),
                ("boss_put_up_shield_fb_3", 1.4, 2.15), ("boss_put_up_shield_fb_4", 2, 2.85),
                (Idle, 2.4, 3.4)),
            new("ShieldThrow", "ShieldThrow", "shield_throw", false,
                ("boss_shield_throw_fb_1", 0, .5), ("boss_shield_throw_fb_2", .25, .75),
                ("boss_shield_throw_fb_3", .5, 1.2), (NoShieldIdle, .9, 1.5)),
            new("Laser", "Laser", "Laser", false,
                (Idle, 0, .5), ("boss_beam_1", .15, 3.5), (Idle, 3, 4)),
            new("Laser_NoShield", "Laser_NoShield", "Laser_NoShield", false,
                (NoShieldIdle, 0, .5), ("boss_noshield_beam_1", .15, 5), (NoShieldIdle, 4.5, 5.5)),
            new("MoveForward", "MoveForward", "MoveForward", true, ("boss_move_f_fb_1", 0, .8)),
            new("MoveBackward", "MoveBackward", "MoveBackward", true, ("boss_move_b_fb_1", 0, 1)),
            new("MoveForward_NoShield", "MoveForward_NoShield", "MoveForward_NoShield", true,
                ("boss_noshield_move_f_fb_1", 0, .6)),
            new("MoveBackward_NoShield", "MoveBackward_NoShield", "MoveBackward_NoShield", true,
                ("boss_noshield_move_b_fb_1", 0, .8))
        };

        [MenuItem("Tools/Boss/Bake Timeline Motions")]
        public static void BakeAll()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || AnimationMode.InAnimationMode())
                throw new InvalidOperationException("Exit Play mode and animation preview before baking.");

            var controller = Load<AnimatorController>(ControllerPath);
            var prefab = Load<GameObject>(PrefabPath);
            var model = Load<GameObject>(ModelPath);
            var runtimeAnimator = prefab.GetComponentsInChildren<Animator>(true)
                .Single(animator => animator.runtimeAnimatorController == controller);
            var modelAnimator = model.GetComponent<Animator>();
            if (modelAnimator == null || runtimeAnimator.avatar == null || modelAnimator.avatar != runtimeAnimator.avatar ||
                !runtimeAnimator.avatar.isHuman || !runtimeAnimator.avatar.isValid)
                throw new InvalidOperationException("The production model must use TestBoss's valid Humanoid Avatar.");

            var stateMachine = controller.layers[0].stateMachine;
            var generated = new Dictionary<string, AnimationTrack>();
            var errors = new List<string>();
            Scene preview = EditorSceneManager.NewPreviewScene();
            try
            {
                var director = CreateDirector(preview);
                foreach (Recipe recipe in Recipes)
                {
                    try
                    {
                        AnimationTrack track = Bake(recipe, stateMachine, model, director, preview);
                        if (track != null)
                            generated.Add(recipe.State, track);
                    }
                    catch (Exception exception)
                    {
                        errors.Add(recipe.State);
                        Debug.LogError($"[Boss motion] {recipe.State}: {exception}");
                    }
                }

                UpdateAttackState("Vertical Slash Attack", "animatorState", "VerticalSlash", generated);
                UpdateAttackState("Laser Attack", "animatorState", "Laser", generated);
                UpdateAttackState("Laser Attack", "noShieldAnimatorState", "Laser_NoShield", generated);
                AssetDatabase.SaveAssetIfDirty(controller);
                ConfigureProductionScene(model, generated);
                VerifyGameAssets(prefab);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(preview);
            }

            Debug.Log($"[Boss motion] Baked and assigned {generated.Count}/{Recipes.Length} states.");
            if (errors.Count != 0)
                throw new InvalidOperationException("Failed motions: " + string.Join(", ", errors));
        }

        private static AnimationTrack Bake(Recipe recipe, AnimatorStateMachine stateMachine,
            GameObject model, PlayableDirector director, Scene preview)
        {
            var sources = new AnimationClip[recipe.Segments.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                string source = recipe.Segments[i].source;
                string path = Samples + source + ".fbx";
                if (recipe.IsLaser && (!File.Exists(path) ||
                    !Encoding.ASCII.GetString(File.ReadAllBytes(path)).Contains("KeyTime")))
                {
                    Debug.LogWarning($"[Boss motion] {recipe.State} held: {source} has no FBX animation keys.");
                    return null;
                }
                var clips = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                    .Where(clip => !clip.name.StartsWith("__preview__", StringComparison.Ordinal) &&
                        !clip.empty && AnimationUtility.GetCurveBindings(clip).Length > 0).ToArray();
                if (clips.Length == 0 && (recipe.IsLaser || sources.Length == 1))
                {
                    Debug.LogWarning($"[Boss motion] {recipe.State} held: {source} has no keyed clip.");
                    return null;
                }
                if (clips.Length != 1)
                    throw new InvalidOperationException($"Expected one keyed clip in {path}, found {clips.Length}.");

                sources[i] = clips[0];
            }

            var state = stateMachine.states.Select(child => child.state)
                .SingleOrDefault(candidate => candidate.name == recipe.State);
            string clipPath = Clips + recipe.ClipName + ".anim";
            var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
            var events = CollectEvents(existing, state?.motion as AnimationClip, recipe.Duration);
            var timeline = GetTimeline(recipe, sources, out AnimationTrack track);
            var animator = CreateModel(model, preview);
            AnimationClip baked = null;
            string stagingPath = AssetDatabase.GenerateUniqueAssetPath(Clips + "__BossMotionBake.anim");
            try
            {
                var poses = EvaluateTimeline(recipe, timeline, track, director, animator, sources);
                VerifyGenericPoses(recipe, animator, sources, poses);
                var times = Enumerable.Range(0, poses.Length).Select(frame => frame / (float)FrameRate).ToArray();
                baked = BossHumanoidPoseClipGenerator.BuildClip(
                    poses, times, BossHumanoidPoseClipGenerator.InterpolationMode.Linear, recipe.Loop, FrameRate);
                baked.name = recipe.ClipName;
                var settings = AnimationUtility.GetAnimationClipSettings(baked);
                settings.keepOriginalOrientation = true;
                settings.keepOriginalPositionXZ = true;
                settings.keepOriginalPositionY = true;
                settings.loopBlendOrientation = true;
                settings.loopBlendPositionXZ = true;
                settings.loopBlendPositionY = true;
                AnimationUtility.SetAnimationClipSettings(baked, settings);
                AnimationUtility.SetAnimationEvents(baked, events);

                // Import the native asset before testing the animation stream.
                AssetDatabase.CreateAsset(baked, stagingPath);
                AssetDatabase.ImportAsset(stagingPath, ImportAssetOptions.ForceSynchronousImport);
                baked = Load<AnimationClip>(stagingPath);
                VerifyClip(recipe, animator, baked, poses);

                if (existing == null)
                {
                    string error = AssetDatabase.MoveAsset(stagingPath, clipPath);
                    if (!string.IsNullOrEmpty(error))
                        throw new InvalidOperationException(error);
                    existing = baked;
                }
                else
                {
                    // Update the same asset so Unity rebuilds its native Humanoid bindings.
                    var bindings = AnimationUtility.GetCurveBindings(baked);
                    var curves = bindings.Select(binding => AnimationUtility.GetEditorCurve(baked, binding)).ToArray();
                    existing.ClearCurves();
                    existing.name = recipe.ClipName;
                    existing.legacy = false;
                    existing.frameRate = FrameRate;
                    AnimationUtility.SetEditorCurves(existing, bindings, curves);
                    AnimationUtility.SetAnimationClipSettings(existing, settings);
                    AnimationUtility.SetAnimationEvents(existing, events);
                    EditorUtility.SetDirty(existing);
                    AssetDatabase.SaveAssetIfDirty(existing);
                    AssetDatabase.ImportAsset(clipPath, ImportAssetOptions.ForceSynchronousImport);
                    existing = Load<AnimationClip>(clipPath);
                    VerifyClip(recipe, animator, existing, poses);
                }

                if (state == null)
                {
                    Vector3 position = stateMachine.states.Last().position + new Vector3(0, 60);
                    state = stateMachine.AddState(recipe.State, position);
                }

                state.motion = existing;
                EditorUtility.SetDirty(state);
                Debug.Log($"[Boss motion] {recipe.State}: {baked.length:F2}s, {poses.Length} samples, " +
                    $"loop={recipe.Loop}, events={events.Length}.");
                return track;
            }
            finally
            {
                director.ClearGenericBinding(track);
                Object.DestroyImmediate(animator.gameObject);
                if (AssetDatabase.LoadMainAssetAtPath(stagingPath) != null)
                    AssetDatabase.DeleteAsset(stagingPath);
                if (baked != null && !EditorUtility.IsPersistent(baked))
                    Object.DestroyImmediate(baked);
            }
        }

        private static TimelineAsset GetTimeline(Recipe recipe, AnimationClip[] sources, out AnimationTrack track)
        {
            string path = Timelines + recipe.TimelineName + ".playable";
            var timeline = AssetDatabase.LoadAssetAtPath<TimelineAsset>(path);
            if (timeline == null)
            {
                timeline = ScriptableObject.CreateInstance<TimelineAsset>();
                AssetDatabase.CreateAsset(timeline, path);
            }

            timeline.editorSettings.frameRate = FrameRate;
            timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
            timeline.fixedDuration = recipe.Duration;
            track = timeline.GetOutputTracks().OfType<AnimationTrack>().SingleOrDefault() ??
                timeline.CreateTrack<AnimationTrack>(null, "Animation Track");
            if (track.infiniteClip != null)
                throw new InvalidOperationException($"{path} contains an infinite Animation Track clip.");

            var unused = track.GetClips().OrderBy(clip => clip.start).ToList();
            track.muted = false;
            for (int i = 0; i < sources.Length; i++)
            {
                var segment = recipe.Segments[i];
                var source = sources[i];
                var clip = unused.FirstOrDefault(candidate => candidate.animationClip == source) ??
                    track.CreateClip(source);
                unused.Remove(clip);
                var asset = (AnimationPlayableAsset)clip.asset;
                asset.loop = AnimationPlayableAsset.LoopMode.Off;
                asset.removeStartOffset = false;
                asset.applyFootIK = false;

                clip.displayName = segment.source;
                clip.start = segment.start;
                clip.duration = segment.end - segment.start;
                clip.timeScale = 1d;
                clip.clipIn = 0d;
                clip.easeInDuration = 0d;
                clip.easeOutDuration = 0d;
                clip.blendInDuration = i == 0 ? -1d : recipe.Segments[i - 1].end - segment.start;
                clip.blendOutDuration = i == sources.Length - 1 ? -1d : segment.end - recipe.Segments[i + 1].start;
                clip.mixInCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);
                clip.mixOutCurve = AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);
                EditorUtility.SetDirty(asset);
            }

            foreach (var clip in unused)
                timeline.DeleteClip(clip);

            foreach (var recorder in timeline.GetOutputTracks().OfType<RecorderTrack>())
            {
                recorder.muted = true;
                foreach (var clip in recorder.GetClips())
                {
                    clip.start = 0d;
                    clip.duration = recipe.Duration;
                }
                EditorUtility.SetDirty(recorder);
            }

            EditorUtility.SetDirty(track);
            EditorUtility.SetDirty(timeline);
            AssetDatabase.SaveAssetIfDirty(timeline);
            return timeline;
        }

        private static HumanPose[] EvaluateTimeline(Recipe recipe, TimelineAsset timeline,
            AnimationTrack track, PlayableDirector director, Animator animator, AnimationClip[] sources)
        {
            var frames = new HumanPose[Mathf.RoundToInt((float)recipe.Duration * FrameRate) + 1];
            using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
            director.playableAsset = timeline;
            director.SetGenericBinding(track, animator);
            director.RebuildGraph();
            try
            {
                for (int frame = 0; frame < frames.Length; frame++)
                {
                    // Timeline clip intervals exclude the right edge.
                    director.time = Math.Min(frame / (double)FrameRate, recipe.Duration - .00001d);
                    director.Evaluate();
                    frames[frame] = ReadPose(handler, $"{recipe.State} Timeline frame {frame}");
                    if (frame > 0 && (MuscleDelta(frames[frame - 1], frames[frame]) > .5f ||
                        Quaternion.Angle(frames[frame - 1].bodyRotation, frames[frame].bodyRotation) > 30f ||
                        Vector3.Distance(frames[frame - 1].bodyPosition, frames[frame].bodyPosition) > .15f))
                        throw new InvalidOperationException($"Discontinuous Timeline pose at frame {frame}.");
                }
            }
            finally
            {
                director.Stop();
            }

            float motion = frames.Max(pose => MuscleDelta(frames[0], pose));
            if (recipe.Segments.Length > 1 && motion < .001f)
                throw new InvalidOperationException("Timeline evaluated to a single pose.");
            if (recipe.Segments.Length == 1 && motion < .001f)
                Debug.LogWarning($"[Boss motion] {recipe.State}: static pose at the requested loop period.");

            if (recipe.Loop)
            {
                if (MuscleDelta(frames[0], frames[^1]) > .02f ||
                    Quaternion.Angle(frames[0].bodyRotation, frames[^1].bodyRotation) > 1f ||
                    Vector3.Distance(frames[0].bodyPosition, frames[^1].bodyPosition) > .01f)
                    throw new InvalidOperationException("The loop's first and final poses differ.");
                frames[^1] = frames[0];
            }

            Debug.Log($"[Boss motion] {recipe.State} sources: " + string.Join(", ", sources.Select(clip =>
                $"{clip.name} ({(clip.humanMotion ? "Humanoid" : "Generic")}, {clip.length:F3}s)")));
            return frames;
        }

        private static HumanPose ReadPose(HumanPoseHandler handler, string context)
        {
            var pose = new HumanPose();
            handler.GetHumanPose(ref pose);
            var p = pose.bodyPosition;
            var q = pose.bodyRotation;
            if (!float.IsFinite(p.x) || !float.IsFinite(p.y) || !float.IsFinite(p.z) ||
                !float.IsFinite(q.x) || !float.IsFinite(q.y) || !float.IsFinite(q.z) ||
                !float.IsFinite(q.w) || Mathf.Abs(Quaternion.Dot(q, q) - 1f) > .01f ||
                pose.muscles.Length != HumanTrait.MuscleCount || pose.muscles.Any(value => !float.IsFinite(value)))
                throw new InvalidOperationException($"{context}: invalid Humanoid pose.");
            return pose;
        }

        private static void VerifyGenericPoses(Recipe recipe, Animator animator, AnimationClip[] sources, HumanPose[] poses)
        {
            using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
            for (int i = 0; i < sources.Length; i++)
            {
                if (sources[i].humanMotion)
                    continue;

                var segment = recipe.Segments[i];
                double fullWeightStart = i == 0 ? segment.start : recipe.Segments[i - 1].end;
                double fullWeightEnd = i == sources.Length - 1 ? segment.end : recipe.Segments[i + 1].start;
                int frame = Mathf.RoundToInt((float)((fullWeightStart + fullWeightEnd) * .5 * FrameRate));

                animator.Rebind();
                float sourceTime = Mathf.Clamp((float)(frame / (double)FrameRate - segment.start), 0f, sources[i].length);
                sources[i].SampleAnimation(animator.gameObject, sourceTime);
                var sourcePose = ReadPose(handler, segment.source);
                float delta = MuscleDelta(sourcePose, poses[frame]);
                if (delta > .02f)
                    throw new InvalidOperationException($"{segment.source} does not match its Timeline pose ({delta:F3}).");
                Debug.Log($"[Boss motion] {segment.source}: Generic source vs. full-weight Timeline muscle delta {delta:F3}.");
            }
        }

        private static float MuscleDelta(HumanPose a, HumanPose b)
        {
            float max = 0f;
            for (int i = 0; i < a.muscles.Length; i++)
                max = Mathf.Max(max, Mathf.Abs(a.muscles[i] - b.muscles[i]));
            return max;
        }

        private static void VerifyClip(Recipe recipe, Animator animator, AnimationClip clip, HumanPose[] expected)
        {
            if (!clip.humanMotion || Mathf.Abs(clip.length - (float)recipe.Duration) > .0001f ||
                AnimationUtility.GetAnimationClipSettings(clip).loopTime != recipe.Loop)
                throw new InvalidOperationException("The baked clip has unexpected Humanoid, duration or loop settings.");

            var graph = PlayableGraph.Create("Verify Boss Motion");
            try
            {
                animator.Rebind();
                using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, clip);
                playable.SetApplyFootIK(false);
                var output = AnimationPlayableOutput.Create(graph, "Humanoid", animator);
                output.SetSourcePlayable(playable);
                output.SetWeight(1f);
                graph.Play();
                float maxMuscleDelta = 0f;
                float maxRootAngle = 0f;
                float maxRootDistance = 0f;
                string peakMuscle = "";
                for (int frame = 0; frame < expected.Length; frame++)
                {
                    playable.SetTime(frame / (double)FrameRate);
                    graph.Evaluate(0f);
                    var actual = ReadPose(handler, $"{recipe.State} baked frame {frame}");
                    for (int muscle = 0; muscle < HumanTrait.MuscleCount; muscle++)
                    {
                        float delta = Mathf.Abs(actual.muscles[muscle] - expected[frame].muscles[muscle]);
                        if (delta <= maxMuscleDelta)
                            continue;
                        maxMuscleDelta = delta;
                        peakMuscle = $"{HumanTrait.MuscleName[muscle]} at frame {frame}: " +
                            $"{actual.muscles[muscle]:F3}, expected {expected[frame].muscles[muscle]:F3}";
                    }
                    maxRootAngle = Mathf.Max(maxRootAngle,
                        Quaternion.Angle(actual.bodyRotation, expected[frame].bodyRotation));
                    maxRootDistance = Mathf.Max(maxRootDistance,
                        Vector3.Distance(actual.bodyPosition, expected[frame].bodyPosition));
                }
                // Retargeting redistributes some arm and leg twist between neighboring bones.
                // Movement source poses can also contain a constant body heading offset.
                float rootAngleTolerance = recipe.Segments.Length == 1 ? 15f : 5f;
                if (maxMuscleDelta > .15f || maxRootAngle > rootAngleTolerance || maxRootDistance > .05f)
                    throw new InvalidOperationException($"Baked pose differs from Timeline: muscle {maxMuscleDelta:F3}, " +
                        $"root rotation {maxRootAngle:F2}°, root position {maxRootDistance:F3}. {peakMuscle}");
                Debug.Log($"[Boss motion] {recipe.State} verified on TestBoss's Avatar: " +
                    $"muscle {maxMuscleDelta:F3}, body rotation {maxRootAngle:F2}°, position {maxRootDistance:F3}.");
            }
            finally
            {
                graph.Destroy();
            }
        }

        private static AnimationEvent[] CollectEvents(AnimationClip existing, AnimationClip assigned, double duration)
        {
            var events = new List<AnimationEvent>();
            if (existing != null)
                events.AddRange(AnimationUtility.GetAnimationEvents(existing));
            if (assigned != null && assigned != existing)
            {
                foreach (var candidate in AnimationUtility.GetAnimationEvents(assigned))
                {
                    if (!events.Any(old => old.time == candidate.time && old.functionName == candidate.functionName &&
                        old.intParameter == candidate.intParameter && old.floatParameter == candidate.floatParameter &&
                        old.stringParameter == candidate.stringParameter && old.messageOptions == candidate.messageOptions &&
                        old.objectReferenceParameter == candidate.objectReferenceParameter))
                        events.Add(candidate);
                }
            }
            if (events.Any(animationEvent => animationEvent.time < 0f || animationEvent.time > (float)duration))
                throw new InvalidOperationException("An existing Animation Event falls outside the new duration.");
            return events.OrderBy(animationEvent => animationEvent.time).ToArray();
        }

        private static void UpdateAttackState(string assetName, string property, string state,
            Dictionary<string, AnimationTrack> generated)
        {
            if (!generated.ContainsKey(state))
                return;
            var definition = Load<BossAttackDefinition>(Sandbox + "Data/" + assetName + ".asset");
            var serialized = new SerializedObject(definition);
            serialized.FindProperty(property).stringValue = state;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(definition);
        }

        private static Animator CreateModel(GameObject model, Scene scene)
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(model, scene);
            var animator = instance.GetComponent<Animator>();
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.fireEvents = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            return animator;
        }

        private static PlayableDirector CreateDirector(Scene scene)
        {
            var gameObject = new GameObject(DirectorName);
            SceneManager.MoveGameObjectToScene(gameObject, scene);
            var director = gameObject.AddComponent<PlayableDirector>();
            director.playOnAwake = false;
            director.timeUpdateMode = DirectorUpdateMode.Manual;
            director.extrapolationMode = DirectorWrapMode.Hold;
            return director;
        }

        private static void ConfigureProductionScene(GameObject model, Dictionary<string, AnimationTrack> tracks)
        {
            if (tracks.Count == 0)
                return;

            Scene scene = SceneManager.GetSceneByPath(ProductionScene);
            bool wasOpen = scene.isLoaded;
            bool exists = File.Exists(ProductionScene);
            if (!wasOpen)
                scene = exists ? EditorSceneManager.OpenScene(ProductionScene, OpenSceneMode.Additive) :
                    EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                if (scene.isDirty && exists)
                    throw new InvalidOperationException($"Save your edits to {ProductionScene} before baking.");

                var roots = scene.GetRootGameObjects();
                var director = roots.SelectMany(root => root.GetComponentsInChildren<PlayableDirector>(true))
                    .SingleOrDefault() ?? CreateDirector(scene);
                var animator = roots.SelectMany(root => root.GetComponentsInChildren<Animator>(true))
                    .SingleOrDefault() ?? CreateModel(model, scene);
                director.playOnAwake = false;
                // GameTime lets the same Director play normally when previewing the authoring scene.
                director.timeUpdateMode = DirectorUpdateMode.GameTime;
                foreach (AnimationTrack track in tracks.Values)
                    director.SetGenericBinding(track, animator);

                if (director.playableAsset == null)
                {
                    var firstTrack = tracks.TryGetValue("Idle", out var idleTrack) ? idleTrack : tracks.Values.First();
                    director.playableAsset = firstTrack.timelineAsset;
                }
                EditorSceneManager.MarkSceneDirty(scene);
                if (!EditorSceneManager.SaveScene(scene, ProductionScene))
                    throw new InvalidOperationException($"Could not save {ProductionScene}.");
            }
            finally
            {
                if (!wasOpen)
                    EditorSceneManager.CloseScene(scene, true);
            }
        }

        private static void VerifyGameAssets(GameObject prefab)
        {
            if (prefab.GetComponentsInChildren<PlayableDirector>(true).Any(director => director.playOnAwake))
                throw new InvalidOperationException("TestBoss has an automatically playing Director.");

            Scene scene = SceneManager.GetSceneByPath(TestScene);
            bool wasOpen = scene.isLoaded;
            if (!wasOpen)
                scene = EditorSceneManager.OpenPreviewScene(TestScene);
            try
            {
                if (scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<PlayableDirector>(true))
                    .Any(director => director.isActiveAndEnabled && director.playOnAwake))
                    throw new InvalidOperationException("Boss-Test has an automatically playing Director.");
            }
            finally
            {
                if (!wasOpen)
                    EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        private static T Load<T>(string path) where T : Object =>
            AssetDatabase.LoadAssetAtPath<T>(path) ??
            throw new InvalidOperationException($"Missing {typeof(T).Name} at {path}.");
    }
}
