using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;
using UnityEngine.UI;
using Project.Rendering.Pixel;

// 最後の命中を撮影し、描画フレーム数を基準に画面全体を切り替える。
[DefaultExecutionOrder(31500)]
[DisallowMultipleComponent]
public sealed class LastEnemyImpactDisplay : MonoBehaviour
{
    private const string ENEMY_VISUAL_ROOT_NAME = "VisualRoot";

    public enum FrameKind
    {
        [InspectorName("閾値変換")] Threshold = 0,
        [InspectorName("全面白")] White = 1,
        [InspectorName("全面黒")] Black = 2,
        [InspectorName("通常画面")] Gameplay = 3,
        [InspectorName("閾値変換（反転）")] InvertedThreshold = 4,
        [InspectorName("色収差")] ChromaticAberration = 5,
        [InspectorName("アウトライン")] Outline = 6,
        [InspectorName("ブラー")] Blur = 7,
        [InspectorName("カメラシェイク")] CameraShake = 8,
        [InspectorName("色反転")] ColorInvert = 9
    }

    [Flags]
    public enum Subjects
    {
        [InspectorName("プレイヤー・チェーンソー")] Player = 1,
        [InspectorName("敵")] Enemies = 2,
        [InspectorName("エフェクト")] Effects = 4,
        [InspectorName("追加対象")] Extras = 8,
        [InspectorName("その他のシーンオブジェクト")] Scenery = 16
    }

    public const Subjects DEFAULT_SUBJECTS = Subjects.Player | Subjects.Enemies | Subjects.Effects | Subjects.Extras;

    [Serializable]
    public struct Step
    {
        [Tooltip("この区間に映す内容です。通常画面を挟むと演出を途中で一度消せます。")]
        public FrameKind kind;
        [Min(1), Tooltip("この種類を連続して映す描画フレーム数です。")]
        public int frames;
        [Tooltip("オンにすると、このコマに映す対象を個別に選べます。")]
        public bool selectSubjects;
        [Tooltip("映したい対象を選びます。追加対象は表示担当のExtra Subjectsで指定します。")]
        public Subjects subjects;
        [Tooltip("対象を各Rendererが付いているゲームオブジェクトのレイヤーでさらに絞ります。")]
        public bool filterLayers;
        [Tooltip("表示を許可するレイヤーです。何も選ばなければ対象は表示されません。")]
        public LayerMask visibleLayers;
        [Tooltip("このコマの映像を画面中央に向かって拡大します。")]
        public bool zoomIn;
        [Min(1f), Tooltip("ズーム中の拡大率です。1で等倍、1.5で1.5倍です。")]
        public float zoomMultiplier;

        // 旧アセットは従来の対象をすべて描画する。
        internal bool Includes(Subjects group, int layer) =>
            ((selectSubjects ? subjects : DEFAULT_SUBJECTS) & group) != 0 &&
            (!filterLayers || (visibleLayers.value & (1 << layer)) != 0);

        // 倍率が保存されていない旧コマのズームには既定値を使う。
        internal float Zoom => zoomIn ? (zoomMultiplier > 0f ? Mathf.Max(1f, zoomMultiplier) : 1.25f) : 1f;
    }

    [Tooltip("ゲームの追従とズームを担当するカメラです。未指定ならMainCameraを使います。")]
    [SerializeField] private Camera gameplayCamera;
    [Tooltip("チェーンソーを含むプレイヤーの親です。未指定ならシーン内のSensorPlayerControllerから取得します。")]
    [SerializeField] private Transform player;
    [Tooltip("プレイヤーの子ではない武器や、独立している攻撃エフェクトの親を指定できます。")]
    [SerializeField] private Transform[] extraSubjects = Array.Empty<Transform>();
    [Tooltip("このシーンで使うインパクトフレーム設定です。未指定のシーンでは移行前の値を使用します。")]
    [SerializeField] private LastEnemyImpactSettings settings;

    // 既存シーンやPrefabから、設定アセットへ値を移行するために保持する。
    [FormerlySerializedAs("threshold")]
    [SerializeField, HideInInspector] private float opacityThreshold = LastEnemyImpactSettings.DEFAULT_OPACITY_THRESHOLD;
    [SerializeField, HideInInspector] private int delayFrames;
    [SerializeField, HideInInspector] private Step[] sequence = LastEnemyImpactSettings.CreateDefaultSequence();

    private readonly Dictionary<Renderer, Subjects> subjects = new();
    private readonly Dictionary<Renderer, Subjects> liveSubjects = new();
    private readonly LastEnemyImpactMask.Pose victimPose = new();
    private readonly Camera[] pixelCameras = new Camera[3];
    private static readonly string[] PIXEL_TEXTURES = { "_PixelNearTex", "_PixelMiddleTex", "_PixelFarTex" };
    private static readonly string[] PIXEL_MASKS = { "_NearMask", "_MiddleMask", "_FarMask" };
    private static readonly uint[] PIXEL_BITS = { PixelRenderingLayerMask.NEAR, PixelRenderingLayerMask.MIDDLE, PixelRenderingLayerMask.FAR };
    private readonly RenderTexture[] pixelMasks = new RenderTexture[3];
    private PixelLayerRenderController pixelController;
    private readonly Dictionary<Camera, (float size, float fov, int mask)> savedCameraSettings = new();
    private readonly HashSet<GameObject> hitEffects = new();
    private readonly HashSet<ParticleSystemRenderer> primedEffects = new();
    private LastEnemyImpactArea owner;
    private SensorPlayerController frozenPlayer;
    private RawImage overlay;
    private Canvas screenCanvas;
    private RenderTexture snapshot;
    private RenderTexture composedSnapshot;
    private RenderTexture styledSnapshot;
    private Shader maskShader;
    private Material styleMaterial;
    private Camera cameraAtHit;
    private Scene hitScene;
    private Camera captureCamera;
    private Material colorMaterial;
    private RenderTexture colorFrame;
    private int colorPass = -1;
    private float blurPixels;
    private float shakeDistance;
    private Vector3 shakeOffset;
    private readonly Dictionary<Camera, Vector3> positionsBeforeShake = new();

    // 通常カメラの映像を使用するコマを判定する。
    public static bool UsesGameplayView(FrameKind kind) =>
        kind == FrameKind.Gameplay || kind == FrameKind.Blur || kind == FrameKind.CameraShake || kind == FrameKind.ColorInvert;

    private float gameplayZoom = 1f;
    private int gameplayLayers = ~0;
    private float chromaticPixels;
    private float outlinePixels;
    private int hitFrame;
    private int shownFrame;
    private Step[] activeSequence;
    private int activeDelayFrames;
    private float activeOpacityThreshold;
    private float activeMaxEffectViewportSpan;
    private bool playing;
    private bool needsSnapshot;

    // シーンやプレイヤーの停止から独立した表示用Canvasを一度だけ用意する。
    private void Awake()
    {
        maskShader = Resources.Load<Shader>("LastEnemyImpactMask");
        GameObject canvasObject = new GameObject("Last Enemy Impact", typeof(RectTransform), typeof(Canvas));
        canvasObject.transform.SetParent(transform, false);
        screenCanvas = canvasObject.GetComponent<Canvas>();
        screenCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
        screenCanvas.sortingOrder = short.MaxValue;
        GameObject imageObject = new GameObject("Impact Frame", typeof(RectTransform), typeof(RawImage));
        imageObject.transform.SetParent(canvasObject.transform, false);
        overlay = imageObject.GetComponent<RawImage>();
        overlay.raycastTarget = false;
        RectTransform rect = overlay.rectTransform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        overlay.enabled = false;
    }

    // 撃破時の姿勢と再生設定を保存し、カメラ更新後の描画を準備する。
    public bool CaptureHit(LastEnemyImpactArea area, EnemyHealth victim)
    {
        Step[] configuredSequence = settings != null ? settings.Sequence : sequence;
        if (!isActiveAndEnabled || overlay == null || configuredSequence == null || configuredSequence.Length == 0) return false;
        if (owner != null && owner != area && hitFrame == Time.frameCount) return false;
        StopPlayback();
        // 演出の途中で共有アセットを編集しても、開始時の設定で最後まで再生する。
        activeSequence = (Step[])configuredSequence.Clone();
        activeDelayFrames = settings != null ? settings.DelayFrames : Mathf.Max(0, delayFrames);
        activeOpacityThreshold = settings != null ? settings.OpacityThreshold : Mathf.Clamp01(opacityThreshold);
        activeMaxEffectViewportSpan = settings != null
            ? settings.MaxEffectViewportSpan : LastEnemyImpactSettings.DEFAULT_MAX_EFFECT_VIEWPORT_SPAN;
        owner = area;
        hitFrame = Time.frameCount;
        hitScene = victim.gameObject.scene;
        needsSnapshot = Array.Exists(activeSequence, step => UsesSubjects(step.kind));
        cameraAtHit = gameplayCamera != null ? gameplayCamera : Camera.main;
        if (cameraAtHit != null)
        {
            screenCanvas.targetDisplay = cameraAtHit.targetDisplay;
            ResolvePixelCameras();
        }
        chromaticPixels = settings != null ? settings.ChromaticPixels : LastEnemyImpactSettings.DEFAULT_CHROMATIC_PIXELS;
        outlinePixels = settings != null ? settings.OutlinePixels : LastEnemyImpactSettings.DEFAULT_OUTLINE_PIXELS;
        bool needsColor = Array.Exists(activeSequence, step => step.kind == FrameKind.Blur || step.kind == FrameKind.ColorInvert);
        blurPixels = settings != null ? settings.BlurPixels : LastEnemyImpactSettings.DEFAULT_BLUR_PIXELS;
        shakeDistance = settings != null ? settings.ShakeDistance : LastEnemyImpactSettings.DEFAULT_SHAKE_DISTANCE;
        bool needsCamera = needsColor || Array.Exists(activeSequence, step => step.kind == FrameKind.CameraShake) || needsSnapshot || Array.Exists(activeSequence, step =>
            step.kind == FrameKind.Gameplay && (step.Zoom > 1f || step.filterLayers));
        if ((needsCamera && cameraAtHit == null) || (needsSnapshot && maskShader == null))
        {
            Debug.LogError("インパクトフレームに必要なゲームカメラまたは描画シェーダーが見つかりません。", this);
            StopPlayback();
            return false;
        }
        try
        {
            if (needsColor && colorMaterial == null)
            {
                var shader = Resources.Load<Shader>("LastEnemyImpactColor");
                if (shader == null || !shader.isSupported)
                    throw new InvalidOperationException("インパクトフレームのカラー効果シェーダーを読み込めません。");
                colorMaterial = new Material(shader);
            }
            SensorPlayerController controller = player != null
                ? player.GetComponentInParent<SensorPlayerController>()
                : FindAnyObjectByType<SensorPlayerController>();
            if (controller == null && player != null) controller = player.GetComponentInChildren<SensorPlayerController>();
            if (player == null && controller != null) player = controller.transform;
            // 撮影から表示終了まで同じ位置を維持する。表示までの待ち時間も含める。
            if (controller != null && Array.Exists(activeSequence, step => step.kind != FrameKind.Gameplay || step.zoomIn))
            {
                if (!controller.FreezeForImpactFrame(this))
                {
                    StopPlayback();
                    return false;
                }
                frozenPlayer = controller;
            }
            if (!needsSnapshot) return true;

            // 撃破直後に消える敵だけは、カメラの更新を待たずに姿勢を確保する。
            CollectEnemy(victim);
            foreach (Renderer renderer in subjects.Keys)
                victimPose.Capture(renderer, cameraAtHit, maskShader, activeOpacityThreshold);
            subjects.Clear();
            Collect(player, Subjects.Player);
            foreach (EnemyHealth enemy in FindObjectsByType<EnemyHealth>(FindObjectsSortMode.None))
                if (enemy != victim && enemy.gameObject.scene == hitScene && !enemy.IsDead) CollectEnemy(enemy);
            foreach (Transform extra in extraSubjects) Collect(extra, Subjects.Extras);
            if (Array.Exists(activeSequence, step => UsesSubjects(step.kind) && step.selectSubjects && (step.subjects & Subjects.Scenery) != 0))
            {
                foreach (Renderer renderer in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                    if (renderer.gameObject.scene == hitScene && !subjects.ContainsKey(renderer) &&
                        !renderer.transform.IsChildOf(victim.transform) && !LastEnemyImpactMask.IsEffect(renderer) &&
                        renderer.GetComponentInParent<Canvas>() == null && renderer.GetComponentInParent<EnemyHealth>() == null &&
                        renderer.GetComponentInParent<SensorPlayerController>() == null)
                        subjects.Add(renderer, Subjects.Scenery);
            }
            return true;
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            StopPlayback();
            return false;
        }
    }

    // 重複する親子が登録されていても各Rendererを一度だけ集める。
    private void Collect(Transform root, Subjects group)
    {
        if (root == null) return;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
            Register(renderer, group);
    }

    // 粒子・線・軌跡を親の分類から独立させ、複数の追加対象をまとめる。
    private void Register(Renderer renderer, Subjects group)
    {
        if (LastEnemyImpactMask.IsEffect(renderer)) group = Subjects.Effects;
        subjects.TryGetValue(renderer, out Subjects existing);
        subjects[renderer] = existing | group;
    }

    // 敵の見た目の階層に絞り、照準線・デバッグ・攻撃補助オブジェクトを巻き込まない。
    private void CollectEnemy(EnemyHealth enemy)
    {
        Transform visual = enemy.transform.Find(ENEMY_VISUAL_ROOT_NAME);
        if (visual != null)
        {
            Collect(visual, Subjects.Enemies);
            return;
        }

        // モデル直付けの敵や、名前が異なるアニメーション付きPrefabも扱う。
        foreach (Renderer renderer in enemy.GetComponents<Renderer>())
            Register(renderer, Subjects.Enemies);
        Animator animator = enemy.GetComponentInChildren<Animator>();
        if (animator != null && animator.transform != enemy.transform) Collect(animator.transform, Subjects.Enemies);
    }

    // 致死打が生成した独立エフェクトを描画直前まで保持する。
    public void AddEffect(LastEnemyImpactArea area, GameObject effect)
    {
        if (owner == area && needsSnapshot) hitEffects.Add(effect);
    }

    // このフレームのカメラ追従とシェイクが終わった後の描画を予約する。
    public bool Play(LastEnemyImpactArea area)
    {
        if (owner != area) return false;
        playing = true;
        return true;
    }

    // ピクセル合成に割り当てられたテクスチャから、この画面専用の撮影カメラを解決する。
    private void ResolvePixelCameras()
    {
        pixelController = null;
        Array.Clear(pixelCameras, 0, pixelCameras.Length);
        foreach (var controller in FindObjectsByType<PixelLayerRenderController>(FindObjectsSortMode.None))
        {
            if (controller.MainCamera != cameraAtHit || !controller.isActiveAndEnabled) continue;
            pixelController = controller;
            Material material = controller.CompositeMaterial != null ? controller.CompositeMaterial : controller.VolumetricFogMaterial;
            if (material == null) return;
            foreach (var marker in FindObjectsByType<PixelCaptureViewMarker>(FindObjectsSortMode.None))
            {
                int i = marker.CaptureIndex;
                if (marker.View != PixelCaptureView.Game || i < 0 || i >= pixelCameras.Length ||
                    !marker.TryGetComponent(out Camera capture) || capture.targetTexture == null) continue;
                if (material.HasProperty(PIXEL_TEXTURES[i]) && material.GetTexture(PIXEL_TEXTURES[i]) == capture.targetTexture)
                    pixelCameras[i] = capture;
            }
            return;
        }
    }

    // 命中時のモデルと生成直後のエフェクトを、通常画面と同じ投影・解像度で重ねる。
    private void ComposeEffects(Step step)
    {
        liveSubjects.Clear();
        foreach (var entry in subjects)
            if (entry.Key != null) liveSubjects.Add(entry.Key, entry.Value);
        bool needsEffects = !step.selectSubjects || (step.subjects & Subjects.Effects) != 0;
        if (needsEffects) CollectSceneEffects();
        else
        {
            // 通知済みのエフェクトは追加対象や地形にも登録されている場合がある。
            foreach (GameObject effect in hitEffects)
                if (effect != null)
                    foreach (Renderer renderer in effect.GetComponentsInChildren<Renderer>())
                        liveSubjects.Remove(renderer);
        }
        if (styleMaterial == null) styleMaterial = new Material(maskShader);
        uint activeBits = 0;
        for (int i = 0; i < pixelCameras.Length; i++)
        {
            Camera capture = pixelCameras[i];
            if (pixelController == null || !pixelController.PixelRenderingEnabled || capture == null ||
                !capture.isActiveAndEnabled || capture.targetTexture == null)
            {
                styleMaterial.SetTexture(PIXEL_MASKS[i], Texture2D.blackTexture);
                continue;
            }
            activeBits |= PIXEL_BITS[i];
            var rt = capture.targetTexture;
            EnsureSnapshot(ref pixelMasks[i], rt.width, rt.height, 0, PIXEL_MASKS[i]);
            DrawView(step, pixelMasks[i], capture, PIXEL_BITS[i], PIXEL_BITS[i]);
            styleMaterial.SetTexture(PIXEL_MASKS[i], pixelMasks[i]);
        }

        int width = Mathf.Max(1, cameraAtHit.pixelWidth);
        int height = Mathf.Max(1, cameraAtHit.pixelHeight);
        EnsureSnapshot(ref snapshot, width, height, 0, "Last Enemy Impact Mask");
        EnsureSnapshot(ref composedSnapshot, width, height, 0, "Last Enemy Impact Composite");
        DrawView(step, snapshot, cameraAtHit, 0, activeBits);
        BlitPass(snapshot, composedSnapshot, "Combine");
    }

    // 命中通知とシーン直下の粒子・軌跡を、この描画フレームの対象に加える。
    private void CollectSceneEffects()
    {
        foreach (GameObject effect in hitEffects)
            if (effect != null)
                foreach (Renderer renderer in effect.GetComponentsInChildren<Renderer>())
                    liveSubjects[renderer] = Subjects.Effects;
        foreach (ParticleSystemRenderer renderer in FindObjectsByType<ParticleSystemRenderer>(FindObjectsSortMode.None))
            if (IsSceneEffect(renderer)) liveSubjects[renderer] = Subjects.Effects;
        foreach (TrailRenderer renderer in FindObjectsByType<TrailRenderer>(FindObjectsSortMode.None))
            if (IsSceneEffect(renderer)) liveSubjects[renderer] = Subjects.Effects;
        foreach (LineRenderer renderer in FindObjectsByType<LineRenderer>(FindObjectsSortMode.None))
            if (IsSceneEffect(renderer)) liveSubjects[renderer] = Subjects.Effects;

        if (Time.timeScale <= 0f) PrepareStartingParticles();
    }

    // 同じカメラに属する対象だけを、フィルター済みのマスクへ描く。
    private void DrawView(Step step, RenderTexture texture, Camera camera, uint groupBits, uint pixelBits)
    {
        LastEnemyImpactMask.Draw(liveSubjects, victimPose, step, texture, camera, groupBits, pixelBits,
            maskShader, activeOpacityThreshold, activeMaxEffectViewportSpan, primedEffects);
    }

    // Playの直後に止まったときだけ、最初の可視粒子を用意して再生を続ける。
    private void PrepareStartingParticles()
    {
        foreach (Renderer renderer in liveSubjects.Keys)
        {
            if (renderer is not ParticleSystemRenderer particles || !particles.enabled || particles.forceRenderingOff ||
                !particles.TryGetComponent(out ParticleSystem system) || !system.isPlaying ||
                system.isPaused || system.main.loop || system.main.useUnscaledTime || system.time > 0f ||
                !primedEffects.Add(particles)) continue;

            if (system.particleCount > 0 || system.main.stopAction != ParticleSystemStopAction.None ||
                system.collision.enabled || system.trigger.enabled || system.subEmitters.enabled) continue;
            system.Simulate(1f / 60f, false, false, false);
            system.Play(false);
        }
    }

    // シーン直下に生成されたエフェクトを取り込み、キャラクター階層との二重撮影を防ぐ。
    private bool IsSceneEffect(Renderer renderer)
    {
        return renderer.gameObject.scene == hitScene &&
               renderer.GetComponentInParent<SensorPlayerController>() == null &&
               renderer.GetComponentInParent<EnemyHealth>() == null;
    }

    // シルエットの撮影を必要とする画面効果を判定する。
    public static bool UsesSubjects(FrameKind kind) =>
        kind == FrameKind.Threshold || kind == FrameKind.InvertedThreshold ||
        kind == FrameKind.ChromaticAberration || kind == FrameKind.Outline;

    // 合成前のRenderTextureを復元して、他の描画処理と干渉しないようにする。
    private void BlitPass(RenderTexture source, RenderTexture target, string pass)
    {
        int index = styleMaterial.FindPass(pass);
        if (index < 0) throw new InvalidOperationException($"インパクトフレームの描画パス {pass} が見つかりません。");
        RenderTexture previous = RenderTexture.active;
        try { Graphics.Blit(source, target, styleMaterial, index); }
        finally { RenderTexture.active = previous; }
    }

    // 選択されたコマの効果を適用する。色ずれと輪郭の幅は表示ピクセル単位。
    private Texture StyleSnapshot(Step step)
    {
        ComposeEffects(step);
        if (step.kind == FrameKind.Threshold) return composedSnapshot;
        EnsureSnapshot(ref styledSnapshot, composedSnapshot.width, composedSnapshot.height, 0, "Last Enemy Impact Style");
        styleMaterial.SetFloat("_ChromaticPixels", chromaticPixels / step.Zoom);
        styleMaterial.SetFloat("_OutlinePixels", outlinePixels / step.Zoom);
        string pass = step.kind switch
        {
            FrameKind.ChromaticAberration => "Chromatic",
            FrameKind.Outline => "Outline",
            _ => "Invert"
        };
        BlitPass(composedSnapshot, styledSnapshot, pass);
        return styledSnapshot;
    }

    // ゲーム時間が停止している間も、描画ごとに一コマ進める。
    private void LateUpdate()
    {
        if (!playing) return;
        try
        {
            ShowFrame();
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            StopPlayback();
        }
    }

    // 開始フレームからの差で区間を求め、同一フレームで二重に進めない。
    private void ShowFrame()
    {
        if (shownFrame == Time.frameCount) return;
        shownFrame = Time.frameCount;
        int elapsed = Time.frameCount - hitFrame - activeDelayFrames;
        if (elapsed < 0) { overlay.enabled = false; return; }
        foreach (Step step in activeSequence)
        {
            int count = Mathf.Max(1, step.frames);
            if (elapsed < count)
            {
                // 撮影範囲と同じ画面領域に置く。左右の余白や分割画面にも追従する。
                Rect viewport = cameraAtHit != null ? cameraAtHit.rect : new Rect(0, 0, 1, 1);
                overlay.rectTransform.anchorMin = viewport.min;
                overlay.rectTransform.anchorMax = viewport.max;
                float span = 1f / step.Zoom;
                overlay.uvRect = new Rect((1f - span) * 0.5f, (1f - span) * 0.5f, span, span);
                bool gameplayView = UsesGameplayView(step.kind);
                bool captureColor = step.kind == FrameKind.Blur || step.kind == FrameKind.ColorInvert;
                SetColorCapture(captureColor ? cameraAtHit : null);
                // 描画コマに合わせた揺れなので、ゲーム時間停止中も同じ長さで再生する。
                shakeOffset = step.kind == FrameKind.CameraShake
                    ? shakeDistance * (cameraAtHit.transform.right * (elapsed % 2 == 0 ? 1f : -1f) +
                        cameraAtHit.transform.up * (elapsed % 4 < 2 ? 0.35f : -0.35f))
                    : Vector3.zero;
                if (gameplayView) overlay.uvRect = new Rect(0f, 0f, 1f, 1f);
                gameplayZoom = gameplayView ? step.Zoom : 1f;
                gameplayLayers = gameplayView && step.filterLayers ? step.visibleLayers.value : ~0;
                if (captureColor)
                {
                    EnsureSnapshot(ref colorFrame, Mathf.Max(1, cameraAtHit.pixelWidth), Mathf.Max(1, cameraAtHit.pixelHeight), 0, "Impact Camera Color");
                    colorFrame.filterMode = FilterMode.Bilinear;
                    colorPass = colorMaterial.FindPass(step.kind == FrameKind.Blur ? "Blur" : "ColorInvert");
                    if (colorPass < 0) throw new InvalidOperationException("カラー効果の描画パスが見つかりません。");
                    colorMaterial.SetVector("_RadiusUV", new Vector4(blurPixels / colorFrame.width, blurPixels / colorFrame.height, 0, 0));
                    overlay.texture = colorFrame;
                }
                else overlay.texture = UsesSubjects(step.kind) ? StyleSnapshot(step) : Texture2D.whiteTexture;
                overlay.color = step.kind == FrameKind.Black ? Color.black : Color.white;
                overlay.enabled = !gameplayView || captureColor;
                return;
            }
            elapsed -= count;
        }
        StopPlayback();
    }

    // カラー効果の区間に限り、ゲームカメラの描画結果を受け取る。
    private void SetColorCapture(Camera camera)
    {
        if (captureCamera == camera) return;
        if (captureCamera != null) CameraCaptureBridge.RemoveCaptureAction(captureCamera, CaptureColor);
        captureCamera = camera;
        if (camera != null) CameraCaptureBridge.AddCaptureAction(camera, CaptureColor);
    }

    // 同じフレームのカメラ映像を加工し、表示用テクスチャへ書き出す。
    private void CaptureColor(RenderTargetIdentifier source, CommandBuffer commands)
    {
        if (colorFrame != null && colorMaterial != null && colorPass >= 0)
            commands.Blit(source, colorFrame, colorMaterial, colorPass);
    }

    // リスポーンや増援で取り消されたエリアの表示だけを終了する。
    public void Cancel(LastEnemyImpactArea area)
    {
        if (owner == area) StopPlayback();
    }

    // 再出現や無効化でプレイヤーが切り替わるときは、終了まで固定し続けない。
    public void CancelForPlayer(SensorPlayerController controller)
    {
        if (frozenPlayer == controller) StopPlayback();
    }

    // 通常のゲーム画面へ戻し、次の戦闘の撮影待ちにする。
    private void StopPlayback()
    {
        if (overlay != null) { overlay.enabled = false; overlay.texture = null; }
        hitEffects.Clear();
        primedEffects.Clear();
        subjects.Clear();
        liveSubjects.Clear();
        victimPose.Dispose();
        SetColorCapture(null);
        shakeOffset = Vector3.zero;
        gameplayZoom = 1f;
        gameplayLayers = ~0;
        RestoreAllCameras();
        shownFrame = -1;
        activeSequence = null;
        owner = null;
        playing = false;
        SensorPlayerController controller = frozenPlayer;
        frozenPlayer = null;
        if (controller != null) controller.ReleaseImpactFrameFreeze(this);
    }

    // 通常画面のズームをレンダリング中だけ適用するため、カメラ通知を購読する。
    private void OnEnable()
    {
        RenderPipelineManager.beginCameraRendering += BeginCamera;
        RenderPipelineManager.endCameraRendering += EndCamera;
    }

    // 通常画面のズームを実際の撮影カメラにだけ適用する。
    private void BeginCamera(ScriptableRenderContext context, Camera camera)
    {
        if (!playing || (gameplayZoom <= 1f && gameplayLayers == ~0 && shakeOffset == Vector3.zero) || savedCameraSettings.ContainsKey(camera)) return;
        if (camera != cameraAtHit && Array.IndexOf(pixelCameras, camera) < 0) return;
        savedCameraSettings.Add(camera, (camera.orthographicSize, camera.fieldOfView, camera.cullingMask));
        if (shakeOffset != Vector3.zero)
        {
            positionsBeforeShake.Add(camera, camera.transform.position);
            camera.transform.position += shakeOffset;
        }
        camera.cullingMask &= gameplayLayers;
        if (gameplayZoom <= 1f) return;
        if (camera.orthographic) camera.orthographicSize /= gameplayZoom;
        else camera.fieldOfView = 2f * Mathf.Rad2Deg * Mathf.Atan(Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) / gameplayZoom);
    }

    // 描画直後にゲーム側のレンズと表示レイヤーを戻す。
    private void EndCamera(ScriptableRenderContext context, Camera camera)
    {
        if (!savedCameraSettings.TryGetValue(camera, out var original)) return;
        RestoreCamera(camera, original);
        savedCameraSettings.Remove(camera);
    }

    // 途中でキャンセルされた場合も、描画中のカメラを元に戻す。
    private void RestoreAllCameras()
    {
        foreach (var pair in savedCameraSettings) RestoreCamera(pair.Key, pair.Value);
        savedCameraSettings.Clear();
        positionsBeforeShake.Clear();
    }

    // 撮影前の表示レイヤーと拡大率を復元する。
    private void RestoreCamera(Camera camera, (float size, float fov, int mask) original)
    {
        if (camera == null) return;
        if (positionsBeforeShake.TryGetValue(camera, out var position))
        {
            camera.transform.position = position;
            positionsBeforeShake.Remove(camera);
        }
        camera.cullingMask = original.mask;
        if (camera.orthographic) camera.orthographicSize = original.size;
        else camera.fieldOfView = original.fov;
    }

    // 無効化されたときも画面や撮影バッファを残さない。
    private void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= BeginCamera;
        RenderPipelineManager.endCameraRendering -= EndCamera;
        StopPlayback();
        for (int i = 0; i < pixelMasks.Length; i++) ReleaseSnapshot(ref pixelMasks[i]);
        ReleaseSnapshot(ref colorFrame);
        if (colorMaterial != null) Destroy(colorMaterial);
        ReleaseSnapshot(ref snapshot);
        ReleaseSnapshot(ref composedSnapshot);
        ReleaseSnapshot(ref styledSnapshot);
        if (styleMaterial != null)
        {
            Destroy(styleMaterial);
            styleMaterial = null;
        }
    }

    // サイズの変更や描画デバイスによる開放に対応し、撮影用テクスチャを再確保する。
    private static void EnsureSnapshot(ref RenderTexture texture, int width, int height, int depth, string textureName)
    {
        if (texture != null && texture.width == width && texture.height == height && texture.IsCreated()) return;
        ReleaseSnapshot(ref texture);
        texture = new RenderTexture(width, height, depth, RenderTextureFormat.ARGB32)
        {
            name = textureName,
            filterMode = FilterMode.Point,
            wrapMode = TextureWrapMode.Clamp
        };
        if (!texture.Create()) throw new InvalidOperationException("撮影用テクスチャを作成できませんでした。");
    }

    // 撮影用に確保したGPUメモリを解放する。
    private static void ReleaseSnapshot(ref RenderTexture texture)
    {
        if (texture == null) return;
        texture.Release();
        Destroy(texture);
        texture = null;
    }

    // コンポーネントだけを破棄した場合も生成したCanvasを回収する。
    private void OnDestroy()
    {
        if (screenCanvas != null) Destroy(screenCanvas.gameObject);
    }
}
