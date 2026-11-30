using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Serialization;
using UnityEngine.UI;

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
        [InspectorName("閾値変換（反転）")] InvertedThreshold = 4
    }

    [Serializable]
    public struct Step
    {
        [Tooltip("この区間に映す内容です。通常画面を挟むと演出を途中で一度消せます。")]
        public FrameKind kind;
        [Min(1), Tooltip("この種類を連続して映す描画フレーム数です。")]
        public int frames;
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

    private readonly HashSet<Renderer> subjects = new();
    private readonly HashSet<GameObject> hitEffects = new();
    private readonly HashSet<ParticleSystemRenderer> primedEffects = new();
    private readonly Plane[] viewPlanes = new Plane[6];
    private LastEnemyImpactArea owner;
    private SensorPlayerController frozenPlayer;
    private RawImage overlay;
    private Canvas screenCanvas;
    private RenderTexture snapshot;
    private RenderTexture composedSnapshot;
    private RenderTexture invertedSnapshot;
    private Shader maskShader;
    private Material inversionMaterial;
    private Camera cameraAtHit;
    private Scene hitScene;
    private Matrix4x4 viewProjection;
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

    // 死亡演出の前にプレイヤーと敵だけを黒背景へ描画する。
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
        needsSnapshot = Array.Exists(activeSequence, step => IsThresholdFrame(step.kind));
        cameraAtHit = gameplayCamera != null ? gameplayCamera : Camera.main;
        if (cameraAtHit != null) screenCanvas.targetDisplay = cameraAtHit.targetDisplay;
        if (needsSnapshot && (cameraAtHit == null || maskShader == null))
        {
            Debug.LogError("閾値変換に必要なゲームカメラまたはLastEnemyImpactMaskシェーダーが見つかりません。", this);
            StopPlayback();
            return false;
        }
        try
        {
            SensorPlayerController controller = player != null
                ? player.GetComponentInParent<SensorPlayerController>()
                : FindAnyObjectByType<SensorPlayerController>();
            if (controller == null && player != null) controller = player.GetComponentInChildren<SensorPlayerController>();
            if (player == null && controller != null) player = controller.transform;
            // 撮影から表示終了まで同じ位置を維持する。表示までの待ち時間も含める。
            if (controller != null && Array.Exists(activeSequence, step => step.kind != FrameKind.Gameplay))
            {
                if (!controller.FreezeForImpactFrame(this))
                {
                    StopPlayback();
                    return false;
                }
                frozenPlayer = controller;
            }
            if (!needsSnapshot) return true;

            int width = Mathf.Max(1, cameraAtHit.pixelWidth);
            int height = Mathf.Max(1, cameraAtHit.pixelHeight);
            EnsureSnapshot(ref snapshot, width, height, 0, "Last Enemy Impact Mask");
            viewProjection = GL.GetGPUProjectionMatrix(cameraAtHit.projectionMatrix, true) * cameraAtHit.worldToCameraMatrix;
            GeometryUtility.CalculateFrustumPlanes(cameraAtHit, viewPlanes);
            subjects.Clear();
            Collect(player);
            CollectEnemy(victim);
            foreach (EnemyHealth enemy in FindObjectsByType<EnemyHealth>(FindObjectsSortMode.None))
                if (enemy != victim && enemy.gameObject.scene == victim.gameObject.scene && !enemy.IsDead) CollectEnemy(enemy);
            foreach (Transform extra in extraSubjects) Collect(extra);
            LastEnemyImpactMask.Draw(subjects, snapshot, cameraAtHit, viewProjection, viewPlanes, maskShader,
                activeOpacityThreshold, activeMaxEffectViewportSpan, true, primedEffects);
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
    private void Collect(Transform root)
    {
        if (root == null) return;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>())
            subjects.Add(renderer);
    }

    // 敵の見た目の階層に絞り、照準線・デバッグ・攻撃補助オブジェクトを巻き込まない。
    private void CollectEnemy(EnemyHealth enemy)
    {
        Transform visual = enemy.transform.Find(ENEMY_VISUAL_ROOT_NAME);
        if (visual != null)
        {
            Collect(visual);
            return;
        }

        // モデル直付けの敵や、名前が異なるアニメーション付きPrefabも扱う。
        foreach (Renderer renderer in enemy.GetComponents<Renderer>())
            subjects.Add(renderer);
        Animator animator = enemy.GetComponentInChildren<Animator>();
        if (animator != null && animator.transform != enemy.transform) Collect(animator.transform);
    }

    // 致死打が生成した独立エフェクトを描画直前まで保持する。
    public void AddEffect(LastEnemyImpactArea area, GameObject effect)
    {
        if (owner == area && needsSnapshot) hitEffects.Add(effect);
    }

    // 命中・死亡エフェクトを重ね、指定した先頭コマを同じフレームで反映する。
    public bool Play(LastEnemyImpactArea area)
    {
        if (owner != area) return false;
        try
        {
            playing = true;
            ShowFrame();
            return true;
        }
        catch (Exception error)
        {
            Debug.LogException(error, this);
            StopPlayback();
            return false;
        }
    }

    // 撃破時に保存したキャラクターの画像へ、この描画フレームの独立エフェクトを重ねる。
    private void ComposeEffects()
    {
        EnsureSnapshot(ref composedSnapshot, snapshot.width, snapshot.height, 0, "Last Enemy Impact With Effects");
        RenderTexture previous = RenderTexture.active;
        try
        {
            if ((SystemInfo.copyTextureSupport & CopyTextureSupport.Basic) != 0)
                Graphics.CopyTexture(snapshot, composedSnapshot);
            else
                Graphics.Blit(snapshot, composedSnapshot);
        }
        finally
        {
            RenderTexture.active = previous;
        }

        subjects.Clear();
        foreach (GameObject effect in hitEffects)
            if (effect != null) Collect(effect.transform);

        // 通知のない斬撃や撃破火花も、同じシーンに実在する独立エフェクトなら拾う。
        foreach (ParticleSystemRenderer renderer in FindObjectsByType<ParticleSystemRenderer>(FindObjectsSortMode.None))
            if (IsSceneEffect(renderer)) subjects.Add(renderer);
        foreach (TrailRenderer renderer in FindObjectsByType<TrailRenderer>(FindObjectsSortMode.None))
            if (IsSceneEffect(renderer)) subjects.Add(renderer);
        foreach (LineRenderer renderer in FindObjectsByType<LineRenderer>(FindObjectsSortMode.None))
            if (IsSceneEffect(renderer)) subjects.Add(renderer);

        // ヒットストップで停止した、生成直後の単発粒子を一度だけ進める。
        if (Time.timeScale <= 0f) PrepareStartingParticles();
        LastEnemyImpactMask.Draw(subjects, composedSnapshot, cameraAtHit, viewProjection, viewPlanes, maskShader,
            activeOpacityThreshold, activeMaxEffectViewportSpan, false, primedEffects);
    }

    // Playの直後に止まったときだけ、最初の可視粒子を用意して再生を続ける。
    private void PrepareStartingParticles()
    {
        foreach (Renderer renderer in subjects)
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

    // 通常・反転どちらもキャラクターとエフェクトを合成した画像を使う。
    private static bool IsThresholdFrame(FrameKind kind)
    {
        return kind == FrameKind.Threshold || kind == FrameKind.InvertedThreshold;
    }

    // 完成した撮影画像を一度だけ反転し、対象の輪郭と背景の色を同時に入れ替える。
    private void InvertSnapshot()
    {
        EnsureSnapshot(ref invertedSnapshot, composedSnapshot.width, composedSnapshot.height, 0, "Last Enemy Impact Inverted");
        if (inversionMaterial == null) inversionMaterial = new Material(maskShader);
        int inversionPass = inversionMaterial.FindPass("Invert");
        if (inversionPass < 0) throw new InvalidOperationException("白黒反転用のシェーダーパスが見つかりません。");
        RenderTexture previous = RenderTexture.active;
        try
        {
            Graphics.Blit(composedSnapshot, invertedSnapshot, inversionMaterial, inversionPass);
        }
        finally
        {
            RenderTexture.active = previous;
        }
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
                if (IsThresholdFrame(step.kind)) ComposeEffects();
                if (step.kind == FrameKind.InvertedThreshold) InvertSnapshot();
                overlay.texture = step.kind switch
                {
                    FrameKind.Threshold => composedSnapshot,
                    FrameKind.InvertedThreshold => invertedSnapshot,
                    _ => Texture2D.whiteTexture
                };
                overlay.color = step.kind == FrameKind.Black ? Color.black : Color.white;
                overlay.enabled = step.kind != FrameKind.Gameplay;
                return;
            }
            elapsed -= count;
        }
        StopPlayback();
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
        shownFrame = -1;
        activeSequence = null;
        owner = null;
        playing = false;
        SensorPlayerController controller = frozenPlayer;
        frozenPlayer = null;
        if (controller != null) controller.ReleaseImpactFrameFreeze(this);
    }

    // 無効化されたときも画面や撮影バッファを残さない。
    private void OnDisable()
    {
        StopPlayback();
        ReleaseSnapshot(ref snapshot);
        ReleaseSnapshot(ref composedSnapshot);
        ReleaseSnapshot(ref invertedSnapshot);
        if (inversionMaterial != null)
        {
            Destroy(inversionMaterial);
            inversionMaterial = null;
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
