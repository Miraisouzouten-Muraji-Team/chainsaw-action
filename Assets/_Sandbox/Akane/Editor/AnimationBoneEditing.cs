using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Project.EditorTools
{
    /// <summary>
    /// Humanoid Animation Clipのボーン単位の編集を行う。
    /// </summary>
    internal static class AnimationBoneEditing
    {
        private const float KEY_TIME_TOLERANCE = 0.0001f;

        internal readonly struct MuscleChannel
        {
            public readonly int Index;
            public readonly EditorCurveBinding Binding;

            public MuscleChannel(
                int index,
                EditorCurveBinding binding)
            {
                Index = index;
                Binding = binding;
            }
        }

        /// <summary>
        /// 選択したボーンに対応するMuscleカーブを取得する。
        /// </summary>
        internal static MuscleChannel[] GetChannels(
            AnimationClip clip,
            HumanBodyBones bone)
        {
            if (clip == null || !clip.humanMotion ||
                bone == HumanBodyBones.LastBone)
            {
                return Array.Empty<MuscleChannel>();
            }

            var channels = new List<MuscleChannel>();

            for (int axis = 0; axis < 3; axis++)
            {
                int index =
                    HumanTrait.MuscleFromBone(
                        (int)bone,
                        axis);

                if (index < 0)
                {
                    continue;
                }

                string muscleName =
                    HumanTrait.MuscleName[index];

                string propertyName =
                    TimelineHumanoidCurveWriter
                        .GetMusclePropertyName(muscleName);

                EditorCurveBinding binding =
                    EditorCurveBinding.FloatCurve(
                        string.Empty,
                        typeof(Animator),
                        propertyName);

                // 未登録のカーブを不用意に生成しない。
                // 既存モーションへの影響を防止する。
                if (AnimationUtility.GetEditorCurve(
                        clip, binding) == null)
                {
                    return Array.Empty<MuscleChannel>();
                }

                channels.Add(
                    new MuscleChannel(index, binding));
            }

            return channels.ToArray();
        }

        /// <summary>
        /// 選択ボーンに存在するキーの時刻を取得する。
        /// </summary>
        internal static float[] GetKeyTimes(
            AnimationClip clip,
            HumanBodyBones bone)
        {
            return GetChannels(clip, bone)
                .SelectMany(channel =>
                    AnimationUtility.GetEditorCurve(
                        clip,
                        channel.Binding).keys)
                .Select(key => key.time)
                .Distinct()
                .OrderBy(time => time)
                .ToArray();
        }

        internal static bool HasKey(
            AnimationClip clip,
            HumanBodyBones bone,
            float time)
        {
            return GetKeyTimes(clip, bone).Any(
                keyTime =>
                    Mathf.Abs(keyTime - time)
                    <= KEY_TIME_TOLERANCE);
        }

        /// <summary>
        /// 現在のHumanoidポーズからMuscle値を取得し、
        /// 選択ボーンのキーを追加または更新する。
        /// </summary>
        internal static void WriteRotationKey(
            AnimationClip clip,
            Animator animator,
            HumanBodyBones bone,
            float time)
        {
            ValidateClip(clip);

            if (animator == null ||
                animator.avatar == null ||
                !animator.avatar.isValid ||
                !animator.avatar.isHuman)
            {
                throw new InvalidOperationException(
                    "有効なHumanoid Avatarが必要です。");
            }

            MuscleChannel[] channels =
                GetChannels(clip, bone);

            if (channels.Length == 0)
            {
                throw new InvalidOperationException(
                    "編集可能なMuscleカーブがありません。");
            }

            var pose = new HumanPose();

            using (var handler = new HumanPoseHandler(
                animator.avatar,
                animator.transform))
            {
                handler.GetHumanPose(ref pose);
            }

            var bindings =
                new EditorCurveBinding[channels.Length];

            var curves =
                new AnimationCurve[channels.Length];

            time = Mathf.Clamp(
                time,
                0f,
                clip.length);

            for (int i = 0; i < channels.Length; i++)
            {
                MuscleChannel channel = channels[i];

                AnimationCurve curve =
                    AnimationUtility.GetEditorCurve(
                        clip,
                        channel.Binding);

                float value =
                    pose.muscles[channel.Index];

                if (!float.IsFinite(value))
                {
                    throw new InvalidOperationException(
                        "Muscle値が不正です。");
                }

                SetKey(curve, time, value);

                bindings[i] = channel.Binding;
                curves[i] = curve;
            }

            Undo.RecordObject(
                clip,
                $"Edit {bone} Rotation");

            AnimationUtility.SetEditorCurves(
                clip,
                bindings,
                curves);

            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);
        }

        /// <summary>
        /// 選択ボーンの指定フレームにあるキーを削除する。
        /// </summary>
        internal static bool DeleteRotationKey(
            AnimationClip clip,
            HumanBodyBones bone,
            float time)
        {
            ValidateClip(clip);

            // クリップ長が変化しないよう、
            // 両端のキーは保護する。
            if (time <= KEY_TIME_TOLERANCE ||
                time >= clip.length - KEY_TIME_TOLERANCE)
            {
                return false;
            }

            MuscleChannel[] channels =
                GetChannels(clip, bone);

            var bindings =
                new List<EditorCurveBinding>();

            var curves =
                new List<AnimationCurve>();

            foreach (MuscleChannel channel in channels)
            {
                AnimationCurve curve =
                    AnimationUtility.GetEditorCurve(
                        clip,
                        channel.Binding);

                int keyIndex =
                    FindKey(curve, time);

                if (keyIndex < 0 ||
                    curve.length <= 1)
                {
                    continue;
                }

                curve.RemoveKey(keyIndex);

                bindings.Add(channel.Binding);
                curves.Add(curve);
            }

            if (bindings.Count == 0)
            {
                return false;
            }

            Undo.RecordObject(
                clip,
                $"Delete {bone} Rotation Key");

            AnimationUtility.SetEditorCurves(
                clip,
                bindings.ToArray(),
                curves.ToArray());

            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);

            return true;
        }

        private static void SetKey(
            AnimationCurve curve,
            float time,
            float value)
        {
            int index = FindKey(curve, time);

            if (index >= 0)
            {
                Keyframe key = curve.keys[index];
                key.value = value;

                curve.MoveKey(index, key);

                return;
            }

            index = curve.AddKey(
                new Keyframe(time, value));

            if (index < 0)
            {
                return;
            }

            AnimationUtility.SetKeyLeftTangentMode(
                curve,
                index,
                AnimationUtility.TangentMode.ClampedAuto);

            AnimationUtility.SetKeyRightTangentMode(
                curve,
                index,
                AnimationUtility.TangentMode.ClampedAuto);
        }

        private static int FindKey(
            AnimationCurve curve,
            float time)
        {
            for (int i = 0; i < curve.length; i++)
            {
                if (Mathf.Abs(
                        curve.keys[i].time - time)
                    <= KEY_TIME_TOLERANCE)
                {
                    return i;
                }
            }

            return -1;
        }

        private static void ValidateClip(AnimationClip clip)
        {
            if (!AnimationClipEditing.IsEditable(clip))
            {
                throw new InvalidOperationException(
                    "編集可能な.animファイルを指定してください。");
            }

            if (!clip.humanMotion)
            {
                throw new InvalidOperationException(
                    "Humanoid Animation Clipが必要です。");
            }
        }
    }
}
