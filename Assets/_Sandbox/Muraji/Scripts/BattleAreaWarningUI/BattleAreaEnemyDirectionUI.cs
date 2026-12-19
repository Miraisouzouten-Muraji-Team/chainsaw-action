using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

// LateUpdateで発生する命中・ヒットストップとカメラシェイクの後で表示を確定する。
[DefaultExecutionOrder(30000)]
[DisallowMultipleComponent]
[RequireComponent(typeof(Canvas))]
public sealed class BattleAreaEnemyDirectionUI : MonoBehaviour
{
    private const string ENEMY_LAYER = "Enemy";
    private const string WARNING_PIVOT_NAME = "Pivot";
    private const string CLOSE_GATE_NAME = "Close_ShutterGate";

    // 現行のShutterDoorGimmickは開閉の最終位置に到達した後にdoorOpenedをtrueにする。
    // 閉じる扉も同じGimmickを使用するが完了状態の公開APIがないため、読み取り専用で参照する。
    // フィールドを変更したり、扉自身のスクリプトを変更したりしない。
    private static readonly FieldInfo DoorTravelCompletedField =
        typeof(ShutterDoorGimmick).GetField("doorOpened", BindingFlags.Instance | BindingFlags.NonPublic);
    private const float CONTAINMENT_TOLERANCE_SQUARED = 0.000001f;

    [Header("バトルエリア")]
    [Tooltip("指定オブジェクトが中にあり、閉鎖用の扉がある場合は閉鎖が完了したエリアだけを対象にします。既存の3D Box Colliderなどを登録してください。")]
    [SerializeField] private Collider[] battleAreas = Array.Empty<Collider>();

    [Tooltip("このオブジェクトの原点でエリアへの進入を判定し、扉が閉まりきった後から表示します。プレイヤー本体や、プレイヤーの足元に置いた空オブジェクトなどを指定してください。")]
    [SerializeField] private Transform activationTarget;

    [Tooltip("重なった矢印を薄くする対象です。未設定ならPlayerタグのオブジェクトを探します。")]
    [SerializeField] private Transform playerRoot;

    [Tooltip("ステージの追従・ズームの基準となるカメラです。未設定ならMainCameraタグのカメラを使います。")]
    [SerializeField] private Camera gameplayCamera;

    [Header("画面内の表示範囲")]
    [Tooltip("矢印を配置できる画面範囲です。ゲームカメラの左下を(0, 0)、右上を(1, 1)として指定します。矢印はこの範囲の縁に並びます。")]
    [SerializeField] private Rect indicatorViewport = new(0f, 0f, 1f, 1f);

    [Tooltip("敵のモデル中心がこの画面範囲に入ると矢印を隠します。左下を(0, 0)、右上を(1, 1)として指定します。")]
    [SerializeField] private Rect hideWarningViewport = new(0.15f, 0.15f, 0.70f, 0.70f);

    [Header("矢印の表示")]
    [Tooltip("右向きの矢印を表示するUI Prefabを指定してください。ルート直下にPivotがあれば、その子の矢印だけを回します。Prefab内のAnimatorもそのまま動きます。")]
    [SerializeField] private RectTransform warningPrefab;

    [Tooltip("矢印の配置に最低限確保する幅と高さです。アニメーションで見た目が広がる場合は、最大時の範囲に合わせてください。")]
    [SerializeField] private Vector2 indicatorSize = new(58f, 48f);

    [Tooltip("画面端とプレイヤーHUDから空ける幅です。矢印同士の間隔には使用しません。Canvas上の単位です。")]
    [SerializeField, Min(0f)] private float padding = 8f;

    [Tooltip("表示中の矢印の位置・回転・透明度の追従時間（秒）です。0なら即時追従します。")]
    [SerializeField, Min(0f)] private float followSmoothingTime = 0.055f;

    [Tooltip("プレイヤーと重なったときの透明度です。0は透明、1は通常表示です。")]
    [SerializeField, Range(0f, 1f)] private float playerOverlapAlpha = 0.35f;

    [Tooltip("敵の出現と消滅を検索する間隔（秒）です。矢印の位置と画面内判定は毎フレーム更新します。")]
    [SerializeField, Min(0.05f)] private float scanInterval = 0.2f;

    [Tooltip("自動判定に加えて避けたいHUD領域です。独自配置の場合はHUD背景のRectTransformを指定してください。")]
    [SerializeField] private RectTransform[] extraHudAreas = Array.Empty<RectTransform>();

    private sealed class EnemyTarget
    {
        public Transform Root;
        public EnemyHealth Health;
        public Renderer[] Renderers;
    }

    private struct Warning
    {
        public Vector2 Target;
        public int EnemyId;
    }

    private sealed class WarningView
    {
        public RectTransform Holder;
        public CanvasGroup Group;
        public Transform RotationTarget;
        public Quaternion BaseRotation;
        public float DisplayedAngle;
        public Graphic[] Graphics;
    }

    private readonly List<Collider> activeAreas = new();
    private readonly Dictionary<Collider, ShutterDoorGimmick> closingGates = new();
    private readonly HashSet<Collider> completedClosingAreas = new();
    private readonly List<EnemyTarget> enemies = new();
    private readonly HashSet<Transform> foundEnemies = new();
    private readonly Dictionary<Transform, EnemyTarget> cachedEnemies = new();
    private readonly List<Transform> departedEnemies = new();
    private readonly List<Warning> warnings = new();
    private readonly List<Rect> blockedRects = new();
    private readonly Dictionary<int, WarningView> visibleWarnings = new();
    private readonly Stack<WarningView> pooledWarnings = new();
    private readonly HashSet<int> placedEnemies = new();
    private readonly List<int> hiddenEnemies = new();
    private readonly Vector3[] rectCorners = new Vector3[4];
    private Canvas canvas;
    private RectTransform indicatorRoot;
    private Vector2 safeWarningSize;
    private Vector2 warningPivotOffset;
    private readonly HashSet<RectTransform> playerHudRects = new();
    private CameraShake_System[] cameraShakes = Array.Empty<CameraShake_System>();
    private Transform resolvedPlayer;
    private Renderer[] playerRenderers = Array.Empty<Renderer>();
    private int enemyLayer;
    private float nextScanTime;

    // エリアとPrefabを確認し、Canvasの中に矢印の表示先を用意する。
    private void Awake()
    {
        canvas = GetComponent<Canvas>();
        enemyLayer = LayerMask.NameToLayer(ENEMY_LAYER);
        if (activationTarget == null || battleAreas.Length == 0 || enemyLayer < 0 ||
            canvas.rootCanvas.renderMode == RenderMode.WorldSpace)
        {
            Debug.LogError("敵方向UIには、スクリーン空間のCanvas、エリアCollider、判定用オブジェクト、Enemyレイヤーが必要です。", this);
            enabled = false;
            return;
        }

        foreach (Collider area in battleAreas)
        {
            if (area == null || area is BoxCollider || area is SphereCollider || area is CapsuleCollider ||
                (area is MeshCollider mesh && mesh.convex)) continue;
            Debug.LogError($"敵方向UIのエリアにはBox、Sphere、CapsuleまたはConvex Mesh Colliderを指定してください。対象は {area.name} です。", area);
            enabled = false;
            return;
        }

        if (warningPrefab == null)
        {
            Debug.LogError("敵方向UIのWarning Prefabに、RectTransformを持つUI Prefabを指定してください。", this);
            enabled = false;
            return;
        }

        // BattleAreaSetの構成に従い、エリアColliderと同じ親にある閉鎖扉を登録する。
        foreach (Collider area in battleAreas)
        {
            if (area == null) continue;
            ShutterDoorGimmick gate = FindClosingGate(area.transform);
            if (gate != null) closingGates[area] = gate;
        }
        if (closingGates.Count > 0 &&
            (DoorTravelCompletedField == null || DoorTravelCompletedField.FieldType != typeof(bool)))
        {
            Debug.LogError("敵方向UI: ShutterDoorGimmickの閉鎖完了状態を取得できません。扉付きエリアの警告を安全のため表示しません。", this);
        }

        indicatorRoot = (RectTransform)new GameObject("Enemy Direction Indicators", typeof(RectTransform)).transform;
        indicatorRoot.gameObject.layer = canvas.gameObject.layer;
        indicatorRoot.SetParent(canvas.transform, false);
        indicatorRoot.anchorMin = Vector2.zero;
        indicatorRoot.anchorMax = Vector2.one;
        indicatorRoot.offsetMin = Vector2.zero;
        indicatorRoot.offsetMax = Vector2.zero;

        // 最初の表示用インスタンスから、Prefabの大きさも含めて予約範囲を決める。
        WarningView firstWarning = CreateWarningView();
        // 回転やアニメーションで画像が広がってもHUDを避けるため、全方向の範囲を予約する。
        safeWarningSize = MeasureSafeWarningSize(firstWarning);
        warningPivotOffset = (Vector2)firstWarning.Holder.InverseTransformPoint(firstWarning.RotationTarget.position);
        pooledWarnings.Push(firstWarning);
    }

    // カメラ移動後に敵の表示状態を確かめ、矢印を表示する。
    private void LateUpdate()
    {
        // 扉の演出ではヒットストップと違い、表示済みの警告も隠す。
        // 操作ロック解除時には閉鎖と通常カメラへの復帰が済んでいる。
        if (GameplaySequenceLock.IsSequenceLocked)
        {
            nextScanTime = 0f;
            placedEnemies.Clear();
            HideUnused();
            return;
        }

        // 通常のヒットストップでは従来通り表示を保持する。
        if (Time.timeScale <= 0f || Time.deltaTime <= 0f) return;

        placedEnemies.Clear();
        Camera camera = gameplayCamera != null ? gameplayCamera : Camera.main;
        RefreshActiveAreas();
        if (activeAreas.Count == 0 || camera == null || !camera.isActiveAndEnabled || !canvas.isActiveAndEnabled)
        {
            nextScanTime = 0f;
            HideUnused();
            return;
        }

        if (Time.time >= nextScanTime)
        {
            nextScanTime = Time.time + Mathf.Max(0.05f, scanInterval);
            ScanScene();
        }

        Canvas rootCanvas = canvas.rootCanvas;
        Camera uiCamera = GetCanvasCamera(rootCanvas, camera);
        // RenderTextureを全画面に合成する場合も、Viewport座標からCanvasへ変換する。
        Rect cameraPixels = camera.targetTexture == null ? camera.pixelRect : rootCanvas.pixelRect;
        Rect safePixels = Intersect(cameraPixels, rootCanvas.pixelRect);
        if (rootCanvas.targetDisplay == 0) safePixels = Intersect(safePixels, Screen.safeArea);
        Rect placement = ClampViewport(indicatorViewport);
        Rect placementPixels = Intersect(safePixels,
            new Rect(cameraPixels.min + Vector2.Scale(placement.min, cameraPixels.size),
                Vector2.Scale(placement.size, cameraPixels.size)));
        if (placementPixels.width <= 0f || placementPixels.height <= 0f ||
            !TryToLocal(placementPixels.min, uiCamera, out Vector2 lowerLeft) ||
            !TryToLocal(placementPixels.max, uiCamera, out Vector2 upperRight))
        {
            HideUnused();
            return;
        }

        Rect display = Intersect(new Rect(lowerLeft, upperRight - lowerLeft), indicatorRoot.rect);
        if (display.width <= 0f || display.height <= 0f)
        {
            HideUnused();
            return;
        }

        Vector3 shakeOffset = GetCameraShakeOffset(camera.transform);
        bool hasPlayerBounds = TryGetPlayerRect(camera, uiCamera, cameraPixels, shakeOffset, out Rect playerRect);
        Vector2 origin = hasPlayerBounds ? playerRect.center : display.center;
        Rect hideViewport = ClampViewport(hideWarningViewport);
        CollectWarnings(camera, uiCamera, cameraPixels, hideViewport, shakeOffset);
        if (warnings.Count == 0)
        {
            HideUnused();
            return;
        }

        // HUDのみを障害物にする。矢印は互いに独立して配置し、重なっても押し出さない。
        CollectHudRects(rootCanvas, camera, uiCamera, display);

        // 現在のアニメーションで広がった表示範囲を反映。最大値を保持してサイズの揺れを防ぐ。
        foreach (WarningView view in visibleWarnings.Values)
            safeWarningSize = Vector2.Max(safeWarningSize, MeasureSafeWarningSize(view));

        // 時間ベースの指数補間で、フレームレートによらず同じ追従感にする。
        float smoothing = Mathf.Max(0f, followSmoothingTime);
        float blend = smoothing <= 0f ? 1f : 1f - Mathf.Exp(-Time.deltaTime / smoothing);
        foreach (Warning warning in warnings)
        {
            float clearance = Mathf.Max(0f, padding);
            if (!BattleAreaWarningPlacement.TryPlace(display, origin, warning.Target, safeWarningSize, blockedRects,
                clearance, warningPivotOffset, false, out Rect footprint, out float angle)) continue;

            float alpha = hasPlayerBounds && playerRect.Overlaps(footprint) ? playerOverlapAlpha : 1f;
            bool isNew = !visibleWarnings.ContainsKey(warning.EnemyId);
            WarningView view = ShowWarning(warning.EnemyId, footprint.center, angle, alpha, blend, display, clearance);

            // プールからの再表示やAnimator初期化で想定より大きい画像になった場合も、
            // そのフレームにHUDへ重ねない。置ける場所がなければHideUnusedで非表示にする。
            if (isNew)
                safeWarningSize = Vector2.Max(safeWarningSize, MeasureSafeWarningSize(view));
            if (!IsWarningPositionClear(view.Holder.anchoredPosition, safeWarningSize, display, clearance))
            {
                if (!BattleAreaWarningPlacement.TryPlace(display, origin, warning.Target, safeWarningSize, blockedRects,
                    clearance, warningPivotOffset, false, out footprint, out angle)) continue;

                view.Holder.anchoredPosition = footprint.center;
                view.DisplayedAngle = angle;
                view.RotationTarget.localRotation = Quaternion.Euler(0f, 0f, angle) * view.BaseRotation;
            }
            placedEnemies.Add(warning.EnemyId);
        }

        HideUnused();
    }

    // 実際のBattleAreaSetではBattleAreaColliderとClose_ShutterGateが同じ親の子。
    // Colliderをルートに登録している場合にも対応し、別エリアの扉をシーン全体から探さない。
    private static ShutterDoorGimmick FindClosingGate(Transform areaTransform)
    {
        for (Transform root = areaTransform; root != null; root = root.parent)
        {
            Transform child = root.Find(CLOSE_GATE_NAME);
            if (child != null && child.TryGetComponent(out ShutterDoorGimmick gate))
                return gate;
        }
        return null;
    }

    // 現在の扉は一度だけ閉鎖する設計。実際の閉鎖完了を確認してから記録する。
    // カメラ演出なし(isPlay=false)でも、閉鎖中は表示を開始しない。
    private bool IsAreaReady(Collider area)
    {
        if (!closingGates.TryGetValue(area, out ShutterDoorGimmick gate)) return true; // 扉のないエリアは従来通り。
        if (completedClosingAreas.Contains(area)) return true;
        if (gate == null || DoorTravelCompletedField == null ||
            DoorTravelCompletedField.FieldType != typeof(bool)) return false;
        if (!(DoorTravelCompletedField.GetValue(gate) is bool completed) || !completed) return false;
        completedClosingAreas.Add(area);
        return true;
    }

    // プレイヤーが範囲内にいて、閉鎖完了済みのエリアだけを対象にする。
    private void RefreshActiveAreas()
    {
        activeAreas.Clear();
        if (activationTarget == null || !activationTarget.gameObject.activeInHierarchy) return;

        Vector3 position = activationTarget.position;
        foreach (Collider area in battleAreas)
        {
            if (area != null && area.enabled && area.gameObject.activeInHierarchy &&
                Contains(area, position) && IsAreaReady(area))
                activeAreas.Add(area);
        }
    }

    // Enemyレイヤーの親を一度だけ登録し、Canvas・カメラシェイク・プレイヤーの描画範囲を取得する。
    private void ScanScene()
    {
        enemies.Clear();
        foundEnemies.Clear();

        foreach (Transform candidate in FindObjectsByType<Transform>(FindObjectsSortMode.None))
        {
            if (candidate.gameObject.layer != enemyLayer) continue;

            // モデルなどの子もEnemyレイヤーなら、最上位のEnemyレイヤーの親にまとめる。
            Transform root = candidate;
            for (Transform parent = root.parent; parent != null; parent = parent.parent)
            {
                if (parent.gameObject.layer == enemyLayer) root = parent;
            }

            if (!foundEnemies.Add(root)) continue;
            if (!cachedEnemies.TryGetValue(root, out EnemyTarget target))
            {
                target = new EnemyTarget
                {
                    Root = root,
                    Health = root.GetComponentInChildren<EnemyHealth>(true),
                    Renderers = root.GetComponentsInChildren<Renderer>(true)
                };
                cachedEnemies.Add(root, target);
            }
            enemies.Add(target);
        }

        departedEnemies.Clear();
        foreach (Transform previous in cachedEnemies.Keys)
        {
            if (!foundEnemies.Contains(previous)) departedEnemies.Add(previous);
        }
        foreach (Transform departed in departedEnemies) cachedEnemies.Remove(departed);

        CachePlayerHudRects();
        cameraShakes = FindObjectsByType<CameraShake_System>(FindObjectsSortMode.None);
        Transform currentPlayer = playerRoot;
        if (currentPlayer == null)
        {
            GameObject taggedPlayer = GameObject.FindGameObjectWithTag("Player");
            if (taggedPlayer != null) currentPlayer = taggedPlayer.transform;
        }
        if (resolvedPlayer != currentPlayer)
        {
            resolvedPlayer = currentPlayer;
            playerRenderers = resolvedPlayer != null
                ? resolvedPlayer.GetComponentsInChildren<Renderer>(true) : Array.Empty<Renderer>();
        }
    }

    // このカメラとその親に加わっている描画用の揺れだけを合計する。
    private Vector3 GetCameraShakeOffset(Transform cameraTransform)
    {
        Vector3 offset = Vector3.zero;
        foreach (CameraShake_System shake in cameraShakes)
        {
            if (shake != null && shake.isActiveAndEnabled)
                offset += shake.GetAppliedWorldOffset(cameraTransform);
        }
        return offset;
    }

    // エリア内にいる生存敵のうち、非表示用の画面範囲に到達していない敵を集める。
    private void CollectWarnings(Camera camera, Camera uiCamera, Rect cameraPixels, Rect hideViewport,
        Vector3 shakeOffset)
    {
        warnings.Clear();
        foreach (EnemyTarget enemy in enemies)
        {
            if (enemy.Root == null || !enemy.Root.gameObject.activeInHierarchy || enemy.Root.gameObject.layer != enemyLayer ||
                (enemy.Health != null && enemy.Health.IsDead) || !IsInActiveArea(enemy.Root.position)) continue;

            // カメラの揺れを打ち消した投影を、非表示判定と矢印の向きに共通で使う。
            Vector3 viewPoint = camera.WorldToViewportPoint(GetEnemyModelCenter(enemy) + shakeOffset);
            if (IsInsideHideViewport(viewPoint, hideViewport, camera)) continue;

            if (viewPoint.z < 0f)
            {
                viewPoint.x = 1f - viewPoint.x;
                viewPoint.y = 1f - viewPoint.y;
            }

            if (!TryToLocal(ViewportToPixels(viewPoint, cameraPixels), uiCamera, out Vector2 targetPoint)) continue;
            warnings.Add(new Warning
            {
                Target = targetPoint,
                EnemyId = enemy.Root.GetInstanceID()
            });
        }

    }

    // 有効なモデルの描画範囲をまとめ、その中心を敵の位置として使う。
    private static Vector3 GetEnemyModelCenter(EnemyTarget enemy)
    {
        Bounds combined = default;
        bool hasModel = false;
        foreach (Renderer renderer in enemy.Renderers)
        {
            if (!IsModelRenderer(renderer)) continue;
            if (hasModel) combined.Encapsulate(renderer.bounds);
            else combined = renderer.bounds;
            hasModel = true;
        }

        return hasModel ? combined.center : enemy.Root.position;
    }

    // 敵の中心が描画可能な奥行きにあり、設定した画面範囲に入った場合だけ矢印を隠す。
    private static bool IsInsideHideViewport(Vector3 point, Rect area, Camera camera) =>
        point.z >= camera.nearClipPlane && point.z <= camera.farClipPlane &&
        area.width > 0f && area.height > 0f &&
        point.x >= area.xMin && point.x <= area.xMax && point.y >= area.yMin && point.y <= area.yMax;

    // Inspectorの矩形を0〜1に収め、負の幅や高さでも両端の間を使う。
    private static Rect ClampViewport(Rect area) => Rect.MinMaxRect(
        Mathf.Clamp01(Mathf.Min(area.xMin, area.xMax)), Mathf.Clamp01(Mathf.Min(area.yMin, area.yMax)),
        Mathf.Clamp01(Mathf.Max(area.xMin, area.xMax)), Mathf.Clamp01(Mathf.Max(area.yMin, area.yMax)));

    // プレイヤーのモデルを投影し、矢印と重なる範囲をCanvas座標で求める。
    private bool TryGetPlayerRect(Camera camera, Camera uiCamera, Rect cameraPixels, Vector3 shakeOffset, out Rect rectangle)
    {
        rectangle = default;
        if (resolvedPlayer == null || !resolvedPlayer.gameObject.activeInHierarchy) return false;

        Bounds bounds = default;
        bool hasModel = false;
        foreach (Renderer renderer in playerRenderers)
        {
            if (!IsModelRenderer(renderer)) continue;
            if (hasModel) bounds.Encapsulate(renderer.bounds);
            else bounds = renderer.bounds;
            hasModel = true;
        }
        if (!hasModel) return false;

        Vector2 min = Vector2.one * float.PositiveInfinity;
        Vector2 max = Vector2.one * float.NegativeInfinity;
        for (int corner = 0; corner < 8; corner++)
        {
            Vector3 world = new((corner & 1) == 0 ? bounds.min.x : bounds.max.x,
                (corner & 2) == 0 ? bounds.min.y : bounds.max.y, (corner & 4) == 0 ? bounds.min.z : bounds.max.z);
            Vector3 viewport = camera.WorldToViewportPoint(world + shakeOffset);
            if (viewport.z <= 0f || !TryToLocal(ViewportToPixels(viewport, cameraPixels), uiCamera, out Vector2 local))
                continue;
            min = Vector2.Min(min, local);
            max = Vector2.Max(max, local);
        }

        if (min.x >= max.x || min.y >= max.y) return false;
        rectangle = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        return true;
    }

    // 現行IngameUI.prefabのBackgroundはIngameUIShakerを持ち、HP/アクセル/回復ゲージを含む。
    // 名前が変わっていてもコンポーネントで見つける。旧InGameCanvasの構成にも対応する。
    // HPの残量や発光、数字の幅の変化で回避範囲が動かないように、ゲージの土台を登録する。
    private void CachePlayerHudRects()
    {
        playerHudRects.Clear();
        foreach (IngameUIShaker shaker in FindObjectsByType<IngameUIShaker>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (shaker != null && shaker.transform is RectTransform rect)
                playerHudRects.Add(rect);
        }

        foreach (Canvas hudCanvas in FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (hudCanvas == null) continue;
            // IngameUI/InGameCanvasの実際のPrefab名とClone/複製にも対応。
            string objectName = hudCanvas.name;
            if (!objectName.StartsWith("IngameUI", StringComparison.OrdinalIgnoreCase) &&
                !objectName.StartsWith("InGameCanvas", StringComparison.OrdinalIgnoreCase)) continue;
            if (hudCanvas.transform.Find("Background") is RectTransform background)
                playerHudRects.Add(background);
        }

        // 旧式のプレイヤーHP Sliderだけを使用するシーンでも保護する。
        foreach (PlayerHealthSlider slider in FindObjectsByType<PlayerHealthSlider>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (slider != null && slider.transform is RectTransform rect)
                playerHudRects.Add(rect);
        }
    }

    // 登録済みのHUDだけを毎フレーム現在のCanvas座標へ投影する。
    private void CollectHudRects(Canvas rootCanvas, Camera camera, Camera uiCamera, Rect display)
    {
        blockedRects.Clear();
        foreach (RectTransform hud in playerHudRects)
            AddPlayerHudRect(hud, rootCanvas, camera, uiCamera, display);
        foreach (RectTransform extra in extraHudAreas)
            AddPlayerHudRect(extra, rootCanvas, camera, uiCamera, display);
    }

    private void AddPlayerHudRect(RectTransform hud, Canvas rootCanvas, Camera camera, Camera uiCamera, Rect display)
    {
        if (hud == null || !hud.gameObject.activeInHierarchy || hud.IsChildOf(indicatorRoot)) return;
        Canvas hudCanvas = hud.GetComponentInParent<Canvas>();
        if (hudCanvas == null || !hudCanvas.isActiveAndEnabled ||
            !hudCanvas.rootCanvas.isActiveAndEnabled ||
            hudCanvas.rootCanvas.targetDisplay != rootCanvas.targetDisplay) return;

        AddHudRect(hud, GetCanvasCamera(hudCanvas.rootCanvas, camera), uiCamera, display);
    }

    // 別Canvasを含めたUIの四隅を、矢印を置くCanvasの座標へ変換する。
    private void AddHudRect(RectTransform source, Camera sourceCamera, Camera uiCamera, Rect display)
    {
        source.GetWorldCorners(rectCorners);
        Vector2 min = Vector2.one * float.PositiveInfinity;
        Vector2 max = Vector2.one * float.NegativeInfinity;
        foreach (Vector3 corner in rectCorners)
        {
            if (sourceCamera != null && sourceCamera.WorldToViewportPoint(corner).z <= 0f) return;
            Vector2 screen = RectTransformUtility.WorldToScreenPoint(sourceCamera, corner);
            if (!TryToLocal(screen, uiCamera, out Vector2 local)) return;
            min = Vector2.Min(min, local);
            max = Vector2.Max(max, local);
        }

        Rect occupied = Intersect(display, Rect.MinMaxRect(min.x, min.y, max.x, max.y));
        if (occupied.width > 0f && occupied.height > 0f) blockedRects.Add(occupied);
    }

    // 配置先だけでなく実際に描画される補間位置もHUDから外れているか確認する。
    private bool IsWarningPositionClear(Vector2 position, Vector2 size, Rect display, float clearance)
    {
        Vector2 extents = size * 0.5f + Vector2.one * clearance;
        Rect occupied = new Rect(position - extents, extents * 2f);
        // 浮動小数点誤差による画面端の再配置を防ぐ。
        const float edgeEpsilon = 0.01f;
        if (occupied.xMin < display.xMin - edgeEpsilon || occupied.xMax > display.xMax + edgeEpsilon ||
            occupied.yMin < display.yMin - edgeEpsilon || occupied.yMax > display.yMax + edgeEpsilon)
            return false;
        foreach (Rect hud in blockedRects)
        {
            if (occupied.Overlaps(hud)) return false;
        }
        return true;
    }

    private Vector2 GetSafeSmoothedPosition(Vector2 current, Vector2 target, float t, Rect display, float clearance)
    {
        // HUDの移動・解像度変更等で現在位置がすでに重なる場合は、すぐ安全な位置へ戻す。
        if (!IsWarningPositionClear(current, safeWarningSize, display, clearance)) return target;
        Vector2 next = Vector2.Lerp(current, target, t);
        if (IsWarningPositionClear(next, safeWarningSize, display, clearance)) return next;

        // 斜めの補間経路でHUDに入る場合は、縁に沿って片軸ずつ移動する。
        Vector2 horizontal = new(next.x, current.y);
        Vector2 vertical = new(current.x, next.y);
        bool canMoveX = Mathf.Abs(next.x - current.x) > 0.001f &&
            IsWarningPositionClear(horizontal, safeWarningSize, display, clearance);
        bool canMoveY = Mathf.Abs(next.y - current.y) > 0.001f &&
            IsWarningPositionClear(vertical, safeWarningSize, display, clearance);
        if (canMoveX && canMoveY)
            return (horizontal - target).sqrMagnitude <= (vertical - target).sqrMagnitude ? horizontal : vertical;
        if (canMoveX) return horizontal;
        if (canMoveY) return vertical;
        // 両軸とも塞がれている場合だけ、重なりを避けることを優先する。
        return target;
    }

    // 表示位置と透明度を外側の親で調整し、Prefab内のPivotを敵の方向に向ける。
    private WarningView ShowWarning(int enemyId, Vector2 position, float angle, float alpha, float blend,
        Rect display, float clearance)
    {
        bool isNew = !visibleWarnings.TryGetValue(enemyId, out WarningView view);
        if (isNew)
        {
            view = pooledWarnings.Count > 0 ? pooledWarnings.Pop() : CreateWarningView();
            visibleWarnings.Add(enemyId, view);
        }

        // 新規表示・プールからの再利用時は前の敵の位置を引き継がない。
        // 表示中のみ補間し、モデルのアニメーション等による細かな位置変化も滑らかにする。
        float t = isNew || !view.Holder.gameObject.activeSelf ? 1f : blend;
        view.Holder.anchoredPosition = t >= 1f ? position :
            GetSafeSmoothedPosition(view.Holder.anchoredPosition, position, t, display, clearance);
        view.DisplayedAngle = Mathf.LerpAngle(view.DisplayedAngle, angle, t);
        view.RotationTarget.localRotation = Quaternion.Euler(0f, 0f, view.DisplayedAngle) * view.BaseRotation;
        view.Group.alpha = Mathf.Lerp(view.Group.alpha, Mathf.Clamp01(alpha), t);
        if (!view.Holder.gameObject.activeSelf) view.Holder.gameObject.SetActive(true);
        return view;
    }

    // Prefabの基準姿勢を保ったまま中央に置き、アニメーションとは別に制御する親を作る。
    private WarningView CreateWarningView()
    {
        GameObject holderObject = new("Enemy Direction", typeof(RectTransform), typeof(CanvasGroup));
        holderObject.layer = indicatorRoot.gameObject.layer;
        holderObject.SetActive(false);
        RectTransform holder = (RectTransform)holderObject.transform;
        holder.SetParent(indicatorRoot, false);
        holder.anchorMin = indicatorRoot.pivot;
        holder.anchorMax = indicatorRoot.pivot;
        holder.pivot = new Vector2(0.5f, 0.5f);
        CanvasGroup group = holderObject.GetComponent<CanvasGroup>();
        group.interactable = false;
        group.blocksRaycasts = false;

        RectTransform content = (RectTransform)new GameObject("Prefab Content", typeof(RectTransform)).transform;
        content.gameObject.layer = holderObject.layer;
        content.SetParent(holder, false);
        content.anchorMin = holder.pivot;
        content.anchorMax = holder.pivot;
        content.pivot = holder.pivot;
        Vector2 minimumSize = new(Mathf.Max(1f, indicatorSize.x), Mathf.Max(1f, indicatorSize.y));
        content.sizeDelta = minimumSize;

        RectTransform instance = Instantiate(warningPrefab, content, false);
        instance.gameObject.SetActive(true);
        instance.ForceUpdateRectTransforms();
        Graphic[] graphics = instance.GetComponentsInChildren<Graphic>(true);
        foreach (Graphic graphic in graphics)
        {
            graphic.raycastTarget = false;
        }
        foreach (Animator animator in instance.GetComponentsInChildren<Animator>(true))
        {
            // 矢印のアニメーションも、ヒットストップ中はゲーム時間に合わせて停止する。
            if (animator.updateMode == AnimatorUpdateMode.UnscaledTime)
                animator.updateMode = AnimatorUpdateMode.Normal;
        }

        // 元のアンカーやピボットは変えず、親の位置で見た目の中心を揃える。
        Rect rect = instance.rect;
        Vector3 scale = instance.localScale;
        Quaternion rotation = instance.localRotation;
        Vector3 center = instance.localPosition + rotation * Vector3.Scale(rect.center, scale);
        Vector3 width = rotation * (Vector3.right * (rect.width * scale.x));
        Vector3 height = rotation * (Vector3.up * (rect.height * scale.y));
        Vector2 prefabSize = new(Mathf.Abs(width.x) + Mathf.Abs(height.x), Mathf.Abs(width.y) + Mathf.Abs(height.y));
        content.anchoredPosition = new Vector2(-center.x, -center.y);
        holder.sizeDelta = Vector2.Max(minimumSize, prefabSize);

        Transform pivot = instance.Find(WARNING_PIVOT_NAME);
        if (pivot != null)
            holder.sizeDelta = MeasurePivotWarning(holder, pivot, graphics);
        Transform rotationTarget = pivot != null ? pivot : holder;
        return new WarningView
        {
            Holder = holder,
            Group = group,
            RotationTarget = rotationTarget,
            BaseRotation = rotationTarget.localRotation,
            Graphics = graphics
        };
    }

    // 回転する矢印の全方向の範囲と、回転せずに残るマークの範囲を予約する。
    private Vector2 MeasurePivotWarning(RectTransform holder, Transform pivot, Graphic[] graphics)
    {
        Vector2 fixedExtents = holder.sizeDelta * 0.5f;
        Vector2 pivotOffset = holder.InverseTransformPoint(pivot.position);
        float arrowRadiusSquared = 0f;
        foreach (Graphic graphic in graphics)
        {
            graphic.rectTransform.ForceUpdateRectTransforms();
            graphic.rectTransform.GetWorldCorners(rectCorners);
            bool rotates = graphic.transform.IsChildOf(pivot);
            foreach (Vector3 corner in rectCorners)
            {
                Vector2 local = holder.InverseTransformPoint(corner);
                if (rotates)
                    arrowRadiusSquared = Mathf.Max(arrowRadiusSquared, (local - pivotOffset).sqrMagnitude);
                else
                    fixedExtents = Vector2.Max(fixedExtents, new Vector2(Mathf.Abs(local.x), Mathf.Abs(local.y)));
            }
        }

        float arrowRadius = Mathf.Sqrt(arrowRadiusSquared);
        Vector2 arrowExtents = new(Mathf.Abs(pivotOffset.x) + arrowRadius, Mathf.Abs(pivotOffset.y) + arrowRadius);
        return Vector2.Max(fixedExtents, arrowExtents) * 2f;
    }

    // 表示されたGraphicの四隅を測り、回転中の全角度でも収まる矩形を求める。
    // Graphic配列は生成時に取得済みなので、毎フレームの階層検索やGCを増やさない。
    private Vector2 MeasureSafeWarningSize(WarningView view)
    {
        Vector2 extents = view.Holder.sizeDelta * 0.5f;
        bool rotatesAtRoot = view.RotationTarget == view.Holder;
        Vector2 pivotOffset = view.Holder.InverseTransformPoint(view.RotationTarget.position);
        float radiusSquared = rotatesAtRoot ? extents.sqrMagnitude : 0f;
        foreach (Graphic graphic in view.Graphics)
        {
            if (graphic == null) continue;
            graphic.rectTransform.GetWorldCorners(rectCorners);
            bool rotates = rotatesAtRoot || graphic.transform.IsChildOf(view.RotationTarget);
            foreach (Vector3 corner in rectCorners)
            {
                Vector2 local = view.Holder.InverseTransformPoint(corner);
                if (rotates)
                    radiusSquared = Mathf.Max(radiusSquared, (local - pivotOffset).sqrMagnitude);
                else
                    extents = Vector2.Max(extents, new Vector2(Mathf.Abs(local.x), Mathf.Abs(local.y)));
            }
        }

        float radius = Mathf.Sqrt(radiusSquared);
        Vector2 rotatedExtents = new(Mathf.Abs(pivotOffset.x) + radius, Mathf.Abs(pivotOffset.y) + radius);
        return Vector2.Max(extents, rotatedExtents) * 2f;
    }

    // 有効なエリアの実形状に敵の原点が入っているか調べる。
    private bool IsInActiveArea(Vector3 position)
    {
        foreach (Collider area in activeAreas)
        {
            if (Contains(area, position)) return true;
        }
        return false;
    }

    // 回転したColliderでも実形状を使い、Boundsは簡易判定にだけ使う。
    private static bool Contains(Collider area, Vector3 position) => area.bounds.Contains(position) &&
        (area.ClosestPoint(position) - position).sqrMagnitude <= CONTAINMENT_TOLERANCE_SQUARED;

    // 一時的なパーティクルや軌跡を除き、モデルの描画範囲だけを判定に使う。
    private static bool IsModelRenderer(Renderer renderer) => renderer != null && renderer.enabled &&
        renderer.gameObject.activeInHierarchy &&
        (renderer is SkinnedMeshRenderer || renderer is MeshRenderer || renderer is SpriteRenderer);

    // Overlayはカメラなし、Cameraモードは描画に使うカメラを使う。
    private static Camera GetCanvasCamera(Canvas target, Camera fallback) => target.renderMode == RenderMode.ScreenSpaceOverlay
        ? null : target.worldCamera != null ? target.worldCamera : fallback;

    // カメラのViewportを、実際に描画している画面のピクセル座標にする。
    private static Vector2 ViewportToPixels(Vector3 viewport, Rect pixels) =>
        new(pixels.xMin + pixels.width * viewport.x, pixels.yMin + pixels.height * viewport.y);

    // ピクセル座標を表示コンテナのローカル座標へ変換する。
    private bool TryToLocal(Vector2 screen, Camera camera, out Vector2 local) =>
        RectTransformUtility.ScreenPointToLocalPointInRectangle(indicatorRoot, screen, camera, out local);

    // 2つの表示領域が重なる部分を返す。
    private static Rect Intersect(Rect a, Rect b) => Rect.MinMaxRect(Mathf.Max(a.xMin, b.xMin),
        Mathf.Max(a.yMin, b.yMin), Mathf.Min(a.xMax, b.xMax), Mathf.Min(a.yMax, b.yMax));

    // 今回表示しない敵だけを非アクティブにし、次に表示する矢印へ再利用する。
    private void HideUnused()
    {
        hiddenEnemies.Clear();
        foreach (int enemyId in visibleWarnings.Keys)
        {
            if (!placedEnemies.Contains(enemyId)) hiddenEnemies.Add(enemyId);
        }

        foreach (int enemyId in hiddenEnemies)
        {
            WarningView view = visibleWarnings[enemyId];
            visibleWarnings.Remove(enemyId);
            view.Holder.gameObject.SetActive(false);
            pooledWarnings.Push(view);
        }
    }

    // 機能を無効にしたら矢印を消し、再有効化時にすぐ再検索する。
    private void OnDisable()
    {
        nextScanTime = 0f;
        placedEnemies.Clear();
        HideUnused();
    }

    // 実行中に作った矢印の表示オブジェクトをまとめて破棄する。
    private void OnDestroy()
    {
        if (indicatorRoot != null) Destroy(indicatorRoot.gameObject);
    }
}
