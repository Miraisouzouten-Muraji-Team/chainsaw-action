using System;
using System.Collections.Generic;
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
    private const string DAMAGE_POPUP_CANVAS_NAME = "Damage Popup Canvas";
    private const float CONTAINMENT_TOLERANCE_SQUARED = 0.000001f;
    private const float FULL_SCREEN_TOLERANCE = 1f;

    [Header("バトルエリア")]
    [Tooltip("指定オブジェクトが中にあるエリアだけを対象にします。既存の3D Box Colliderなどを登録してください。")]
    [SerializeField] private Collider[] battleAreas = Array.Empty<Collider>();

    [Tooltip("このオブジェクトの原点がエリアに入ると表示を開始します。プレイヤー本体や、プレイヤーの足元に置いた空オブジェクトなどを指定してください。")]
    [SerializeField] private Transform activationTarget;

    [Tooltip("重なった矢印を薄くする対象です。未設定ならPlayerタグのオブジェクトを探します。")]
    [SerializeField] private Transform playerRoot;

    [Tooltip("ステージの追従・ズームの基準となるカメラです。未設定ならMainCameraタグのカメラを使います。")]
    [SerializeField] private Camera gameplayCamera;

    [Header("矢印の表示")]
    [Tooltip("右向きの矢印を表示するUI Prefabを指定してください。ルート直下にPivotがあれば、その子の矢印だけを回します。Prefab内のAnimatorもそのまま動きます。")]
    [SerializeField] private RectTransform warningPrefab;

    [Tooltip("矢印の配置に最低限確保する幅と高さです。アニメーションで見た目が広がる場合は、最大時の範囲に合わせてください。")]
    [SerializeField] private Vector2 indicatorSize = new(58f, 48f);

    [Tooltip("画面端、HUD、矢印同士の間に空ける幅です。Canvas上の単位です。")]
    [SerializeField, Min(0f)] private float padding = 8f;

    [Tooltip("プレイヤーと重なったときの透明度です。0は透明、1は通常表示です。")]
    [SerializeField, Range(0f, 1f)] private float playerOverlapAlpha = 0.35f;

    [Tooltip("敵の出現と消滅を検索する間隔（秒）です。矢印の位置と画面内判定は毎フレーム更新します。")]
    [SerializeField, Min(0.05f)] private float scanInterval = 0.2f;

    [Header("距離によるサイズと表示時間")]
    [Tooltip("この距離以下では矢印を最小倍率で表示します。プレイヤーからのワールド距離です。")]
    [SerializeField, Min(0f)] private float nearDistance = 5f;

    [Tooltip("この距離以上では矢印を最大倍率で表示します。プレイヤーからのワールド距離です。")]
    [SerializeField, Min(0f)] private float farDistance = 25f;

    [Tooltip("近い敵の矢印の倍率です。1はPrefabの元の大きさです。")]
    [SerializeField, Min(0.01f)] private float minScale = 0.7f;

    [Tooltip("遠い敵の矢印の倍率です。最小倍率以上の値を使います。")]
    [SerializeField, Min(0.01f)] private float maxScale = 1.3f;

    [Tooltip("敵が画面に入ってから矢印を残す時間です。0にすると入った時点で消えます。")]
    [SerializeField, Min(0f)] private float onScreenHoldSeconds = 0.35f;

    [Header("HUDとの重なり")]
    [Tooltip("自動判定に加えて避けたいUI領域です。ワールド空間のUIや、複数のUIを含む親のRectTransformも指定できます。")]
    [SerializeField] private RectTransform[] extraHudAreas = Array.Empty<RectTransform>();

    [Tooltip("HUDの重なり判定から外す背景などです。指定したRectTransformとその子が対象です。")]
    [SerializeField] private RectTransform[] ignoredHudRoots = Array.Empty<RectTransform>();

    private sealed class EnemyTarget
    {
        public Transform Root;
        public EnemyHealth Health;
        public Renderer[] Renderers;
    }

    private struct Warning
    {
        public Vector2 Target;
        public float DistanceSquared;
        public int EnemyId;
        public bool IsOnScreen;
    }

    private sealed class WarningView
    {
        public RectTransform Holder;
        public CanvasGroup Group;
        public Transform RotationTarget;
        public Quaternion BaseRotation;
        public double OnScreenSince;
    }

    private readonly List<Collider> activeAreas = new();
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
    private readonly Plane[] viewPlanes = new Plane[6];
    private readonly Vector3[] rectCorners = new Vector3[4];
    private Canvas canvas;
    private RectTransform indicatorRoot;
    private Vector2 warningLayoutSize;
    private Vector2 warningPivotOffset;
    private bool warningRotatesAtRoot;
    private Canvas[] sceneCanvases = Array.Empty<Canvas>();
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

        indicatorRoot = (RectTransform)new GameObject("Enemy Direction Indicators", typeof(RectTransform)).transform;
        indicatorRoot.gameObject.layer = canvas.gameObject.layer;
        indicatorRoot.SetParent(canvas.transform, false);
        indicatorRoot.anchorMin = Vector2.zero;
        indicatorRoot.anchorMax = Vector2.one;
        indicatorRoot.offsetMin = Vector2.zero;
        indicatorRoot.offsetMax = Vector2.zero;

        // 最初の表示用インスタンスから、Prefabの大きさも含めて予約範囲を決める。
        WarningView firstWarning = CreateWarningView();
        warningLayoutSize = firstWarning.Holder.sizeDelta;
        warningPivotOffset = (Vector2)firstWarning.Holder.InverseTransformPoint(firstWarning.RotationTarget.position);
        warningRotatesAtRoot = firstWarning.RotationTarget == firstWarning.Holder;
        pooledWarnings.Push(firstWarning);
    }

    // カメラ移動後に敵の表示状態を確かめ、HUDを避けて矢印を表示する。
    private void LateUpdate()
    {
        // 命中したフレームから表示を保持し、ゲーム時間が再び進んだフレームで更新を再開する。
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
        if (safePixels.width <= 0f || safePixels.height <= 0f ||
            !TryToLocal(safePixels.min, uiCamera, out Vector2 lowerLeft) ||
            !TryToLocal(safePixels.max, uiCamera, out Vector2 upperRight))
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
        GeometryUtility.CalculateFrustumPlanes(camera, viewPlanes);
        // 投影と同じ補正を画面外判定にも適用する。
        for (int i = 0; i < viewPlanes.Length; i++)
            viewPlanes[i].distance += Vector3.Dot(viewPlanes[i].normal, shakeOffset);

        Vector3 playerPosition = resolvedPlayer != null ? resolvedPlayer.position : activationTarget.position;
        bool hasPlayerBounds = TryGetPlayerRect(camera, uiCamera, cameraPixels, shakeOffset, out Rect playerRect);
        Vector2 origin = hasPlayerBounds && display.Contains(playerRect.center) ? playerRect.center : display.center;
        CollectWarnings(camera, uiCamera, cameraPixels, display, origin, playerPosition, shakeOffset);
        if (warnings.Count == 0)
        {
            HideUnused();
            return;
        }

        CollectHudRects(rootCanvas, camera, uiCamera, display);
        foreach (Warning warning in warnings)
        {
            float scale = GetWarningScale(warning.DistanceSquared);
            // 表示倍率を、画面端やHUDとの重なり判定にも反映する。
            if (!BattleAreaWarningPlacement.TryPlace(display, origin, warning.Target, warningLayoutSize * scale, blockedRects,
                Mathf.Max(0f, padding), warningPivotOffset * scale, warningRotatesAtRoot, out Rect footprint, out float angle)) continue;

            float alpha = hasPlayerBounds && playerRect.Overlaps(footprint) ? playerOverlapAlpha : 1f;
            ShowWarning(warning.EnemyId, footprint.center, angle, alpha, scale);
            placedEnemies.Add(warning.EnemyId);
            blockedRects.Add(footprint);
        }

        HideUnused();
    }

    // 判定用オブジェクトの原点が入っているColliderだけを調べる。
    private void RefreshActiveAreas()
    {
        activeAreas.Clear();
        if (activationTarget == null || !activationTarget.gameObject.activeInHierarchy) return;

        Vector3 position = activationTarget.position;
        foreach (Collider area in battleAreas)
        {
            if (area != null && area.enabled && area.gameObject.activeInHierarchy && Contains(area, position))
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

        sceneCanvases = FindObjectsByType<Canvas>(FindObjectsSortMode.None);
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

    // エリア内の生存敵から、画面外にいる敵と表示を保持中の敵を集める。
    private void CollectWarnings(Camera camera, Camera uiCamera, Rect cameraPixels, Rect display,
        Vector2 origin, Vector3 playerPosition, Vector3 shakeOffset)
    {
        warnings.Clear();
        double now = Time.timeAsDouble;
        foreach (EnemyTarget enemy in enemies)
        {
            if (enemy.Root == null || !enemy.Root.gameObject.activeInHierarchy || enemy.Root.gameObject.layer != enemyLayer ||
                (enemy.Health != null && enemy.Health.IsDead) || !IsInActiveArea(enemy.Root.position)) continue;

            int enemyId = enemy.Root.GetInstanceID();
            bool isOnScreen = IsEnemyOnScreen(enemy, camera, shakeOffset, out Vector3 target);
            if (!ShouldShowWarning(enemyId, isOnScreen, now)) continue;

            // ワールド側にも同じ差分を足し、実際のカメラを揺らしたまま揺れる前の投影を得る。
            Vector3 viewPoint = camera.WorldToViewportPoint(target + shakeOffset);
            if (viewPoint.z < 0f)
            {
                viewPoint.x = 1f - viewPoint.x;
                viewPoint.y = 1f - viewPoint.y;
            }

            if (!TryToLocal(ViewportToPixels(viewPoint, cameraPixels), uiCamera, out Vector2 targetPoint)) continue;
            if (display.Contains(targetPoint))
            {
                // 保持中などに投影先が画面内に来ても、矢印は敵がいる側の端を向く。
                Vector2 direction = (targetPoint - origin).normalized;
                if (direction == Vector2.zero) direction = Vector2.right;
                targetPoint += direction * display.size.magnitude;
            }

            warnings.Add(new Warning
            {
                Target = targetPoint,
                DistanceSquared = (enemy.Root.position - playerPosition).sqrMagnitude,
                EnemyId = enemyId,
                IsOnScreen = isOnScreen
            });
        }

        // 画面外の敵を先に配置し、同じ表示状態なら近い敵を優先する。
        warnings.Sort(CompareWarnings);
    }

    // 表示中の矢印だけ、敵が画面に入ってから指定時間まで維持する。
    private bool ShouldShowWarning(int enemyId, bool isOnScreen, double now)
    {
        if (!visibleWarnings.TryGetValue(enemyId, out WarningView view))
            return !isOnScreen;

        if (!isOnScreen)
        {
            view.OnScreenSince = -1d;
            return true;
        }

        if (view.OnScreenSince < 0d)
            view.OnScreenSince = now;

        return now - view.OnScreenSince < onScreenHoldSeconds;
    }

    // 向きを計算するため、画面に入った敵についてもモデル全体の中心を取得する。
    // モデルがない敵はオブジェクトの原点で判定する。
    private bool IsEnemyOnScreen(EnemyTarget enemy, Camera camera, Vector3 shakeOffset, out Vector3 target)
    {
        Bounds combined = default;
        bool hasModel = false;
        bool isOnScreen = false;
        target = enemy.Root.position;
        foreach (Renderer renderer in enemy.Renderers)
        {
            if (!IsModelRenderer(renderer)) continue;
            Bounds bounds = renderer.bounds;
            if (!isOnScreen)
                isOnScreen = GeometryUtility.TestPlanesAABB(viewPlanes, bounds);
            if (hasModel) combined.Encapsulate(bounds);
            else combined = bounds;
            hasModel = true;
        }

        if (hasModel)
        {
            target = combined.center;
            return isOnScreen;
        }

        Vector3 point = camera.WorldToViewportPoint(target + shakeOffset);
        return point.z >= camera.nearClipPlane && point.z <= camera.farClipPlane &&
            point.x >= 0f && point.x <= 1f && point.y >= 0f && point.y <= 1f;
    }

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

    // 表示中のスクリーン空間UIと、明示的に登録したUI領域を避ける範囲に加える。
    private void CollectHudRects(Canvas rootCanvas, Camera camera, Camera uiCamera, Rect display)
    {
        blockedRects.Clear();
        foreach (Canvas other in sceneCanvases)
        {
            if (other == null || !other.isActiveAndEnabled) continue;
            Canvas otherRoot = other.rootCanvas;
            if (otherRoot.renderMode == RenderMode.WorldSpace || otherRoot.targetDisplay != rootCanvas.targetDisplay)
                continue;
            // ワールド座標に追従するダメージ数字・敵HPバーで、画面端の矢印を押し出さない。
            if (otherRoot.name == DAMAGE_POPUP_CANVAS_NAME ||
                otherRoot.TryGetComponent<EnemyHealthBarCanvas>(out _) || other.TryGetComponent<EnemyHealthBarCanvas>(out _))
                continue;

            Camera sourceCamera = GetCanvasCamera(otherRoot, camera);
            IList<Graphic> graphics = GraphicRegistry.GetGraphicsForCanvas(other);
            for (int i = 0; i < graphics.Count; i++)
            {
                Graphic graphic = graphics[i];
                if (graphic == null || !graphic.isActiveAndEnabled || graphic.color.a <= 0f ||
                    graphic.canvasRenderer.cull || graphic.canvasRenderer.GetAlpha() <= 0f ||
                    graphic.canvasRenderer.GetInheritedAlpha() <= 0f ||
                    graphic.transform.IsChildOf(indicatorRoot) || IsIgnoredHud(graphic.rectTransform)) continue;

                AddHudRect(graphic.rectTransform, sourceCamera, uiCamera, display, ignoreFullScreen: true);
            }
        }

        foreach (RectTransform extra in extraHudAreas)
        {
            if (extra == null || !extra.gameObject.activeInHierarchy) continue;
            Canvas extraCanvas = extra.GetComponentInParent<Canvas>();
            if (extraCanvas != null)
                AddHudRect(extra, GetCanvasCamera(extraCanvas.rootCanvas, camera), uiCamera, display, ignoreFullScreen: false);
        }
    }

    // 別Canvasを含めたUIの四隅を、矢印を置くCanvasの座標へ変換する。
    private void AddHudRect(RectTransform source, Camera sourceCamera, Camera uiCamera, Rect display, bool ignoreFullScreen)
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
        // 全画面の背景・演出が点灯しても、画面端の全枠を塞がないようにする。
        if (ignoreFullScreen && occupied.width >= display.width - FULL_SCREEN_TOLERANCE &&
            occupied.height >= display.height - FULL_SCREEN_TOLERANCE) return;
        if (occupied.width > 0f && occupied.height > 0f) blockedRects.Add(occupied);
    }

    // 調整用に登録された背景と、その子を自動のHUD判定から外す。
    private bool IsIgnoredHud(RectTransform graphic)
    {
        foreach (RectTransform root in ignoredHudRoots)
        {
            if (root != null && graphic.IsChildOf(root)) return true;
        }
        return false;
    }

    // プレイヤーからの距離を、近距離と遠距離の間で倍率へ変換する。
    private float GetWarningScale(float distanceSquared)
    {
        float near = Mathf.Max(0f, nearDistance);
        float far = Mathf.Max(near + 0.01f, farDistance);
        float smaller = Mathf.Max(0.01f, minScale);
        float larger = Mathf.Max(smaller, maxScale);
        float t = Mathf.InverseLerp(near, far, Mathf.Sqrt(distanceSquared));
        return Mathf.Lerp(smaller, larger, t);
    }

    // Prefabの外側で位置、倍率、透明度を調整し、Prefab内のPivotを敵に向ける。
    private void ShowWarning(int enemyId, Vector2 position, float angle, float alpha, float scale)
    {
        if (!visibleWarnings.TryGetValue(enemyId, out WarningView view))
        {
            view = pooledWarnings.Count > 0 ? pooledWarnings.Pop() : CreateWarningView();
            view.OnScreenSince = -1d;
            visibleWarnings.Add(enemyId, view);
        }

        view.Holder.anchoredPosition = position;
        view.Holder.localScale = new Vector3(scale, scale, 1f);
        view.RotationTarget.localRotation = Quaternion.Euler(0f, 0f, angle) * view.BaseRotation;
        view.Group.alpha = Mathf.Clamp01(alpha);
        if (!view.Holder.gameObject.activeSelf) view.Holder.gameObject.SetActive(true);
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
            BaseRotation = rotationTarget.localRotation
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

    // 並び順を画面内外、距離、敵のIDで決める。
    private static int CompareWarnings(Warning a, Warning b)
    {
        int screenOrder = a.IsOnScreen.CompareTo(b.IsOnScreen);
        if (screenOrder != 0) return screenOrder;

        int distance = a.DistanceSquared.CompareTo(b.DistanceSquared);
        return distance != 0 ? distance : a.EnemyId.CompareTo(b.EnemyId);
    }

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
