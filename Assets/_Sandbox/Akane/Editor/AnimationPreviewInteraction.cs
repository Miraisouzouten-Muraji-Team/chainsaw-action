using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Project.EditorTools
{
    /// <summary>
    /// アニメーションプレビューのマウス操作、
    /// ボーン編集、キーフレーム保存を管理する。
    /// </summary>
    internal sealed partial class AnimationEditingPreview
    {
        private const float ORBIT_SPEED = 0.5f;
        private const float ROTATION_SPEED = 0.8f;
        private const float BONE_PICK_RADIUS = 10f;
        private const float RING_PICK_RADIUS = 7f;
        private const int RING_SEGMENTS = 48;

        private static readonly Color[] AxisColors =
        {
            new(.94f, .28f, .28f),
            new(.28f, .88f, .37f),
            new(.28f, .55f, 1f)
        };

        private static readonly Vector3[] Axes =
        {
            Vector3.right,
            Vector3.up,
            Vector3.forward
        };

        private enum DragMode
        {
            None,
            Orbit,
            Model,
            Pan,
            Bone,
            Effect
        }

        private readonly List<HumanBodyBones> boneIds = new();
        private readonly List<Transform> bones = new();
        private readonly List<string> boneNames = new();

        private float yaw = 30f;
        private float pitch = 8f;
        private float zoom = 1f;

        private float lastPreset = float.NaN;

        private Vector3 pan;

        private Quaternion modelRotation =
            Quaternion.identity;

        private int selectedBone = -1;

        private bool showBones = true;

        private DragMode dragMode;

        private int activeControl;
        private int activeAxis = -1;

        private Vector2 ringTangent;

        private Quaternion? poseOverride;

        private Transform SelectedTransform =>
            selectedBone >= 0 &&
            selectedBone < bones.Count
                ? bones[selectedBone]
                : null;

        private HumanBodyBones SelectedBone =>
            selectedBone >= 0 &&
            selectedBone < boneIds.Count
                ? boneIds[selectedBone]
                : HumanBodyBones.LastBone;

        internal bool HasPoseOverride =>
            poseOverride.HasValue;

        #region Bone Management

        /// <summary>
        /// Humanoid Avatarに割り当てられたボーンを取得する。
        /// </summary>
        private void BuildBoneList()
        {
            ClearBoneList();

            if (rig == null ||
                rig.avatar == null ||
                !rig.avatar.isHuman ||
                !rig.avatar.isValid)
            {
                return;
            }

            var entries =
                new List<(
                    HumanBodyBones id,
                    Transform bone,
                    string path)>();

            for (int i = 0;
                 i < (int)HumanBodyBones.LastBone;
                 i++)
            {
                var id = (HumanBodyBones)i;

                Transform bone =
                    rig.GetBoneTransform(id);

                if (bone == null)
                {
                    continue;
                }

                string path =
                    AnimationUtility.CalculateTransformPath(
                        bone,
                        rig.transform);

                entries.Add((id, bone, path));
            }

            foreach (var entry in
                entries.OrderBy(item => item.path))
            {
                boneIds.Add(entry.id);
                bones.Add(entry.bone);
                boneNames.Add(entry.path);
            }

            selectedBone =
                boneIds.IndexOf(
                    HumanBodyBones.RightUpperArm);

            if (selectedBone < 0 &&
                bones.Count > 0)
            {
                selectedBone = 0;
            }
        }

        private void ClearBoneList()
        {
            boneIds.Clear();
            bones.Clear();
            boneNames.Clear();

            selectedBone = -1;

            ClearPoseOverride();
        }

        /// <summary>
        /// 選択ボーンを変更する。
        /// 未保存の角度変更がある場合は確認する。
        /// </summary>
        private bool SelectBone(int index)
        {
            if (selectedBone == index)
            {
                return true;
            }

            if (index < 0 ||
                index >= bones.Count)
            {
                return false;
            }

            if (!TryLeavePendingPose())
            {
                return false;
            }

            selectedBone = index;

            ClearPoseOverride();

            return true;
        }

        private void ClearPoseOverride()
        {
            poseOverride = null;
        }

        /// <summary>
        /// サンプリングした姿勢に編集中の回転を適用する。
        /// </summary>
        private void ApplyPoseOverride()
        {
            Transform bone = SelectedTransform;

            if (bone != null &&
                poseOverride.HasValue)
            {
                bone.localRotation =
                    poseOverride.Value;
            }
        }

        private bool CanEditSelectedBone()
        {
            return SelectedTransform != null &&
                AnimationClipEditing.IsEditable(currentClip) &&
                AnimationBoneEditing.GetChannels(
                    currentClip,
                    SelectedBone).Length > 0;
        }

        internal float[] GetSelectedKeyTimes()
        {
            if (!IsBound)
            {
                return Array.Empty<float>();
            }

            return AnimationBoneEditing.GetKeyTimes(
                currentClip,
                SelectedBone);
        }

        #endregion

        #region Camera

        private void UpdatePresetAngle(float angle)
        {
            if (!float.IsNaN(lastPreset) &&
                Mathf.Approximately(lastPreset, angle))
            {
                return;
            }

            lastPreset = angle;

            yaw = angle;
            pitch = 8f;
        }

        /// <summary>
        /// カメラの角度、注視点、ズームを反映する。
        /// </summary>
        private void UpdateCamera(Rect area)
        {
            Camera camera = preview.camera;

            Quaternion rotation =
                Quaternion.Euler(
                    pitch,
                    yaw,
                    0f);

            float radius = Mathf.Max(
                framing.extents.magnitude,
                0.1f);

            Vector3 center =
                presentationRoot.transform.TransformPoint(
                    framing.center);

            center += pan;

            camera.transform.SetPositionAndRotation(
                center +
                rotation *
                (Vector3.back * radius * 3.5f),
                rotation);

            float aspect = Mathf.Max(
                0.1f,
                area.width /
                Mathf.Max(1f, area.height));

            camera.aspect = aspect;

            camera.orthographicSize =
                Mathf.Max(
                    framing.extents.y,
                    radius / aspect) *
                1.22f *
                zoom;

            camera.nearClipPlane =
                radius * 0.01f;

            camera.farClipPlane =
                radius * 8f;
        }

        /// <summary>
        /// プレビュー専用の表示設定を初期状態へ戻す。
        /// Animation Clipは変更しない。
        /// </summary>
        private void ResetView()
        {
            yaw =
                float.IsNaN(lastPreset)
                    ? 30f
                    : lastPreset;

            pitch = 8f;
            zoom = 1f;

            pan = Vector3.zero;

            modelRotation =
                Quaternion.identity;
        }

        #endregion

        #region Mouse Input

        /// <summary>
        /// プレビュー領域のマウス操作を処理する。
        /// </summary>
        private void HandlePreviewInput(
            Rect area,
            bool allowEdit,
            Action repaint)
        {
            Event input = Event.current;

            int control = GUIUtility.GetControlID(
                FocusType.Passive,
                area);

            EventType type =
                input.GetTypeForControl(control);

            // マウスホイールによるズーム。
            if (type == EventType.ScrollWheel &&
                area.Contains(input.mousePosition))
            {
                zoom *= Mathf.Exp(
                    input.delta.y * .04f);

                zoom = Mathf.Clamp(
                    zoom,
                    .15f,
                    5f);

                input.Use();

                repaint?.Invoke();

                return;
            }

            // ドラッグ開始。
            if (type == EventType.MouseDown &&
                area.Contains(input.mousePosition))
            {
                if (input.button == 0)
                {
                    if (!input.alt && TryBeginEffectDrag(area, input.mousePosition))
                    {
                        dragMode = DragMode.Effect;
                        repaint?.Invoke();
                    }
                    // ボーン回転リングを優先する。
                    else if (!input.alt &&
                        showBones &&
                        allowEdit &&
                        CanEditSelectedBone() &&
                        TryPickRing(
                            area,
                            input.mousePosition,
                            out activeAxis,
                            out ringTangent))
                    {
                        dragMode = DragMode.Bone;

                        poseOverride ??=
                            SelectedTransform.localRotation;
                    }
                    // ボーン選択。
                    else if (!input.alt &&
                             showBones &&
                             allowEdit &&
                             TryPickBone(
                                 area,
                                 input.mousePosition,
                                 out int index))
                    {
                        SelectBone(index);

                        input.Use();

                        repaint?.Invoke();

                        return;
                    }
                    else
                    {
                        dragMode = DragMode.Orbit;
                    }
                }
                else if (input.button == 1)
                {
                    dragMode = DragMode.Model;
                }
                else if (input.button == 2)
                {
                    dragMode = DragMode.Pan;
                }
                else
                {
                    return;
                }

                GUIUtility.hotControl = control;
                activeControl = control;

                input.Use();

                return;
            }

            // ドラッグ中。
            if (type == EventType.MouseDrag &&
                GUIUtility.hotControl == control)
            {
                switch (dragMode)
                {
                    case DragMode.Orbit:
                        RotateCamera(input.delta);
                        break;

                    case DragMode.Model:
                        RotateModel(input.delta);
                        break;

                    case DragMode.Pan:
                        PanCamera(
                            area,
                            input.delta);
                        break;

                    case DragMode.Bone:
                        if (allowEdit)
                        {
                            RotateBone(input.delta);
                        }
                        break;
                    case DragMode.Effect:
                        DragEffect(input.mousePosition);
                        break;
                }

                input.Use();

                repaint?.Invoke();

                return;
            }

            // ドラッグ終了。
            if (dragMode == DragMode.Effect && input.type == EventType.KeyDown && input.keyCode == KeyCode.Escape)
            {
                ReleasePreviewControl();
                input.Use();
                repaint?.Invoke();
                return;
            }

            if (type == EventType.MouseUp &&
                GUIUtility.hotControl == control)
            {
                if (dragMode == DragMode.Effect)
                    SaveEffectOffset();

                ReleasePreviewControl();

                input.Use();

                repaint?.Invoke();
            }
        }

        private void RotateCamera(Vector2 delta)
        {
            yaw += delta.x * ORBIT_SPEED;

            pitch = Mathf.Clamp(
                pitch + delta.y * ORBIT_SPEED,
                -89f,
                89f);
        }

        private void RotateModel(Vector2 delta)
        {
            Quaternion horizontal =
                Quaternion.AngleAxis(
                    delta.x * ORBIT_SPEED,
                    preview.camera.transform.up);

            Quaternion vertical =
                Quaternion.AngleAxis(
                    delta.y * ORBIT_SPEED,
                    preview.camera.transform.right);

            modelRotation =
                horizontal *
                vertical *
                modelRotation;
        }

        private void PanCamera(
            Rect area,
            Vector2 delta)
        {
            float scale =
                preview.camera.orthographicSize *
                2f /
                Mathf.Max(1f, area.height);

            pan -=
                preview.camera.transform.right *
                delta.x *
                scale;

            pan +=
                preview.camera.transform.up *
                delta.y *
                scale;
        }

        private void RotateBone(Vector2 delta)
        {
            if (SelectedTransform == null ||
                activeAxis < 0 ||
                activeAxis >= Axes.Length)
            {
                return;
            }

            float angle =
                Vector2.Dot(
                    delta,
                    ringTangent) *
                ROTATION_SPEED;

            Quaternion rotation =
                poseOverride ??
                SelectedTransform.localRotation;

            poseOverride =
                rotation *
                Quaternion.AngleAxis(
                    angle,
                    Axes[activeAxis]);
        }

        private void ReleasePreviewControl()
        {
            if (activeControl != 0 &&
                GUIUtility.hotControl == activeControl)
            {
                GUIUtility.hotControl = 0;
            }

            activeControl = 0;
            activeAxis = -1;
            effectOffsetDraft = null;

            dragMode = DragMode.None;
        }

        #endregion

        #region Picking

        /// <summary>
        /// ワールド座標をプレビュー上のGUI座標へ変換する。
        /// </summary>
        private bool TryProject(
            Rect area,
            Vector3 world,
            out Vector2 point)
        {
            Vector3 viewport =
                preview.camera.WorldToViewportPoint(world);

            point = new Vector2(
                area.x + viewport.x * area.width,
                area.y + (1f - viewport.y) * area.height);

            return viewport.z > 0f;
        }

        /// <summary>
        /// マウスカーソルに最も近いボーンを取得する。
        /// </summary>
        private bool TryPickBone(
            Rect area,
            Vector2 mouse,
            out int index)
        {
            index = -1;

            float nearest = BONE_PICK_RADIUS;

            for (int i = 0; i < bones.Count; i++)
            {
                if (!TryProject(
                        area,
                        bones[i].position,
                        out Vector2 point) ||
                    !area.Contains(point))
                {
                    continue;
                }

                float distance =
                    Vector2.Distance(point, mouse);

                if (distance > nearest)
                {
                    continue;
                }

                nearest = distance;
                index = i;
            }

            return index >= 0;
        }

        /// <summary>
        /// 指定軸の回転リングをGUI座標で生成する。
        /// </summary>
        private Vector3[] BuildRing(
            Rect area,
            int axis)
        {
            Transform bone = SelectedTransform;

            if (bone == null)
            {
                return Array.Empty<Vector3>();
            }

            Vector3 normal =
                bone.rotation * Axes[axis];

            Vector3 tangent =
                bone.rotation *
                Axes[(axis + 1) % 3];

            Vector3 bitangent =
                Vector3.Cross(
                    normal,
                    tangent).normalized;

            float radius =
                preview.camera.orthographicSize *
                2f *
                36f /
                Mathf.Max(1f, area.height);

            var points =
                new Vector3[RING_SEGMENTS + 1];

            for (int i = 0;
                 i <= RING_SEGMENTS;
                 i++)
            {
                float angle =
                    i / (float)RING_SEGMENTS *
                    Mathf.PI *
                    2f;

                Vector3 world =
                    bone.position +
                    (tangent * Mathf.Cos(angle) +
                     bitangent * Mathf.Sin(angle)) *
                    radius;

                TryProject(
                    area,
                    world,
                    out Vector2 point);

                points[i] = point;
            }

            return points;
        }

        /// <summary>
        /// マウスが回転リング上にあるか判定する。
        /// </summary>
        private bool TryPickRing(
            Rect area,
            Vector2 mouse,
            out int axis,
            out Vector2 tangent)
        {
            axis = -1;
            tangent = Vector2.zero;

            float nearest = RING_PICK_RADIUS;

            for (int i = 0; i < 3; i++)
            {
                Vector3[] points =
                    BuildRing(area, i);

                for (int j = 0;
                     j < points.Length - 1;
                     j++)
                {
                    Vector2 start = points[j];
                    Vector2 end = points[j + 1];

                    if (!area.Contains(start) ||
                        !area.Contains(end))
                    {
                        continue;
                    }

                    Vector2 segment =
                        end - start;

                    if (segment.sqrMagnitude < .0001f)
                    {
                        continue;
                    }

                    float t = Mathf.Clamp01(
                        Vector2.Dot(
                            mouse - start,
                            segment) /
                        segment.sqrMagnitude);

                    Vector2 closest =
                        start + segment * t;

                    float distance =
                        Vector2.Distance(
                            mouse,
                            closest);

                    if (distance > nearest)
                    {
                        continue;
                    }

                    nearest = distance;
                    axis = i;
                    tangent = segment.normalized;
                }
            }

            return axis >= 0;
        }

        #endregion

        #region Bone Drawing

        /// <summary>
        /// ボーンの接続線、選択位置、回転リングを描画する。
        /// </summary>
        private void DrawBoneOverlay(
            Rect area,
            bool allowEdit)
        {
            if (!showBones ||
                bones.Count == 0)
            {
                return;
            }

            Handles.BeginGUI();

            Color previousColor = Handles.color;

            try
            {
                DrawBoneConnections(area);

                if (allowEdit &&
                    CanEditSelectedBone())
                {
                    DrawRotationRings(area);
                }

                DrawSelectedBoneLabel(area);
            }
            finally
            {
                Handles.color = previousColor;

                Handles.EndGUI();
            }
        }

        private void DrawBoneConnections(Rect area)
        {
            for (int i = 0; i < bones.Count; i++)
            {
                Transform bone = bones[i];

                if (!TryProject(
                        area,
                        bone.position,
                        out Vector2 point) ||
                    !area.Contains(point))
                {
                    continue;
                }

                bool isSelected =
                    i == selectedBone;

                Handles.color =
                    isSelected
                        ? Color.cyan
                        : new Color(
                            1f,
                            .78f,
                            .32f,
                            .8f);

                Transform parent =
                    bone.parent;

                while (parent != null &&
                       !bones.Contains(parent))
                {
                    parent = parent.parent;
                }

                if (parent != null &&
                    TryProject(
                        area,
                        parent.position,
                        out Vector2 parentPoint) &&
                    area.Contains(parentPoint))
                {
                    Handles.DrawAAPolyLine(
                        2f,
                        parentPoint,
                        point);
                }

                float size =
                    isSelected ? 8f : 5f;

                EditorGUI.DrawRect(
                    new Rect(
                        point.x - size * .5f,
                        point.y - size * .5f,
                        size,
                        size),
                    Handles.color);
            }
        }

        private void DrawRotationRings(Rect area)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                Handles.color =
                    activeAxis == axis
                        ? Color.yellow
                        : AxisColors[axis];

                Vector3[] points =
                    BuildRing(area, axis);

                for (int i = 0;
                     i < points.Length - 1;
                     i++)
                {
                    if (!area.Contains(points[i]) ||
                        !area.Contains(points[i + 1]))
                    {
                        continue;
                    }

                    Handles.DrawAAPolyLine(
                        2.5f,
                        points[i],
                        points[i + 1]);
                }
            }
        }

        private void DrawSelectedBoneLabel(Rect area)
        {
            if (SelectedTransform == null ||
                !TryProject(
                    area,
                    SelectedTransform.position,
                    out Vector2 point) ||
                !area.Contains(point))
            {
                return;
            }

            GUI.Label(
                new Rect(
                    point.x + 10f,
                    point.y - 18f,
                    180f,
                    20f),
                SelectedBone.ToString(),
                EditorStyles.whiteMiniLabel);
        }

        #endregion

        #region Bone Editor GUI

        /// <summary>
        /// ボーン選択、回転角度、キーフレーム操作を描画する。
        /// </summary>
        internal void DrawBoneEditor(
            bool playing,
            Action repaint)
        {
            EditorGUILayout.LabelField(
                "ボーン編集",
                EditorStyles.boldLabel);

            showBones =
                EditorGUILayout.Toggle(
                    "ボーン表示",
                    showBones);

            if (GUILayout.Button("表示リセット"))
            {
                ResetView();

                repaint?.Invoke();
            }

            if (bones.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "Humanoidボーンがありません。",
                    MessageType.Info);

                return;
            }

            using (new EditorGUI.DisabledScope(playing))
            {
                int next =
                    EditorGUILayout.Popup(
                        selectedBone,
                        boneNames.ToArray());

                if (next != selectedBone)
                {
                    if (SelectBone(next))
                    {
                        repaint?.Invoke();
                    }
                }
            }

            Transform bone = SelectedTransform;

            if (bone == null)
            {
                return;
            }

            EditorGUILayout.LabelField(
                SelectedBone.ToString(),
                EditorStyles.boldLabel);

            bool canEdit =
                !playing &&
                CanEditSelectedBone();

            Quaternion rotation =
                poseOverride ??
                bone.localRotation;

            Vector3 euler =
                rotation.eulerAngles;

            euler.x = Mathf.DeltaAngle(0f, euler.x);
            euler.y = Mathf.DeltaAngle(0f, euler.y);
            euler.z = Mathf.DeltaAngle(0f, euler.z);

            using (new EditorGUI.DisabledScope(!canEdit))
            {
                EditorGUI.BeginChangeCheck();

                Vector3 nextEuler =
                    EditorGUILayout.Vector3Field(
                        "ローカル回転",
                        euler);

                if (EditorGUI.EndChangeCheck())
                {
                    if (float.IsFinite(nextEuler.x) &&
                        float.IsFinite(nextEuler.y) &&
                        float.IsFinite(nextEuler.z))
                    {
                        poseOverride =
                            Quaternion.Euler(nextEuler);

                        repaint?.Invoke();
                    }
                }

                EditorGUILayout.Space();

                bool hasKey =
                    AnimationBoneEditing.HasKey(
                        currentClip,
                        SelectedBone,
                        sampledTime);

                int currentFrame =
                    AnimationClipEditing.FrameAt(
                        currentClip,
                        sampledTime);

                EditorGUILayout.LabelField(
                    $"フレーム : {currentFrame} F");

                EditorGUILayout.LabelField(
                    hasKey
                        ? "キーフレームあり"
                        : "キーフレームなし",
                    EditorStyles.miniLabel);

                // 現在フレームのポーズを即時保存する。
                if (GUILayout.Button(
                    hasKey
                        ? "キーフレームを更新"
                        : "キーフレームを追加"))
                {
                    if (SaveRotationKey())
                    {
                        repaint?.Invoke();
                    }
                }

                // 未保存ポーズがある場合は、
                // 意図しないキー削除を防止する。
                using (new EditorGUI.DisabledScope(
                    !hasKey ||
                    HasPoseOverride ||
                    sampledTime <= 0f ||
                    sampledTime >= currentClip.length))
                {
                    if (GUILayout.Button("キーを削除"))
                    {
                        DeleteRotationKey();

                        repaint?.Invoke();
                    }
                }

                using (new EditorGUI.DisabledScope(
                    !HasPoseOverride))
                {
                    if (GUILayout.Button(
                        "ポーズ変更を破棄"))
                    {
                        ClearPoseOverride();

                        repaint?.Invoke();
                    }
                }
            }

            DrawPoseStatus();

            EditorGUILayout.Space();

            DrawMouseHelp();
        }

        private void DrawPoseStatus()
        {
            if (HasPoseOverride)
            {
                EditorGUILayout.HelpBox(
                    "未保存のポーズ変更があります。\n" +
                    "キーを追加・更新するか、" +
                    "上書き保存を押してください。",
                    MessageType.Warning);
            }

            if (!AnimationClipEditing.IsEditable(currentClip))
            {
                EditorGUILayout.HelpBox(
                    "読み取り専用クリップです。" +
                    "別名で保存してから編集してください。",
                    MessageType.Info);
            }
            else if (!CanEditSelectedBone())
            {
                EditorGUILayout.HelpBox(
                    "このボーンには編集可能な" +
                    "Muscleカーブがありません。",
                    MessageType.Info);
            }
        }

        private static void DrawMouseHelp()
        {
            EditorGUILayout.LabelField(
                "左ドラッグ：カメラ回転",
                EditorStyles.miniLabel);

            EditorGUILayout.LabelField(
                "右ドラッグ：モデル回転",
                EditorStyles.miniLabel);

            EditorGUILayout.LabelField(
                "中ドラッグ：平行移動",
                EditorStyles.miniLabel);

            EditorGUILayout.LabelField(
                "ホイール：ズーム",
                EditorStyles.miniLabel);

            EditorGUILayout.LabelField(
                "ボーンクリック：ボーン選択",
                EditorStyles.miniLabel);

            EditorGUILayout.LabelField(
                "回転リング：ボーン回転",
                EditorStyles.miniLabel);

            EditorGUILayout.LabelField(
                "Alt + 左ドラッグ：カメラ回転",
                EditorStyles.miniLabel);
        }

        #endregion

        #region Pose Saving

        /// <summary>
        /// 現在のボーン角度をキーフレームとして保存する。
        /// 既存の.animを直接更新する。
        /// </summary>
        private bool SaveRotationKey()
        {
            if (!CanEditSelectedBone())
            {
                return false;
            }

            try
            {
                // クリップをサンプリングした後、
                // 編集中のボーン回転を適用する。
                SamplePose();

                // 表示用モデル回転を保存データに含めない。
                presentationRoot.transform.rotation =
                    Quaternion.identity;

                AnimationBoneEditing.WriteRotationKey(
                    currentClip,
                    rig,
                    SelectedBone,
                    sampledTime);

                ClearPoseOverride();

                // 保存されたクリップでプレビューを再生成する。
                ReloadPreviewClip();

                return true;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);

                EditorUtility.DisplayDialog(
                    "保存エラー",
                    exception.Message,
                    "OK");

                return false;
            }
            finally
            {
                if (presentationRoot != null)
                {
                    presentationRoot.transform.rotation =
                        modelRotation;
                }
            }
        }

        private bool DeleteRotationKey()
        {
            if (!CanEditSelectedBone() ||
                HasPoseOverride)
            {
                return false;
            }

            try
            {
                bool deleted =
                    AnimationBoneEditing.DeleteRotationKey(
                        currentClip,
                        SelectedBone,
                        sampledTime);

                if (deleted)
                {
                    ReloadPreviewClip();
                }

                return deleted;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);

                EditorUtility.DisplayDialog(
                    "キーを削除できませんでした",
                    exception.Message,
                    "OK");

                return false;
            }
        }

        /// <summary>
        /// ウィンドウ側の上書き保存から、
        /// 現在編集中のポーズを保存する。
        /// </summary>
        internal bool TrySavePendingPose(
            AnimationClip clip,
            float seconds)
        {
            if (!HasPoseOverride)
            {
                return true;
            }

            if (!IsBound ||
                currentClip != clip ||
                clip == null)
            {
                return false;
            }

            float frameTime =
                AnimationClipEditing.TimeAt(
                    clip,
                    AnimationClipEditing.FrameAt(
                        clip,
                        seconds));

            // 異なるフレームへ誤って保存することを防止する。
            if (Mathf.Abs(
                    sampledTime - frameTime) > .0001f)
            {
                return false;
            }

            return SaveRotationKey();
        }

        /// <summary>
        /// フレームやボーンを切り替える前に、
        /// 未保存のポーズを保存するか確認する。
        /// </summary>
        internal bool TryLeavePendingPose()
        {
            if (!HasPoseOverride)
            {
                return true;
            }

            int result =
                EditorUtility.DisplayDialogComplex(
                    "未保存のポーズ",
                    "現在のボーン角度が保存されていません。\n\n" +
                    $"ボーン：{SelectedBone}\n" +
                    $"フレーム：{AnimationClipEditing.FrameAt(currentClip, sampledTime)} F\n\n" +
                    "変更をキーフレームに保存しますか？",
                    "保存して続行",
                    "キャンセル",
                    "破棄して続行");

            switch (result)
            {
                // 保存。
                case 0:
                    return SaveRotationKey();

                // キャンセル。
                case 1:
                    return false;

                // 破棄。
                case 2:
                    ClearPoseOverride();

                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Animation Clipの編集内容を
        /// プレビュー用PlayableGraphへ反映する。
        /// </summary>
        private void ReloadPreviewClip()
        {
            if (!graph.IsValid() ||
                rig == null ||
                currentClip == null)
            {
                return;
            }

            graph.Destroy();

            presentationRoot.transform.rotation =
                Quaternion.identity;

            rig.Rebind();

            graph =
                PlayableGraph.Create(
                    "Animation Editor Preview");

            graph.SetTimeUpdateMode(
                DirectorUpdateMode.Manual);

            playable =
                AnimationClipPlayable.Create(
                    graph,
                    currentClip);

            playable.SetApplyFootIK(false);
            playable.SetApplyPlayableIK(false);

            var output =
                AnimationPlayableOutput.Create(
                    graph,
                    "Preview",
                    rig);

            output.SetSourcePlayable(playable);

            graph.Play();

            ClearPoseOverride();

            SamplePose();
        }

        #endregion
    }
}
