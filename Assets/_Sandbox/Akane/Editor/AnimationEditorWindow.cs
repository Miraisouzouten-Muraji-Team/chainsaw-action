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
    public sealed class AnimationPlannerWindow : EditorWindow
    {
        private const string PlayerPrefab = "Assets/_Sandbox/Muraji/Prefabs/Player/Player 1.prefab";
        private const string BossPrefab = "Assets/_Sandbox/Akane/Prefabs/InGame/TestBoss.prefab";
        private static readonly Color Accent = new(.30f, .82f, .77f);
        private static readonly Color Marker = new(.96f, .68f, .30f);
        private static readonly Color Track = new(.16f, .186f, .21f);
        private static readonly Dictionary<string, string> ActionNames = new()
        {
            ["Idle"] = "待機", ["Idle_NoShield"] = "待機（盾なし）", ["Run"] = "走る", ["Turn"] = "振り向き",
            ["Jump"] = "ジャンプ", ["Doublejump"] = "二段ジャンプ", ["Kickjump"] = "壁ジャンプ",
            ["Landing"] = "落下・着地", ["Hurt"] = "被弾", ["Rebound"] = "リバウンド",
            ["Slash1"] = "弱攻撃 1", ["Slash2"] = "弱攻撃 2", ["Slash3"] = "弱攻撃 3", ["Digging"] = "食い込み",
            ["MoveForward"] = "スラスター前進", ["MoveBackward"] = "スラスター後退",
            ["MoveBackward_NoShield"] = "スラスター後退（盾なし）", ["LandForward"] = "前進から着地",
            ["LandBackward"] = "後退から着地", ["ShieldBash"] = "盾打ち込み", ["ShieldThrow"] = "盾投げ",
            ["Thrust"] = "突き", ["Thrust_NoShield"] = "突き（盾なし）", ["VerticalSlash"] = "縦切り",
            ["VerticalSlash_NoShield"] = "縦切り（盾なし）", ["Laser"] = "ビーム", ["Laser_NoShield"] = "ビーム（盾なし）",
        };
        private static readonly Dictionary<string, string> EventNames = new()
        {
            ["OnFallHoldFrame"] = "落下ポーズ保持", ["OnJumpHoldFrame"] = "ジャンプポーズ保持",
            ["EnableAttackHitBox"] = "当たり判定を開始", ["DisableAttackHitBox"] = "当たり判定を終了",
            ["OnWeakAttackSwing"] = "振り抜き判定", ["OnWeakAttackEffect"] = "弱攻撃エフェクト",
            ["PlayAttackTrail"] = "斬撃トレイルを開始", ["StopAttackTrail"] = "斬撃トレイルを終了",
        };
        private static readonly (string field, string label)[] PlayerActions =
        {
            ("idleState", "待機"), ("jumpState", "ジャンプ"), ("doubleJumpState", "二段ジャンプ"),
            ("wallJumpState", "壁ジャンプ"), ("fallState", "落下・着地"), ("hurtState", "被弾"),
            ("slash1State", "弱攻撃 1"), ("slash2State", "弱攻撃 2"), ("slash3State", "弱攻撃 3"),
            ("airSlashState", "空中弱攻撃"), ("diggingState", "食い込み"),
            ("wallDiggingState", "壁食い込み"), ("ceilingDiggingState", "天井食い込み"),
            ("enemyDiggingState", "敵食い込み"), ("enemyDiggingJumpState", "敵食い込みジャンプ"),
        };

        [SerializeField] private Animator target;
        [SerializeField] private AnimatorState selected;
        [SerializeField] private int view;
        [SerializeField] private int playbackFps = 60;
        [SerializeField] private bool repeatPreview;
        private AnimationPlannerPreview preview;
        private Vector2 listScroll;
        private Vector2 detailScroll;
        private string search = "";
        private string status;
        private AnimationClip draftClip;
        private float draftSpeed;
        private Motion savedMotion;
        private float savedSpeed;
        private float time;
        private double lastUpdate;
        private bool playing;
        private int selectedEvent = -1;
        private int firstFrame;
        private int lastFrame;
        private bool draftLoop;
        private bool addingEvent;
        private string newEventName;
        private AnimationEvent newEvent = new();
        private string previewError;

        [MenuItem("Tools/Animation/Animation Planner")]
        public static void Open()
        {
            var window = GetWindow<AnimationPlannerWindow>("Animation Planner");
            window.minSize = new Vector2(720, 450);
            window.SetTarget(FindRig(Selection.activeGameObject) ?? window.target ?? PresetRig(PlayerPrefab));
        }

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
            if (selected != null && !HasDraft && (selected.motion != savedMotion || selected.speed != savedSpeed))
                ReloadSelection();
        }

        private void OnPlayModeChanged(PlayModeStateChange change)
        {
            playing = false;
            DisposePreview();
            Repaint();
        }

        private void DisposePreview()
        {
            preview?.Dispose();
            preview = null;
            previewError = null;
        }

        private static Animator PresetRig(string path) =>
            FindRig(AssetDatabase.LoadAssetAtPath<GameObject>(path));

        private static Animator FindRig(GameObject root)
        {
            if (root == null)
                return null;
            if (root.TryGetComponent<Animator>(out var animator) && animator.runtimeAnimatorController != null)
                return animator;

            var player = root.GetComponentInChildren<PlayerAnimator>(true);
            if (player != null && player.TryGetComponent(out animator))
                return animator;

            var boss = root.GetComponentInChildren<BossController>(true);
            if (boss != null && boss.Animator != null)
                return boss.Animator;

            var rigs = root.GetComponentsInChildren<Animator>(true).Where(item => item.runtimeAnimatorController != null).Take(2).ToArray();
            if (rigs.Length == 1)
                return rigs[0];
            return rigs.Length == 0 ? root.GetComponentInParent<Animator>(true) : null;
        }

        private AnimatorController GetController() => target == null ? null : target.runtimeAnimatorController as AnimatorController;

        private void SetTarget(Animator next)
        {
            if (target == next || !CanSwitch())
                return;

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
            savedMotion = selected != null ? selected.motion : null;
            savedSpeed = selected != null ? selected.speed : 1f;
            SetDraftClip(savedMotion as AnimationClip);
            draftSpeed = savedSpeed;
            Repaint();
        }

        private void OnUndo()
        {
            if (!HasDraft)
                ReloadSelection();
            else
                Repaint();
        }

        private bool ClipChanged => savedMotion is not BlendTree && draftClip != savedMotion;
        private bool SpeedChanged => draftSpeed != savedSpeed;
        private bool RangeChanged => draftClip != null &&
            (firstFrame > 0 || lastFrame < AnimationPlannerClipEditing.LastFrame(draftClip));
        private bool LoopChanged => draftClip != null && draftLoop != draftClip.isLooping;
        private bool NeedsNewClip => RangeChanged || LoopChanged;
        private bool HasDraft => selected != null && (ClipChanged || SpeedChanged || NeedsNewClip);

        private void SetDraftClip(AnimationClip clip)
        {
            draftClip = clip;
            firstFrame = 0;
            lastFrame = clip != null ? AnimationPlannerClipEditing.LastFrame(clip) : 0;
            draftLoop = clip != null && clip.isLooping;
            time = 0f;
            playing = false;
            selectedEvent = -1;
            addingEvent = false;
            previewError = null;
        }

        private float RangeStart => AnimationPlannerClipEditing.TimeAt(draftClip, firstFrame);
        private float RangeEnd => AnimationPlannerClipEditing.TimeAt(draftClip, lastFrame);

        private bool CanSwitch() => !HasDraft || EditorUtility.DisplayDialog("編集中の変更", "まだ反映していない変更があります。切り替えて破棄しますか？", "破棄して切り替え", "編集中に戻る");

        private void OnGUI()
        {
            DrawToolbar();
            var controller = GetController();
            if (controller == null)
            {
                EditorGUILayout.HelpBox("プレイヤーかボスを選ぶか、対象の Animator を指定してください。Animator Controller が設定されたモデルを表示できます。", MessageType.Info);
                return;
            }

            var playerLabels = ReadPlayerActionLabels();
            var states = controller.layers.SelectMany(layer => GetStates(layer.stateMachine, layer.name))
                .Select(item => (item.state, item.path, ActionName(item.state, item.path, playerLabels)))
                .ToArray();
            if (states.Length == 0)
            {
                EditorGUILayout.HelpBox("この Animator にステートがありません。", MessageType.Info);
                return;
            }
            if (!states.Any(item => item.state == selected))
            {
                selected = states.FirstOrDefault(item => item.state.name == "Idle").state ?? states[0].state;
                ReloadSelection();
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                DrawList(states);
                detailScroll = EditorGUILayout.BeginScrollView(detailScroll);
                DrawSelected(controller, states.First(item => item.state == selected).Item3);
                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button("プレイヤー", EditorStyles.toolbarButton, GUILayout.Width(88)))
                    SetTarget(PresetRig(PlayerPrefab));
                if (GUILayout.Button("ボス", EditorStyles.toolbarButton, GUILayout.Width(55)))
                    SetTarget(PresetRig(BossPrefab));
                if (GUILayout.Button("選択中のモデル", EditorStyles.toolbarButton, GUILayout.Width(104)))
                {
                    var rig = FindRig(Selection.activeGameObject);
                    if (rig != null)
                        SetTarget(rig);
                    else
                        status = "対象の Animator があるオブジェクトを選んでください。";
                }
                var next = (Animator)EditorGUILayout.ObjectField(target, typeof(Animator), true);
                if (next != target)
                    SetTarget(next);
            }
        }

        private static IEnumerable<(AnimatorState state, string path)> GetStates(AnimatorStateMachine machine, string prefix)
        {
            foreach (var entry in machine.states)
                yield return (entry.state, prefix + "." + entry.state.name);
            foreach (var child in machine.stateMachines)
            {
                foreach (var entry in GetStates(child.stateMachine, prefix + "." + child.stateMachine.name))
                    yield return entry;
            }
        }

        private Dictionary<string, string> ReadPlayerActionLabels()
        {
            if (!target.TryGetComponent<PlayerAnimator>(out var player))
                return null;

            using var data = new SerializedObject(player);
            return PlayerActions.Select(action => (data.FindProperty(action.field)?.stringValue, action.label))
                .Where(item => !string.IsNullOrEmpty(item.Item1))
                .GroupBy(item => item.Item1)
                .ToDictionary(group => group.Key, group => string.Join(" / ", group.Select(item => item.label)));
        }

        private static string ActionName(AnimatorState state, string path, Dictionary<string, string> playerLabels)
        {
            if (playerLabels != null && playerLabels.TryGetValue(path, out var playerLabel))
                return playerLabel;
            return ActionNames.TryGetValue(state.name, out var label) ? label : state.name;
        }

        private void DrawList((AnimatorState state, string path, string label)[] states)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox, GUILayout.Width(216)))
            {
                EditorGUILayout.LabelField("モーション", EditorStyles.boldLabel);
                search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField);
                listScroll = EditorGUILayout.BeginScrollView(listScroll);
                foreach (var item in states)
                {
                    if (!item.label.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                        !item.path.Contains(search, StringComparison.OrdinalIgnoreCase))
                        continue;

                    bool active = item.state == selected;
                    var area = GUILayoutUtility.GetRect(1f, 29f, GUILayout.ExpandWidth(true));
                    if (active)
                    {
                        EditorGUI.DrawRect(area, new Color(.12f, .35f, .36f));
                        EditorGUI.DrawRect(new Rect(area.x, area.y, 3f, area.height), Accent);
                    }
                    area.xMin += 9f;
                    area.xMax -= 3f;
                    if (GUI.Button(area, new GUIContent(item.label, item.path), EditorStyles.label) && !active && CanSwitch())
                    {
                        selected = item.state;
                        ReloadSelection();
                    }
                }
                EditorGUILayout.EndScrollView();
            }
        }

        private void DrawSelected(AnimatorController controller, string label)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(label, EditorStyles.largeLabel);
                view = EditorGUILayout.Popup(view, new[] { "斜め", "横", "正面" }, GUILayout.Width(69));
            }
            var clip = draftClip;
            var events = clip != null ? AnimationUtility.GetAnimationEvents(clip) : Array.Empty<AnimationEvent>();
            DrawPreview(clip);
            if (clip != null)
            {
                DrawTransport(clip);
                DrawRuler(clip, events);
                DrawRange(clip);
            }
            DrawStateSettings(controller);
            if (clip != null)
                DrawEvents(clip, events);
            if (!string.IsNullOrEmpty(status))
                EditorGUILayout.HelpBox(status, MessageType.Info);
        }

        private void DrawPreview(AnimationClip clip)
        {
            float height = Mathf.Clamp(position.height * .37f, 162f, 382f);
            var area = GUILayoutUtility.GetRect(1f, height, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(area, new Color(.075f, .095f, .115f));
            if (clip == null)
            {
                GUI.Label(area, selected.motion is BlendTree ? "Blend Tree は Animator で確認できます" : "クリップを選ぶとモデルで確認できます", EditorStyles.centeredGreyMiniLabel);
                return;
            }
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                GUI.Label(area, "プレビューは編集モードで使用できます", EditorStyles.centeredGreyMiniLabel);
                return;
            }
            if (clip.humanMotion && (target.avatar == null || !target.avatar.isHuman || !target.avatar.isValid))
            {
                GUI.Label(area, "このモデルには有効な Humanoid Avatar がありません", EditorStyles.centeredGreyMiniLabel);
                return;
            }

            if (previewError == null)
            {
                preview ??= new AnimationPlannerPreview();
                try
                {
                    float angle = view == 1 ? 90f : view == 2 ? 0f : 30f;
                    if (!preview.Draw(area, target, clip, time, angle))
                        previewError = "表示できるモデルが見つかりません";
                }
                catch (Exception exception)
                {
                    DisposePreview();
                    previewError = "モデルをプレビューできませんでした";
                    Debug.LogException(exception);
                }
            }
            if (previewError != null)
                GUI.Label(area, previewError, EditorStyles.centeredGreyMiniLabel);
        }

        private void DrawTransport(AnimationClip clip)
        {
            using (new EditorGUILayout.HorizontalScope())
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button(playing ? "一時停止" : "再生", GUILayout.Width(74)))
                {
                    playing = !playing && draftSpeed != 0f && float.IsFinite(draftSpeed);
                    if (playing && (time < RangeStart || time > RangeEnd ||
                        (draftSpeed > 0f ? time == RangeEnd : time == RangeStart)))
                        time = draftSpeed > 0f ? RangeStart : RangeEnd;
                    lastUpdate = EditorApplication.timeSinceStartup;
                }
                if (GUILayout.Button("先頭", GUILayout.Width(47)))
                    Seek(RangeStart);
                if (GUILayout.Button("−1コマ", GUILayout.Width(60)))
                    Seek(AnimationPlannerClipEditing.TimeAt(clip, AnimationPlannerClipEditing.FrameAt(clip, time) - 1));
                if (GUILayout.Button("+1コマ", GUILayout.Width(60)))
                    Seek(AnimationPlannerClipEditing.TimeAt(clip, AnimationPlannerClipEditing.FrameAt(clip, time) + 1));
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{AnimationPlannerClipEditing.FrameAt(clip, time)} F  ·  {time:0.00}s", EditorStyles.miniLabel);
            }
        }

        private void Seek(float seconds)
        {
            if (draftClip == null)
                return;
            time = Mathf.Clamp(seconds, 0f, draftClip.length);
            playing = false;
            Repaint();
        }

        private void Advance()
        {
            if (!playing || draftClip == null || RangeEnd <= RangeStart)
                return;
            double now = EditorApplication.timeSinceStartup;
            time += (float)Math.Min(now - lastUpdate, .1) * draftSpeed;
            lastUpdate = now;
            if (repeatPreview)
                time = RangeStart + Mathf.Repeat(time - RangeStart, RangeEnd - RangeStart);
            else if (time >= RangeEnd || time < RangeStart)
                Seek(Mathf.Clamp(time, RangeStart, RangeEnd));
            Repaint();
        }

        private void DrawRuler(AnimationClip clip, AnimationEvent[] events)
        {
            var area = GUILayoutUtility.GetRect(1f, 51f, GUILayout.ExpandWidth(true));
            var rail = new Rect(area.x + 7f, area.y + 19f, Mathf.Max(1f, area.width - 14f), 26f);
            EditorGUI.DrawRect(rail, Track);
            float fromX = OnRail(rail, RangeStart, clip.length);
            float toX = OnRail(rail, RangeEnd, clip.length);
            EditorGUI.DrawRect(new Rect(fromX, rail.y, toX - fromX, rail.height), new Color(.14f, .34f, .35f));
            for (int i = 0; i <= 4; i++)
            {
                float fraction = i / 4f;
                float x = Mathf.Lerp(rail.xMin, rail.xMax, fraction);
                EditorGUI.DrawRect(new Rect(x, rail.y, 1f, rail.height), new Color(.29f, .33f, .36f));
                var label = new Rect(Mathf.Min(x + 2f, rail.xMax - 42f), area.y, 44f, 17f);
                GUI.Label(label, $"{AnimationPlannerClipEditing.FrameAt(clip, clip.length * fraction)} F", EditorStyles.miniLabel);
            }

            for (int i = 0; i < events.Length; i++)
            {
                float x = OnRail(rail, events[i].time, clip.length);
                var marker = new Rect(x - 6f, rail.y + 9f, 12f, 15f);
                EditorGUI.DrawRect(new Rect(x - 2f, marker.y + 2f, 4f, marker.height - 2f), i == selectedEvent ? Color.white : Marker);
                if (GUI.Button(marker, new GUIContent("", EventName(events[i])), GUIStyle.none))
                {
                    selectedEvent = i;
                    Seek(events[i].time);
                }
            }

            float head = OnRail(rail, time, clip.length);
            EditorGUI.DrawRect(new Rect(head - 1f, rail.y - 4f, 2f, rail.height + 4f), Accent);
            var scrub = new Rect(rail.x, rail.y, rail.width, rail.height);
            int control = GUIUtility.GetControlID(FocusType.Passive, scrub);
            var input = Event.current;
            if ((input.type == EventType.MouseDown && input.button == 0 && scrub.Contains(input.mousePosition)) ||
                (input.type == EventType.MouseDrag && GUIUtility.hotControl == control))
            {
                GUIUtility.hotControl = control;
                float seconds = Mathf.InverseLerp(rail.xMin, rail.xMax, input.mousePosition.x) * clip.length;
                Seek(AnimationPlannerClipEditing.TimeAt(clip, AnimationPlannerClipEditing.FrameAt(clip, seconds)));
                input.Use();
            }
            if (input.type == EventType.MouseUp && GUIUtility.hotControl == control)
            {
                GUIUtility.hotControl = 0;
                input.Use();
            }
        }

        private static float OnRail(Rect rail, float seconds, float length) =>
            Mathf.Lerp(rail.xMin, rail.xMax, length > 0f ? seconds / length : 0f);

        private void DrawRange(AnimationClip clip)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"試写する区間  ·  素材 {clip.frameRate:0.##} fps", EditorStyles.boldLabel);
                int limit = AnimationPlannerClipEditing.LastFrame(clip);
                int current = AnimationPlannerClipEditing.FrameAt(clip, time);
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("開始 F", GUILayout.Width(44));
                    int start = EditorGUILayout.DelayedIntField(firstFrame, GUILayout.Width(50));
                    if (GUILayout.Button("今のコマ", GUILayout.Width(67)))
                        start = current;
                    GUILayout.Space(8);
                    GUILayout.Label("終了 F", GUILayout.Width(44));
                    int end = EditorGUILayout.DelayedIntField(lastFrame, GUILayout.Width(50));
                    if (GUILayout.Button("今のコマ", GUILayout.Width(67)))
                        end = current;
                    if (GUILayout.Button("全区間", GUILayout.Width(53)))
                    {
                        start = 0;
                        end = limit;
                    }
                    if (start != firstFrame || end != lastFrame)
                    {
                        firstFrame = Mathf.Clamp(start, 0, limit - 1);
                        lastFrame = Mathf.Clamp(end, firstFrame + 1, limit);
                        playing = false;
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("再生コマ数", GUILayout.Width(78));
                    float span = RangeEnd - RangeStart;
                    int frames = Mathf.Abs(draftSpeed) > .0001f
                        ? Mathf.Max(1, Mathf.RoundToInt(span * playbackFps / Mathf.Abs(draftSpeed)))
                        : 0;
                    int entered = EditorGUILayout.DelayedIntField(frames, GUILayout.Width(51));
                    if (entered > 0 && entered != frames)
                        draftSpeed = (draftSpeed < 0f ? -1f : 1f) * span * playbackFps / entered;
                    playbackFps = EditorGUILayout.IntPopup(playbackFps, new[] { "30 fps", "60 fps", "120 fps" },
                        new[] { 30, 60, 120 }, GUILayout.Width(71));
                    repeatPreview = GUILayout.Toggle(repeatPreview, "試写を繰り返す");
                }
            }
        }

        private void DrawStateSettings(AnimatorController controller)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("クリップと再生速度", EditorStyles.boldLabel);
                using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode || !AssetDatabase.IsOpenForEdit(controller)))
                {
                    using (new EditorGUI.DisabledScope(selected.motion is BlendTree))
                    {
                        var next = (AnimationClip)EditorGUILayout.ObjectField("クリップ", draftClip, typeof(AnimationClip), false);
                        if (draftClip != next)
                            SetDraftClip(next);
                    }
                    draftSpeed = EditorGUILayout.DelayedFloatField("速度（倍）", draftSpeed);
                    if (selected.speedParameterActive)
                        EditorGUILayout.LabelField("ゲーム内の速度パラメーター", selected.speedParameter);
                    if (selected.timeParameterActive)
                        EditorGUILayout.LabelField("ゲーム内の再生位置パラメーター", selected.timeParameter);
                    if (draftClip != null)
                        draftLoop = EditorGUILayout.Toggle("ゲーム内でループ", draftLoop);
                    bool conflictingEdit = ((ClipChanged || NeedsNewClip) && selected.motion != savedMotion) ||
                        (SpeedChanged && selected.speed != savedSpeed);
                    if (conflictingEdit)
                        EditorGUILayout.HelpBox("Animator 側で同じ設定が変更されました。「戻す」で現在の設定を読み込めます。", MessageType.Warning);

                    if (HasDraft && selected.motion is AnimationClip previous && draftClip != null && previous != draftClip)
                    {
                        var missing = AnimationUtility.GetAnimationEvents(previous).Select(item => item.functionName)
                            .Except(AnimationUtility.GetAnimationEvents(draftClip).Select(item => item.functionName)).ToArray();
                        if (missing.Length > 0)
                            EditorGUILayout.HelpBox("差し替え先にないイベント  " + string.Join(", ", missing), MessageType.Warning);
                    }

                    using (new EditorGUILayout.HorizontalScope())
                    {
                        using (new EditorGUI.DisabledScope(!HasDraft || !float.IsFinite(draftSpeed) || conflictingEdit ||
                            (draftClip != null && draftClip.legacy)))
                        {
                            if (GUILayout.Button("変更を反映"))
                                ApplyStateChanges(controller);
                        }
                        using (new EditorGUI.DisabledScope(!HasDraft && !conflictingEdit))
                        {
                            if (GUILayout.Button("戻す", GUILayout.Width(66)))
                                ReloadSelection();
                        }
                        if (GUILayout.Button("Animator で確認", GUILayout.Width(116)))
                        {
                            Selection.activeObject = selected;
                            EditorApplication.ExecuteMenuItem("Window/Animation/Animator");
                        }
                    }
                }
                if (NeedsNewClip)
                    EditorGUILayout.LabelField("反映すると、変更した区間やループ設定を新しい .anim に保存します。", EditorStyles.miniLabel);
                using (new EditorGUI.DisabledScope(draftClip == null || EditorApplication.isPlayingOrWillChangePlaymode))
                {
                    if (GUILayout.Button("区間を編集用 .anim に保存"))
                        SaveDraftCopy();
                    using (new EditorGUI.DisabledScope(HasDraft || !AnimationPlannerClipEditing.IsEditable(draftClip)))
                    {
                        if (GUILayout.Button("Animation でキーフレームを編集"))
                            OpenAnimationEditor();
                    }
                }
            }
        }

        private void ApplyStateChanges(AnimatorController controller)
        {
            if (NeedsNewClip && !SaveDraftCopy())
                return;

            Undo.RecordObject(selected, "Apply Animation Planner Changes");
            if (ClipChanged)
                selected.motion = draftClip;
            if (SpeedChanged)
                selected.speed = draftSpeed;
            EditorUtility.SetDirty(selected);
            AssetDatabase.SaveAssetIfDirty(selected);
            savedMotion = selected.motion;
            savedSpeed = selected.speed;
            draftSpeed = savedSpeed;
            status = $"{controller.name} に反映しました";
        }

        private bool SaveDraftCopy()
        {
            try
            {
                float relativeTime = time - RangeStart;
                var copy = AnimationPlannerClipEditing.SaveCopy(draftClip, target, RangeStart, RangeEnd, draftLoop);
                if (copy == null)
                    return false;
                SetDraftClip(copy);
                Seek(relativeTime);
                status = $"{copy.name}.anim を保存しました";
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                EditorUtility.DisplayDialog("クリップを保存できませんでした", exception.Message, "OK");
                return false;
            }
        }

        private void OpenAnimationEditor()
        {
            var rig = target;
            if (EditorUtility.IsPersistent(rig))
            {
                string path = AssetDatabase.GetAssetPath(rig);
                var stage = PrefabStageUtility.OpenPrefab(path);
                if (stage == null)
                    return;
                rig = FindRig(stage.prefabContentsRoot);
            }
            if (rig == null)
                return;

            Selection.activeGameObject = rig.gameObject;
            var window = GetWindow<AnimationWindow>();
            window.animationClip = draftClip;
            if (window.animationClip == draftClip)
                window.time = time;
        }

        private void DrawEvents(AnimationClip clip, AnimationEvent[] events)
        {
            var path = AssetDatabase.GetAssetPath(clip);
            bool editable = AnimationPlannerClipEditing.IsEditable(clip) && !EditorApplication.isPlayingOrWillChangePlaymode;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("イベント", EditorStyles.boldLabel);
                for (int i = 0; i < events.Length; i++)
                {
                    var marker = events[i];
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button(new GUIContent(EventName(marker), marker.functionName), GUILayout.MinWidth(126)))
                        {
                            selectedEvent = i;
                            Seek(marker.time);
                        }
                        using (new EditorGUI.DisabledScope(!editable))
                        {
                            int frame = AnimationPlannerClipEditing.FrameAt(clip, marker.time);
                            int nextFrame = EditorGUILayout.DelayedIntField(frame, GUILayout.Width(48));
                            GUILayout.Label("F", GUILayout.Width(13));
                            bool setAtPlayhead = GUILayout.Button("再生位置へ", GUILayout.Width(83));
                            if (editable && (setAtPlayhead || nextFrame != frame))
                            {
                                int newFrame = setAtPlayhead ? AnimationPlannerClipEditing.FrameAt(clip, time) : nextFrame;
                                marker.time = AnimationPlannerClipEditing.TimeAt(clip, newFrame);
                                SaveEvents(clip, events, marker);
                                return;
                            }
                            if (GUILayout.Button("削除", GUILayout.Width(43)))
                            {
                                SaveEvents(clip, events.Where(item => item != marker), null);
                                return;
                            }
                        }
                    }
                }
                if (events.Length == 0)
                    EditorGUILayout.LabelField("イベントなし", EditorStyles.miniLabel);
                if (editable)
                {
                    if (GUILayout.Button(addingEvent ? "追加をキャンセル" : "現在のコマにイベントを追加"))
                    {
                        addingEvent = !addingEvent;
                        newEvent = new AnimationEvent();
                        newEventName = null;
                    }
                    if (addingEvent)
                        DrawNewEvent(clip, events);
                }
                else if (AssetImporter.GetAtPath(path) is ModelImporter)
                {
                    EditorGUILayout.LabelField("上のボタンで編集用 .anim に保存すると、イベントを追加できます。", EditorStyles.wordWrappedMiniLabel);
                    if (GUILayout.Button("FBX の取込設定を開く"))
                        Selection.activeObject = AssetDatabase.LoadMainAssetAtPath(path);
                }
            }
        }

        private void DrawNewEvent(AnimationClip clip, AnimationEvent[] events)
        {
            var functions = AnimationPlannerClipEditing.FindEvents(target)
                .OrderByDescending(item => EventNames.ContainsKey(item.name) || item.name == "OnBossAnimationEvent")
                .ToArray();
            if (functions.Length == 0)
            {
                EditorGUILayout.HelpBox("対象モデルに Animation Event を受け取れる関数がありません。", MessageType.Info);
                return;
            }
            int before = Mathf.Max(0, Array.FindIndex(functions, item => item.name == newEventName));
            int index = EditorGUILayout.Popup("発火するイベント", before, functions.Select(item =>
                EventNames.TryGetValue(item.name, out var name) ? name : item.name).ToArray());
            var function = functions[index];
            if (newEventName != function.name)
            {
                newEvent = new AnimationEvent { functionName = function.name };
                if (function.name == "OnBossAnimationEvent")
                    newEvent.intParameter = (int)BossAnimationEventType.Action;
                newEventName = function.name;
            }
            DrawArgument(newEvent, function.argument);
            int frame = AnimationPlannerClipEditing.FrameAt(clip, time);
            if (GUILayout.Button($"{frame} F に追加"))
            {
                newEvent.time = AnimationPlannerClipEditing.TimeAt(clip, frame);
                SaveEvents(clip, events.Append(newEvent), newEvent);
                addingEvent = false;
            }
        }

        private static void DrawArgument(AnimationEvent item, Type argument)
        {
            if (item.functionName == "OnBossAnimationEvent")
                item.intParameter = EditorGUILayout.IntPopup("イベント種別", item.intParameter,
                    new[] { "攻撃を開始", "当たり判定を終了", "攻撃を終了" },
                    new[] { (int)BossAnimationEventType.Action, (int)BossAnimationEventType.HitboxOff, (int)BossAnimationEventType.Finished });
            else if (argument == typeof(AnimationEvent))
            {
                item.intParameter = EditorGUILayout.IntField("整数", item.intParameter);
                item.floatParameter = EditorGUILayout.FloatField("数値", item.floatParameter);
                item.stringParameter = EditorGUILayout.TextField("テキスト", item.stringParameter);
                item.objectReferenceParameter = EditorGUILayout.ObjectField("参照", item.objectReferenceParameter, typeof(Object), false);
            }
            else if (argument == typeof(int))
                item.intParameter = EditorGUILayout.IntField("整数", item.intParameter);
            else if (argument == typeof(float))
                item.floatParameter = EditorGUILayout.FloatField("数値", item.floatParameter);
            else if (argument == typeof(string))
                item.stringParameter = EditorGUILayout.TextField("テキスト", item.stringParameter);
            else if (argument != null && typeof(Object).IsAssignableFrom(argument))
                item.objectReferenceParameter = EditorGUILayout.ObjectField("参照", item.objectReferenceParameter, argument, false);
        }

        private void SaveEvents(AnimationClip clip, IEnumerable<AnimationEvent> events, AnimationEvent marker)
        {
            Undo.RegisterCompleteObjectUndo(clip, "Edit Animation Events");
            var ordered = events.OrderBy(item => item.time).ToArray();
            AnimationUtility.SetAnimationEvents(clip, ordered);
            EditorUtility.SetDirty(clip);
            AssetDatabase.SaveAssetIfDirty(clip);
            selectedEvent = marker != null ? Array.IndexOf(ordered, marker) : -1;
            if (marker != null)
                Seek(marker.time);
        }

        private static string EventName(AnimationEvent marker)
        {
            if (marker.functionName == "OnBossAnimationEvent" &&
                Enum.IsDefined(typeof(BossAnimationEventType), marker.intParameter))
            {
                return (BossAnimationEventType)marker.intParameter switch
                {
                    BossAnimationEventType.Action => "攻撃を開始",
                    BossAnimationEventType.HitboxOff => "当たり判定を終了",
                    BossAnimationEventType.Finished => "攻撃を終了",
                    _ => marker.functionName
                };
            }
            return EventNames.TryGetValue(marker.functionName, out var label) ? label : marker.functionName;
        }
    }
}
