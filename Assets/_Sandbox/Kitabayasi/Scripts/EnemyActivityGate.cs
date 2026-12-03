using UnityEngine;

/// <summary>
/// 距離とカメラの表示範囲から、EnemyStateMachineへ休止・復帰を要求する。
/// State、物理、攻撃の具体的な終了・再開処理は担当しない。
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(EnemyStateMachine))]
[DefaultExecutionOrder(21000)] // PlayerCameraとCameraShakeのLateUpdate後に判定する。
public sealed class EnemyActivityGate : MonoBehaviour
{
    private const float MINIMUM_HYSTERESIS = 0.1f;
    private const float MINIMUM_CHECK_INTERVAL = 0.05f;

    [SerializeField, Min(0f)] private float activationDistance = 20f;
    [SerializeField, Min(0f)] private float deactivationDistance = 25f;
    [SerializeField, Min(MINIMUM_CHECK_INTERVAL)] private float distanceCheckInterval = 0.2f;
    [Tooltip("モデル全体のBoundsに追加する画面端の余裕。カメラ移動・揺れによる早期表示に備える。")]
    [SerializeField, Min(0f)] private float visibilityPadding = 2f;

    private readonly EnemyPlayerReference playerReference = new EnemyPlayerReference();
    private readonly Plane[] frustumPlanes = new Plane[6];
    private Camera[] cameraBuffer = new Camera[4];
    private EnemyStateMachine stateMachine;
    private Renderer[] renderers;
    private EnemyHealthBarTarget healthBarTarget;
    private Transform cachedPlayer;
    private Collider[] playerColliders;
    private float maximumVisualRadius;
    private float nextCheckTime;
    private bool hasVisualBounds;
    private int visualLayerMask;

    public bool IsSuspended => stateMachine != null && stateMachine.IsActivitySuspended;

    internal void Initialize(EnemyStateMachine owner)
    {
        stateMachine = owner;
        renderers = GetComponentsInChildren<Renderer>(true);
        healthBarTarget = GetComponentInChildren<EnemyHealthBarTarget>(true);
        RefreshVisualRadius();
        // 同時生成した個体が同一フレームに全判定を行うことを避ける。
        float phase = (unchecked((uint)GetInstanceID()) % 997u) / 997f;
        nextCheckTime = Time.time + phase * GetCheckInterval();
    }

    private void OnValidate()
    {
        activationDistance = Mathf.Max(0f, activationDistance);
        deactivationDistance = Mathf.Max(activationDistance + MINIMUM_HYSTERESIS, deactivationDistance);
        distanceCheckInterval = Mathf.Max(MINIMUM_CHECK_INTERVAL, distanceCheckInterval);
        visibilityPadding = Mathf.Max(0f, visibilityPadding);
    }

    private void LateUpdate()
    {
        if (stateMachine == null || !stateMachine.isActiveAndEnabled || Time.timeScale <= 0f)
            return;
        if (stateMachine.IsActivityDead)
        {
            enabled = false;
            return;
        }
        if (Time.time < nextCheckTime) return;
        nextCheckTime = Time.time + GetCheckInterval();

        if (!playerReference.TryGetPlayerTransform(out Transform player) ||
            !player.gameObject.activeInHierarchy)
        {
            playerReference.Clear();
            cachedPlayer = null;
            playerColliders = null;
            stateMachine.ResumeActivity();
            return;
        }
        if (cachedPlayer != player)
        {
            cachedPlayer = player;
            playerColliders = player.GetComponentsInChildren<Collider>(true);
        }

        Vector3 position = stateMachine.ActivityPosition;
        Vector3 restPosition = stateMachine.ActivityRestPosition;
        float distanceSquared = PlanarDistanceSquared(position, player.position);
        float restDistanceSquared = PlanarDistanceSquared(restPosition, player.position);

        if (!IsSuspended && (!stateMachine.CanSuspendActivity ||
            distanceSquared < deactivationDistance * deactivationDistance ||
            restDistanceSquared < deactivationDistance * deactivationDistance)) return;

        // 索敵の中心とPlayer Colliderの端を含め、設定値が実際の索敵半径より小さくならないようにする。
        float playerRadius = GetPlayerPlanarRadius(player.position);
        float minimumActivation = stateMachine.ActivityDetectionRadius + maximumVisualRadius +
            playerRadius + visibilityPadding;
        float activation = Mathf.Max(activationDistance, minimumActivation);
        float deactivation = Mathf.Max(deactivationDistance, activation +
            Mathf.Max(MINIMUM_HYSTERESIS, deactivationDistance - activationDistance));
        Camera mainCamera = Camera.main;
        if (mainCamera == null || !mainCamera.isActiveAndEnabled)
        {
            stateMachine.ResumeActivity();
            return;
        }

        if (IsSuspended)
        {
            if (distanceSquared <= activation * activation ||
                !AreOutsideCameras(position, position, mainCamera))
            {
                stateMachine.ResumeActivity();
            }
            return;
        }

        if (distanceSquared < deactivation * deactivation ||
            restDistanceSquared < deactivation * deactivation)
            return;

        // 現在のモデルが初期姿勢より広がっていても判定範囲を縮めない。
        RefreshVisualRadius();
        activation = Mathf.Max(activation, stateMachine.ActivityDetectionRadius +
            maximumVisualRadius + playerRadius + visibilityPadding);
        deactivation = Mathf.Max(deactivation, activation +
            Mathf.Max(MINIMUM_HYSTERESIS, deactivationDistance - activationDistance));
        if (distanceSquared < deactivation * deactivation ||
            restDistanceSquared < deactivation * deactivation || !hasVisualBounds)
            return;

        if (AreOutsideCameras(position, restPosition, mainCamera))
        {
            stateMachine.TrySuspendActivity();
        }
    }

    private float GetCheckInterval() => Mathf.Max(MINIMUM_CHECK_INTERVAL, distanceCheckInterval);

    private static float PlanarDistanceSquared(Vector3 a, Vector3 b)
    {
        float dx = a.x - b.x;
        float dy = a.y - b.y;
        return dx * dx + dy * dy;
    }

    private float GetPlayerPlanarRadius(Vector3 origin)
    {
        float radiusSquared = 0f;
        if (playerColliders == null) return 0f;
        foreach (Collider collider in playerColliders)
        {
            if (collider == null || !collider.enabled || !collider.gameObject.activeInHierarchy ||
                collider.isTrigger) continue;
            Bounds bounds = collider.bounds;
            Vector2 extent = new Vector2(Mathf.Abs(bounds.center.x - origin.x) + bounds.extents.x,
                Mathf.Abs(bounds.center.y - origin.y) + bounds.extents.y);
            radiusSquared = Mathf.Max(radiusSquared, extent.sqrMagnitude);
        }
        return Mathf.Sqrt(radiusSquared);
    }

    private void RefreshVisualRadius()
    {
        Vector3 origin = stateMachine.ActivityPosition;
        foreach (Renderer renderer in renderers)
        {
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy)
                continue;
            Bounds bounds = renderer.bounds;
            // ルート中心の保守的な球をAABBに変換するため、向きが変わっても
            // 初期位置へ移したBoundsが過小になりにくい。補間中の描画位置の差も含む。
            Vector3 extent = bounds.center - origin;
            extent = new Vector3(Mathf.Abs(extent.x), Mathf.Abs(extent.y), Mathf.Abs(extent.z)) + bounds.extents;
            maximumVisualRadius = Mathf.Max(maximumVisualRadius, extent.magnitude);
            hasVisualBounds = true;
            visualLayerMask |= 1 << renderer.gameObject.layer;
        }
        if (healthBarTarget != null)
        {
            maximumVisualRadius = Mathf.Max(maximumVisualRadius,
                (healthBarTarget.HealthBarWorldPosition - origin).magnitude);
        }
    }

    private bool AreOutsideCameras(Vector3 position, Vector3 restPosition, Camera mainCamera)
    {
        if (!hasVisualBounds) return false;
        float size = 2f * (maximumVisualRadius + visibilityPadding);
        Bounds currentBounds = new Bounds(position, Vector3.one * size);
        Bounds restBounds = new Bounds(restPosition, Vector3.one * size);
        int cameraCount = Camera.allCamerasCount;
        if (cameraCount <= 0) return false;
        if (cameraBuffer.Length < cameraCount) cameraBuffer = new Camera[cameraCount];
        int count = Camera.GetAllCameras(cameraBuffer);
        bool checkedCamera = false;
        for (int i = 0; i < count; i++)
        {
            Camera camera = cameraBuffer[i];
            if (camera == null || !camera.isActiveAndEnabled ||
                (camera != mainCamera && (camera.cullingMask & visualLayerMask) == 0)) continue;
            checkedCamera = true;
            GeometryUtility.CalculateFrustumPlanes(camera, frustumPlanes);
            if (GeometryUtility.TestPlanesAABB(frustumPlanes, currentBounds) ||
                GeometryUtility.TestPlanesAABB(frustumPlanes, restBounds))
                return false;
        }
        return checkedCamera;
    }

    private void OnDisable()
    {
        if (stateMachine != null && stateMachine.isActiveAndEnabled)
            stateMachine.ResumeActivity();
    }
}
