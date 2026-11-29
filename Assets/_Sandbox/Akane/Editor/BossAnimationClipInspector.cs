using UnityEditor;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// FBXから生成されたAnimation Clipの情報を調査する。
    /// </summary>
    public static class BossAnimationClipInspector
    {
        [MenuItem("Tools/Boss/Inspect Animation Clips")]
        private static void InspectAnimationClips()
        {
            foreach (Object selectedObject in Selection.objects)
            {
                string path = AssetDatabase.GetAssetPath(selectedObject);

                if (string.IsNullOrEmpty(path))
                    continue;

                if (AssetImporter.GetAtPath(path) is ModelImporter importer)
                {
                    ModelImporterClipAnimation[] definitions =
                        importer.clipAnimations;

                    if (definitions.Length == 0)
                    {
                        definitions = importer.defaultClipAnimations;
                    }

                    foreach (var definition in definitions)
                    {
                        Debug.Log(
                            $"[Import Settings]\n" +
                            $"Path: {path}\n" +
                            $"Name: {definition.name}\n" +
                            $"Take: {definition.takeName}\n" +
                            $"Start: {definition.firstFrame}\n" +
                            $"End: {definition.lastFrame}");
                    }
                }

                foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    if (asset is not AnimationClip clip)
                        continue;

                    InspectClip(clip, path);
                }
            }
        }

        /// <summary>
        /// クリップの長さとキーフレームの記録状況を確認する。
        /// </summary>
        private static void InspectClip(AnimationClip clip, string path)
        {
            EditorCurveBinding[] bindings =
                AnimationUtility.GetCurveBindings(clip);

            int totalKeys = 0;
            int maxKeys = 0;
            int movingCurves = 0;
            float maxKeyTime = 0f;

            foreach (EditorCurveBinding binding in bindings)
            {
                Debug.Log(
    $"Bone Path: {binding.path} | " +
    $"Property: {binding.propertyName} | " +
    $"Type: {binding.type.Name}");
                AnimationCurve curve =
                    AnimationUtility.GetEditorCurve(clip, binding);

                if (curve == null || curve.length == 0)
                    continue;

                Keyframe[] keys = curve.keys;

                totalKeys += keys.Length;
                maxKeys = Mathf.Max(maxKeys, keys.Length);

                maxKeyTime = Mathf.Max(
                    maxKeyTime,
                    keys[keys.Length - 1].time);

                float firstValue = keys[0].value;

                bool hasMotion = false;

                foreach (Keyframe key in keys)
                {
                    if (!Mathf.Approximately(key.value, firstValue))
                    {
                        hasMotion = true;
                        break;
                    }
                }

                if (hasMotion)
                {
                    movingCurves++;
                }
            }

            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(
                clip, out string guid, out long localId);

            Debug.Log(
                $"[Animation Clip]\n" +
                $"Path: {path}\n" +
                $"Name: {clip.name}\n" +
                $"GUID: {guid}\n" +
                $"Local ID: {localId}\n" +
                $"Length: {clip.length:F3}\n" +
                $"FrameRate: {clip.frameRate}\n" +
                $"CurveCount: {bindings.Length}\n" +
                $"TotalKeys: {totalKeys}\n" +
                $"MaxKeysPerCurve: {maxKeys}\n" +
                $"MovingCurves: {movingCurves}\n" +
                $"MaxKeyTime: {maxKeyTime:F3}\n" +
                $"IsEmpty: {clip.empty}",
                clip);
        }
    }
}
