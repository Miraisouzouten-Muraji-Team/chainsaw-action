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

    private enum ModelVisibility { Unknown, Outside, Inside }

    [SerializeField, Min(0f)] private float activationDistance = 20f;
    [SerializeField, Min(0f)] private float deactivationDistance = 25f;
    [SerializeField, Min(MINIMUM_CHECK_INTERVAL)] private float distanceCheckInterval = 0.2f;
    [Tooltip("モデル全体のBoundsに追加する画面端の余裕。カメラ移動・揺れによる早期表示に備える。")]
    [SerializeField, Min(0f)] private float visibilityPadding = 2f;

    private readonly EnemyPlayerReference playerReference = new EnemyPlayerReference();
    private readonly Plane[] frustumPlanes = new Plane[6];
    private EnemyStateMachine stateMachine;
    private Renderer[] renderers;
    private float nextCheckTime;

    public bool IsSuspended => stateMachine != null && stateMachine.IsActivitySuspended;

    internal void Initialize(EnemyStateMachine owner)
    {
        stateMachine = owner;
        renderers = GetComponentsInChildren<Renderer>(true);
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
            stateMachine.ResumeActivity();
            return;
        }

        bool isSuspended = IsSuspended;
        float distanceSquared = PlanarDistanceSquared(stateMachine.ActivityPosition, player.position);
        if (isSuspended && distanceSquared <= activationDistance * activationDistance)
        {
            stateMachine.ResumeActivity();
            return;
        }
        if (!isSuspended && (distanceSquared < deactivationDistance * deactivationDistance ||
            !stateMachine.CanSuspendActivity))
        {
            return;
        }

        bool isOutside = GetModelVisibility(visibilityPadding) == ModelVisibility.Outside;
        if (isSuspended && !isOutside)
        {
            stateMachine.ResumeActivity();
        }
        else if (!isSuspended && isOutside)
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

    internal bool IsInGameView() => GetModelVisibility(0f) == ModelVisibility.Inside;

    private ModelVisibility GetModelVisibility(float padding)
    {
        Camera camera = Camera.main;
        if (camera == null || !camera.isActiveAndEnabled || renderers == null)
        {
            return ModelVisibility.Unknown;
        }

        GeometryUtility.CalculateFrustumPlanes(camera, frustumPlanes);
        bool hasModelBounds = false;
        foreach (Renderer renderer in renderers)
        {
            // 攻撃予告線やパーティクルを本体モデルの範囲に含めない。
            if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                !(renderer is MeshRenderer || renderer is SkinnedMeshRenderer))
            {
                continue;
            }

            hasModelBounds = true;
            Bounds bounds = renderer.bounds;
            bounds.Expand(2f * padding);
            if (GeometryUtility.TestPlanesAABB(frustumPlanes, bounds))
            {
                return ModelVisibility.Inside;
            }
        }

        return hasModelBounds ? ModelVisibility.Outside : ModelVisibility.Unknown;
    }

    private void OnDisable()
    {
        if (stateMachine != null && stateMachine.isActiveAndEnabled)
            stateMachine.ResumeActivity();
    }
}
