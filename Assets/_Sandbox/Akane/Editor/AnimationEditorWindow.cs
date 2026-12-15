using System;
using System.Collections.Generic;
using System.Linq;
using Project.InGame.Boss;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Project.EditorTools
{
    /// <summary>
    /// アニメーションの再生、ポーズ編集、イベント編集、
    /// クリップ保存、Animator設定を行うエディタ。
    /// </summary>
    public sealed class AnimationEditorWindow : EditorWindow
    {
        private const string PLAYER_PREFAB =
            "Assets/_Sandbox/Muraji/Prefabs/Player/Player 1.prefab";

        private const string BOSS_PREFAB =
            "Assets/_Sandbox/Akane/Prefabs/InGame/TestBoss.prefab";

        private static readonly Color Accent =
            new(.30f, .82f, .77f);

        private static readonly Color Marker =
            new(.96f, .68f, .30f);

        private static readonly Color Track =
            new(.16f, .186f, .21f);

        private static readonly Dictionary<string, string> ActionNames = new()
        {
            ["Idle"] = "待機",
            ["Idle_NoShield"] = "待機（盾なし）",
            ["Run"] = "走る",
            ["Turn"] = "振り向き",
            ["Jump"] = "ジャンプ",
            ["Doublejump"] = "二段ジャンプ",
            ["Kickjump"] = "壁ジャンプ",
            ["Landing"] = "落下・着地",
            ["Hurt"] = "被弾",
            ["Rebound"] = "リバウンド",
            ["Slash1"] = "弱攻撃 1",
            ["Slash2"] = "弱攻撃 2",
            ["Slash3"] = "弱攻撃 3",
            ["Digging"] = "食い込み",
            ["MoveForward"] = "スラスター前進",
            ["MoveBackward"] = "スラスター後退",
            ["MoveBackward_NoShield"] = "スラスター後退（盾なし）",
            ["LandForward"] = "前進から着地",
            ["LandBackward"] = "後退から着地",
            ["ShieldBash"] = "盾打ち込み",
            ["ShieldThrow"] = "盾投げ",
            ["Thrust"] = "突き",
            ["Thrust_NoShield"] = "突き（盾なし）",
            ["VerticalSlash"] = "縦切り",
            ["VerticalSlash_NoShield"] = "縦切り（盾なし）",
            ["Laser"] = "ビーム",
            ["Laser_NoShield"] = "ビーム（盾なし）",
            ["Dead"] = "死亡"
        };

        private static readonly Dictionary<string, string> EventNames = new()
        {
            ["OnFallHoldFrame"] = "落下ポーズ保持",
            ["OnJumpHoldFrame"] = "ジャンプポーズ保持",
            ["EnableAttackHitBox"] = "当たり判定を開始",
            ["DisableAttackHitBox"] = "当たり判定を終了",
            ["OnWeakAttackSwing"] = "振り抜き判定",
            ["OnWeakAttackEffect"] = "弱攻撃エフェクト",
            ["PlayAttackTrail"] = "斬撃トレイルを開始",
            ["StopAttackTrail"] = "斬撃トレイルを終了",
            ["OnBossAnimationEvent"] = "ボスの攻撃タイミング",
            ["OnBossEffect"] = "ボスのエフェクト"
        };

        private static readonly (string field, string label)[] PlayerActions =
        {
            ("idleState", "待機"),
            ("jumpState", "ジャンプ"),
            ("doubleJumpState", "二段ジャンプ"),
            ("wallJumpState", "壁ジャンプ"),
            ("fallState", "落下・着地"),
            ("hurtState", "被弾"),
            ("slash1State", "弱攻撃 1"),
            ("slash2State", "弱攻撃 2"),
            ("slash3State", "弱攻撃 3"),
            ("airSlashState", "空中弱攻撃"),
            ("diggingState", "食い込み"),
            ("wallDiggingState", "壁食い込み"),
            ("ceilingDiggingState", "天井食い込み"),
            ("enemyDiggingState", "敵食い込み"),
            ("enemyDiggingJumpState", "敵食い込みジャンプ")
        };

        [SerializeField] private Animator target;
        [SerializeField] private AnimatorState selected;
        [SerializeField] private int view;
        [SerializeField] private int playbackFps = 60;
        [SerializeField] private bool repeatPreview;
        [SerializeField] private bool showClipManagement;

        private AnimationEditingPreview preview;

        private Vector2 listScroll;
        private Vector2 detailScroll;

        private string search = "";
        private string status;
        private string previewError;

        private AnimationClip draftClip;
        private float draftSpeed;
        private bool draftLoop;

        private Motion savedMotion;
        private float savedSpeed;

        private float time;
        private double lastUpdate;
        private bool playing;

        private int firstFrame;
        private int lastFrame;

        private int selectedEvent = -1;
        private bool addingEvent;

        private string newEventName;
        private AnimationEvent newEvent = new();

        private bool ClipChanged =>
            savedMotion is not BlendTree &&
            draftClip != savedMotion;

        private bool SpeedChanged =>
            draftSpeed != savedSpeed;

        private bool RangeChanged =>
            draftClip != null &&
            (firstFrame > 0 ||
             lastFrame < AnimationClipEditing.LastFrame(draftClip));

        private bool LoopChanged =>
            draftClip != null &&
            draftLoop != draftClip.isLooping;

        private bool HasPendingPose =>
            preview?.HasPoseOverride == true;

        private bool HasClipChanges =>
            draftClip != null &&
            (HasPendingPose ||
             LoopChanged ||
             EditorUtility.IsDirty(draftClip));

        private bool HasStateDraft =>
            selected != null &&
            (ClipChanged || SpeedChanged);

        private bool HasDraft =>
            HasStateDraft || HasClipChanges;

        private float RangeStart =>
            draftClip != null
                ? AnimationClipEditing.TimeAt(draftClip, firstFrame)
                : 0f;

        private float RangeEnd =>
            draftClip != null
                ? AnimationClipEditing.TimeAt(draftClip, lastFrame)
                : 0f;

        [MenuItem("Tools/Animation/Animation Editor")]
        public static void Open()
        {
            var window =
                GetWindow<AnimationEditorWindow>("Animation Editor");

            window.minSize = new Vector2(1080f, 580f);

            window.SetTarget(
                FindRig(Selection.activeGameObject) ??
                window.target ??
                PresetRig(PLAYER_PREFAB));
        }

        #region Lifecycle

        private void OnEnable()
        {
            EditorApplication.update += Advance;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            Undo.undoRedoPerformed += OnUndo;

            ReloadSelection();
        }

        private void OnDisable()
        {
            EditorApplication.update -= Advance;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            Undo.undoRedoPerformed -= OnUndo;

            DisposePreview();
        }

        private void OnFocus()
        {
            if (selected != null &&
                !HasDraft &&
                (selected.motion != savedMotion ||
                 selected.speed != savedSpeed))
            {
                ReloadSelection();
            }
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            playing = false;

            DisposePreview();

            Repaint();
        }

        private void OnUndo()
        {
            float previousTime = time;
            AnimationClip previousClip = draftClip;
            AnimationEvent previousEffect = SelectedBossEffect(
                previousClip != null ? AnimationUtility.GetAnimationEvents(previousClip) : Array.Empty<AnimationEvent>());

            bool preserveDraft =
                HasStateDraft || LoopChanged;

            DisposePreview();

            if (!preserveDraft)
            {
                ReloadSelection();

                Seek(previousTime);
                if (previousEffect != null && draftClip == previousClip)
                {
                    selectedEvent = Array.FindIndex(AnimationUtility.GetAnimationEvents(draftClip), marker =>
                        marker.functionName == previousEffect.functionName &&
                        marker.objectReferenceParameter == previousEffect.objectReferenceParameter &&
                        Mathf.Approximately(marker.time, previousEffect.time));
                }
            }
            else
            {
                Repaint();
            }
        }

        private void DisposePreview()
        {
            preview?.Dispose();
            preview = null;
            previewError = null;
        }

        #endregion

        #region Target And Clip

        private static Animator PresetRig(string path)
        {
            return FindRig(
                AssetDatabase.LoadAssetAtPath<GameObject>(path));
        }

        private static Animator FindRig(GameObject root)
        {
            if (root == null)
            {
                return null;
            }

            if (root.TryGetComponent<Animator>(out var animator) &&
                animator.runtimeAnimatorController != null)
            {
                return animator;
            }

            var player =
                root.GetComponentInChildren<PlayerAnimator>(true);

            if (player != null &&
                player.TryGetComponent(out animator))
            {
                return animator;
            }

            var boss =
                root.GetComponentInChildren<BossController>(true);

            if (boss != null && boss.Animator != null)
            {
                return boss.Animator;
            }

            var rigs =
                root.GetComponentsInChildren<Animator>(true)
                    .Where(item => item.runtimeAnimatorController != null)
                    .Take(2)
                    .ToArray();

            if (rigs.Length == 1)
            {
                return rigs[0];
            }

            return rigs.Length == 0
                ? root.GetComponentInParent<Animator>(true)
                : null;
        }

        private AnimatorController GetController()
        {
            return target != null
                ? target.runtimeAnimatorController as AnimatorController
                : null;
        }

        private void SetTarget(Animator next)
        {
            if (target == next || !CanSwitch())
            {
                return;
            }

            target = next;
            selected = null;

            search = "";

            DisposePreview();
            ReloadSelection();
        }

        private void ReloadSelection()
        {
            playing = false;
            time = 0f;

            selectedEvent = -1;
            status = null;
            previewError = null;

            savedMotion =
                selected != null
                    ? selected.motion
                    : null;

            savedSpeed =
                selected != null
                    ? selected.speed
                    : 1f;

            SetDraftClip(savedMotion as AnimationClip);

            draftSpeed = savedSpeed;

            Repaint();
        }

        private void SetDraftClip(AnimationClip clip)
        {
            DisposePreview();

            draftClip = clip;

            firstFrame = 0;

            lastFrame =
                clip != null
                    ? AnimationClipEditing.LastFrame(clip)
                    : 0;

            draftLoop =
                clip != null && clip.isLooping;

            time = 0f;
            playing = false;

            selectedEvent = -1;
            addingEvent = false;

            previewError = null;
        }

        /// <summary>
        /// 未保存のポーズを残したまま編集対象が変わらないようにする。
        /// </summary>
        private bool CanLeavePose()
        {
            return preview == null ||
                   preview.TryLeavePendingPose();
        }

        /// <summary>
        /// モデルやステートの変更前に未反映設定を確認する。
        /// 保存済みのキーやイベントは取り消さない。
        /// </summary>
        private bool CanSwitch()
        {
            if (HasStateDraft || LoopChanged)
            {
                bool discard = EditorUtility.DisplayDialog(
                    "未反映の設定",
                    "クリップの割り当て、再生速度、" +
                    "ループ設定などに未反映の変更があります。\n\n" +
                    "未反映の設定を破棄して切り替えますか？",
                    "切り替える",
                    "編集を続ける");

                if (!discard)
                {
                    return false;
                }
            }

            return CanLeavePose();
        }

        /// <summary>
        /// 編集クリップだけを切り替える場合の確認。
        /// Animatorの再生速度設定は維持する。
        /// </summary>
        private bool CanSwitchClip()
        {
            if (LoopChanged)
            {
                bool discard = EditorUtility.DisplayDialog(
                    "未保存のループ設定",
                    "ループ設定の変更を破棄して切り替えますか？",
                    "切り替える",
                    "編集を続ける");

                if (!discard)
                {
                    return false;
                }
            }

            return CanLeavePose();
        }

        #endregion

        #region Window GUI

        private void OnGUI()
        {
            DrawToolbar();

            var controller = GetController();

            if (controller == null)
            {
                EditorGUILayout.HelpBox(
                    "対象のAnimatorを指定してください。",
                    MessageType.Info);

                return;
            }

            var playerLabels =
                ReadPlayerActionLabels();

            var states =
                controller.layers
                    .SelectMany(layer =>
                        GetStates(layer.stateMachine, layer.name))
                    .Select(item =>
                        (item.state,
                         item.path,
                         ActionName(
                             item.state,
                             item.path,
                             playerLabels)))
                    .ToArray();

            if (states.Length == 0)
            {
                EditorGUILayout.HelpBox(
                    "このAnimatorにはステートがありません。",
                    MessageType.Info);

                return;
            }

            if (!states.Any(item => item.state == selected))
            {
                selected =
                    states.FirstOrDefault(item =>
                        item.state.name == "Idle").state ??
                    states[0].state;

                ReloadSelection();
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                DrawList(states);

                detailScroll =
                    EditorGUILayout.BeginScrollView(detailScroll);

                DrawSelected(
                    controller,
                    states.First(item =>
                        item.state == selected).Item3);

                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(
                EditorStyles.toolbar))
            {
                if (GUILayout.Button(
                    "プレイヤー",
                    EditorStyles.toolbarButton,
                    GUILayout.Width(88)))
                {
                    SetTarget(PresetRig(PLAYER_PREFAB));
                }

                if (GUILayout.Button(
                    "ボス",
                    EditorStyles.toolbarButton,
                    GUILayout.Width(55)))
                {
                    SetTarget(PresetRig(BOSS_PREFAB));
                }

                if (GUILayout.Button(
                    "選択中のモデル",
                    EditorStyles.toolbarButton,
                    GUILayout.Width(104)))
                {
                    var rig =
                        FindRig(Selection.activeGameObject);

                    if (rig != null)
                    {
                        SetTarget(rig);
                    }
                    else
                    {
                        status =
                            "Animatorを持つモデルを選択してください。";
                    }
                }

                var next = (Animator)
                    EditorGUILayout.ObjectField(
                        target,
                        typeof(Animator),
                        true);

                if (next != target)
                {
                    SetTarget(next);
                }
            }
        }

        private static IEnumerable<(AnimatorState state, string path)>
            GetStates(
                AnimatorStateMachine machine,
                string prefix)
        {
            foreach (var entry in machine.states)
            {
                yield return (
                    entry.state,
                    prefix + "." + entry.state.name);
            }

            foreach (var child in machine.stateMachines)
            {
                foreach (var entry in GetStates(
                    child.stateMachine,
                    prefix + "." + child.stateMachine.name))
                {
                    yield return entry;
                }
            }
        }

        private Dictionary<string, string> ReadPlayerActionLabels()
        {
            if (!target.TryGetComponent<PlayerAnimator>(out var player))
            {
                return null;
            }

            using var data = new SerializedObject(player);

            return PlayerActions
                .Select(action =>
                    (data.FindProperty(action.field)?.stringValue,
                     action.label))
                .Where(item =>
                    !string.IsNullOrEmpty(item.Item1))
                .GroupBy(item => item.Item1)
                .ToDictionary(
                    group => group.Key,
                    group => string.Join(
                        " / ",
                        group.Select(item => item.label)));
        }

        private static string ActionName(
            AnimatorState state,
            string path,
            Dictionary<string, string> playerLabels)
        {
            if (playerLabels != null &&
                playerLabels.TryGetValue(path, out var playerLabel))
            {
                return playerLabel;
            }

            return ActionNames.TryGetValue(
                state.name, out var label)
                    ? label
                    : state.name;
        }

        private void DrawList(
            (AnimatorState state, string path, string label)[] states)
        {
            using (new EditorGUILayout.VerticalScope(
                EditorStyles.helpBox,
                GUILayout.Width(216)))
            {
                EditorGUILayout.LabelField(
                    "モーション",
                    EditorStyles.boldLabel);

                search =
                    EditorGUILayout.TextField(
                        search,
                        EditorStyles.toolbarSearchField);

                listScroll =
                    EditorGUILayout.BeginScrollView(listScroll);

                foreach (var item in states)
                {
                    if (!item.label.Contains(
                            search,
                            StringComparison.OrdinalIgnoreCase) &&
                        !item.path.Contains(
                            search,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    bool active = item.state == selected;

                    Rect area = GUILayoutUtility.GetRect(
                        1f,
                        29f,
                        GUILayout.ExpandWidth(true));

                    if (active)
                    {
                        EditorGUI.DrawRect(
                            area,
                            new Color(.12f, .35f, .36f));

                        EditorGUI.DrawRect(
                            new Rect(
                                area.x,
                                area.y,
                                3f,
                                area.height),
                            Accent);
                    }

                    area.xMin += 9f;
                    area.xMax -= 3f;

                    if (GUI.Button(
                            area,
                            new GUIContent(
                                item.label,
                                item.path),
                            EditorStyles.label) &&
                        !active &&
                        CanSwitch())
                    {
                        selected = item.state;

                        ReloadSelection();

                        GUIUtility.ExitGUI();
                    }
                }

                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawSelected(
            AnimatorController controller,
            string label)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(
                    label,
                    EditorStyles.largeLabel);

                view = EditorGUILayout.Popup(
                    view,
                    new[] { "斜め", "横", "正面" },
                    GUILayout.Width(69));
            }

            var clip = draftClip;
            var events = clip != null ? AnimationUtility.GetAnimationEvents(clip) : Array.Empty<AnimationEvent>();
            var effectMarker = SelectedBossEffect(events);

            // 3Dプレビューとボーン編集。
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope())
                {
                    DrawPreview(clip, effectMarker);
                    if (effectMarker != null && preview != null && preview.IsBound)
                        DrawEffectPreviewControls(effectMarker);
                }

                using (new EditorGUILayout.VerticalScope(
                    EditorStyles.helpBox,
                    GUILayout.Width(260)))
                {
                    if (preview != null &&
                        preview.IsBound &&
                        clip != null &&
                        !EditorApplication.isPlayingOrWillChangePlaymode)
                    {
                        preview.DrawBoneEditor(
                            playing,
                            Repaint);
                    }
                    else
                    {
                        EditorGUILayout.LabelField(
                            "ボーン編集",
                            EditorStyles.boldLabel);

                        EditorGUILayout.HelpBox(
                            "編集対象のクリップを選択してください。",
                            MessageType.Info);
                    }
                }
            }

            // 保存操作。
            DrawClipSaveControls();

            if (clip != null)
            {
                DrawTransport(clip);
                DrawRuler(clip, events);
                DrawBoneKeyTrack(clip);
                DrawRange(clip);
            }

            DrawStateSettings(controller);

            if (clip != null)
            {
                DrawEvents(clip, events);
            }

            if (!string.IsNullOrEmpty(status))
            {
                EditorGUILayout.HelpBox(
                    status,
                    MessageType.Info);
            }
        }

        #endregion

        #region Preview

        private AnimationEvent SelectedBossEffect(AnimationEvent[] events)
        {
            return selectedEvent >= 0 && selectedEvent < events.Length &&
                events[selectedEvent].functionName == "OnBossEffect" &&
                events[selectedEvent].objectReferenceParameter is BossAnimationEffect
                ? events[selectedEvent]
                : null;
        }

        private void DrawPreview(AnimationClip clip, AnimationEvent effectMarker)
        {
            float height = Mathf.Clamp(
                position.height * .48f,
                280f,
                560f);

            Rect area = GUILayoutUtility.GetRect(
                1f,
                height,
                GUILayout.ExpandWidth(true));

            EditorGUI.DrawRect(
                area,
                new Color(.075f, .095f, .115f));

            if (clip == null)
            {
                GUI.Label(
                    area,
                    selected.motion is BlendTree
                        ? "Blend TreeはAnimatorで確認できます"
                        : "クリップを選択してください",
                    EditorStyles.centeredGreyMiniLabel);

                return;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                GUI.Label(
                    area,
                    "プレビューは編集モードで使用できます",
                    EditorStyles.centeredGreyMiniLabel);

                return;
            }

            if (clip.humanMotion &&
                (target.avatar == null ||
                 !target.avatar.isHuman ||
                 !target.avatar.isValid))
            {
                GUI.Label(
                    area,
                    "有効なHumanoid Avatarがありません",
                    EditorStyles.centeredGreyMiniLabel);

                return;
            }

            if (previewError == null)
            {
                preview ??= new AnimationEditingPreview();

                try
                {
                    float angle = view switch
                    {
                        1 => 90f,
                        2 => 0f,
                        _ => 30f
                    };

                    bool canMoveEffect = effectMarker != null && !playing &&
                        AnimationClipEditing.FrameAt(clip, effectMarker.time) == AnimationClipEditing.FrameAt(clip, time);

                    if (!preview.Draw(
                            area,
                            target,
                            clip,
                            time,
                            angle,
                            !playing,
                            effectMarker,
                            canMoveEffect,
                            Repaint))
                    {
                        previewError =
                            "表示できるモデルが見つかりません";
                    }
                }
                catch (Exception exception)
                {
                    DisposePreview();

                    previewError =
                        "モデルをプレビューできませんでした";

                    Debug.LogException(exception);
                }
            }

            if (previewError != null)
            {
                GUI.Label(
                    area,
                    previewError,
                    EditorStyles.centeredGreyMiniLabel);
            }
        }

        private void DrawEffectPreviewControls(AnimationEvent marker)
        {
            var effect = (BossAnimationEffect)marker.objectReferenceParameter;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                bool wasFacingRight = !preview.FacingLeft;
                bool facingRight = GUILayout.Toggle(wasFacingRight, "右向き", EditorStyles.toolbarButton);
                if (facingRight != wasFacingRight)
                {
                    preview.SetEffectFacing(!facingRight);
                    Repaint();
                }

                using (new EditorGUI.DisabledScope(!preview.HasEffectAnchor))
                {
                    if (GUILayout.Button("発生点を中央に", EditorStyles.toolbarButton))
                    {
                        preview.CenterEffect();
                        Repaint();
                    }
                }

                GUILayout.FlexibleSpace();

                using (new EditorGUI.DisabledScope(!preview.HasEffectAnchor || effect.Prefab == null))
                {
                    if (GUILayout.Button("エフェクトを試し再生", EditorStyles.toolbarButton) && Seek(marker.time))
                    {
                        preview.RequestEffectPreview();
                        Repaint();
                    }
                }

                if (preview.IsEffectPlaying && GUILayout.Button("停止", EditorStyles.toolbarButton))
                {
                    preview.StopEffectPreview();
                    Repaint();
                }
            }

            EditorGUILayout.LabelField($"発生位置は「{effect.name}」アセットに保存されます。",
                EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawTransport(AnimationClip clip)
        {
            using (new EditorGUILayout.HorizontalScope())
            using (new EditorGUI.DisabledScope(
                EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button(
                    playing ? "一時停止" : "再生",
                    GUILayout.Width(74)))
                {
                    if (playing)
                    {
                        playing = false;
                    }
                    else if (CanLeavePose())
                    {
                        preview?.StopEffectPreview();
                        playing =
                            draftSpeed != 0f &&
                            float.IsFinite(draftSpeed);

                        if (playing &&
                            (time < RangeStart ||
                             time > RangeEnd ||
                             (draftSpeed > 0f
                                 ? time == RangeEnd
                                 : time == RangeStart)))
                        {
                            time = draftSpeed > 0f
                                ? RangeStart
                                : RangeEnd;
                        }

                        lastUpdate =
                            EditorApplication.timeSinceStartup;
                    }
                }

                if (GUILayout.Button(
                    "先頭",
                    GUILayout.Width(47)))
                {
                    Seek(RangeStart);
                }

                if (GUILayout.Button(
                    "−1コマ",
                    GUILayout.Width(60)))
                {
                    Seek(
                        AnimationClipEditing.TimeAt(
                            clip,
                            AnimationClipEditing.FrameAt(
                                clip, time) - 1));
                }

                if (GUILayout.Button(
                    "+1コマ",
                    GUILayout.Width(60)))
                {
                    Seek(
                        AnimationClipEditing.TimeAt(
                            clip,
                            AnimationClipEditing.FrameAt(
                                clip, time) + 1));
                }

                GUILayout.FlexibleSpace();

                GUILayout.Label(
                    $"{AnimationClipEditing.FrameAt(clip, time)} F" +
                    $" / {AnimationClipEditing.LastFrame(clip)} F" +
                    $"  ·  {time:0.00}s",
                    EditorStyles.miniLabel);
            }
        }

        private bool Seek(float seconds)
        {
            if (draftClip == null)
            {
                return false;
            }

            float nextTime = Mathf.Clamp(
                seconds,
                0f,
                draftClip.length);

            if (Mathf.Abs(nextTime - time) > .0001f &&
                !CanLeavePose())
            {
                return false;
            }

            if (!Mathf.Approximately(time, nextTime))
                preview?.StopEffectPreview();

            time = nextTime;
            playing = false;

            Repaint();

            return true;
        }

        private void Advance()
        {
            if (preview?.IsEffectPlaying == true)
                Repaint();

            if (!playing ||
                draftClip == null ||
                RangeEnd <= RangeStart)
            {
                return;
            }

            double now =
                EditorApplication.timeSinceStartup;

            time +=
                (float)Math.Min(now - lastUpdate, .1) *
                draftSpeed;

            lastUpdate = now;

            if (repeatPreview)
            {
                time = RangeStart + Mathf.Repeat(
                    time - RangeStart,
                    RangeEnd - RangeStart);
            }
            else if (time >= RangeEnd ||
                     time < RangeStart)
            {
                time = Mathf.Clamp(
                    time,
                    RangeStart,
                    RangeEnd);

                playing = false;
            }

            Repaint();
        }

        #endregion

        #region Timeline

        private void DrawRuler(
            AnimationClip clip,
            AnimationEvent[] events)
        {
            Rect area = GUILayoutUtility.GetRect(
                1f,
                51f,
                GUILayout.ExpandWidth(true));

            Rect rail = new Rect(
                area.x + 7f,
                area.y + 19f,
                Mathf.Max(1f, area.width - 14f),
                26f);

            EditorGUI.DrawRect(rail, Track);

            float fromX =
                OnRail(rail, RangeStart, clip.length);

            float toX =
                OnRail(rail, RangeEnd, clip.length);

            EditorGUI.DrawRect(
                new Rect(
                    fromX,
                    rail.y,
                    toX - fromX,
                    rail.height),
                new Color(.14f, .34f, .35f));

            for (int i = 0; i <= 4; i++)
            {
                float fraction = i / 4f;

                float x = Mathf.Lerp(
                    rail.xMin,
                    rail.xMax,
                    fraction);

                EditorGUI.DrawRect(
                    new Rect(
                        x,
                        rail.y,
                        1f,
                        rail.height),
                    new Color(.29f, .33f, .36f));

                Rect frameLabel = new Rect(
                    Mathf.Min(x + 2f, rail.xMax - 42f),
                    area.y,
                    44f,
                    17f);

                GUI.Label(
                    frameLabel,
                    $"{AnimationClipEditing.FrameAt(clip, clip.length * fraction)} F",　EditorStyles.miniLabel);
            }

            for (int i = 0; i < events.Length; i++)
            {
                float x =
                    OnRail(
                        rail,
                        events[i].time,
                        clip.length);

                Rect marker = new Rect(
                    x - 6f,
                    rail.y + 9f,
                    12f,
                    15f);

                EditorGUI.DrawRect(
                    new Rect(
                        x - 2f,
                        marker.y + 2f,
                        4f,
                        marker.height - 4f),
                    i == selectedEvent
                        ? Color.white
                        : Marker);

                if (GUI.Button(
                    marker,
                    new GUIContent(
                        "",
                        EventName(events[i])),
                    GUIStyle.none))
                {
                    if (Seek(events[i].time))
                    {
                        selectedEvent = i;
                    }
                }
            }

            float head =
                OnRail(rail, time, clip.length);

            EditorGUI.DrawRect(
                new Rect(
                    head - 1f,
                    rail.y - 4f,
                    2f,
                    rail.height + 4f),
                Accent);

            int control = GUIUtility.GetControlID(
                FocusType.Passive,
                rail);

            var input = Event.current;

            if (input.type == EventType.MouseDown &&
                input.button == 0 &&
                rail.Contains(input.mousePosition))
            {
                float seconds =
                    Mathf.InverseLerp(
                        rail.xMin,
                        rail.xMax,
                        input.mousePosition.x) *
                    clip.length;

                float nextTime =
                    AnimationClipEditing.TimeAt(
                        clip,
                        AnimationClipEditing.FrameAt(
                            clip,
                            seconds));

                if (Seek(nextTime))
                {
                    GUIUtility.hotControl = control;
                }

                input.Use();
            }
            else if (input.type == EventType.MouseDrag &&
                     GUIUtility.hotControl == control)
            {
                float seconds =
                    Mathf.InverseLerp(
                        rail.xMin,
                        rail.xMax,
                        input.mousePosition.x) *
                    clip.length;

                Seek(
                    AnimationClipEditing.TimeAt(
                        clip,
                        AnimationClipEditing.FrameAt(
                            clip,
                            seconds)));

                input.Use();
            }

            if (input.type == EventType.MouseUp &&
                GUIUtility.hotControl == control)
            {
                GUIUtility.hotControl = 0;

                input.Use();
            }
        }

        /// <summary>
        /// 選択中のボーンに設定されているキーを描画する。
        /// </summary>
        private void DrawBoneKeyTrack(AnimationClip clip)
        {
            EditorGUILayout.LabelField(
                "選択ボーンのキーフレーム",
                EditorStyles.miniBoldLabel);

            Rect area = GUILayoutUtility.GetRect(
                1f,
                28f,
                GUILayout.ExpandWidth(true));

            Rect rail = new Rect(
                area.x + 7f,
                area.y + 2f,
                Mathf.Max(1f, area.width - 14f),
                24f);

            EditorGUI.DrawRect(rail, Track);

            float[] keyTimes =
                preview?.GetSelectedKeyTimes() ??
                Array.Empty<float>();

            foreach (float keyTime in keyTimes)
            {
                float x =
                    OnRail(
                        rail,
                        keyTime,
                        clip.length);

                Rect marker = new Rect(
                    x - 5f,
                    rail.center.y - 5f,
                    10f,
                    10f);

                bool isCurrentFrame =
                    Mathf.Abs(time - keyTime) <= .0001f;

                EditorGUI.DrawRect(
                    marker,
                    isCurrentFrame
                        ? Color.white
                        : Accent);

                if (GUI.Button(
                    marker,
                    new GUIContent(string.Empty, $"{AnimationClipEditing.FrameAt(clip, keyTime)} F"),
                    GUIStyle.none))
                {
                    Seek(keyTime);
                }
            }

            float head =
                OnRail(
                    rail,
                    time,
                    clip.length);

            EditorGUI.DrawRect(
                new Rect(
                    head - 1f,
                    rail.y,
                    2f,
                    rail.height),
                Color.white);
        }

        private static float OnRail(
            Rect rail,
            float seconds,
            float length)
        {
            return Mathf.Lerp(
                rail.xMin,
                rail.xMax,
                length > 0f
                    ? seconds / length
                    : 0f);
        }

        /// <summary>
        /// プレビューする区間を設定する。
        /// ここでの変更はクリップ自体には反映しない。
        /// </summary>
        private void DrawRange(AnimationClip clip)
        {
            using (new EditorGUILayout.VerticalScope(
                EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    $"プレビュー区間  ·  素材 {clip.frameRate:0.##} fps",
                    EditorStyles.boldLabel);

                int limit =
                    AnimationClipEditing.LastFrame(clip);

                int current =
                    AnimationClipEditing.FrameAt(clip, time);

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(
                        "開始 F",
                        GUILayout.Width(44));

                    int start =
                        EditorGUILayout.DelayedIntField(
                            firstFrame,
                            GUILayout.Width(50));

                    if (GUILayout.Button(
                        "今のコマ",
                        GUILayout.Width(67)))
                    {
                        start = current;
                    }

                    GUILayout.Space(8);

                    GUILayout.Label(
                        "終了 F",
                        GUILayout.Width(44));

                    int end =
                        EditorGUILayout.DelayedIntField(
                            lastFrame,
                            GUILayout.Width(50));

                    if (GUILayout.Button(
                        "今のコマ",
                        GUILayout.Width(67)))
                    {
                        end = current;
                    }

                    if (GUILayout.Button(
                        "全区間",
                        GUILayout.Width(53)))
                    {
                        start = 0;
                        end = limit;
                    }

                    if (start != firstFrame ||
                        end != lastFrame)
                    {
                        firstFrame = Mathf.Clamp(
                            start, 0, limit - 1);

                        lastFrame = Mathf.Clamp(
                            end, firstFrame + 1, limit);

                        playing = false;
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(
                        "再生コマ数",
                        GUILayout.Width(78));

                    float span =
                        RangeEnd - RangeStart;

                    int frames =
                        Mathf.Abs(draftSpeed) > .0001f
                            ? Mathf.Max(
                                1,
                                Mathf.RoundToInt(
                                    span * playbackFps /
                                    Mathf.Abs(draftSpeed)))
                            : 0;

                    int entered =
                        EditorGUILayout.DelayedIntField(
                            frames,
                            GUILayout.Width(51));

                    if (entered > 0 &&
                        entered != frames)
                    {
                        draftSpeed =
                            (draftSpeed < 0f ? -1f : 1f) *
                            span *
                            playbackFps /
                            entered;
                    }

                    playbackFps =
                        EditorGUILayout.IntPopup(
                            playbackFps,
                            new[] { "30 fps", "60 fps", "120 fps" },
                            new[] { 30, 60, 120 },
                            GUILayout.Width(71));

                    repeatPreview = GUILayout.Toggle(
                        repeatPreview,
                        "試写を繰り返す");
                }

                EditorGUILayout.LabelField(
                    "区間指定はプレビュー専用です。" +
                    "クリップを短縮する場合はクリップ管理から保存してください。",
                    EditorStyles.wordWrappedMiniLabel);
            }
        }

        #endregion

        #region Clip Saving

        /// <summary>
        /// クリップの上書き保存、別名保存、
        /// 区間切り出しを表示する。
        /// </summary>
        private void DrawClipSaveControls()
        {
            if (draftClip == null)
            {
                return;
            }

            bool isEditable =
                AnimationClipEditing.IsEditable(draftClip);

            bool isPlayMode =
                EditorApplication.isPlayingOrWillChangePlaymode;

            using (new EditorGUILayout.VerticalScope(
                EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(
                        draftClip.name,
                        EditorStyles.boldLabel);

                    GUILayout.FlexibleSpace();

                    string saveStatus;

                    if (HasPendingPose)
                    {
                        saveStatus = "● 未保存ポーズあり";
                    }
                    else if (!isEditable)
                    {
                        saveStatus = "読み取り専用";
                    }
                    else if (HasClipChanges)
                    {
                        saveStatus = "● 未保存の変更あり";
                    }
                    else
                    {
                        saveStatus = "保存済み";
                    }

                    Color previousColor = GUI.color;

                    try
                    {
                        GUI.color =
                            HasClipChanges
                                ? new Color(1f, .78f, .3f)
                                : isEditable
                                    ? new Color(.5f, .9f, .6f)
                                    : previousColor;

                        GUILayout.Label(
                            saveStatus,
                            EditorStyles.miniLabel);
                    }
                    finally
                    {
                        GUI.color = previousColor;
                    }
                }

                EditorGUILayout.LabelField(
                    AssetDatabase.GetAssetPath(draftClip),
                    EditorStyles.wordWrappedMiniLabel);

                using (new EditorGUI.DisabledScope(
                    !isEditable || isPlayMode || playing))
                {
                    if (GUILayout.Button(
                        "上書き保存 (.anim)",
                        GUILayout.Height(30f)))
                    {
                        SaveCurrentClip();
                    }
                }

                if (!isEditable)
                {
                    EditorGUILayout.HelpBox(
                        "読み取り専用のクリップです。" +
                        "別名で保存してから編集してください。",
                        MessageType.Info);
                }

                showClipManagement =
                    EditorGUILayout.Foldout(
                        showClipManagement,
                        "クリップ管理",
                        true);

                if (!showClipManagement)
                {
                    return;
                }

                using (new EditorGUI.DisabledScope(
                    isPlayMode || playing || HasPendingPose))
                {
                    if (GUILayout.Button(
                        "別名で保存（全区間）"))
                    {
                        if (SaveClipAs(false))
                        {
                            GUIUtility.ExitGUI();
                        }
                    }

                    using (new EditorGUI.DisabledScope(
                        !RangeChanged))
                    {
                        if (GUILayout.Button(
                            "選択区間を切り出して保存"))
                        {
                            if (SaveClipAs(true))
                            {
                                GUIUtility.ExitGUI();
                            }
                        }
                    }

                    if (GUILayout.Button(
                        "Projectウィンドウで表示"))
                    {
                        EditorGUIUtility.PingObject(draftClip);
                    }
                }

                if (HasPendingPose)
                {
                    EditorGUILayout.HelpBox(
                        "複製前に現在のポーズを保存するか、" +
                        "変更を破棄してください。",
                        MessageType.Warning);
                }
            }
        }

        /// <summary>
        /// 現在の.animにボーンキーとクリップ設定を上書き保存する。
        /// Animator Controllerの参照は変更しない。
        /// </summary>
        private bool SaveCurrentClip()
        {
            if (draftClip == null ||
                !AnimationClipEditing.IsEditable(draftClip) ||
                EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return false;
            }

            playing = false;

            try
            {
                if (HasPendingPose &&
                    !preview.TrySavePendingPose(draftClip, time))
                {
                    status =
                        "編集中のポーズを保存できませんでした。";

                    return false;
                }

                if (LoopChanged)
                {
                    Undo.RegisterCompleteObjectUndo(
                        draftClip,
                        "Edit Animation Clip Settings");

                    var settings =
                        AnimationUtility.GetAnimationClipSettings(
                            draftClip);

                    settings.loopTime = draftLoop;

                    if (!draftLoop)
                    {
                        settings.loopBlend = false;
                    }

                    AnimationUtility.SetAnimationClipSettings(
                        draftClip,
                        settings);

                    EditorUtility.SetDirty(draftClip);

                    DisposePreview();
                }

                AssetDatabase.SaveAssetIfDirty(draftClip);

                status =
                    $"{draftClip.name}.anim を上書き保存しました。";

                Repaint();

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
        }

        /// <summary>
        /// 新しい.animとして保存する。
        /// trimがtrueの場合は選択区間だけを保存する。
        /// </summary>
        private bool SaveClipAs(bool trim)
        {
            if (draftClip == null ||
                HasPendingPose ||
                EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return false;
            }

            playing = false;

            try
            {
                float start =
                    trim ? RangeStart : 0f;

                float end =
                    trim ? RangeEnd : draftClip.length;

                float previousTime = time;

                AnimationClip copy =
                    AnimationClipEditing.SaveCopy(
                        draftClip,
                        target,
                        start,
                        end,
                        draftLoop);

                if (copy == null)
                {
                    return false;
                }

                SetDraftClip(copy);

                Seek(previousTime - start);

                status =
                    $"{copy.name}.anim を新規保存しました。" +
                    "使用する場合はAnimatorへ変更を反映してください。";

                return true;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);

                EditorUtility.DisplayDialog(
                    "クリップを保存できませんでした",
                    exception.Message,
                    "OK");

                return false;
            }
        }

        #endregion

        #region Animator Settings

        private void DrawStateSettings(
            AnimatorController controller)
        {
            using (new EditorGUILayout.VerticalScope(
                EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    "Animator設定",
                    EditorStyles.boldLabel);

                bool isPlayMode =
                    EditorApplication.isPlayingOrWillChangePlaymode;

                bool isEditable =
                    AssetDatabase.IsOpenForEdit(controller);

                using (new EditorGUI.DisabledScope(
                    isPlayMode || !isEditable))
                {
                    using (new EditorGUI.DisabledScope(
                        selected.motion is BlendTree))
                    {
                        var next = (AnimationClip)
                            EditorGUILayout.ObjectField(
                                "クリップ",
                                draftClip,
                                typeof(AnimationClip),
                                false);

                        if (draftClip != next &&
                            CanSwitchClip())
                        {
                            SetDraftClip(next);

                            GUIUtility.ExitGUI();
                        }
                    }

                    draftSpeed =
                        EditorGUILayout.DelayedFloatField(
                            "再生速度（倍）",
                            draftSpeed);

                    if (selected.speedParameterActive)
                    {
                        EditorGUILayout.LabelField(
                            "速度パラメータ",
                            selected.speedParameter);
                    }

                    if (selected.timeParameterActive)
                    {
                        EditorGUILayout.LabelField(
                            "再生位置パラメータ",
                            selected.timeParameter);
                    }

                    bool conflictingEdit =
                        HasStateConflict();

                    if (conflictingEdit)
                    {
                        EditorGUILayout.HelpBox(
                            "Animator側で設定が変更されています。" +
                            "現在の設定を再読み込みしてください。",
                            MessageType.Warning);
                    }

                    if (ClipChanged &&
                        savedMotion is AnimationClip previous &&
                        draftClip != null)
                    {
                        var missing =
                            AnimationUtility
                                .GetAnimationEvents(previous)
                                .Select(item => item.functionName)
                                .Except(
                                    AnimationUtility
                                        .GetAnimationEvents(draftClip)
                                        .Select(item => item.functionName))
                                .ToArray();

                        if (missing.Length > 0)
                        {
                            EditorGUILayout.HelpBox(
                                "差し替え先にないイベント：" +
                                string.Join(", ", missing),
                                MessageType.Warning);
                        }
                    }

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(
                            !HasStateDraft ||
                            HasPendingPose ||
                            !float.IsFinite(draftSpeed) ||
                            conflictingEdit ||
                            (draftClip != null && draftClip.legacy)))
                        {
                            if (GUILayout.Button(
                                "Animatorへ変更を反映"))
                            {
                                ApplyStateChanges(controller);
                            }
                        }

                        if (GUILayout.Button(
                            "再読み込み",
                            GUILayout.Width(90)))
                        {
                            if (CanSwitch())
                            {
                                ReloadSelection();

                                GUIUtility.ExitGUI();
                            }
                        }
                    }
                }

                if (draftClip != null)
                {
                    EditorGUILayout.Space();

                    EditorGUILayout.LabelField(
                        "クリップ設定",
                        EditorStyles.boldLabel);

                    using (new EditorGUI.DisabledScope(isPlayMode))
                    {
                        draftLoop =
                            EditorGUILayout.Toggle(
                                "ループ再生",
                                draftLoop);
                    }

                    if (LoopChanged)
                    {
                        EditorGUILayout.HelpBox(
                            "ループ設定は上書き保存、" +
                            "または別名保存で反映されます。",
                            MessageType.Info);
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Animatorで確認"))
                    {
                        Selection.activeObject = selected;

                        EditorApplication.ExecuteMenuItem(
                            "Window/Animation/Animator");
                    }

                    using (new EditorGUI.DisabledScope(
                        HasDraft ||
                        !AnimationClipEditing.IsEditable(draftClip) ||
                        isPlayMode))
                    {
                        if (GUILayout.Button(
                            "標準Animationで編集"))
                        {
                            OpenAnimationEditor();
                        }
                    }
                }
            }
        }

        private bool HasStateConflict()
        {
            return selected != null &&
                ((ClipChanged &&
                  selected.motion != savedMotion) ||
                 (SpeedChanged &&
                  selected.speed != savedSpeed));
        }

        /// <summary>
        /// クリップの割り当てと再生速度をAnimatorに反映する。
        /// プレビュー区間は保存しない。
        /// </summary>
        private void ApplyStateChanges(
            AnimatorController controller)
        {
            if (selected == null ||
                controller == null ||
                !AssetDatabase.IsOpenForEdit(controller) ||
                EditorApplication.isPlayingOrWillChangePlaymode ||
                HasPendingPose ||
                HasStateConflict() ||
                !float.IsFinite(draftSpeed))
            {
                return;
            }

            Undo.RecordObject(
                selected,
                "Apply Animation Editor Changes");

            if (ClipChanged)
            {
                selected.motion = draftClip;
            }

            if (SpeedChanged)
            {
                selected.speed = draftSpeed;
            }

            EditorUtility.SetDirty(selected);
            EditorUtility.SetDirty(controller);

            AssetDatabase.SaveAssetIfDirty(controller);

            savedMotion = selected.motion;
            savedSpeed = selected.speed;

            draftSpeed = savedSpeed;

            status =
                $"{controller.name} に設定を反映しました。";
        }

        private void OpenAnimationEditor()
        {
            var rig = target;

            if (EditorUtility.IsPersistent(rig))
            {
                string path =
                    AssetDatabase.GetAssetPath(rig);

                var stage =
                    PrefabStageUtility.OpenPrefab(path);

                if (stage == null)
                {
                    return;
                }

                rig =
                    FindRig(stage.prefabContentsRoot);
            }

            if (rig == null)
            {
                return;
            }

            Selection.activeGameObject =
                rig.gameObject;

            var window =
                GetWindow<AnimationWindow>();

            window.animationClip = draftClip;

            if (window.animationClip == draftClip)
            {
                window.time = time;
            }
        }

        #endregion

        #region Animation Events

        private void DrawEvents(
            AnimationClip clip,
            AnimationEvent[] events)
        {
            string path =
                AssetDatabase.GetAssetPath(clip);

            bool editable =
                AnimationClipEditing.IsEditable(clip) &&
                !EditorApplication.isPlayingOrWillChangePlaymode &&
                !playing &&
                !HasPendingPose;

            using (new EditorGUILayout.VerticalScope(
                EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(
                    "Animation Event",
                    EditorStyles.boldLabel);

                for (int i = 0; i < events.Length; i++)
                {
                    var marker = events[i];

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button(
                            new GUIContent(
                                EventName(marker),
                                marker.functionName),
                            GUILayout.MinWidth(126)))
                        {
                            if (Seek(marker.time))
                            {
                                selectedEvent = i;
                            }
                        }

                        using (new EditorGUI.DisabledScope(!editable))
                        {
                            int frame =
                                AnimationClipEditing.FrameAt(
                                    clip,
                                    marker.time);

                            int nextFrame =
                                EditorGUILayout.DelayedIntField(
                                    frame,
                                    GUILayout.Width(48));

                            GUILayout.Label(
                                "F",
                                GUILayout.Width(13));

                            bool setAtPlayhead =
                                GUILayout.Button(
                                    "再生位置へ",
                                    GUILayout.Width(83));

                            if (editable &&
                                (setAtPlayhead ||
                                 nextFrame != frame))
                            {
                                int newFrame =
                                    setAtPlayhead
                                        ? AnimationClipEditing.FrameAt(
                                            clip, time)
                                        : nextFrame;

                                marker.time =
                                    AnimationClipEditing.TimeAt(
                                        clip,
                                        newFrame);

                                SaveEvents(
                                    clip,
                                    events,
                                    marker);

                                return;
                            }

                            if (GUILayout.Button(
                                "削除",
                                GUILayout.Width(43)))
                            {
                                SaveEvents(
                                    clip,
                                    events.Where(item =>
                                        item != marker),
                                    null);

                                return;
                            }
                        }
                    }
                }

                if (events.Length == 0)
                {
                    EditorGUILayout.LabelField(
                        "イベントなし",
                        EditorStyles.miniLabel);
                }

                if (editable)
                {
                    if (selectedEvent >= 0 && selectedEvent < events.Length &&
                        events[selectedEvent].functionName is "OnBossAnimationEvent" or "OnBossEffect")
                    {
                        var marker = events[selectedEvent];
                        EditorGUI.BeginChangeCheck();
                        DrawArgument(marker, typeof(AnimationEvent));
                        if (EditorGUI.EndChangeCheck())
                        {
                            SaveEvents(clip, events, marker);
                            return;
                        }
                    }

                    if (GUILayout.Button(
                        addingEvent
                            ? "追加をキャンセル"
                            : "現在のコマにイベントを追加"))
                    {
                        addingEvent = !addingEvent;

                        newEvent = new AnimationEvent();

                        newEventName = null;
                    }

                    if (addingEvent)
                    {
                        DrawNewEvent(clip, events);
                    }
                }
                else if (AssetImporter.GetAtPath(path)
                         is ModelImporter)
                {
                    EditorGUILayout.LabelField(
                        "別名で保存するとイベントを編集できます。",
                        EditorStyles.wordWrappedMiniLabel);

                    if (GUILayout.Button("FBXの取込設定を開く"))
                    {
                        Selection.activeObject =
                            AssetDatabase.LoadMainAssetAtPath(path);
                    }
                }
                else if (HasPendingPose)
                {
                    EditorGUILayout.HelpBox(
                        "ボーンの変更を保存してから" +
                        "イベントを編集してください。",
                        MessageType.Info);
                }
            }
        }

        private void DrawNewEvent(
            AnimationClip clip,
            AnimationEvent[] events)
        {
            var functions =
                AnimationClipEditing.FindEvents(target)
                    .OrderByDescending(item =>
                        EventNames.ContainsKey(item.name))
                    .ToArray();

            if (functions.Length == 0)
            {
                EditorGUILayout.HelpBox(
                    "対象モデルにAnimation Eventを受け取れる関数がありません。",
                    MessageType.Info);

                return;
            }

            int before = Mathf.Max(
                0,
                Array.FindIndex(
                    functions,
                    item => item.name == newEventName));

            int index =
                EditorGUILayout.Popup(
                    "発火するイベント",
                    before,
                    functions.Select(item =>
                        EventNames.TryGetValue(
                            item.name,
                            out var name)
                                ? name
                                : item.name)
                        .ToArray());

            var function = functions[index];

            if (newEventName != function.name)
            {
                newEvent = new AnimationEvent
                {
                    functionName = function.name
                };

                if (function.name == "OnBossAnimationEvent")
                {
                    newEvent.intParameter =
                        (int)BossAnimationEventType.Action;
                }

                newEventName = function.name;
            }

            DrawArgument(
                newEvent,
                function.argument);

            int frame =
                AnimationClipEditing.FrameAt(
                    clip,
                    time);

            using var addScope = new EditorGUI.DisabledScope(newEvent.functionName == "OnBossEffect" &&
                newEvent.objectReferenceParameter == null);
            if (GUILayout.Button($"{frame} F に追加"))
            {
                newEvent.time =
                    AnimationClipEditing.TimeAt(
                        clip,
                        frame);

                SaveEvents(
                    clip,
                    events.Append(newEvent),
                    newEvent);

                addingEvent = false;
            }
        }

        private static void DrawArgument(
            AnimationEvent item,
            Type argument)
        {
            if (item.functionName == "OnBossAnimationEvent")
            {
                item.intParameter =
                    EditorGUILayout.IntPopup(
                        "イベント種別",
                        item.intParameter,
                        new[]
                        {
                            "盾打ち込みで離陸",
                            "攻撃を開始",
                            "当たり判定を終了",
                            "攻撃を終了"
                        },
                        new[]
                        {
                            (int)BossAnimationEventType.LiftOff,
                            (int)BossAnimationEventType.Action,
                            (int)BossAnimationEventType.HitboxOff,
                            (int)BossAnimationEventType.Finished
                        });

                return;
            }

            if (item.functionName == "OnBossEffect")
            {
                item.objectReferenceParameter = EditorGUILayout.ObjectField(
                    "ボスのエフェクト", item.objectReferenceParameter, typeof(BossAnimationEffect), false);
                return;
            }

            if (argument == typeof(AnimationEvent))
            {
                item.intParameter =
                    EditorGUILayout.IntField(
                        "整数",
                        item.intParameter);

                item.floatParameter =
                    EditorGUILayout.FloatField(
                        "数値",
                        item.floatParameter);

                item.stringParameter =
                    EditorGUILayout.TextField(
                        "テキスト",
                        item.stringParameter);

                item.objectReferenceParameter =
                    EditorGUILayout.ObjectField(
                        "参照",
                        item.objectReferenceParameter,
                        typeof(Object),
                        false);
            }
            else if (argument == typeof(int))
            {
                item.intParameter =
                    EditorGUILayout.IntField(
                        "整数",
                        item.intParameter);
            }
            else if (argument == typeof(float))
            {
                item.floatParameter =
                    EditorGUILayout.FloatField(
                        "数値",
                        item.floatParameter);
            }
            else if (argument == typeof(string))
            {
                item.stringParameter =
                    EditorGUILayout.TextField(
                        "テキスト",
                        item.stringParameter);
            }
            else if (argument != null &&
                     typeof(Object).IsAssignableFrom(argument))
            {
                item.objectReferenceParameter =
                    EditorGUILayout.ObjectField(
                        "参照",
                        item.objectReferenceParameter,
                        argument,
                        false);
            }
        }

        /// <summary>
        /// イベントを既存の.animへ即時保存する。
        /// </summary>
        private void SaveEvents(
            AnimationClip clip,
            IEnumerable<AnimationEvent> events,
            AnimationEvent marker)
        {
            if (!AnimationClipEditing.IsEditable(clip) ||
                EditorApplication.isPlayingOrWillChangePlaymode ||
                HasPendingPose)
            {
                return;
            }

            Undo.RegisterCompleteObjectUndo(
                clip,
                "Edit Animation Events");

            var ordered =
                events.OrderBy(item => item.time).ToArray();

            AnimationUtility.SetAnimationEvents(
                clip,
                ordered);

            EditorUtility.SetDirty(clip);

            AssetDatabase.SaveAssetIfDirty(clip);

            selectedEvent =
                marker != null
                    ? Array.IndexOf(ordered, marker)
                    : -1;

            if (marker != null)
            {
                Seek(marker.time);
            }

            status =
                $"{clip.name}.anim のイベントを保存しました。";

            Repaint();
        }

        private static string EventName(AnimationEvent marker)
        {
            if (marker.functionName == "OnBossEffect" && marker.objectReferenceParameter != null)
                return marker.objectReferenceParameter.name;

            if (marker.functionName == "OnBossAnimationEvent" &&
                Enum.IsDefined(
                    typeof(BossAnimationEventType),
                    marker.intParameter))
            {
                return (BossAnimationEventType)
                    marker.intParameter switch
                {
                    BossAnimationEventType.LiftOff =>
                        "盾打ち込みで離陸",

                    BossAnimationEventType.Action =>
                        "攻撃を開始",

                    BossAnimationEventType.HitboxOff =>
                        "当たり判定を終了",

                    BossAnimationEventType.Finished =>
                        "攻撃を終了",

                    _ => marker.functionName
                };
            }

            return EventNames.TryGetValue(
                marker.functionName,
                out var label)
                    ? label
                    : marker.functionName;
        }

        #endregion
    }
}
