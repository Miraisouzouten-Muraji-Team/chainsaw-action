using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Project.EditorTools
{
    internal static class AnimationClipInspector
    {
        [MenuItem("Assets/Inspect Animation Clips", true)]
        private static bool CanInspect() => Selection.objects.Any(selected =>
            selected is AnimationClip || AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(selected)) is ModelImporter);

        [MenuItem("Assets/Inspect Animation Clips", false, 2001)]
        private static void Inspect()
        {
            foreach (string path in Selection.objects.Select(AssetDatabase.GetAssetPath).Distinct())
            {
                if (string.IsNullOrEmpty(path))
                    continue;

                var importer = AssetImporter.GetAtPath(path) as ModelImporter;
                if (importer != null)
                    Debug.Log($"{path}\nRig: {importer.animationType} / {importer.avatarSetup}", importer);

                foreach (var clip in AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                             .Where(clip => (clip.hideFlags & HideFlags.HideInHierarchy) == 0))
                {
                    var events = AnimationUtility.GetAnimationEvents(clip);
                    var timings = string.Join(", ", events.Select(item => $"{item.functionName} ({item.time:0.###}s)"));
                    Debug.Log($"{clip.name} · {clip.length:0.###}s at {clip.frameRate:0.##} fps · " +
                        $"{(clip.humanMotion ? "Humanoid" : "Generic")} · Loop: {clip.isLooping}\nEvents: {timings}", clip);
                }
            }
        }
    }
}
