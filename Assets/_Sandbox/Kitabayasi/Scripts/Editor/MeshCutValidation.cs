#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

internal static class MeshCutValidation
{
    private const string ChargeEnemyPath = "Assets/_Sandbox/Kitabayasi/Prefabs/Enemy/ChargeEnemy.prefab";
    private static readonly float[] PlaneHeights = { .4f, .55f, .7f, .45f, .5f, .65f };
    private static readonly MethodInfo Split = typeof(MeshPlaneSplitter).GetMethod(
        "TrySplitConnectedPieces", BindingFlags.Instance | BindingFlags.NonPublic);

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
        var arguments = new object[]
        {
            mesh, new Plane(Vector3.up, -height), 1f, null, null, null, null, null,
            "Validation_Positive", "Validation_Negative", null, false, false, false, null, null
        };
        bool success = (bool)Split.Invoke(splitter, arguments);
        var pieces = (List<Mesh>)arguments[14];
        Debug.Log(FormattableString.Invariant(
            $"[MeshCutValidation] Case={label}, PlaneDistance={-height:R}, Success={success}, Pieces={pieces.Count}, Failure={arguments[15]}"));
        foreach (var piece in pieces) Object.DestroyImmediate(piece);
        return success;
    }
}
#endif
