using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Project.EditorTools
{
    internal static class TimelineHumanoidCurveWriter
    {
        internal static AnimationClip BuildClip(
            HumanPose[] humanPoses,
            float[] times,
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
                    pose => pose.muscles[muscleIndex]);
            }

            WriteBodyCurves(
                clip, humanPoses, times);

            AnimationClipSettings settings =
                AnimationUtility.GetAnimationClipSettings(clip);

            settings.loopTime = loop;

            AnimationUtility.SetAnimationClipSettings(
                clip, settings);

            if (!clip.humanMotion)
            {
                UnityEngine.Object.DestroyImmediate(clip);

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
            float[] times)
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
                pose => pose.bodyPosition.x);

            WriteCurve(clip, "RootT.y", humanPoses, times,
                pose => pose.bodyPosition.y);

            WriteCurve(clip, "RootT.z", humanPoses, times,
                pose => pose.bodyPosition.z);

            WriteCurve(clip, "RootQ.x", humanPoses, times,
                pose => pose.bodyRotation.x);

            WriteCurve(clip, "RootQ.y", humanPoses, times,
                pose => pose.bodyRotation.y);

            WriteCurve(clip, "RootQ.z", humanPoses, times,
                pose => pose.bodyRotation.z);

            WriteCurve(clip, "RootQ.w", humanPoses, times,
                pose => pose.bodyRotation.w);
        }

        /// <summary>
        /// 指定されたHumanoidプロパティの曲線を作成する。
        /// </summary>
        private static void WriteCurve(
            AnimationClip clip,
            string propertyName,
            HumanPose[] humanPoses,
            float[] times,
            Func<HumanPose, float> valueSelector)
        {
            var keys = new Keyframe[humanPoses.Length];

            for (int i = 0; i < humanPoses.Length; i++)
            {
                keys[i] = new Keyframe(
                    times[i],
                    valueSelector(humanPoses[i]));
            }

            if (keys.Length > 2)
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


            for (int i = 0; i < curve.length; i++)
            {
                AnimationUtility.SetKeyLeftTangentMode(
                    curve, i, AnimationUtility.TangentMode.Linear);

                AnimationUtility.SetKeyRightTangentMode(
                    curve, i, AnimationUtility.TangentMode.Linear);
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
        internal static string GetMusclePropertyName(string muscleName)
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
    }
}

