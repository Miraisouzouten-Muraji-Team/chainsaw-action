using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Project.InGame.Boss
{
    /// <summary>Evaluates existing assets; never calls the recipe-based Timeline builder.</summary>
    public static class BossExistingTimelineBaker
    {
        const string Base = "Assets/_Sandbox/Akane/";
        const string TimelineFolder = Base + "Animations/Timeline";
        const string ControllerPath = Base + "Animations/Controller/AC_Boss.controller";
        const string ScenePath = Base + "Scenes/Boss-Animation.unity";
        const int Fps = 60;

        // Names are routing only. All timing, blending, offsets, masks and extrapolation
        // are evaluated by Unity from the actual Timeline, including unsaved asset edits.
        static readonly (string timeline, string clip, string state, bool loop)[] Routes =
        {
            ("Idle", "Idle", "Idle", true),
            ("Idle_NoShield", "no_shield_Idle", "Idle_NoShield", true),
            ("MoveForward", "MoveForward", "MoveForward", true),
            ("MoveBackward", "MoveBackward", "MoveBackward", true),
            ("MoveBackward_NoShield", "MoveBackward_NoShield", "MoveBackward_NoShield", true),
            ("Jab", "Jab", "Thrust", false),
            ("Jab_NoShield", "no_shield_jab", "Thrust_NoShield", false),
            ("ShieldBash", "put_up_shield", "ShieldBash", false),
            ("ShieldThrow", "shield_throw", "ShieldThrow", false),
            ("VerticalSlash", "sword", "VerticalSlash", false),
            ("VerticalSlash_NoShield", "no_shield_sword", "VerticalSlash_NoShield", false),
            ("Beam", "Beam", "Laser", false),
            ("LandForward", "LandForward", "LandForward", false),
            ("LandBackward", "LandBackward", "LandBackward", false)
        };

        sealed class Job
        {
            public TimelineAsset timeline;
            public AnimationTrack[] tracks;
            public AnimationClip target, staged;
            public AnimatorState state;
            public string path, guid;
            public long localId;
            public bool loop;
            public double duration;
            public float[] times;
            public float floorY;
            public HumanPose[] expected;
            public AnimationEvent[] events;
            public byte[] backup;
        }

        [MenuItem("Tools/Boss/Bake Existing Timelines (Preserve Edits)")]
        public static void BakeAll() => Bake(false);

        [MenuItem("Tools/Boss/Bake Beam, Slash and Landings")]
        public static void BakeContactMotions() => Bake(true);

        static void Bake(bool contactOnly)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || AnimationMode.InAnimationMode())
                throw new InvalidOperationException("Stop Play mode and Timeline/Animation preview before baking.");

            var report = new StringBuilder("Existing Timeline direct bake, 60 FPS\n");
            var run = "Library/BossExistingTimelineBake/" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
            Directory.CreateDirectory(run);
            var jobs = new List<Job>();
            string staging = null;
            Scene authoring = default, preview = default;
            bool closeAuthoring = false, committing = false;
            Dictionary<string, string> protectedFiles = null;
            var controller = Load<AnimatorController>(ControllerPath);
            var controllerBytes = File.ReadAllBytes(ControllerPath);
            try
            {
                // No global SaveAssets: dirty Timeline assets and scenes belong to the user.
                if (AssetDatabase.LoadAllAssetsAtPath(ControllerPath).Any(EditorUtility.IsDirty))
                    throw new InvalidOperationException("Save AC_Boss controller edits before baking.");
                protectedFiles = Directory.GetFiles(TimelineFolder, "*", SearchOption.AllDirectories)
                    .Concat(new[] { ScenePath, ControllerPath + ".meta" })
                    .ToDictionary(p => p, Hash);
                var actual = AssetDatabase.FindAssets("t:TimelineAsset", new[] { TimelineFolder })
                    .Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p).ToArray();
                var routes = Routes.Where(r => !contactOnly || GroundedMotion(r.timeline)).ToArray();
                var wanted = routes.Select(r => TimelineFolder + "/TL_Boss_" + r.timeline + ".playable")
                    .OrderBy(p => p).ToArray();
                Require(wanted.All(path => actual.Contains(path)), "A mapped boss Timeline is missing; no assets were created.");
                foreach (var route in routes)
                {
                    var timeline = Load<TimelineAsset>(TimelineFolder + "/TL_Boss_" + route.timeline + ".playable");
                    var allTracks = timeline.GetRootTracks().SelectMany(Descendants).ToArray();
                    // Fail closed BEFORE graph construction. Even an unbound Recorder can run.
                    foreach (var track in allTracks)
                        Require(track is AnimationTrack || track is GroupTrack || track.mutedInHierarchy,
                            timeline.name + ": active non-animation track (including Recorder): " + track.name);
                    Require(timeline.markerTrack == null || timeline.markerTrack.GetMarkerCount() == 0,
                        timeline.name + ": Timeline-level markers are unsupported.");
                    var tracks = timeline.GetOutputTracks().OfType<AnimationTrack>()
                        .Where(t => !t.mutedInHierarchy).ToArray();
                    Require(tracks.Length > 0, timeline.name + ": no active animation output.");
                    foreach (var track in allTracks.OfType<AnimationTrack>())
                        Require(track.GetMarkerCount() == 0, timeline.name + ": animation markers are unsupported.");
                    string path = Base + "Animations/Clips/Boss_" + route.clip + ".anim";
                    var target = Load<AnimationClip>(path);
                    Require(!EditorUtility.IsDirty(target), path + ": save existing clip edits before baking.");
                    var state = controller.layers.SelectMany(l => States(l.stateMachine))
                        .Single(s => s.name == route.state);
                    // Updating the same asset retains every controller reference, including other states.
                    Require(state.motion == target, route.state + ": unexpected Motion reference; inspect routing before baking.");
                    if (route.timeline == "Beam")
                        Require(controller.layers.SelectMany(l => States(l.stateMachine))
                            .Single(s => s.name == "Laser_NoShield").motion == target,
                            "Laser_NoShield must reference the same Beam clip.");
                    // fixedDuration's getter subtracts a Timeline tick in this package.
                    // duration returns the actual serialized fixed length instead.
                    var duration = timeline.duration;
                    Require(double.IsFinite(duration) && duration > 0 && duration < 600, "Invalid duration.");
                    var events = AnimationUtility.GetAnimationEvents(target);
                    Require(events.All(e => float.IsFinite(e.time) && e.time >= 0 && e.time <= (float)duration),
                        target.name + ": an existing event is outside the new length; it will not be moved or deleted.");
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(target, out string guid, out long id);
                    var job = new Job { timeline = timeline, tracks = tracks, target = target,
                        state = state, path = path, loop = route.loop, duration = duration,
                        events = events, guid = guid, localId = id, backup = File.ReadAllBytes(path) };
                    jobs.Add(job);
                    File.WriteAllBytes(run + "/" + Path.GetFileName(path), job.backup);
                    File.Copy(path + ".meta", run + "/" + Path.GetFileName(path) + ".meta");
                    Describe(job, report);
                }

                authoring = SceneManager.GetSceneByPath(ScenePath);
                if (!authoring.isLoaded)
                {
                    authoring = EditorSceneManager.OpenPreviewScene(ScenePath);
                    closeAuthoring = true;
                }
                var sourceDirector = authoring.GetRootGameObjects()
                    .SelectMany(g => g.GetComponentsInChildren<PlayableDirector>(true)).Single();
                var prefab = Load<GameObject>(Base + "Prefabs/InGame/TestBoss.prefab");
                var runtime = prefab.GetComponentsInChildren<Animator>(true)
                    .Single(a => a.runtimeAnimatorController == controller);
                var collider = prefab.GetComponent<BoxCollider>();
                Vector3 floor = prefab.transform.TransformPoint(collider.center - Vector3.up * (collider.size.y * 0.5f));
                float floorY = runtime.transform.InverseTransformPoint(floor).y;

                preview = EditorSceneManager.NewPreviewScene();
                var clipsFolder = Base + "Animations/Clips";
                staging = clipsFolder + "/__BossExistingBake_" + Guid.NewGuid().ToString("N");
                AssetDatabase.CreateFolder(clipsFolder, Path.GetFileName(staging));
                foreach (var job in jobs)
                {
                    var source = Binding(sourceDirector, job.tracks[0]);
                    Require(job.tracks.All(t => Binding(sourceDirector, t) == source),
                        job.timeline.name + ": multiple bound actors cannot be flattened to one Humanoid clip.");
                    Require(source.avatar != null && source.avatar.isHuman && source.avatar.isValid &&
                        source.avatar == runtime.avatar, "Authoring and runtime Humanoid Avatars must match.");
                    Require(source.GetComponentsInChildren<MonoBehaviour>(true).Length == 0 &&
                        source.GetComponentsInChildren<PlayableDirector>(true).Length == 0,
                        "Authoring model must not contain gameplay scripts or additional Directors.");
                    job.times = SampleTimes(job.duration, Fps);
                    job.floorY = floorY;
                    job.expected = Capture(job, source, preview, job.times, report);
                    job.staged = BossHumanoidPoseClipGenerator.BuildClip(job.expected, job.times,
                        BossHumanoidPoseClipGenerator.InterpolationMode.Linear, job.loop, Fps);
                    job.staged.name = job.target.name;
                    var settings = AnimationUtility.GetAnimationClipSettings(job.target);
                    settings.startTime = 0;
                    settings.stopTime = (float)job.duration;
                    settings.loopTime = job.loop;
                    // Do not add loop-pose blending or root projection to the evaluated pose.
                    settings.loopBlend = false;
                    settings.keepOriginalOrientation = true;
                    settings.keepOriginalPositionXZ = true;
                    settings.keepOriginalPositionY = true;
                    settings.orientationOffsetY = 0;
                    settings.level = 0;
                    AnimationUtility.SetAnimationClipSettings(job.staged, settings);
                    AnimationUtility.SetAnimationEvents(job.staged, job.events);
                    string path = staging + "/" + Path.GetFileName(job.path);
                    AssetDatabase.CreateAsset(job.staged, path);
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                    job.staged = Load<AnimationClip>(path);
                    ValidateAsset(job, job.staged);
                    VerifyPlayback(job, source, preview, report);
                }
                CheckHashes(protectedFiles);
                Require(File.ReadAllBytes(ControllerPath).SequenceEqual(controllerBytes), "Controller changed during bake.");
                foreach (var job in jobs)
                    Require(File.ReadAllBytes(job.path).SequenceEqual(job.backup) && !EditorUtility.IsDirty(job.target),
                        job.path + ": edited during bake; aborting.");

                // All selected clips have passed before committing. Roll back on failure.
                committing = true;
                foreach (var job in jobs)
                {
                    var bindings = AnimationUtility.GetCurveBindings(job.staged);
                    var curves = bindings.Select(b => AnimationUtility.GetEditorCurve(job.staged, b)).ToArray();
                    job.target.ClearCurves();
                    job.target.legacy = false;
                    job.target.frameRate = Fps;
                    AnimationUtility.SetEditorCurves(job.target, bindings, curves);
                    AnimationUtility.SetAnimationClipSettings(job.target, AnimationUtility.GetAnimationClipSettings(job.staged));
                    AnimationUtility.SetAnimationEvents(job.target, job.events);
                    EditorUtility.SetDirty(job.target);
                    AssetDatabase.SaveAssetIfDirty(job.target);
                    AssetDatabase.ImportAsset(job.path, ImportAssetOptions.ForceSynchronousImport);
                    job.target = Load<AnimationClip>(job.path);
                    ValidateAsset(job, job.target);
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(job.target, out string guid, out long id);
                    Require(guid == job.guid && id == job.localId && job.state.motion == job.target,
                        job.path + ": GUID/fileID/Motion reference changed.");
                    Require(CurveSignature(job.target) == CurveSignature(job.staged), "Saved curves differ from verified staging clip.");
                }
                CheckHashes(protectedFiles);
                Require(File.ReadAllBytes(ControllerPath).SequenceEqual(controllerBytes), "Controller was modified.");
                report.AppendLine($"SUCCESS: {jobs.Count} clips committed. GUIDs, fileIDs, events and Motion references preserved. Timeline files and controller unchanged.");
                committing = false;
                Debug.Log($"[Existing Boss Timeline] SUCCESS: {jobs.Count}/{jobs.Count}. Report: " + run + "/report.txt");
            }
            catch (Exception ex)
            {
                if (committing)
                {
                    foreach (var job in jobs)
                    {
                        File.WriteAllBytes(job.path, job.backup);
                        AssetDatabase.ImportAsset(job.path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
                    }
                    report.AppendLine("All existing clips restored from this run's backups.");
                }
                report.AppendLine("FAILED (not generated): " + ex);
                Debug.LogError("[Existing Boss Timeline] FAILED. Report: " + run + "/report.txt\n" + ex);
                throw;
            }
            finally
            {
                if (preview.IsValid()) EditorSceneManager.ClosePreviewScene(preview);
                if (closeAuthoring) EditorSceneManager.ClosePreviewScene(authoring);
                if (staging != null) AssetDatabase.DeleteAsset(staging);
                File.WriteAllText(run + "/report.txt", report.ToString());
            }
        }

        static HumanPose[] Capture(Job job, Animator source, Scene scene, float[] times, StringBuilder report = null)
        {
            var animator = Clone(source, scene);
            var go = new GameObject("Existing Timeline evaluation only");
            SceneManager.MoveGameObjectToScene(go, scene);
            var director = go.AddComponent<PlayableDirector>();
            director.playOnAwake = false;
            director.timeUpdateMode = DirectorUpdateMode.Manual;
            director.extrapolationMode = DirectorWrapMode.Hold;
            director.playableAsset = job.timeline;
            foreach (var track in job.tracks) director.SetGenericBinding(track, animator);
            var contacts = GroundedMotion(job.timeline.name[8..]) ? new SoleSampler(animator) : null;
            try
            {
                director.RebuildGraph();
                using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
                var result = new HumanPose[times.Length];
                float minGap = float.PositiveInfinity, maxGap = float.NegativeInfinity;
                for (int i = 0; i < times.Length; i++)
                {
                    // Evaluate the actual end, not duration-epsilon, not the final clip's end.
                    // Fixed Duration is not rounded to frames; the final sample is exact.
                    director.time = i == times.Length - 1 ? job.duration : times[i];
                    director.Evaluate();
                    result[i] = Read(handler);
                    float weight = GroundWeight(job.timeline.name, times[i]);
                    if (contacts == null || weight <= 0f)
                        continue;

                    float gap = (contacts.GetHeight() - job.floorY) * animator.transform.lossyScale.y;
                    minGap = Mathf.Min(minGap, gap);
                    maxGap = Mathf.Max(maxGap, gap);
                    result[i].bodyPosition.y -= weight * gap / animator.humanScale;
                }

                if (contacts != null)
                    report?.AppendLine(FormattableString.Invariant(
                        $"  Source sole vs. floor (world units): [{minGap:F4}, {maxGap:F4}]. Correction translates only body Y; all muscles and body rotation are preserved."));
                return result;
            }
            finally
            {
                contacts?.Dispose();
                director.Stop();
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(animator.gameObject);
            }
        }

        static void VerifyPlayback(Job job, Animator source, Scene scene, StringBuilder report)
        {
            // An independent Timeline pass also checks halfway between the 60 FPS keys.
            var times = SampleTimes(job.duration, Fps * 2);
            var expected = Capture(job, source, scene, times);
            var animator = Clone(source, scene);
            var clip = Object.Instantiate(job.staged);
            // Compare the stored endpoint, not loop wrap to t=0. The exported loop flag
            // is checked separately and the unmodified seam is reported below.
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = false;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            var graph = PlayableGraph.Create("Verify existing boss Timeline");
            float muscle = 0, angle = 0, position = 0, soleError = 0;
            var contacts = GroundedMotion(job.timeline.name[8..]) ? new SoleSampler(animator) : null;
            try
            {
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, clip);
                playable.SetApplyFootIK(false);
                playable.SetApplyPlayableIK(false);
                var output = AnimationPlayableOutput.Create(graph, "Baked", animator);
                output.SetSourcePlayable(playable);
                graph.Play();
                using var handler = new HumanPoseHandler(animator.avatar, animator.transform);
                for (int i = 0; i < times.Length; i++)
                {
                    playable.SetTime(times[i]);
                    graph.Evaluate(0);
                    var actual = Read(handler);
                    muscle = Mathf.Max(muscle, MuscleDelta(actual, expected[i]));
                    angle = Mathf.Max(angle, Quaternion.Angle(actual.bodyRotation, expected[i].bodyRotation));
                    position = Mathf.Max(position, Vector3.Distance(actual.bodyPosition, expected[i].bodyPosition));
                    if (contacts != null && GroundWeight(job.timeline.name, times[i]) >= 0.9999f)
                        soleError = Mathf.Max(soleError, Mathf.Abs(contacts.GetHeight() - job.floorY) * animator.transform.lossyScale.y);
                }
            }
            finally
            {
                contacts?.Dispose();
                graph.Destroy();
                Object.DestroyImmediate(clip);
                Object.DestroyImmediate(animator.gameObject);
            }
            report.AppendLine(FormattableString.Invariant($"  Playback {times.Length} checks: max muscle={muscle:R}, body angle={angle:R} deg, body position={position:R}; humanMotion={job.staged.humanMotion}, length={job.staged.length:R}, loop={job.loop}, events={job.events.Length}"));
            report.AppendLine(FormattableString.Invariant($"  Unmodified first/last pose: muscle={MuscleDelta(job.expected[0], job.expected[^1]):R}, body angle={Quaternion.Angle(job.expected[0].bodyRotation, job.expected[^1].bodyRotation):R} deg"));
            if (contacts != null)
            {
                report.AppendLine(FormattableString.Invariant($"  Baked sole max floor error: {soleError:F4} world units."));
                Require(soleError <= 0.08f, job.timeline.name + ": baked soles do not meet floor.");
            }
            // Humanoid conversion may redistribute twist. Report actual errors; never
            // silently relax these bounds or alter the source pose to make them pass.
            Require(muscle <= .15f && angle <= 5f && position <= .05f,
                job.timeline.name + ": playback mismatch; no existing clips committed.");
        }

        static bool GroundedMotion(string name) =>
            name is "Beam" or "VerticalSlash" or "LandForward" or "LandBackward";

        static float GroundWeight(string timelineName, float time) => timelineName switch
        {
            "TL_Boss_Beam" => 1f,
            "TL_Boss_VerticalSlash" => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.05f, 1.25f, time)),
            "TL_Boss_LandForward" or "TL_Boss_LandBackward" =>
                Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.08f, 0.24f, time)),
            _ => 0f
        };

        // The sole of the skinned model is more reliable than the foot-bone pivot.
        sealed class SoleSampler : IDisposable
        {
            readonly Animator animator;
            readonly SkinnedMeshRenderer[] renderers;
            readonly Mesh mesh = new();
            readonly List<Vector3> vertices = new();

            public SoleSampler(Animator animator)
            {
                this.animator = animator;
                renderers = animator.GetComponentsInChildren<SkinnedMeshRenderer>();
                Require(renderers.Length > 0, "A skinned boss model is required to measure sole height.");
            }

            public float GetHeight()
            {
                float sole = float.PositiveInfinity;
                foreach (var renderer in renderers)
                {
                    // Compensate for the FBX renderer scale; the matrix below applies it once.
                    renderer.BakeMesh(mesh, useScale: true);
                    mesh.GetVertices(vertices);
                    Matrix4x4 toActor = animator.transform.worldToLocalMatrix *
                        renderer.transform.localToWorldMatrix;
                    foreach (var vertex in vertices)
                    {
                        float y = toActor.m10 * vertex.x + toActor.m11 * vertex.y +
                            toActor.m12 * vertex.z + toActor.m13;
                        if (y < sole)
                            sole = y;
                    }
                }
                Require(float.IsFinite(sole), "Cannot measure the boss's sole height.");
                return sole;
            }

            public void Dispose() => Object.DestroyImmediate(mesh);
        }

        static void ValidateAsset(Job job, AnimationClip clip)
        {
            Require(clip.humanMotion && !clip.legacy && clip.frameRate == Fps &&
                Mathf.Abs(clip.length - (float)job.duration) < .00001f &&
                AnimationUtility.GetAnimationClipSettings(clip).loopTime == job.loop,
                job.path + ": invalid humanMotion, duration, FPS or loop flag.");
            var bindings = AnimationUtility.GetCurveBindings(clip);
            Require(bindings.Length == HumanTrait.MuscleCount + 7, "Unexpected curve count.");
            foreach (var binding in bindings)
                foreach (var key in AnimationUtility.GetEditorCurve(clip, binding).keys)
                    Require(float.IsFinite(key.time) && float.IsFinite(key.value) &&
                        float.IsFinite(key.inTangent) && float.IsFinite(key.outTangent), "Non-finite curve key.");
            var events = AnimationUtility.GetAnimationEvents(clip);
            Require(events.Length == job.events.Length && events.Zip(job.events, SameEvent).All(v => v),
                "Animation events changed.");
        }

        static bool SameEvent(AnimationEvent a, AnimationEvent b) => a.time == b.time &&
            a.functionName == b.functionName && a.stringParameter == b.stringParameter &&
            a.floatParameter == b.floatParameter && a.intParameter == b.intParameter &&
            a.objectReferenceParameter == b.objectReferenceParameter && a.messageOptions == b.messageOptions;

        static HumanPose Read(HumanPoseHandler handler)
        {
            var pose = new HumanPose();
            handler.GetHumanPose(ref pose);
            var p = pose.bodyPosition; var q = pose.bodyRotation;
            Require(pose.muscles != null && pose.muscles.Length == HumanTrait.MuscleCount &&
                pose.muscles.All(float.IsFinite) && float.IsFinite(p.x) && float.IsFinite(p.y) &&
                float.IsFinite(p.z) && float.IsFinite(q.x) && float.IsFinite(q.y) &&
                float.IsFinite(q.z) && float.IsFinite(q.w) && Mathf.Abs(Quaternion.Dot(q, q) - 1) < .01f,
                "Invalid HumanPose.");
            return pose;
        }

        static Animator Clone(Animator source, Scene scene)
        {
            var go = Object.Instantiate(source.gameObject);
            SceneManager.MoveGameObjectToScene(go, scene);
            go.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            go.transform.localScale = source.transform.lossyScale;
            var animator = go.GetComponent<Animator>();
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.fireEvents = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.enabled = true;
            return animator;
        }

        static Animator Binding(PlayableDirector director, TrackAsset track)
        {
            var value = director.GetGenericBinding(track);
            var animator = value as Animator ?? (value as GameObject)?.GetComponent<Animator>();
            Require(animator != null, "Missing authoring scene binding for " + track.name);
            return animator;
        }

        static float[] SampleTimes(double duration, int fps)
        {
            var times = new List<float>();
            for (int frame = 0; frame / (double)fps < duration - 1e-8; frame++)
                times.Add(frame / (float)fps);
            times.Add((float)duration);
            return times.ToArray();
        }

        static void Describe(Job job, StringBuilder report)
        {
            var clips = job.tracks.SelectMany(t => Descendants(t)).OfType<AnimationTrack>()
                .SelectMany(t => t.GetClips()).ToArray();
            report.AppendLine(FormattableString.Invariant($"\n{job.timeline.name}: durationMode={job.timeline.durationMode}, fixed={job.timeline.fixedDuration:R}, evaluatedLength={job.duration:R}, lastClipEnd={(clips.Length == 0 ? 0 : clips.Max(c => c.end)):R}"));
            report.AppendLine("  Source SHA256=" + Hash(AssetDatabase.GetAssetPath(job.timeline)) + "; GUID=" + job.guid);
            foreach (var track in job.tracks)
            {
                report.AppendLine($"  Track {track.name}: offsets={track.trackOffset}, position={track.position}, euler={track.eulerAngles}");
                foreach (var clip in track.GetClips())
                    report.AppendLine(FormattableString.Invariant($"    {clip.displayName}: start={clip.start:R}, end={clip.end:R}, clipIn={clip.clipIn:R}, scale={clip.timeScale:R}, blendIn={clip.blendInDuration:R}, blendOut={clip.blendOutDuration:R}"));
            }
        }

        static string CurveSignature(AnimationClip clip)
        {
            var text = new StringBuilder();
            foreach (var binding in AnimationUtility.GetCurveBindings(clip).OrderBy(b => b.propertyName))
            {
                text.Append(binding.path).Append(binding.type).Append(binding.propertyName);
                foreach (var k in AnimationUtility.GetEditorCurve(clip, binding).keys)
                    text.Append(FormattableString.Invariant($"|{k.time:R},{k.value:R},{k.inTangent:R},{k.outTangent:R}"));
            }
            return text.ToString();
        }
        static float MuscleDelta(HumanPose a, HumanPose b) => a.muscles.Zip(b.muscles, (x, y) => Mathf.Abs(x - y)).Max();
        static IEnumerable<TrackAsset> Descendants(TrackAsset track)
        {
            yield return track;
            foreach (var child in track.GetChildTracks().SelectMany(Descendants)) yield return child;
        }
        static IEnumerable<AnimatorState> States(AnimatorStateMachine machine) =>
            machine.states.Select(s => s.state).Concat(machine.stateMachines.SelectMany(s => States(s.stateMachine)));
        static string Hash(string path)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path)));
        }
        static void CheckHashes(Dictionary<string, string> before)
        {
            foreach (var pair in before) Require(Hash(pair.Key) == pair.Value, "Protected asset changed: " + pair.Key);
        }
        static T Load<T>(string path) where T : Object => AssetDatabase.LoadAssetAtPath<T>(path)
            ?? throw new InvalidOperationException("Missing " + path);
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
