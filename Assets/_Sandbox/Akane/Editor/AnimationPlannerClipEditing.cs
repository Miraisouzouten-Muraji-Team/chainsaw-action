using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace Project.EditorTools
{
    internal static class AnimationPlannerClipEditing
    {
        internal static float SourceRate(AnimationClip clip) => Mathf.Max(clip.frameRate, 1f);

        internal static int LastFrame(AnimationClip clip) =>
            Mathf.Max(1, Mathf.CeilToInt(clip.length * SourceRate(clip) - .0001f));

        internal static int FrameAt(AnimationClip clip, float seconds) =>
            seconds >= clip.length ? LastFrame(clip) : Mathf.RoundToInt(seconds * SourceRate(clip));

        internal static float TimeAt(AnimationClip clip, int frame) =>
            frame >= LastFrame(clip) ? clip.length : Mathf.Max(0, frame) / SourceRate(clip);

        internal static bool IsEditable(AnimationClip clip) => clip != null && AssetDatabase.IsMainAsset(clip)
            && string.Equals(Path.GetExtension(AssetDatabase.GetAssetPath(clip)), ".anim", StringComparison.OrdinalIgnoreCase)
            && AssetDatabase.IsOpenForEdit(clip);

        internal static AnimationClip SaveCopy(AnimationClip source, Animator rig, float start, float stop, bool loop)
        {
            if (source.legacy || start < 0f || stop <= start || stop > source.length)
                throw new InvalidOperationException("Animator 用クリップと有効な再生区間を指定してください。");

            bool clipped = start > 0f || stop < source.length;
            string path = EditorUtility.SaveFilePanelInProject(
                "編集用クリップを保存", source.name.Replace('/', '_') + (clipped ? "_Trim" : "_Edit"), "anim",
                "新しい .anim の保存先を選んでください。");
            if (string.IsNullOrEmpty(path))
                return null;
            if (AssetDatabase.LoadMainAssetAtPath(path) != null || File.Exists(path))
                throw new InvalidOperationException("新しいファイル名を選んでください。");

            AnimationClip output = clipped ? BakeRange(source, rig, start, stop) : Object.Instantiate(source);
            try
            {
                output.name = Path.GetFileNameWithoutExtension(path);
                output.hideFlags = HideFlags.None;
                var settings = AnimationUtility.GetAnimationClipSettings(output);
                settings.loopTime = loop;
                if (!loop)
                    settings.loopBlend = false;
                AnimationUtility.SetAnimationClipSettings(output, settings);
                AssetDatabase.CreateAsset(output, path);
                return output;
            }
            finally
            {
                if (!EditorUtility.IsPersistent(output))
                    Object.DestroyImmediate(output);
            }
        }

        private static AnimationClip BakeRange(AnimationClip source, Animator rig, float start, float stop)
        {
            float duration = stop - start;
            var timeline = ScriptableObject.CreateInstance<TimelineAsset>();
            var track = timeline.CreateTrack<AnimationTrack>();
            // Evaluate extracted Humanoid root motion as part of the pose, then restore the source's root settings.
            var sample = Object.Instantiate(source);
            var original = AnimationUtility.GetAnimationClipSettings(source);
            AnimationClip result = null;
            AnimationPlayableAsset playable = null;
            try
            {
                var settings = AnimationUtility.GetAnimationClipSettings(sample);
                settings.loopTime = false;
                settings.loopBlend = false;
                if (source.humanMotion)
                {
                    settings.loopBlendOrientation = true;
                    settings.loopBlendPositionY = true;
                    settings.loopBlendPositionXZ = true;
                }
                AnimationUtility.SetAnimationClipSettings(sample, settings);
                AnimationUtility.SetAnimationEvents(sample, Array.Empty<AnimationEvent>());
                var clip = track.CreateClip(sample);
                clip.start = 0d;
                clip.clipIn = start;
                clip.duration = duration;
                playable = (AnimationPlayableAsset)clip.asset;
                playable.removeStartOffset = false;
                playable.applyFootIK = false;
                playable.loop = AnimationPlayableAsset.LoopMode.Off;
                track.trackOffset = TrackOffset.ApplyTransformOffsets;
                timeline.durationMode = TimelineAsset.DurationMode.FixedLength;
                timeline.fixedDuration = duration;

                result = TimelineClipExporter.Bake(timeline, track, rig.gameObject,
                    Mathf.Max(60, Mathf.CeilToInt(SourceRate(source))), source.isLooping);
                original.startTime = 0f;
                original.stopTime = duration;
                original.cycleOffset = 0f;
                original.loopBlend = false;
                AnimationUtility.SetAnimationClipSettings(result, original);
                var events = AnimationUtility.GetAnimationEvents(source)
                    .Where(item => item.time >= start - .00001f && item.time <= stop + .00001f)
                    .ToArray();
                foreach (var item in events)
                    item.time = Mathf.Clamp(item.time - start, 0f, result.length);
                AnimationUtility.SetAnimationEvents(result, events);
                return result;
            }
            catch
            {
                if (result != null)
                    Object.DestroyImmediate(result);
                throw;
            }
            finally
            {
                Object.DestroyImmediate(timeline);
                if (track != null)
                    Object.DestroyImmediate(track);
                if (playable != null)
                    Object.DestroyImmediate(playable);
                Object.DestroyImmediate(sample);
            }
        }

        internal static (string name, Type argument)[] FindEvents(Animator rig)
        {
            var methods = new List<(string name, Type argument)>();
            foreach (var component in rig.GetComponents<MonoBehaviour>())
            {
                if (component == null)
                    continue;
                for (var type = component.GetType(); type != typeof(MonoBehaviour); type = type.BaseType)
                {
                    foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    {
                        if (method.ReturnType != typeof(void) || method.IsSpecialName || method.ContainsGenericParameters)
                            continue;
                        var arguments = method.GetParameters();
                        if (arguments.Length == 0)
                            methods.Add((method.Name, null));
                        else if (arguments.Length == 1 && SupportsEventArgument(arguments[0].ParameterType))
                            methods.Add((method.Name, arguments[0].ParameterType));
                    }
                }
            }

            return methods.Distinct().GroupBy(method => method.name)
                .Where(group => group.Count() == 1)
                .Select(group => group.Single())
                .OrderBy(method => method.name, StringComparer.Ordinal)
                .ToArray();
        }

        private static bool SupportsEventArgument(Type type) => type == typeof(AnimationEvent) || type == typeof(int)
            || type == typeof(float) || type == typeof(string) || typeof(Object).IsAssignableFrom(type);
    }
}
