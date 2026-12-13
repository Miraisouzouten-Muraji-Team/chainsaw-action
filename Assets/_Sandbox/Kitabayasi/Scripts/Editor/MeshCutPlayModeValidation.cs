#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Unity.Profiling;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

internal static class MeshCutPlayModeValidation
{
    private const string Menu = "Tools/Enemy/Mesh Cut Validation/Play Mode Death Comparison";
    private const string Request = "Kitabayasi.MeshCutPlayModeValidation";
    private const int ImpactFrames = 5;
    private static readonly string[] Enemies = { "ChargeEnemy", "SandBag", "OldDroneEnemy", "NewDroneEnemy" };
    private static readonly string[] CutMarkers =
    {
        "BakeMesh", "BVH Refit", "BVH Refit Wait", "Candidate Range", "Cap", "CDT Run", "CDT Wait",
        "Connected Components", "MeshData Write", "MeshData Apply", "Legacy Mesh Upload", "Emission Data", "Geometry", "Activate Pieces"
    };

    private static IEnumerator validation;
    private static PlayerLoopSystem originalLoop;
    private static bool changedLoop;

    [MenuItem(Menu, true)]
    private static bool CanRun() => !EditorApplication.isPlayingOrWillChangePlaymode;

    [MenuItem(Menu)]
    private static void Run()
    {
        SessionState.SetBool(Request, true);
        EditorApplication.EnterPlaymode();
    }

    [InitializeOnLoadMethod]
    private static void Register() => EditorApplication.playModeStateChanged += OnPlayModeChanged;

    private static void OnPlayModeChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(Request, false))
        {
            SessionState.EraseBool(Request);
            validation = Validate();
            originalLoop = PlayerLoop.GetCurrentPlayerLoop();
            var validationLoop = originalLoop;
            validationLoop.subSystemList = (PlayerLoopSystem[])originalLoop.subSystemList.Clone();
            for (int i = 0; i < validationLoop.subSystemList.Length; i++)
            {
                ref var stage = ref validationLoop.subSystemList[i];
                if (stage.type != typeof(UnityEngine.PlayerLoop.PostLateUpdate)) continue;
                var systems = new List<PlayerLoopSystem>(stage.subSystemList);
                systems.Insert(0, new PlayerLoopSystem { type = typeof(MeshCutPlayModeValidation), updateDelegate = Advance });
                stage.subSystemList = systems.ToArray();
                PlayerLoop.SetPlayerLoop(validationLoop);
                changedLoop = true;
                break;
            }
        }
        if (state == PlayModeStateChange.ExitingPlayMode)
            Stop();
    }

    private static void Advance()
    {
        try
        {
            if (validation.MoveNext()) return;
        }
        catch (Exception exception) { Debug.LogException(exception); }
        Stop();
        EditorApplication.ExitPlaymode();
    }

    private static void Stop()
    {
        if (changedLoop)
        {
            PlayerLoop.SetPlayerLoop(originalLoop);
            changedLoop = false;
        }
        (validation as IDisposable)?.Dispose();
        validation = null;
    }

    private static IEnumerator Validate()
    {
        // Play Modeだけの検証シーンを使い、既存シーンのカメラ・AI・演出を計測から外す。
        var original = SceneManager.GetActiveScene();
        foreach (var root in original.GetRootGameObjects()) root.SetActive(false);
        var scene = SceneManager.CreateScene("Mesh Cut Death Validation");
        SceneManager.SetActiveScene(scene);
        var camera = new GameObject("Validation Camera").AddComponent<Camera>();
        camera.transform.position = new Vector3(0, 2, -16);
        camera.orthographic = true;
        camera.orthographicSize = 7;
        camera.gameObject.tag = "MainCamera";
        camera.gameObject.AddComponent<AudioListener>();
        var player = new GameObject("Validation Trajectory Reference");
        player.tag = "Player";
        var floor = new GameObject("Validation Floor").AddComponent<BoxCollider>();
        floor.transform.position = new Vector3(0, -0.5f, 0);
        floor.size = new Vector3(40, 1, 10);
        var canvasObject = new GameObject("Validation Health Bars", typeof(RectTransform), typeof(Canvas));
        canvasObject.SetActive(false);
        canvasObject.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var canvas = canvasObject.AddComponent<EnemyHealthBarCanvas>();
        Set(canvas, "worldCamera", camera);
        Set(canvas, "healthBarPrefab", AssetDatabase.LoadAssetAtPath<GameObject>(
            "Assets/_Sandbox/Kitabayasi/Prefabs/EnemyHealth/EnemyHealthBar.prefab").GetComponent<EnemyHealthBar>());
        canvasObject.SetActive(true);

        using var main = ProfilerRecorder.StartNew(ProfilerCategory.Internal, "Main Thread");
        using var gc = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
        var markers = new Recorder[CutMarkers.Length];
        bool wasProfiling = Profiler.enabled;
        Profiler.enabled = true;
        int failures = 0;
        try
        {
            foreach (string enemy in Enemies)
            for (int scenario = 0; scenario < 7; scenario++)
            {
                bool impact = scenario == 5;
                bool fallback = scenario == 6;
                var victims = new[] { new Victim(enemy, Vector3.up, player.transform, camera, impact, fallback) };
                IEnumerator sample = Measure(victims, canvas, main, gc, markers, scenario, impact, fallback,
                    check => { if (!check) failures++; });
                using (sample as IDisposable)
                    while (sample.MoveNext()) yield return null;
            }
            for (int round = 0; round < 12; round++)
            {
                bool impact = round >= 6;
                var victims = new Victim[Enemies.Length];
                for (int i = 0; i < victims.Length; i++)
                    victims[i] = new Victim(Enemies[i], new Vector3((i - 1.5f) * 5f, 1, 0), player.transform, camera, impact, false);
                IEnumerator sample = Measure(victims, canvas, main, gc, markers, round, impact, false,
                    check => { if (!check) failures++; });
                using (sample as IDisposable)
                    while (sample.MoveNext()) yield return null;
            }
            // 5体を5コマに重ね、1コマ1件の先行処理に収まらない場合と同じスキンモデルの並行更新を検証する。
            var deadlineVictims = new Victim[Enemies.Length + 1];
            for (int i = 0; i < deadlineVictims.Length; i++)
                deadlineVictims[i] = new Victim(i == 0 ? Enemies[0] : Enemies[i - 1],
                    new Vector3((i - 2) * 5f, 1, 0), player.transform, camera, impact: true, fallback: false);
            IEnumerator deadlineSample = Measure(deadlineVictims, canvas, main, gc, markers, 12, impact: true,
                fallback: false, check => { if (!check) failures++; });
            using (deadlineSample as IDisposable)
                while (deadlineSample.MoveNext()) yield return null;
            Debug.Log($"[MeshCutPlayMode] Finished. Failures={failures}");
        }
        finally
        {
            foreach (var marker in markers) if (marker != null) marker.enabled = false;
            Profiler.enabled = wasProfiling;
            if (scene.IsValid() && scene.isLoaded) SceneManager.UnloadSceneAsync(scene);
        }
    }

    private static IEnumerator Measure(Victim[] victims, EnemyHealthBarCanvas canvas, ProfilerRecorder main,
        ProfilerRecorder gc, Recorder[] markers, int iteration, bool impact, bool fallback, Action<bool> record)
    {
        var stageNanoseconds = new long[markers.Length];
        var labels = new string[victims.Length];
        var results = new string[victims.Length];
        try
        {
            yield return null;
            foreach (var victim in victims) victim.PrepareTrajectory();
            Physics.SyncTransforms();
            yield return null;

            int firstFrame = Time.frameCount;
            for (int i = 0; i < markers.Length; i++)
            {
                if (markers[i] == null)
                {
                    var stage = Recorder.Get("Enemy Mesh Cut." + CutMarkers[i]);
                    if (!stage.isValid) continue;
                    markers[i] = stage;
                    stage.FilterToCurrentThread();
                }
                markers[i].enabled = true;
            }
            int initialHealthBarEffects = canvas.GetComponentsInChildren<EnemyHealthBarSplitEffect>().Length;
            long beforeGc = gc.Valid ? gc.CurrentValue : -1;
            long start = Stopwatch.GetTimestamp();
            foreach (var victim in victims) victim.Kill();
            double hitMs = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
            long hitGc = beforeGc >= 0 ? gc.CurrentValue - beforeGc : -1;
            if (impact)
                foreach (var victim in victims) victim.CaptureImpactAnimatorSpeeds();
            bool timing = true;
            int lastCutFrame = -1;
            double peakFrame = 0;
            double peakMain = 0;
            long peakGc = 0;
            for (int i = 0; i <= (impact ? ImpactFrames + 1 : 1); i++)
            {
                bool shouldHold = impact && Time.frameCount - firstFrame < ImpactFrames;
                for (int j = 0; j < victims.Length; j++)
                {
                    var victim = victims[j];
                    if (shouldHold)
                        timing &= victim.Renderer.enabled && !victim.HasPieces(fallback) && victim.PoseIsFrozen();
                    else if (victim.HasPieces(fallback) && victim.CutFrame < 0)
                        victim.CutFrame = Time.frameCount - firstFrame;
                }
                if (shouldHold)
                    timing &= canvas.GetComponentsInChildren<EnemyHealthBarSplitEffect>().Length == initialHealthBarEffects;
                if (i > 0)
                {
                    peakFrame = Math.Max(peakFrame, Time.unscaledDeltaTime * 1000d);
                    if (main.Valid) peakMain = Math.Max(peakMain, main.LastValue / 1e6);
                    if (gc.Valid) peakGc = Math.Max(peakGc, gc.LastValue);
                }
                for (int marker = 0; marker < markers.Length; marker++)
                {
                    if (markers[marker] != null && i > 0)
                        stageNanoseconds[marker] += markers[marker].elapsedNanoseconds;
                }
                yield return null;
            }

            int expectedBars = fallback ? 0 : victims.Length;
            int healthBars = canvas.GetComponentsInChildren<EnemyHealthBarSplitEffect>().Length - initialHealthBarEffects;
            float fixedTime = Time.fixedTime;
            for (int i = 0; i < 6 && Time.fixedTime == fixedTime; i++) yield return null;
            bool valid = timing && healthBars == expectedBars;
            for (int i = 0; i < victims.Length; i++)
            {
                labels[i] = victims[i].Name;
                bool piecesValid = victims[i].ValidatePieces(fallback, impact, out results[i]);
                lastCutFrame = Math.Max(lastCutFrame, victims[i].CutFrame);
                valid &= piecesValid;
            }
            var stages = new List<string>();
            for (int i = 0; i < markers.Length; i++)
                if (stageNanoseconds[i] != 0)
                    stages.Add(FormattableString.Invariant($"{CutMarkers[i]}={stageNanoseconds[i] / 1e6:F3}"));
            Debug.Log(FormattableString.Invariant($"[MeshCutPlayMode] Enemies={string.Join("+", labels)}, Iteration={iteration}, Impact={impact}, Fallback={fallback}, Valid={valid}, Timing={timing}, CutFrame={lastCutFrame}, HealthBars={healthBars}, HitMs={hitMs:F3}, HitGcBytes={hitGc}, PeakFrameMs={peakFrame:F3}, PeakMainMs={peakMain:F3}, PeakFrameGcBytes={peakGc}, {string.Join("; ", results)}, StagesMs=[{string.Join(", ", stages)}]"));
            record(valid);
        }
        finally
        {
            foreach (var victim in victims) victim.Dispose();
            foreach (var marker in markers) if (marker != null) marker.enabled = false;
            foreach (var effect in canvas.GetComponentsInChildren<EnemyHealthBarSplitEffect>())
                Object.Destroy(effect.gameObject);
        }
        yield return null;
    }

    private sealed class Victim : IDisposable
    {
        private readonly GameObject instance;
        private readonly GameObject impactArea;
        private readonly GameObject impactDisplay;
        private readonly EnemyMeshCutter cutter;
        private readonly EnemyDiggingMeshDeathEffect digging;
        private readonly EnemyAttackHitReceiver receiver;
        private readonly EnemyHealth health;
        private readonly StandardEnemyDeathStrategy strategy;
        private readonly Transform player;
        private readonly ChainsawAttackTrajectoryProfile profile;
        private readonly List<Transform> pieces = new();
        private readonly SkinnedMeshRenderer skin;
        private readonly bool sourceHasTangents;
        private Vector3 positionAtHit;
        private Quaternion rotationAtHit;
        private float[] animatorSpeeds;
        private Animator[] animators;
        private int deaths;
        internal string Name { get; }
        internal Renderer Renderer { get; }
        internal int CutFrame { get; set; } = -1;

        internal Victim(string name, Vector3 position, Transform player, Camera camera, bool impact, bool fallback)
        {
            Name = name;
            this.player = player;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/_Sandbox/Kitabayasi/Prefabs/Enemy/{name}.prefab");
            instance = Object.Instantiate(prefab, position, prefab.transform.rotation);
            cutter = instance.GetComponent<EnemyMeshCutter>();
            digging = instance.GetComponent<EnemyDiggingMeshDeathEffect>();
            receiver = instance.GetComponent<EnemyAttackHitReceiver>();
            health = instance.GetComponent<EnemyHealth>();
            health.Died += () => deaths++;
            strategy = Get<StandardEnemyDeathStrategy>(instance.GetComponent<EnemyStateMachine>(), "deathStrategy");
            var original = Get<ChainsawAttackTrajectoryProfile[]>(strategy, "chainsawAttackTrajectoryProfiles")[0];
            profile = Object.Instantiate(original);
            Set(strategy, "chainsawAttackTrajectoryProfiles", new[] { profile });
            skin = Get<SkinnedMeshRenderer>(cutter, "targetSkinnedMeshRenderer");
            var filter = Get<MeshFilter>(cutter, "targetMeshFilter");
            Renderer = skin != null ? skin : filter.GetComponent<MeshRenderer>();
            sourceHasTangents = (skin != null ? skin.sharedMesh : filter.sharedMesh).HasVertexAttribute(VertexAttribute.Tangent);
            if (fallback) Set(cutter, "cutRangeMaximumNormalized", 0f);
            if (!impact) return;
            impactDisplay = new GameObject("Validation Impact Display");
            var display = impactDisplay.AddComponent<LastEnemyImpactDisplay>();
            Set(display, "gameplayCamera", camera);
            Set(display, "player", player);
            Set(display, "sequence", new[] { new LastEnemyImpactDisplay.Step
                { kind = LastEnemyImpactDisplay.FrameKind.Black, frames = ImpactFrames } });
            impactArea = new GameObject("Validation Impact Area");
            impactArea.SetActive(false);
            impactArea.transform.position = position;
            var box = impactArea.AddComponent<BoxCollider>();
            box.size = new Vector3(4, 8, 4);
            box.isTrigger = true;
            var area = impactArea.AddComponent<LastEnemyImpactArea>();
            Set(area, "area", box);
            Set(area, "display", display);
            impactArea.SetActive(true);
        }

        internal void PrepareTrajectory()
        {
            Set(receiver, "playerTransform", player);
            animators = instance.GetComponentsInChildren<Animator>(true);
            animatorSpeeds = new float[animators.Length];
            for (int i = 0; i < animators.Length; i++)
            {
                var animator = animators[i];
                animatorSpeeds[i] = animator.speed;
                if (animator.isActiveAndEnabled)
                {
                    animator.Rebind();
                    animator.Update(0f);
                }
                animator.speed = 0;
            }
            var bake = skin != null ? new Mesh() : null;
            try
            {
                Matrix4x4 meshToWorld = Renderer.transform.localToWorldMatrix;
                Mesh mesh = skin == null ? Renderer.GetComponent<MeshFilter>().sharedMesh : bake;
                if (skin != null)
                {
                    skin.BakeMesh(bake, false);
                    meshToWorld = Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one);
                }
                Matrix4x4 meshToRange = cutter.transform.worldToLocalMatrix * meshToWorld;
                var vertices = mesh.vertices;
                var bounds = new Bounds(meshToRange.MultiplyPoint3x4(vertices[0]), Vector3.zero);
                foreach (var vertex in vertices) bounds.Encapsulate(meshToRange.MultiplyPoint3x4(vertex));
                Matrix4x4 rangeToPlayer = player.worldToLocalMatrix * cutter.transform.localToWorldMatrix;
                int axis = (int)Get<MeshCutRangeAxis>(cutter, "cutRangeAxis");
                int bladeAxis = (axis + 1) % 3, travelAxis = (axis + 2) % 3;
                Vector3 root = bounds.min;
                float fraction = (Get<float>(cutter, "cutRangeMinimumNormalized") +
                    Get<float>(cutter, "cutRangeMaximumNormalized")) * 0.5f;
                root[axis] = Mathf.Lerp(bounds.min[axis], bounds.max[axis], fraction);
                Vector3 tip = root;
                tip[bladeAxis] = bounds.max[bladeAxis];
                var first = new ChainsawBladeTrajectorySample(rangeToPlayer.MultiplyPoint3x4(tip),
                    rangeToPlayer.MultiplyPoint3x4(root), 0);
                root[travelAxis] = tip[travelAxis] = bounds.max[travelAxis];
                var second = new ChainsawBladeTrajectorySample(rangeToPlayer.MultiplyPoint3x4(tip),
                    rangeToPlayer.MultiplyPoint3x4(root), 1);
                profile.SetBakedData(profile.AttackData, null, player.name, player.name, "", "", "",
                    Vector3.one, Vector3.one, new[] { first, second });
            }
            finally { if (bake != null) Object.Destroy(bake); }
        }

        internal void Kill()
        {
            for (int i = 0; i < animators.Length; i++) animators[i].speed = animatorSpeeds[i];
            positionAtHit = instance.transform.position;
            rotationAtHit = instance.transform.rotation;
            receiver.ReceiveAttackHit(new PlayerAttackHitData(profile.AttackData, int.MaxValue, new Vector2(8, 3)));
        }

        internal void CaptureImpactAnimatorSpeeds()
        {
            var hold = instance.GetComponent("EnemyDeathImpactHold");
            if (hold == null) return;
            var speeds = Get<(Animator animator, float speed)[]>(hold, "animatorSpeeds");
            for (int i = 0; i < speeds.Length; i++) animatorSpeeds[i] = speeds[i].speed;
        }

        internal bool PoseIsFrozen()
        {
            if (instance.transform.position != positionAtHit || instance.transform.rotation != rotationAtHit) return false;
            foreach (var animator in animators) if (animator.speed != 0) return false;
            return true;
        }

        internal bool HasPieces(bool fallback) => fallback ? digging.TryGetPieceTransforms(pieces) : cutter.TryGetCutPieceTransforms(pieces);

        internal bool ValidatePieces(bool fallback, bool impact, out string result)
        {
            bool gotPieces = HasPieces(fallback);
            bool geometry = gotPieces && pieces.Count >= 2;
            bool physics = gotPieces;
            bool launched = false;
            int caps = 0, emission = 0;
            var properties = new MaterialPropertyBlock();
            foreach (var piece in pieces)
            {
                var mesh = piece.GetComponent<MeshFilter>().sharedMesh;
                var pieceRenderer = piece.GetComponent<MeshRenderer>();
                geometry &= mesh.vertexCount > 0 && mesh.HasVertexAttribute(VertexAttribute.Normal) &&
                    mesh.HasVertexAttribute(VertexAttribute.TexCoord0) && pieceRenderer.enabled &&
                    pieceRenderer.sharedMaterials.Length == mesh.subMeshCount && mesh.bounds.size.sqrMagnitude > 0;
                if (!fallback && sourceHasTangents)
                    geometry &= mesh.GetVertexAttributeDimension(VertexAttribute.Tangent) == 4;
                int capSlot = mesh.subMeshCount - 1;
                if (mesh.GetIndexCount(capSlot) > 0) caps++;
                pieceRenderer.GetPropertyBlock(properties, capSlot);
                if (properties.GetTexture("_CutBoundaryData") != null && mesh.HasVertexAttribute(VertexAttribute.TexCoord1)) emission++;
                var body = piece.GetComponent<Rigidbody>();
                physics &= body != null && !body.isKinematic && body.detectCollisions &&
                    (body.constraints & RigidbodyConstraints.FreezePositionZ) != 0;
                launched |= body != null && (Mathf.Abs(body.linearVelocity.x) > .01f || body.angularVelocity.sqrMagnitude > .0001f);
            }
            bool restored = true;
            for (int i = 0; i < animators.Length; i++) restored &= animators[i].speed == animatorSpeeds[i];
            bool valid = deaths == 1 && !Renderer.enabled && geometry && physics && launched && CutFrame == (impact ? ImpactFrames : 0) &&
                (fallback ? pieces.Count == 8 : caps >= 2 && emission >= 2) && (!impact || restored);
            result = $"{Name}[Pieces={pieces.Count}, Caps={caps}, Emission={emission}, Physics={physics}, Launched={launched}, Died={deaths}, Restored={restored}, AppliedFrame={CutFrame}]";
            return valid;
        }

        public void Dispose()
        {
            if (instance != null) Object.Destroy(instance);
            if (impactArea != null) Object.Destroy(impactArea);
            if (impactDisplay != null) Object.Destroy(impactDisplay);
            if (profile != null) Object.Destroy(profile);
        }
    }

    private static FieldInfo Field(object instance, string name) =>
        instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

    private static void Set(object instance, string name, object value) => Field(instance, name).SetValue(instance, value);
    private static T Get<T>(object instance, string name) => (T)Field(instance, name).GetValue(instance);
}
#endif
