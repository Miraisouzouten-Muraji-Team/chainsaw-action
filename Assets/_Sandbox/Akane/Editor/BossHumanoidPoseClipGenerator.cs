using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// キーポーズFBXからHumanoid用Animation Clipを生成する。
    /// </summary>
    public sealed class BossHumanoidPoseClipGenerator : EditorWindow
    {
        private const float POSE_CLIP_DURATION = 1f;

        internal enum InterpolationMode
        {
            Linear,
            Smooth,
            Constant
        }

        [Serializable]
        private sealed class KeyPose
        {
            public GameObject model;
            public float time;
        }

        [SerializeField] private GameObject targetModel;
        [SerializeField] private string boneRootPath = "Armature";
        [SerializeField] private string clipName = "Boss_Idle";
        [SerializeField] private int frameRate = 60;
        [SerializeField] private bool loopTime;

        [SerializeField]
        private InterpolationMode interpolation =
            InterpolationMode.Smooth;

        [SerializeField]
        private List<KeyPose> poses = new()
        {
            new KeyPose { time = 0f },
            new KeyPose { time = 1f },
            new KeyPose { time = 2f }
        };

        private Vector2 scrollPosition;

        [MenuItem("Tools/Boss/Humanoid Pose Clip Generator")]
        private static void Open()
        {
            GetWindow<BossHumanoidPoseClipGenerator>(
                "Boss Pose Generator");
        }

        private void OnGUI()
        {
            scrollPosition = EditorGUILayout.BeginScrollView(
                scrollPosition);

            DrawSettings();

            EditorGUILayout.Space(10f);

            DrawPoseList();

            EditorGUILayout.Space(10f);

            using (new EditorGUI.DisabledScope(
                       targetModel == null || poses.Count == 0))
            {
                if (GUILayout.Button("Generate Pose Clips",
                        GUILayout.Height(30f)))
                {
                    GeneratePoseClips();
                }

                if (GUILayout.Button("Generate Animation Clip",
                        GUILayout.Height(36f)))
                {
                    GenerateMotionClip();
                }
            }

            EditorGUILayout.EndScrollView();
        }

        /// <summary>
        /// Animation Clipの生成設定を描画する。
        /// </summary>
        private void DrawSettings()
        {
            EditorGUILayout.LabelField(
                "生成設定", EditorStyles.boldLabel);

            targetModel = (GameObject)EditorGUILayout.ObjectField(
                "Target Model",
                targetModel,
                typeof(GameObject),
                false);

            boneRootPath = EditorGUILayout.TextField(
                "Bone Root Path", boneRootPath);

            clipName = EditorGUILayout.TextField(
                "Clip Name", clipName);

            frameRate = EditorGUILayout.IntPopup(
                "Frame Rate",
                frameRate,
                new[] { "24 FPS", "30 FPS", "60 FPS" },
                new[] { 24, 30, 60 });

            interpolation = (InterpolationMode)
                EditorGUILayout.EnumPopup(
                    "Interpolation", interpolation);

            loopTime = EditorGUILayout.Toggle(
                "Loop Time", loopTime);

            if (targetModel == null)
                return;

            Animator animator = targetModel.GetComponent<Animator>();

            bool isHumanoid =
                animator != null &&
                animator.avatar != null &&
                animator.avatar.isValid &&
                animator.avatar.isHuman;

            EditorGUILayout.HelpBox(
                isHumanoid
                    ? "有効なHumanoid Avatarを確認しました。"
                    : "Target Modelに有効なHumanoid Avatarが必要です。",
                isHumanoid
                    ? MessageType.Info
                    : MessageType.Error);
        }

        /// <summary>
        /// キーポーズ一覧を描画する。
        /// </summary>
        private void DrawPoseList()
        {
            EditorGUILayout.LabelField(
                "Key Poses", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();

            GUILayout.Label("FBX");
            GUILayout.Label("Time (sec)", GUILayout.Width(80f));
            GUILayout.Space(80f);

            EditorGUILayout.EndHorizontal();

            for (int i = 0; i < poses.Count; i++)
            {
                KeyPose pose = poses[i];

                EditorGUILayout.BeginHorizontal();

                GUILayout.Label(
                    $"{i + 1}", GUILayout.Width(20f));

                pose.model = (GameObject)
                    EditorGUILayout.ObjectField(
                        pose.model,
                        typeof(GameObject),
                        false);

                pose.time = EditorGUILayout.FloatField(
                    pose.time, GUILayout.Width(80f));

                bool moveUp = GUILayout.Button(
                    "↑", GUILayout.Width(24f));

                bool moveDown = GUILayout.Button(
                    "↓", GUILayout.Width(24f));

                bool remove = GUILayout.Button(
                    "×", GUILayout.Width(24f));

                EditorGUILayout.EndHorizontal();

                if (moveUp && i > 0)
                {
                    SwapModels(i, i - 1);
                    break;
                }

                if (moveDown && i < poses.Count - 1)
                {
                    SwapModels(i, i + 1);
                    break;
                }

                if (remove)
                {
                    poses.RemoveAt(i);
                    break;
                }
            }

            if (GUILayout.Button("Add Pose"))
            {
                float time = poses.Count > 0
                    ? poses[poses.Count - 1].time + 0.5f
                    : 0f;

                poses.Add(new KeyPose { time = time });
            }

            if (poses.Count > 0)
            {
                EditorGUILayout.LabelField(
                    $"Clip Length: {poses[poses.Count - 1].time:F3}s");
            }
        }

        /// <summary>
        /// 時刻を維持したまま姿勢の順番を入れ替える。
        /// </summary>
        private void SwapModels(int firstIndex, int secondIndex)
        {
            GameObject model = poses[firstIndex].model;

            poses[firstIndex].model = poses[secondIndex].model;
            poses[secondIndex].model = model;
        }

        /// <summary>
        /// 複数のキーポーズから完成モーションを生成する。
        /// </summary>
        private void GenerateMotionClip()
        {
            try
            {
                ValidateSettings(true);

                string path = EditorUtility.SaveFilePanelInProject(
                    "Save Animation Clip",
                    clipName,
                    "anim",
                    "完成モーションの保存先を指定してください。");

                if (string.IsNullOrEmpty(path))
                    return;

                HumanPose[] humanPoses = CapturePoses();

                var times = new float[poses.Count];

                for (int i = 0; i < poses.Count; i++)
                {
                    times[i] = poses[i].time;
                }

                AnimationClip clip = BuildClip(
                    humanPoses,
                    times,
                    interpolation,
                    loopTime,
                    frameRate);

                path = AssetDatabase.GenerateUniqueAssetPath(path);

                SaveClip(clip, path);

                Selection.activeObject = clip;
                EditorGUIUtility.PingObject(clip);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }

        /// <summary>
        /// 各キーポーズを個別の静止Animation Clipに変換する。
        /// </summary>
        private void GeneratePoseClips()
        {
            try
            {
                ValidateSettings(false);

                string folder = EditorUtility.OpenFolderPanel(
                    "Select Pose Clip Folder",
                    Application.dataPath,
                    string.Empty);

                if (string.IsNullOrEmpty(folder))
                    return;

                string relativeFolder =
                    FileUtil.GetProjectRelativePath(folder);

                if (!AssetDatabase.IsValidFolder(relativeFolder) ||
                    (relativeFolder != "Assets" &&
                     !relativeFolder.StartsWith("Assets/")))
                {
                    throw new InvalidOperationException(
                        "Assets内のフォルダを指定してください。");
                }

                HumanPose[] humanPoses = CapturePoses();

                var generatedModels = new HashSet<GameObject>();

                for (int i = 0; i < poses.Count; i++)
                {
                    // 同じFBXを重複して生成しない。
                    if (!generatedModels.Add(poses[i].model))
                        continue;

                    AnimationClip clip = BuildClip(
                        new[] { humanPoses[i], humanPoses[i] },
                        new[] { 0f, POSE_CLIP_DURATION },
                        InterpolationMode.Constant,
                        false,
                        frameRate);

                    string path =
                        $"{relativeFolder}/Pose_{poses[i].model.name}.anim";

                    path = AssetDatabase.GenerateUniqueAssetPath(path);

                    SaveClip(clip, path);
                }
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }

        /// <summary>
        /// 一時モデルへ各FBXの姿勢を適用し、
        /// Humanoidの関節制御情報を取得する。
        /// </summary>
        private HumanPose[] CapturePoses()
        {
            var previewScene = EditorSceneManager.NewPreviewScene();

            try
            {
                GameObject instance = (GameObject)
                    PrefabUtility.InstantiatePrefab(
                        targetModel, previewScene);

                Animator animator = instance.GetComponent<Animator>();

                animator.enabled = false;
                animator.applyRootMotion = false;
                animator.runtimeAnimatorController = null;

                Transform targetRoot = animator.transform;

                // HumanPoseの座標取得に使用する基準を統一する。
                targetRoot.SetPositionAndRotation(
                    Vector3.zero, Quaternion.identity);

                targetRoot.localScale = Vector3.one;

                Transform boneRoot =
                    targetRoot.Find(boneRootPath);

                if (boneRoot == null)
                {
                    throw new InvalidOperationException(
                        $"ボーンルートが存在しません: {boneRootPath}");
                }

                Transform[] targetBones =
                    boneRoot.GetComponentsInChildren<Transform>(true);

                var bonePaths = new string[targetBones.Length];

                for (int i = 0; i < targetBones.Length; i++)
                {
                    bonePaths[i] =
                        AnimationUtility.CalculateTransformPath(
                            targetBones[i], targetRoot);
                }

                using var poseHandler = new HumanPoseHandler(
                    animator.avatar, targetRoot);

                var results = new HumanPose[poses.Count];

                for (int poseIndex = 0;
                     poseIndex < poses.Count;
                     poseIndex++)
                {
                    GameObject sourceModel = poses[poseIndex].model;

                    CopyPose(
                        sourceModel,
                        targetBones,
                        bonePaths);

                    // 姿勢ごとに独立した配列を生成する。
                    var humanPose = new HumanPose();

                    poseHandler.GetHumanPose(ref humanPose);

                    results[poseIndex] = humanPose;

                    Debug.Log(
                        $"[Pose Capture] {sourceModel.name}\n" +
                        $"Bones: {targetBones.Length}\n" +
                        $"Muscles: {humanPose.muscles.Length}\n" +
                        $"BodyPosition: {humanPose.bodyPosition}");
                }

                ValidatePoseDifferences(results);

                return results;
            }
            finally
            {
                // 作業中のSceneにはモデルを残さない。
                EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }

        /// <summary>
        /// FBXの初期Transformを本体モデルへコピーする。
        /// </summary>
        private static void CopyPose(
            GameObject sourceModel,
            Transform[] targetBones,
            string[] bonePaths)
        {
            for (int i = 0; i < targetBones.Length; i++)
            {
                Transform sourceBone =
                    sourceModel.transform.Find(bonePaths[i]);

                if (sourceBone == null)
                {
                    throw new InvalidOperationException(
                        $"{sourceModel.name} に対応するボーンがありません。\n" +
                        $"Path: {bonePaths[i]}");
                }

                Transform targetBone = targetBones[i];

                targetBone.localPosition = sourceBone.localPosition;
                targetBone.localRotation = sourceBone.localRotation;
                targetBone.localScale = sourceBone.localScale;
            }
        }

        /// <summary>
        /// Humanoidの姿勢情報からAnimation Clipを生成する。
        /// </summary>
        internal static AnimationClip BuildClip(
            HumanPose[] humanPoses,
            float[] times,
            InterpolationMode mode,
            bool loop,
            int frameRate)
        {
            var clip = new AnimationClip
            {
                frameRate = frameRate,
                legacy = false
            };

            string[] muscleNames = HumanTrait.MuscleName;

            // 各関節の制御値をAnimation Clipへ登録する。
            for (int i = 0; i < HumanTrait.MuscleCount; i++)
            {
                int muscleIndex = i;

                WriteCurve(
                    clip,
                    GetMusclePropertyName(muscleNames[i]),
                    humanPoses,
                    times,
                    pose => pose.muscles[muscleIndex],
                    mode);
            }

            WriteBodyCurves(
                clip, humanPoses, times, mode);

            AnimationClipSettings settings =
                AnimationUtility.GetAnimationClipSettings(clip);

            settings.loopTime = loop;

            AnimationUtility.SetAnimationClipSettings(
                clip, settings);

            if (!clip.humanMotion)
            {
                DestroyImmediate(clip);

                throw new InvalidOperationException(
                    "Humanoid Animation Clipの生成に失敗しました。");
            }

            return clip;
        }

        /// <summary>
        /// 身体全体の位置と回転を記録する。
        /// </summary>
        private static void WriteBodyCurves(
            AnimationClip clip,
            HumanPose[] humanPoses,
            float[] times,
            InterpolationMode mode)
        {
            // Quaternionの符号を連続させる。
            for (int i = 1; i < humanPoses.Length; i++)
            {
                HumanPose current = humanPoses[i];

                if (Quaternion.Dot(
                        humanPoses[i - 1].bodyRotation,
                        current.bodyRotation) < 0f)
                {
                    Quaternion rotation = current.bodyRotation;

                    current.bodyRotation = new Quaternion(
                        -rotation.x,
                        -rotation.y,
                        -rotation.z,
                        -rotation.w);

                    humanPoses[i] = current;
                }
            }

            WriteCurve(clip, "RootT.x", humanPoses, times,
                pose => pose.bodyPosition.x, mode);

            WriteCurve(clip, "RootT.y", humanPoses, times,
                pose => pose.bodyPosition.y, mode);

            WriteCurve(clip, "RootT.z", humanPoses, times,
                pose => pose.bodyPosition.z, mode);

            WriteCurve(clip, "RootQ.x", humanPoses, times,
                pose => pose.bodyRotation.x, mode);

            WriteCurve(clip, "RootQ.y", humanPoses, times,
                pose => pose.bodyRotation.y, mode);

            WriteCurve(clip, "RootQ.z", humanPoses, times,
                pose => pose.bodyRotation.z, mode);

            WriteCurve(clip, "RootQ.w", humanPoses, times,
                pose => pose.bodyRotation.w, mode);
        }

        /// <summary>
        /// 指定されたHumanoidプロパティの曲線を作成する。
        /// </summary>
        private static void WriteCurve(
            AnimationClip clip,
            string propertyName,
            HumanPose[] humanPoses,
            float[] times,
            Func<HumanPose, float> valueSelector,
            InterpolationMode mode)
        {
            var keys = new Keyframe[humanPoses.Length];

            for (int i = 0; i < humanPoses.Length; i++)
            {
                keys[i] = new Keyframe(
                    times[i],
                    valueSelector(humanPoses[i]));
            }

            if (mode == InterpolationMode.Linear && keys.Length > 2)
            {
                var distinctKeys = new List<Keyframe> { keys[0] };
                for (int i = 1; i < keys.Length - 1; i++)
                {
                    // Endpoints preserve linear interpolation over constant spans.
                    if (keys[i].value != keys[i - 1].value || keys[i].value != keys[i + 1].value)
                        distinctKeys.Add(keys[i]);
                }
                distinctKeys.Add(keys[^1]);
                keys = distinctKeys.ToArray();
            }

            var curve = new AnimationCurve(keys);

            AnimationUtility.TangentMode tangentMode = mode switch
            {
                InterpolationMode.Linear =>
                    AnimationUtility.TangentMode.Linear,

                InterpolationMode.Constant =>
                    AnimationUtility.TangentMode.Constant,

                _ => AnimationUtility.TangentMode.ClampedAuto
            };

            for (int i = 0; i < curve.length; i++)
            {
                AnimationUtility.SetKeyLeftTangentMode(
                    curve, i, tangentMode);

                AnimationUtility.SetKeyRightTangentMode(
                    curve, i, tangentMode);
            }

            clip.SetCurve(
                string.Empty,
                typeof(Animator),
                propertyName,
                curve);
        }

        /// <summary>
        /// 指のMuscle名をAnimation Clipのプロパティ名へ変換する。
        /// </summary>
        private static string GetMusclePropertyName(string muscleName)
        {
            string[] parts = muscleName.Split(' ');

            if (parts.Length < 3)
                return muscleName;

            bool isHand =
                parts[0] == "Left" || parts[0] == "Right";

            bool isFinger =
                parts[1] == "Thumb" ||
                parts[1] == "Index" ||
                parts[1] == "Middle" ||
                parts[1] == "Ring" ||
                parts[1] == "Little";

            if (!isHand || !isFinger)
                return muscleName;

            string hand = $"{parts[0]}Hand.{parts[1]}";

            return parts.Length == 3
                ? $"{hand}.{parts[2]}"
                : $"{hand}.{parts[2]} {parts[3]}";
        }

        /// <summary>
        /// 取得した姿勢間に関節の違いが存在するか確認する。
        /// </summary>
        private static void ValidatePoseDifferences(
            HumanPose[] humanPoses)
        {
            for (int i = 1; i < humanPoses.Length; i++)
            {
                int changedMuscles = 0;

                for (int j = 0; j < HumanTrait.MuscleCount; j++)
                {
                    float difference = Mathf.Abs(
                        humanPoses[i].muscles[j] -
                        humanPoses[i - 1].muscles[j]);

                    if (difference > 0.0001f)
                    {
                        changedMuscles++;
                    }
                }

                Debug.Log(
                    $"[Pose Difference] {i} → {i + 1}\n" +
                    $"Changed Muscles: {changedMuscles}");

                if (changedMuscles == 0)
                {
                    Debug.LogWarning(
                        $"Pose {i} とPose {i + 1} の関節姿勢が同じです。");
                }
            }
        }

        /// <summary>
        /// 生成に必要な設定を検証する。
        /// </summary>
        private void ValidateSettings(bool requireMultiplePoses)
        {
            if (targetModel == null)
            {
                throw new InvalidOperationException(
                    "Target Modelを設定してください。");
            }

            Animator animator = targetModel.GetComponent<Animator>();

            if (animator == null ||
                animator.avatar == null ||
                !animator.avatar.isValid ||
                !animator.avatar.isHuman)
            {
                throw new InvalidOperationException(
                    "有効なHumanoid Avatarが必要です。");
            }

            int minimumCount = requireMultiplePoses ? 2 : 1;

            if (poses.Count < minimumCount)
            {
                throw new InvalidOperationException(
                    $"キーポーズを{minimumCount}個以上設定してください。");
            }

            if (requireMultiplePoses &&
                !Mathf.Approximately(poses[0].time, 0f))
            {
                throw new InvalidOperationException(
                    "最初のキーポーズを0秒にしてください。");
            }

            for (int i = 0; i < poses.Count; i++)
            {
                if (poses[i].model == null)
                {
                    throw new InvalidOperationException(
                        $"Pose {i + 1} のFBXが未設定です。");
                }

                if (!requireMultiplePoses)
                    continue;

                if (float.IsNaN(poses[i].time) ||
                    float.IsInfinity(poses[i].time) ||
                    poses[i].time < 0f)
                {
                    throw new InvalidOperationException(
                        "キーポーズの時刻が不正です。");
                }

                if (i > 0 &&
                    poses[i].time <= poses[i - 1].time)
                {
                    throw new InvalidOperationException(
                        "キーポーズの時刻を昇順にしてください。");
                }
            }
        }

        /// <summary>
        /// Animation Clipをアセットとして保存する。
        /// </summary>
        private static void SaveClip(
            AnimationClip clip, string path)
        {
            clip.name =
                System.IO.Path.GetFileNameWithoutExtension(path);

            AssetDatabase.CreateAsset(clip, path);
            AssetDatabase.SaveAssets();

            Debug.Log(
                $"[Animation Clip Generated]\n" +
                $"Path: {path}\n" +
                $"Length: {clip.length:F3}s\n" +
                $"FrameRate: {clip.frameRate}\n" +
                $"HumanMotion: {clip.humanMotion}",
                clip);
        }
    }
}
