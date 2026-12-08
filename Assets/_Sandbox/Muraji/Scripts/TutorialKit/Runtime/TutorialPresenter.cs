using UnityEngine;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;

namespace Project.Tutorial
{
    [DefaultExecutionOrder(-10000), DisallowMultipleComponent]
    public sealed class TutorialPresenter : MonoBehaviour
    {
        [Tooltip("従来の看板と説明スライドに使うフォントです。未指定ならUnity標準フォントを使います。")]
        public Font uiFont;

        private InputAction openAction, closeAction, navigateAction, releaseGuardAction;

        private static TutorialPresenter instance;
        public static bool IsModalOpen => instance != null && instance.paused;
        private Canvas canvas;
        private RectTransform canvasRect;
        private TutorialView sign, modal;
        private TutorialSignOcclusion signOcclusion, promptOcclusion, legacyPromptOcclusion;
        private Image prompt;
        private Text legacyPrompt;
        private GameObject shade;
        private TutorialZone selected, shownSign, modalZone;
        private TutorialPlayer selectedPlayer, modalPlayer;
        private TutorialDefinition modalDefinition;
        private int pageIndex, closingFrame;
        private float signClock, modalClock, savedTimeScale;
        private bool signExitStarted;
        private float signExitRemaining;
        private bool paused, closing, navigationHeld;
        private CursorLockMode savedLock;
        private bool savedCursor;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() { instance = null; }
        internal static void EnsureExists()
        {
            if (instance != null) return;
            var found = FindFirstObjectByType<TutorialPresenter>();
            if (found != null) return;
            new GameObject("Tutorial Presenter").AddComponent<TutorialPresenter>();
        }
        private void Awake()
        {
            if (instance != null && instance != this) { Destroy(this); return; }
            instance = this;
            // 専用のルートオブジェクトに配置する。
            transform.SetParent(null);
            DontDestroyOnLoad(gameObject);
            BuildUI();
        }
        // UI入力を有効化し、シーン変更を監視する。
        private void OnEnable()
        {
            if (instance != this) return;
            if (canvas != null) canvas.gameObject.SetActive(true);
            SceneManager.activeSceneChanged += SceneChanged;
            SceneManager.sceneUnloaded += SceneUnloaded;
        }
        private void SceneChanged(Scene oldScene, Scene newScene)
        {
            CloseImmediately(); ClearSelection(); EnsureEventSystem();
        }
        private void SceneUnloaded(Scene scene)
        {
            if (paused && (modalZone == null || modalZone.gameObject.scene == scene)) CloseImmediately();
        }
        private void ClearSelection()
        {
            selected = null; selectedPlayer = null;
            ClearShownSign();
            if (prompt != null) prompt.gameObject.SetActive(false);
            if (legacyPrompt != null) legacyPrompt.gameObject.SetActive(false);
        }

        // 看板を非表示にし、前の範囲のアニメーションと離脱状態を解放する。
        private void ClearShownSign()
        {
            shownSign = null;
            signExitStarted = false;
            signExitRemaining = 0f;
            sign?.ReleaseClip();
            if (sign != null) sign.root.gameObject.SetActive(false);
        }
        // 両方のページ表示で同じCanvasと開閉処理を使う。
        private void BuildUI()
        {
            Font font = uiFont != null ? uiFont : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            canvasRect = TutorialView.Rect("Tutorial Overlay", transform, Vector2.zero);
            canvas = canvasRect.gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 30000;
            var scaler = canvasRect.gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080); scaler.matchWidthOrHeight = .5f;
            canvasRect.gameObject.AddComponent<GraphicRaycaster>();
            sign = new TutorialView(canvasRect, font, false); sign.group.alpha = 0f;
            signOcclusion = sign.root.gameObject.AddComponent<TutorialSignOcclusion>();
            prompt = TutorialView.Rect("Interact Prompt", canvasRect, new Vector2(520, 56))
                .gameObject.AddComponent<Image>();
            prompt.preserveAspect = true;
            prompt.raycastTarget = false;
            promptOcclusion = prompt.gameObject.AddComponent<TutorialSignOcclusion>();
            prompt.gameObject.SetActive(false);
            legacyPrompt = TutorialView.Label(canvasRect, font, "Legacy Interact Prompt", 28, Color.cyan);
            legacyPrompt.rectTransform.sizeDelta = new Vector2(520, 56);
            legacyPromptOcclusion = legacyPrompt.gameObject.AddComponent<TutorialSignOcclusion>();
            legacyPrompt.gameObject.SetActive(false);
            var shadeRect = TutorialView.Rect("Modal Backdrop", canvasRect, Vector2.zero);
            TutorialView.Place(shadeRect, Vector2.zero, Vector2.one);
            var backdrop = shadeRect.gameObject.AddComponent<Image>(); backdrop.color = new Color(0, 0, 0, .72f);
            shade = shadeRect.gameObject; shade.SetActive(false);
            modal = new TutorialView(canvasRect, font, true);
            modal.BindButtons(() => ChangePage(-1), () => ChangePage(1), RequestClose);
            EnsureEventSystem();
        }
        private void EnsureEventSystem()
        {
            if (EventSystem.current != null || FindFirstObjectByType<EventSystem>() != null) return;
            var go = new GameObject("Tutorial EventSystem", typeof(EventSystem));
            // シーンごとに既存EventSystemを優先。自動生成物はそのシーンと一緒に破棄される。
            go.AddComponent<InputSystemUIInputModule>();
        }

        private struct InputState
        {
            internal bool close, actionHeld;
            internal float horizontal;
        }
        // UI専用Actionから入力を取得する。停止中も動く既存Updateで使用する。
        private InputState ReadInput()
        {
            return new InputState
            {
                close = closeAction != null && closeAction.WasPressedThisFrame(),
                horizontal = navigateAction != null ? navigateAction.ReadValue<float>() : 0f,
                actionHeld = (openAction != null && openAction.IsPressed()) ||
                    (closeAction != null && closeAction.IsPressed()) ||
                    (releaseGuardAction != null && releaseGuardAction.IsPressed())
            };
        }

        // 選択中のプレイヤーが所有する入力アセットからチュートリアル操作を取得する。
        private void BindTutorialInput(TutorialPlayer player)
        {
            var map = player != null
                ? player.InputHandler?.SharedInputActions?.FindActionMap("Tutorial")
                : null;
            openAction = map?.FindAction("Open");
            closeAction = map?.FindAction("Close");
            navigateAction = map?.FindAction("Navigate");
            releaseGuardAction = map?.FindAction("ReleaseGuard");
        }

        private void Update()
        {
            if (instance != this || canvas == null) return;
            if (paused)
            {
                var input = ReadInput();
                if (modalZone == null || !modalZone.isActiveAndEnabled || modalPlayer == null || !modalPlayer.isActiveAndEnabled)
                { CloseImmediately(); return; }
                if (closing)
                {
                    // 閉じるボタンの押しっぱなしやスティックがゲーム側へ漏れるのを防ぐ。
                    if (Time.frameCount > closingFrame && !input.actionHeld && Mathf.Abs(input.horizontal) < .25f)
                        CloseImmediately();
                    return;
                }
                modalClock += Time.unscaledDeltaTime; modal.Tick(modalClock);
                if (input.close) { RequestClose(); return; }
                if (Mathf.Abs(input.horizontal) < .25f) navigationHeld = false;
                if (!navigationHeld && Mathf.Abs(input.horizontal) > .65f)
                { navigationHeld = true; ChangePage(input.horizontal > 0 ? 1 : -1); }
                return;
            }
            SelectZone();
            UpdateSign();
            bool interactive = selected != null && selected.definition.OpensWithButton;
            BindTutorialInput(interactive ? selectedPlayer : null);
            interactive = interactive && openAction != null && openAction.enabled && closeAction != null && navigateAction != null;
            UpdatePrompt(interactive);
            if (interactive)
            {
                if (openAction.WasPressedThisFrame() && Time.timeScale > 0f) Open();
            }
        }

        // 自動表示の看板は、最後の接触がなくなったときに終了アニメを再生してから隠す。
        private void UpdateSign()
        {
            TutorialZone nextSign = selected != null && !selected.definition.OpensWithButton ? selected : null;
            if (shownSign != null && nextSign != shownSign && !signExitStarted &&
                shownSign.isActiveAndEnabled && shownSign.FindPlayer() == null)
            {
                signExitRemaining = sign.StartZoneExitAnimation();
                signExitStarted = signExitRemaining > 0f;
            }

            bool returnedToSign = nextSign != null && nextSign == shownSign && signExitStarted;
            bool playingExit = !returnedToSign && signExitRemaining > 0f &&
                shownSign != null && shownSign.isActiveAndEnabled;
            if (!playingExit && nextSign != null && (nextSign != shownSign || returnedToSign))
            {
                shownSign = nextSign;
                signClock = 0f;
                signExitStarted = false;
                signExitRemaining = 0f;
                if (!returnedToSign) sign.group.alpha = 0f;
                sign.SetPage(shownSign.definition.pages[0], shownSign.definition.mode == TutorialMode.ImageAndClip);
                sign.SetFooter("TUTORIAL");
            }

            if (shownSign == null)
            {
                if (!ReferenceEquals(shownSign, null)) ClearShownSign();
                return;
            }

            float deltaTime = Time.unscaledDeltaTime;
            if (playingExit)
            {
                signExitRemaining = Mathf.Max(0f, signExitRemaining - deltaTime);
            }
            else
            {
                bool showSign = nextSign == shownSign;
                if (showSign) signOcclusion.Configure(selectedPlayer, shownSign);
                float fade = Mathf.Max(.01f, shownSign.definition.fadeSeconds);
                sign.group.alpha = Mathf.MoveTowards(sign.group.alpha, showSign ? 1f : 0f, deltaTime / fade);
            }

            if (sign.group.alpha <= 0f)
            {
                ClearShownSign();
                return;
            }

            sign.root.gameObject.SetActive(true);
            signClock += deltaTime;
            sign.Tick(signClock);
            Position(sign.root, shownSign);
        }
        // 開く操作の案内を、スライドでは文字、画像・Clipでは指定した画像で表示する。
        private void UpdatePrompt(bool interactive)
        {
            bool showLegacyPrompt = interactive && selected.definition.mode == TutorialMode.InteractiveSlides;
            if (showLegacyPrompt && !legacyPrompt.gameObject.activeSelf)
                legacyPrompt.text = $"[ {openAction.GetBindingDisplayString()} ] 説明を見る";

            legacyPrompt.gameObject.SetActive(showLegacyPrompt);
            if (showLegacyPrompt)
            {
                legacyPromptOcclusion.Configure(selectedPlayer, selected);
                Position(legacyPrompt.rectTransform, selected);
            }

            prompt.sprite = interactive && !showLegacyPrompt ? selected.definition.openPromptSprite : null;
            prompt.gameObject.SetActive(prompt.sprite != null);
            if (prompt.sprite != null)
            {
                promptOcclusion.Configure(selectedPlayer, selected);
                Position(prompt.rectTransform, selected);
            }
        }

        private void SelectZone()
        {
            selected = null; selectedPlayer = null;
            float distance = float.PositiveInfinity; int priority = int.MinValue;
            foreach (var zone in TutorialZone.Active)
            {
                if (zone == null || !zone.isActiveAndEnabled || zone.definition == null ||
                    zone.definition.pages == null || zone.definition.pages.Length == 0 || zone.definition.pages[0] == null) continue;
                var player = zone.FindPlayer(); if (player == null) continue;
                float d = (player.transform.position - zone.transform.position).sqrMagnitude;
                if (zone.priority < priority || (zone.priority == priority && d >= distance)) continue;
                selected = zone; selectedPlayer = player; priority = zone.priority; distance = d;
            }
        }
        private void Position(RectTransform target, TutorialZone zone)
        {
            var camera = zone.projectionCamera != null ? zone.projectionCamera : Camera.main;
            if (camera == null) { target.gameObject.SetActive(false); return; }
            Vector3 view = camera.WorldToViewportPoint(zone.AnchorPosition);
            if (view.z < camera.nearClipPlane || view.z > camera.farClipPlane)
            { target.gameObject.SetActive(false); return; }
            Rect viewport = zone.outputViewport;
            // RenderTexture合成は既定で全画面。通常カメラは自身のviewportを使う。
            if (camera.targetTexture == null && viewport == new Rect(0, 0, 1, 1)) viewport = camera.rect;
            Vector2 screen = new Vector2((viewport.x + view.x * viewport.width) * Screen.width,
                (viewport.y + view.y * viewport.height) * Screen.height);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, screen, null, out Vector2 local);
            Vector2 half = target.rect.size * .5f;
            float limitX = Mathf.Max(0, canvasRect.rect.width * .5f - half.x - 16);
            float limitY = Mathf.Max(0, canvasRect.rect.height * .5f - half.y - 16);
            target.anchoredPosition = new Vector2(Mathf.Clamp(local.x, -limitX, limitX), Mathf.Clamp(local.y, -limitY, limitY));
        }
        private void Open()
        {
            modalZone = selected; modalPlayer = selectedPlayer; modalDefinition = selected.definition;
            savedTimeScale = Time.timeScale; savedLock = Cursor.lockState; savedCursor = Cursor.visible;
            paused = true; closing = false;
            modalPlayer.SuspendInput(); Time.timeScale = 0f;
            Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
            ClearShownSign(); prompt.gameObject.SetActive(false);
            legacyPrompt.gameObject.SetActive(false);
            shade.SetActive(true); modal.root.gameObject.SetActive(true);
            pageIndex = 0; navigationHeld = true; RefreshPage();
        }
        private void ChangePage(int direction)
        {
            if (!paused || closing || modalDefinition == null) return;
            int next = Mathf.Clamp(pageIndex + direction, 0, modalDefinition.pages.Length - 1);
            if (next == pageIndex) return;
            pageIndex = next; RefreshPage();
        }
        // 表示方式に合ったページと案内を更新する。
        private void RefreshPage()
        {
            modalClock = 0f;
            var page = modalDefinition.pages[pageIndex] ?? new TutorialPage
            { title = "未設定", description = "このページの内容を設定してください。" };
            modal.SetPage(page, modalDefinition.mode == TutorialMode.ImageAndClip);
            modal.Tick(0f);
            modal.SetFooter($"{pageIndex + 1} / {modalDefinition.pages.Length}　 ← → / 左スティック・十字キー：切替　 Esc / Xbox B / PS ○：閉じる");
            modal.SetButtons(modalDefinition, pageIndex);
        }
        private void RequestClose()
        {
            if (!paused || closing) return;
            closing = true; closingFrame = Time.frameCount;
            modal.SetFooter("ボタンを離し、スティックを中央に戻すと再開します");
        }
        private void CloseImmediately()
        {
            if (!paused) return;
            if (modalPlayer != null) modalPlayer.RestoreInput();
            // 別システムが既に時間を変更した場合は上書きしない。
            if (Mathf.Approximately(Time.timeScale, 0f)) Time.timeScale = savedTimeScale;
            Cursor.lockState = savedLock; Cursor.visible = savedCursor;
            paused = closing = false; modalPlayer = null; modalZone = null; modalDefinition = null;
            if (modal != null) modal.root.gameObject.SetActive(false);
            modal?.ReleaseClip();
            if (shade != null) shade.SetActive(false);
        }
        // シーン通知を解除し、説明表示中ならゲームを再開する。
        private void OnDisable()
        {
            SceneManager.activeSceneChanged -= SceneChanged;
            SceneManager.sceneUnloaded -= SceneUnloaded;
            CloseImmediately();
            if (canvas != null) canvas.gameObject.SetActive(false);
        }
        // 破棄時にゲームを再開し、Presenterの参照を解除する。
        private void OnDestroy()
        {
            CloseImmediately(); if (instance == this) instance = null;
            sign?.ReleaseClip();
            modal?.ReleaseClip();
        }
    }
}
