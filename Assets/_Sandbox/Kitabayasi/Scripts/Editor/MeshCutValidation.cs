#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using Unity.Jobs;
using Unity.Profiling;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

internal static class MeshCutValidation
{
    private const string ChargeEnemyPath = "Assets/_Sandbox/Kitabayasi/Prefabs/Enemy/ChargeEnemy.prefab";
    private static readonly float[] PlaneHeights = { .4f, .55f, .7f, .45f, .5f, .65f };
    private static readonly MethodInfo Split = typeof(MeshPlaneSplitter).GetMethod(
        "TrySplitConnectedPieces", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly MethodInfo ExportPreparedSource = typeof(ChainsawMeshCutProcessor).GetMethod(
        "ExportPreparedSource", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly MethodInfo PrepareSource = typeof(ChainsawMeshCutProcessor).GetMethod(
        "PrepareSourceMesh", BindingFlags.Static | BindingFlags.NonPublic);
    private const string ChargeConnectivityPath =
        "Assets/_Sandbox/Kitabayasi/Prefabs/Enemy/ChargeEnemy/ChargeEnemyConnectivity.bytes";

    [MenuItem("Tools/Enemy/Mesh Cut Validation/Bake Selected Enemy Prepared Source")]
    private static void BakeSelectedPreparedSource()
    {
        string path = AssetDatabase.GetAssetPath(Selection.activeObject);
        if (string.IsNullOrEmpty(path) || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("ProjectでEnemy Prefabを選択してください。");
        BakePrefabPreparedSource(path);
    }

    [MenuItem("Tools/Enemy/Mesh Cut Validation/Bake Prepared Sources for Enemy Prefabs")]
    private static void BakeAllPreparedSources()
    {
        foreach (string name in new[] { "ChargeEnemy", "SandBag", "OldDroneEnemy", "NewDroneEnemy" })
            BakePrefabPreparedSource($"Assets/_Sandbox/Kitabayasi/Prefabs/Enemy/{name}.prefab");
    }

    private static void BakePrefabPreparedSource(string prefabPath)
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Play Modeを終了してから事前計算してください。");
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
        var component = prefab != null ? prefab.GetComponent<EnemyMeshCutter>() : null;
        if (component == null)
            throw new InvalidOperationException($"EnemyMeshCutterが見つかりません。{prefabPath}");

        using var cutter = new SerializedObject(component);
        var renderer = (SkinnedMeshRenderer)cutter.FindProperty("targetSkinnedMeshRenderer").objectReferenceValue;
        var filter = (MeshFilter)cutter.FindProperty("targetMeshFilter").objectReferenceValue;
        Mesh mesh = renderer != null ? renderer.sharedMesh : filter != null ? filter.sharedMesh : null;
        if (mesh == null || !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh, out string guid, out long fileId))
            throw new InvalidOperationException($"切断元のMeshアセットが見つかりません。{prefabPath}");

        var bytes = (byte[])ExportPreparedSource.Invoke(null, new object[] { mesh, renderer != null });
        if (bytes == null)
            throw new InvalidOperationException($"事前計算データを生成できません。Mesh={mesh.name}");

        const string enemyFolder = "Assets/_Sandbox/Kitabayasi/Prefabs/Enemy";
        const string outputFolder = enemyFolder + "/PreparedSources";
        string path;
        var charge = AssetDatabase.LoadAssetAtPath<GameObject>(ChargeEnemyPath);
        using var chargeCutter = new SerializedObject(charge.GetComponent<EnemyMeshCutter>());
        var chargeRenderer = (SkinnedMeshRenderer)chargeCutter.FindProperty("targetSkinnedMeshRenderer").objectReferenceValue;
        if (renderer != null && mesh == chargeRenderer.sharedMesh)
        {
            // 旧バージョンのアセットを同じGUIDのまま更新する。
            path = ChargeConnectivityPath;
        }
        else
        {
            if (!AssetDatabase.IsValidFolder(outputFolder))
                AssetDatabase.CreateFolder(enemyFolder, "PreparedSources");
            string geometry = renderer != null ? "Skinned" : "Fixed";
            path = $"{outputFolder}/{guid}_{fileId}_{geometry}.bytes";
        }

        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
        {
            File.WriteAllBytes(path, bytes);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }
        var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        if (asset == null)
            throw new InvalidOperationException($"事前計算アセットをインポートできません。{path}");
        cutter.FindProperty("preparedSourceMesh").objectReferenceValue = mesh;
        cutter.FindProperty("preparedSourceAsset").objectReferenceValue = asset;
        if (cutter.ApplyModifiedPropertiesWithoutUndo())
            PrefabUtility.SavePrefabAsset(prefab);
        Debug.Log($"[MeshCutValidation] Prepared source {mesh.name}, vertices={mesh.vertexCount}, bytes={bytes.Length}, asset={path}", prefab);
    }

    [MenuItem("Tools/Enemy/Mesh Cut Validation/Normal Cut Optimization Comparison")]
    private static void ValidateNormalOptimizations()
    {
        using var allocationsRecorder = new ProfilerRecorder(ProfilerCategory.Memory, "GC.Alloc", 1,
            ProfilerRecorderOptions.WrapAroundWhenCapacityReached | ProfilerRecorderOptions.SumAllSamplesInFrame |
            ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
        using var allocationBytes = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
        allocationsRecorder.Start();
        long bytesBeforeProbe = allocationBytes.CurrentValue;
        byte[] allocationProbe = new byte[4096];
        long bytesAfterProbe = allocationBytes.CurrentValue;
        GC.KeepAlive(allocationProbe);
        allocationsRecorder.Stop();
        bool canMeasureBytes = bytesAfterProbe - bytesBeforeProbe >= allocationProbe.Length;
        Debug.Log($"[MeshCutProfiler] GC allocation counter usable={canMeasureBytes}, ProbeDelta={bytesAfterProbe - bytesBeforeProbe}, GcMarkerSample={allocationsRecorder.LastValue}");
        ValidateSharedComponentOutput();
        ValidateSyntheticOptimizations();
        var scene = EditorSceneManager.NewPreviewScene();
        var bake = new Mesh();
        try
        {
            int regressions = 0;
            foreach (string name in new[] { "ChargeEnemy", "SandBag", "OldDroneEnemy", "NewDroneEnemy", "TurretEnemy" })
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/_Sandbox/Kitabayasi/Prefabs/Enemy/{name}.prefab");
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                using var cutter = new SerializedObject(instance.GetComponent<EnemyMeshCutter>());
                var renderer = (SkinnedMeshRenderer)cutter.FindProperty("targetSkinnedMeshRenderer").objectReferenceValue;
                var filter = (MeshFilter)cutter.FindProperty("targetMeshFilter").objectReferenceValue;
                var asset = (TextAsset)cutter.FindProperty("preparedSourceAsset").objectReferenceValue;
                var rangeAxis = (MeshCutRangeAxis)cutter.FindProperty("cutRangeAxis").enumValueIndex;
                float rangeMin = cutter.FindProperty("cutRangeMinimumNormalized").floatValue;
                float rangeMax = cutter.FindProperty("cutRangeMaximumNormalized").floatValue;
                float uvScale = cutter.FindProperty("cutSurfaceUvScale").floatValue;
                int directionSamples = cutter.FindProperty("cutDirectionSampleCount").intValue;
                bool singlePiece = cutter.FindProperty("keepCutSidesAsSinglePieces").boolValue;
                Mesh original = renderer != null ? renderer.sharedMesh : filter.sharedMesh;
                if (original != cutter.FindProperty("preparedSourceMesh").objectReferenceValue) asset = null;
                Debug.Log($"[MeshCutModel] Enemy={name}, Mesh={original.name}, Path={AssetDatabase.GetAssetPath(original)}, Skinned={renderer != null}, Readable={original.isReadable}, Vertices={original.vertexCount}, BlendShapes={original.blendShapeCount}, Asset={asset != null}");
                object[] prepareArguments = PrepareSource.GetParameters().Length == 7
                    ? new object[] { original, renderer, scene, true, true, asset, null }
                    : new object[] { original, renderer, scene, true, true, asset };
                PrepareSource.Invoke(null, prepareArguments);
                PrepareSource.Invoke(null, prepareArguments);
                Mesh source = renderer != null ? bake : original;
                var animator = renderer != null ? renderer.GetComponentInParent<Animator>() : null;
                var clips = animator != null && animator.runtimeAnimatorController != null
                    ? animator.runtimeAnimatorController.animationClips : Array.Empty<AnimationClip>();
                var processors = Enumerable.Range(0, 4).Select(_ => new ChainsawMeshCutProcessor()).ToArray();
                var times = processors.Select(_ => new List<double>()).ToArray();
                var allocations = processors.Select(_ => new List<long>()).ToArray();
                var first = new double[4];
                var firstAllocations = new long[4];
                var allocationCounts = processors.Select(_ => new List<long>()).ToArray();
                var successes = new int[4];
                var outputSignatures = new ulong[4];
                int cases = 0, fastResultDifferences = 0, cacheSuccessRegressions = 0;
                var roots = new Vector3[2];
                var tips = new Vector3[2];
                for (int clipIndex = 0; clipIndex < Math.Max(clips.Length, 1); clipIndex++)
                for (int pose = 0; pose < (clips.Length == 0 ? 6 : 4); pose++)
                {
                    if (clips.Length > 0)
                        clips[clipIndex].SampleAnimation(animator.gameObject, clips[clipIndex].length * pose / 4f);
                    if (renderer != null)
                    {
                        renderer.BakeMesh(bake, false);
                        bake.RecalculateBounds();
                    }
                    Matrix4x4 meshToWorld = renderer == null ? filter.transform.localToWorldMatrix :
                        Matrix4x4.TRS(renderer.transform.position, renderer.transform.rotation, Vector3.one);
                    Matrix4x4 sourceToRange = instance.transform.worldToLocalMatrix * meshToWorld;
                    Matrix4x4 rangeToSource = sourceToRange.inverse;
                    var vertices = source.vertices;
                    var bounds = new Bounds(sourceToRange.MultiplyPoint3x4(vertices[0]), Vector3.zero);
                    foreach (var vertex in vertices) bounds.Encapsulate(sourceToRange.MultiplyPoint3x4(vertex));
                    int axis = (int)rangeAxis, bladeAxis = (axis + 1) % 3, travelAxis = (axis + 2) % 3;
                    foreach (float fraction in new[] { .15f, .5f, .85f })
                    {
                        Vector3 root = bounds.min;
                        root[axis] = Mathf.Lerp(bounds.min[axis], bounds.max[axis], Mathf.Lerp(rangeMin, rangeMax, fraction));
                        Vector3 tip = root;
                        tip[bladeAxis] = bounds.max[bladeAxis];
                        roots[0] = rangeToSource.MultiplyPoint3x4(root);
                        tips[0] = rangeToSource.MultiplyPoint3x4(tip);
                        root[travelAxis] = tip[travelAxis] = bounds.max[travelAxis];
                        roots[1] = rangeToSource.MultiplyPoint3x4(root);
                        tips[1] = rangeToSource.MultiplyPoint3x4(tip);
                        var results = new (bool Success, int Pieces, long Faces, long CapFaces, double CapArea)[4];
                        for (int order = 0; order < 4; order++)
                        {
                            int mode = (order + cases) % 4;
                            allocationsRecorder.Reset();
                            allocationsRecorder.Start();
                            long allocatedBefore = canMeasureBytes ? allocationBytes.CurrentValue : 0;
                            long start = Stopwatch.GetTimestamp();
                            bool success;
                            List<Mesh> pieces;
                            success = RunProcessor(mode, out pieces, out _);
                            double ms = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
                            long allocated = canMeasureBytes ? allocationBytes.CurrentValue - allocatedBefore : -1;
                            allocationsRecorder.Stop();
                            long allocationCount = allocationsRecorder.Count > 0 ? allocationsRecorder.GetSample(0).Count : 0;
                            if (cases == 0) first[mode] = ms;
                            else times[mode].Add(ms);
                            if (cases == 0) firstAllocations[mode] = allocated;
                            else allocations[mode].Add(allocated);
                            if (cases > 0) allocationCounts[mode].Add(allocationCount);
                            if (success) successes[mode]++;
                            results[mode] = DescribePieces(success, pieces, source.subMeshCount);
                            var summary = results[mode];
                            unchecked
                            {
                                ulong signature = outputSignatures[mode];
                                signature = signature * 1099511628211UL ^ (summary.Success ? 1UL : 0UL);
                                signature = signature * 1099511628211UL ^ (ulong)summary.Pieces;
                                signature = signature * 1099511628211UL ^ (ulong)summary.Faces;
                                signature = signature * 1099511628211UL ^ (ulong)summary.CapFaces;
                                signature = signature * 1099511628211UL ^ (ulong)BitConverter.DoubleToInt64Bits(summary.CapArea);
                                outputSignatures[mode] = signature;
                            }
                            foreach (var piece in pieces) Object.DestroyImmediate(piece);

                        }
                        if (!results[0].Equals(results[2]) || !results[1].Equals(results[3]))
                        {
                            fastResultDifferences++;
                            Debug.LogError($"[MeshCutComparison] {name} case {cases}: cap path changed output for identical connectivity.");
                        }
                        if (results[0].Success && !results[1].Success)
                        {
                            cacheSuccessRegressions++;
                            Debug.LogError($"[MeshCutComparison] {name} case {cases}: cached topology failed where the legacy path succeeded.");
                        }
                        cases++;

                        bool RunProcessor(int mode, out List<Mesh> pieces, out string failure)
                        {
                            return processors[mode].TryCut(source, (mode & 1) != 0, singlePiece, tips, roots,
                                directionSamples, sourceToRange, rangeAxis, rangeMin, rangeMax, uvScale,
                                out pieces, out failure, true,
                                renderer != null ? original : null,
                                asset, (mode & 2) != 0);
                        }
                    }
                }
                for (int mode = 0; mode < 4; mode++)
                {
                    times[mode].Sort();
                    allocations[mode].Sort();
                    allocationCounts[mode].Sort();
                    Debug.Log(FormattableString.Invariant($"[MeshCutComparison] Enemy={name}, Cache={(mode & 1) != 0}, Fast={(mode & 2) != 0}, Success={successes[mode]}/{cases}, FirstMs={first[mode]:F3}, WarmMedianMs={times[mode][times[mode].Count / 2]:F3}, WarmP95Ms={times[mode][(times[mode].Count - 1) * 95 / 100]:F3}, FirstGcBytes={firstAllocations[mode]}, WarmMedianGcBytes={allocations[mode][allocations[mode].Count / 2]}, WarmMedianGcCount={allocationCounts[mode][allocationCounts[mode].Count / 2]}, OutputSignature={outputSignatures[mode]:X16}, FastResultDifferences={fastResultDifferences}, CacheSuccessRegressions={cacheSuccessRegressions}"));
                }
                regressions += fastResultDifferences + cacheSuccessRegressions;
            }
            if (regressions > 0) throw new InvalidOperationException($"通常切断の比較で {regressions} 件の回帰を検出しました。");
        }
        finally
        {
            Object.DestroyImmediate(bake);
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private static void ValidateSharedComponentOutput()
    {
        var splitter = new MeshConnectedComponentSplitter();
        var split = typeof(MeshConnectedComponentSplitter).GetMethod(
            "TrySplitTrustedWorkingData", BindingFlags.Instance | BindingFlags.NonPublic);
        var pieces = new List<Mesh>(8);
        try
        {
            foreach (var (positiveCount, negativeCount) in new[] { (3, 2), (2, 3), (2, 2), (1, 1) })
            {
                AppendSide("Positive", positiveCount);
                Mesh[] positive = pieces.ToArray();
                AppendSide("Negative", negativeCount);

                if (pieces.Count != positiveCount + negativeCount || pieces.Capacity != 8 ||
                    !pieces.Take(positiveCount).SequenceEqual(positive) ||
                    pieces.Skip(positiveCount).Any(piece => !piece.name.StartsWith("Negative_", StringComparison.Ordinal)))
                    throw new InvalidOperationException($"Shared component output changed for {positiveCount}+{negativeCount}.");

                foreach (Mesh piece in pieces)
                    Object.DestroyImmediate(piece);
                pieces.Clear();
            }
        }
        finally
        {
            foreach (Mesh piece in pieces)
                Object.DestroyImmediate(piece);
        }

        void AppendSide(string name, int count)
        {
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uv = new List<Vector2>();
            var indices = new List<int>();
            for (int i = 0; i < count; i++)
            {
                var origin = Vector3.right * (i * 3);
                vertices.Add(origin);
                vertices.Add(origin + Vector3.right);
                vertices.Add(origin + Vector3.up);
                for (int corner = 0; corner < 3; corner++)
                {
                    indices.Add(indices.Count);
                    normals.Add(Vector3.forward);
                    uv.Add(Vector2.zero);
                }
            }

            var arguments = new object[]
            {
                vertices, normals, uv, new List<Vector4>(), false, new List<List<int>> { indices }, indices,
                count, new Bounds(Vector3.zero, Vector3.one * 20), name, pieces, null, null
            };
            if (!(bool)split.Invoke(splitter, arguments))
                throw new InvalidOperationException($"{name}: {arguments[11]}");
        }
    }

    private static void ValidateSyntheticOptimizations()
    {
        var assembly = typeof(MeshPlaneSplitter).Assembly;
        var graphType = assembly.GetType("CutBoundaryPlanarGraph", true);
        var edgeType = assembly.GetType("CutPieceBoundaryUpdater+BoundaryEdge", true);
        var listType = typeof(List<>).MakeGenericType(edgeType);
        var build = graphType.GetMethod("TryBuildSimple", BindingFlags.NonPublic | BindingFlags.Static);
        var cdt = assembly.GetType("ConstrainedDelaunayTriangulator", true)
            .GetMethod("TryTriangulate", BindingFlags.NonPublic | BindingFlags.Static);
        var classify = graphType.GetMethod("TryClassify", BindingFlags.NonPublic | BindingFlags.Instance);

        var square = new[] { new Vector3(0, 0), new Vector3(4, 0), new Vector3(4, 4), new Vector3(0, 4) };
        CheckPlanar("Convex", true, 2, square);
        CheckPlanar("Concave", true, 3, new[] { square[0], square[1], square[2], new Vector3(2, 2), square[3] });
        var hole = new[] { new Vector3(1, 1), new Vector3(1, 3), new Vector3(3, 3), new Vector3(3, 1) };
        CheckPlanar("Hole", true, 8, square, hole);
        CheckPlanar("SeparateLoops", true, 4, square, square.Select(v => v + Vector3.right * 6).ToArray());
        CheckPlanar("SelfIntersection", false, 0, new[] { square[0], square[2], square[1], square[3] });
        CheckPlanar("ShortEdge", false, 0, new[] { square[0], new Vector3(.00000001f, 0), square[1], square[2], square[3] });
        CheckPlanar("DegenerateEdge", false, 0, new[] { square[0], square[0], square[1], square[2], square[3] });
        CheckPlanar("DuplicateEdge", false, 0, square, square);
        CheckPlanar("Open", false, 0, square);
        CheckPlanar("Branch", false, 0, square);
        const int ringSize = 192;
        var ring = Enumerable.Range(0, ringSize).Select(i =>
        {
            float angle = i * (Mathf.PI * 2f / ringSize);
            return new Vector3(Mathf.Cos(angle), Mathf.Sin(angle));
        }).ToArray();
        CheckPlanar("ConcurrentCDT", true, ringSize - 2, ring);

        var topology = typeof(ChainsawMeshCutProcessor).GetMethod("BuildSkinnedConnectivity",
            BindingFlags.NonPublic | BindingFlags.Static);
        var mesh = new Mesh();
        try
        {
            var vertices = new List<Vector3> { Vector3.zero, Vector3.right, Vector3.up, Vector3.right,
                Vector3.zero, Vector3.down, Vector3.zero, Vector3.back, Vector3.left };
            var triangles = new List<List<int>> { new List<int> { 0, 1, 2, 6, 7, 8 }, new List<int> { 3, 4, 5 } };
            mesh.SetVertices(vertices);
            mesh.subMeshCount = triangles.Count;
            for (int sub = 0; sub < triangles.Count; sub++) mesh.SetTriangles(triangles[sub], sub);
            mesh.bindposes = new[] { Matrix4x4.identity, Matrix4x4.identity };
            var weights = Enumerable.Repeat(new BoneWeight { weight0 = 1, boneIndex0 = 0 }, vertices.Count).ToArray();
            mesh.boneWeights = weights;
            int[] ids = GetIds();
            if (ids[0] != ids[4] || ids[1] != ids[3] || ids[0] == ids[6])
                throw new InvalidOperationException("Skinned seam or point-contact topology differs from expectation.");

            var deltas = new Vector3[vertices.Count];
            deltas[4] = Vector3.forward;
            mesh.AddBlendShapeFrame("SplitSeam", 100, deltas, null, null);
            if (GetIds()[0] == GetIds()[4])
                throw new InvalidOperationException("BlendShape can open a welded seam.");
            mesh.ClearBlendShapes();
            weights[4].boneIndex0 = 1;
            mesh.boneWeights = weights;
            ids = GetIds();
            if (ids[0] == ids[4])
                throw new InvalidOperationException("Different bone influences were welded.");

            int[] GetIds() => (int[])topology.Invoke(null, new object[] { mesh, vertices, triangles });
        }
        finally
        {
            Object.DestroyImmediate(mesh);
        }
        Debug.Log("[MeshCutSynthetic] 11 planar cases and skinned UV seam, point contact, BlendShape and bone influence checks passed.");

        void CheckPlanar(string name, bool expectedFast, int faces, params Vector3[][] loops)
        {
            var edges = (System.Collections.IList)Activator.CreateInstance(listType);
            int id = 0;
            foreach (var loop in loops)
            {
                int count = name == "Open" ? loop.Length - 1 : loop.Length;
                for (int i = 0; i < count; i++)
                    AddEdge(id + i, id + (i + 1) % loop.Length, loop[i], loop[(i + 1) % loop.Length]);
                id += loop.Length;
            }
            if (name == "Branch") AddEdge(0, 2, square[0], square[2]);
            object[] parameters = build.GetParameters().Length == 7
                ? new object[] { edges, Vector3.right, Vector3.up, .00001f, null, null, null }
                : new object[] { edges, Vector3.right, Vector3.up, .00001f, null, null };
            bool fast = (bool)build.Invoke(null, parameters);
            if (fast != expectedFast)
                throw new InvalidOperationException($"{name}: Fast={fast}, Reason={parameters[5]}");
            if (!fast) return;
            var triangles = new List<int>();
            var selected = new List<int>();
            var cdtArgs = new object[] { parameters[4], triangles, null };
            var windingArgs = new object[] { triangles, selected, null, null };
            if (!(bool)cdt.Invoke(null, cdtArgs) || !(bool)classify.Invoke(parameters[4], windingArgs) ||
                selected.Count != faces * 3)
                throw new InvalidOperationException($"{name}: CDT={cdtArgs[2]}, Winding={windingArgs[3]}, Faces={selected.Count / 3}");
            if (name == "ConcurrentCDT") CompareScheduledCdt(parameters[4], triangles);

            void AddEdge(int a, int b, Vector3 start, Vector3 end)
            {
                var edge = Activator.CreateInstance(edgeType);
                edgeType.GetField("FirstId").SetValue(edge, a);
                edgeType.GetField("SecondId").SetValue(edge, b);
                edgeType.GetField("First").SetValue(edge, start);
                edgeType.GetField("Second").SetValue(edge, end);
                edges.Add(edge);
            }
        }

        void CompareScheduledCdt(object graph, List<int> expected)
        {
            var rent = cdt.DeclaringType.GetMethod("Rent", BindingFlags.NonPublic | BindingFlags.Static);
            if (rent == null) return;
            var jobs = new IDisposable[2];
            try
            {
                for (int i = 0; i < jobs.Length; i++)
                {
                    jobs[i] = (IDisposable)rent.Invoke(null, new[] { graph });
                    jobs[i].GetType().GetMethod("Start", BindingFlags.NonPublic | BindingFlags.Instance)
                        .Invoke(jobs[i], new[] { graph, (object)true });
                }
                JobHandle.ScheduleBatchedJobs();
                foreach (var job in jobs)
                {
                    var triangles = new List<int>();
                    object[] args = { triangles, null };
                    bool success = (bool)job.GetType().GetMethod("TryRead", BindingFlags.NonPublic | BindingFlags.Instance)
                        .Invoke(job, args);
                    if (!success || !triangles.SequenceEqual(expected))
                        throw new InvalidOperationException($"Scheduled CDT differs from synchronous output. {args[1]}");
                }
                Debug.Log("[MeshCutSynthetic] Two concurrently scheduled CDT outputs match the synchronous result.");
            }
            finally
            {
                foreach (var job in jobs) job?.Dispose();
            }
        }
    }

    private static (bool Success, int Pieces, long Faces, long CapFaces, double CapArea) DescribePieces(
        bool success, List<Mesh> pieces, int capSubMesh)
    {
        long faces = 0, capFaces = 0;
        double capArea = 0;
        foreach (Mesh piece in pieces)
        {
            for (int sub = 0; sub < piece.subMeshCount; sub++) faces += piece.GetIndexCount(sub) / 3;
            if (piece.subMeshCount <= capSubMesh) continue;
            var indices = piece.GetTriangles(capSubMesh);
            var vertices = piece.vertices;
            capFaces += indices.Length / 3;
            for (int i = 0; i < indices.Length; i += 3)
                capArea += 0.5 * Vector3.Cross(vertices[indices[i + 1]] - vertices[indices[i]],
                    vertices[indices[i + 2]] - vertices[indices[i]]).magnitude;
        }
        return (success, pieces.Count, faces, capFaces, capArea);
    }

    [MenuItem("Tools/Enemy/Mesh Cut Validation/ChargeEnemy")]
    private static void ValidateChargeEnemy()
    {
        var scene = EditorSceneManager.NewPreviewScene();
        var mesh = new Mesh();
        try
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ChargeEnemyPath);
            var renderer = InstantiateRenderer();
            var animator = renderer.GetComponentInParent<Animator>();
            var clips = animator.runtimeAnimatorController.animationClips.OrderBy(clip => clip.name, StringComparer.Ordinal).ToArray();
            var splitter = new MeshPlaneSplitter();

            int standaloneSuccess = 0, firstSuccess = 0, successfulPoses = 0, attempts = 0, maxAttempts = 0;
            foreach (var clip in clips)
            {
                for (int pose = 0; pose < 6; pose++)
                {
                    Bake(clip, clip.length * pose / 6f);
                    var bounds = mesh.bounds;
                    float epsilon = Mathf.Max(.000001f, bounds.size.magnitude * .00001f);
                    int firstPassingPlane = -1;
                    for (int candidate = 0; candidate < PlaneHeights.Length; candidate++)
                    {
                        float height = Mathf.Lerp(bounds.min.y, bounds.max.y, PlaneHeights[candidate]);
                        if (candidate == 0) height += epsilon * 2;
                        if (candidate == 2) height -= epsilon * 2;
                        if (!RunPlane(splitter, mesh, height, $"{clip.name}/{pose}/{candidate}")) continue;
                        standaloneSuccess++;
                        if (firstPassingPlane < 0) firstPassingPlane = candidate;
                    }
                    if (firstPassingPlane == 0) firstSuccess++;
                    if (firstPassingPlane >= 0) successfulPoses++;
                    int poseAttempts = firstPassingPlane < 0 ? PlaneHeights.Length : firstPassingPlane + 1;
                    attempts += poseAttempts;
                    maxAttempts = Mathf.Max(maxAttempts, poseAttempts);
                }
            }
            int poseCount = clips.Length * 6;
            Debug.Log(FormattableString.Invariant(
                $"[MeshCutValidation] FixedPlanes={standaloneSuccess}/{poseCount * PlaneHeights.Length}, FirstPlane={firstSuccess}/{poseCount}, SuccessfulPoses={successfulPoses}/{poseCount}, AverageAttempts={(double)attempts / poseCount:F3}, MaxAttempts={maxAttempts}"));

            // 元の死亡フレームのMeshは保存されていないため、ログのBoundsに最も近い歩行姿勢を使う。
            // 別インスタンスで、他のClipを先にサンプリングした影響を受けないようにする。
            var fixedRenderer = InstantiateRenderer();
            var fixedAnimator = fixedRenderer.GetComponentInParent<Animator>();
            var walk = clips.Single(clip => clip.name == "rush_enemy_walk");
            walk.SampleAnimation(fixedAnimator.gameObject, .9081529f);
            fixedRenderer.BakeMesh(mesh, false);
            mesh.RecalculateBounds();
            RunPlane(splitter, mesh, .58880347f, "logged-plane");

            SkinnedMeshRenderer InstantiateRenderer()
            {
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
                using var cutter = new SerializedObject(instance.GetComponent<EnemyMeshCutter>());
                return (SkinnedMeshRenderer)cutter.FindProperty("targetSkinnedMeshRenderer").objectReferenceValue;
            }

            void Bake(AnimationClip clip, float time)
            {
                clip.SampleAnimation(animator.gameObject, time);
                renderer.BakeMesh(mesh, false);
                mesh.RecalculateBounds();
            }
        }
        finally
        {
            Object.DestroyImmediate(mesh);
            EditorSceneManager.ClosePreviewScene(scene);
        }
    }

    private static bool RunPlane(MeshPlaneSplitter splitter, Mesh mesh, float height, string label)
    {
        var pieces = new List<Mesh>();
        var arguments = new object[]
        {
            mesh, new Plane(Vector3.up, -height), 1f, null, null, null, null, null,
            "Validation_Positive", "Validation_Negative", null, false, false, pieces, null,
            null, default((int[], int, bool[])), true, null, null
        };
        try
        {
            bool success = (bool)Split.Invoke(splitter, arguments);
            Debug.Log(FormattableString.Invariant(
                $"[MeshCutValidation] Case={label}, PlaneDistance={-height:R}, Success={success}, Pieces={pieces.Count}, Failure={arguments[14]}"));
            return success;
        }
        finally
        {
            foreach (Mesh piece in pieces)
                Object.DestroyImmediate(piece);
        }
    }
}
#endif
