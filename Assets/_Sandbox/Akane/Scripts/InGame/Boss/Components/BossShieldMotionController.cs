using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Project.InGame.Boss
{
    /// <summary>
    /// 盾の投擲、地面待機、加速帰還、装備位置への復帰を管理する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class BossShieldMotionController : MonoBehaviour
    {
        [Header("参照")]
        [SerializeField] private Transform shieldRoot;
        [SerializeField] private Transform shieldSocket;
        [SerializeField] private Rigidbody shieldBody;
        [SerializeField] private Collider shieldBodyCollider;
        [SerializeField] private BoxCollider airDiggingCollider;
        [SerializeField] private BoxCollider[] wallDiggingColliders = Array.Empty<BoxCollider>();
        [SerializeField] private BossAttackHitbox attackHitbox;
        [SerializeField] private BossAttackVisualController attackVisuals;

        [Header("右手への装備")]
        [SerializeField] private bool holdInRightHand;
        [SerializeField] private Transform heldShieldModel;
        [SerializeField] private Vector3 rightHandSocketPosition;
        [SerializeField] private Quaternion rightHandSocketRotation = Quaternion.identity;

        [Header("地形")]
        [SerializeField] private LayerMask stageMask;
        [SerializeField, HideInInspector] private float groundRayHeight = 20f;
        [SerializeField, HideInInspector] private float groundRayDistance = 50f;

        private CancellationTokenSource motionCancellation;
        private GameObject returnEffectInstance;
        private Vector3 equippedShieldScale;
        private Renderer heldShieldRenderer;
        private BossSoundPlayer sound;

        internal Transform ShieldRoot => shieldRoot;
        internal BoxCollider AirDiggingCollider => airDiggingCollider;

        internal Vector3 BashImpactAnchorPosition
        {
            get
            {
                if (heldShieldRenderer != null && heldShieldRenderer.gameObject.activeInHierarchy)
                {
                    Bounds shieldBounds = heldShieldRenderer.bounds;
                    return new Vector3(shieldBounds.center.x, shieldBounds.min.y, shieldBounds.center.z);
                }

                return shieldRoot != null ? shieldRoot.position : transform.position;
            }
        }

        internal Vector3 HealthBarAnchorPosition
        {
            get
            {
                if (heldShieldRenderer != null && heldShieldRenderer.gameObject.activeInHierarchy)
                {
                    Bounds shieldBounds = heldShieldRenderer.bounds;
                    return new Vector3(shieldBounds.center.x, shieldBounds.max.y, shieldBounds.center.z);
                }

                return (shieldRoot != null ? shieldRoot.position : transform.position) + Vector3.up;
            }
        }

        internal bool IsThrown =>
            motionCancellation != null && shieldRoot != null && shieldRoot.parent == null;

        private void Awake()
        {
            if (shieldRoot != null)
                equippedShieldScale = shieldRoot.localScale;

            if (heldShieldModel != null)
                heldShieldRenderer = heldShieldModel.GetComponentInChildren<Renderer>();

            if (shieldBody == null && shieldRoot != null)
            {
                shieldBody = shieldRoot.GetComponent<Rigidbody>();
            }

            if (shieldBodyCollider == null && shieldRoot != null)
            {
                shieldBodyCollider = shieldRoot.GetComponent<Collider>();
            }

            FitShieldColliders();
            sound = GetComponent<BossSoundPlayer>();
            attackVisuals ??= GetComponent<BossAttackVisualController>();
            SnapToSocket();
        }

        private void FitShieldColliders()
        {
            if (heldShieldRenderer == null ||
                !heldShieldRenderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null)
                return;

            FitBox(shieldBodyCollider as BoxCollider);
            FitBox(airDiggingCollider);
            FitBox(attackHitbox != null ? attackHitbox.HitCollider : null);

            foreach (BoxCollider wall in wallDiggingColliders)
                FitBox(wall);

            void FitBox(BoxCollider collider)
            {
                if (collider == null)
                    return;

                Bounds fitted = GetMeshBoundsIn(filter, collider.transform);
                collider.center = fitted.center;
                collider.size = fitted.size;
            }
        }

        private static Bounds GetMeshBoundsIn(MeshFilter filter, Transform target)
        {
            Bounds meshBounds = filter.sharedMesh.bounds;
            Matrix4x4 meshToTarget = target.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            var bounds = new Bounds(meshToTarget.MultiplyPoint3x4(meshBounds.center), Vector3.zero);
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3(
                    (i & 1) == 0 ? meshBounds.min.x : meshBounds.max.x,
                    (i & 2) == 0 ? meshBounds.min.y : meshBounds.max.y,
                    (i & 4) == 0 ? meshBounds.min.z : meshBounds.max.z);
                bounds.Encapsulate(meshToTarget.MultiplyPoint3x4(corner));
            }

            return bounds;
        }

        internal void AttachSocketToRightHand(Animator animator)
        {
            if (!holdInRightHand || shieldSocket == null || animator == null || !animator.isHuman)
                return;

            Transform hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            if (hand == null)
                return;

            // ボーンのインポート時の縮尺を、盾の見た目と物理判定に伝えない。
            shieldSocket.SetParent(hand, true);
            shieldSocket.SetLocalPositionAndRotation(rightHandSocketPosition, rightHandSocketRotation);
        }

        public async UniTask ThrowAsync(
            Vector3 targetPosition,
            BossAttackDefinition definition,
            BossShieldThrowParameters parameters,
            float damage,
            Action<float> onReturnProgress,
            Action<bool> onHitWindowChanged,
            CancellationToken cancellationToken)
        {
            // 前の投擲が残っていれば停止する。
            CancelMotion();

            if (shieldRoot == null || shieldSocket == null ||
                shieldBody == null ||
                definition == null || parameters == null)
            {
                Debug.LogError(
                    "BossShieldMotionController: 投擲用の参照が不足しています。",
                    this);
                return;
            }

            var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, destroyCancellationToken);

            motionCancellation = source;
            CancellationToken token = source.Token;

            try
            {
                token.ThrowIfCancellationRequested();

                // 盾をボスから分離する。
                Vector3 start = shieldRoot.position;
                shieldRoot.SetParent(null, true);

                if (!shieldBody.isKinematic)
                {
                    shieldBody.linearVelocity = Vector3.zero;
                    shieldBody.angularVelocity = Vector3.zero;
                }

                shieldBody.isKinematic = true;
                shieldBody.useGravity = false;

                // 盾の攻撃・被攻撃・食い込みの判定を、放した時点でプレイヤーの奥行きにそろえる。
                start.z = targetPosition.z;
                shieldRoot.position = start;
                shieldBody.position = start;

                Vector3 destination = ResolveGroundDestination(targetPosition, parameters, out Vector3? groundPoint);
                Vector3 control = (start + destination) * 0.5f + Vector3.up * parameters.ArcHeight;

                float releaseTime = Time.time;
                sound?.PlayAttackAction(definition.Type);
                definition.ActiveEffect?.Play(start, shieldBody.rotation);

                // 往路は1回分の命中履歴を持つ。
                attackHitbox?.ConfigureAttackBox(parameters.HasMigratedTuning ? parameters.AttackBox : null);
                attackHitbox?.OpenHitWindow(definition, damage, useScreenSpace: true);
                token.ThrowIfCancellationRequested();
                onHitWindowChanged?.Invoke(true);

                await MoveAlongArcAsync(
                    start,
                    control,
                    destination,
                    parameters.OutboundDuration,
                    parameters.MinVerticalSpeed,
                    token);

                attackHitbox?.CloseHitWindow();
                token.ThrowIfCancellationRequested();

                onHitWindowChanged?.Invoke(false);
                if (groundPoint.HasValue)
                {
                    sound?.PlayShieldThrowImpact();
                    parameters.LandingEffect?.Play(groundPoint.Value, Quaternion.identity);
                }

                // 最低速度で着地が早まっても、帰還開始時刻は投擲時点を基準にする。
                float waitDuration = Mathf.Max(0f, releaseTime + parameters.ReturnDelay - Time.time);

                attackVisuals?.SetShieldReturnCue(true);
                sound?.PlayShieldRecallCue();
                await DelayAsync(waitDuration, token);
                attackVisuals?.SetShieldReturnCue(false);

                token.ThrowIfCancellationRequested();

                sound?.StartShieldRecall();
                returnEffectInstance = parameters.ReturnEffect?.Play(shieldRoot.position, shieldRoot.rotation,
                    useLifetime: parameters.UseReturnEffectLifetime);
                if (returnEffectInstance != null)
                    returnEffectInstance.transform.SetParent(shieldRoot, worldPositionStays: true);

                // 復路は往路と独立した命中履歴を持つ。
                attackHitbox?.ConfigureAttackBox(parameters.HasMigratedTuning ? parameters.AttackBox : null);
                attackHitbox?.OpenHitWindow(definition, damage, useScreenSpace: true);
                token.ThrowIfCancellationRequested();
                onHitWindowChanged?.Invoke(true);

                await ReturnAlongGroundAsync(parameters, destination.z, onReturnProgress, token);
                token.ThrowIfCancellationRequested();

                sound?.StopShieldRecall();
                sound?.PlayShieldCatch();
                attackHitbox?.CloseHitWindow();
                onHitWindowChanged?.Invoke(false);
            }
            catch (OperationCanceledException)
                when (token.IsCancellationRequested)
            {
                // 盾破壊・死亡・状態終了による正常なキャンセル。
            }
            finally
            {
                // 新しい投擲が始まっていた場合は、その状態を変更しない。
                if (ReferenceEquals(motionCancellation, source))
                {
                    motionCancellation = null;
                    sound?.StopShieldRecall();
                    attackHitbox?.CloseHitWindow();
                    attackVisuals?.SetShieldReturnCue(false);
                    SnapToSocket();
                }

                source.Dispose();
            }
        }

        private async UniTask MoveAlongArcAsync(
            Vector3 start,
            Vector3 control,
            Vector3 destination,
            float duration,
            float minVerticalSpeed,
            CancellationToken cancellationToken)
        {
            float deltaTime = Time.fixedDeltaTime;
            float progressStep = deltaTime / Mathf.Max(deltaTime, duration);
            float minVerticalStep = minVerticalSpeed * deltaTime;
            float progress = 0f;

            float rise = control.y - start.y;
            float curvature = rise - (destination.y - control.y);
            float apex = curvature > 0f ? Mathf.Clamp01(rise / curvature) : 1f;

            while (progress < 1f)
            {
                cancellationToken.ThrowIfCancellationRequested();

                float nextProgress = Mathf.Min(progress + progressStep, 1f);
                if (minVerticalStep > 0f)
                {
                    // 上昇と下降を別々に扱い、頂点や着地点を越えない。
                    float legEnd = progress < apex ? apex : 1f;
                    nextProgress = Mathf.Min(nextProgress, legEnd);
                    float currentHeight = EvaluateHeight(progress);
                    float endHeight = EvaluateHeight(legEnd);
                    float requiredStep = Mathf.Min(minVerticalStep, Mathf.Abs(endHeight - currentHeight));

                    // 通常の進み方で速度が足りないときだけ、同じ放物線上で必要な距離まで進める。
                    if (Mathf.Abs(EvaluateHeight(nextProgress) - currentHeight) < requiredStep)
                    {
                        float low = nextProgress;
                        float high = legEnd;
                        for (int i = 0; i < 16; i++)
                        {
                            float middle = (low + high) * 0.5f;
                            if (Mathf.Abs(EvaluateHeight(middle) - currentHeight) < requiredStep)
                                low = middle;
                            else
                                high = middle;
                        }

                        nextProgress = high;
                    }
                }

                progress = nextProgress;
                Vector3 position = Vector3.LerpUnclamped(
                    Vector3.LerpUnclamped(start, control, progress),
                    Vector3.LerpUnclamped(control, destination, progress), progress);
                MoveShield(position, cancellationToken);
                await UniTask.WaitForFixedUpdate(cancellationToken);
            }

            // 始点からの高さを使い、ワールド座標のオフセットで精度が落ちるのを抑える。
            float EvaluateHeight(float t) => t * (2f * rise - curvature * t);
        }

        private void MoveShield(Vector3 position, CancellationToken cancellationToken)
        {
            attackHitbox?.CheckSweptMovement(shieldBody, position);
            cancellationToken.ThrowIfCancellationRequested();
            shieldBody.MovePosition(position);
        }

        /// <summary>
        /// 地形の高さに追従しながら、徐々に加速して盾を戻す。
        /// </summary>
        private async UniTask ReturnAlongGroundAsync(
            BossShieldThrowParameters parameters,
            float flightDepth,
            Action<float> onReturnProgress,
            CancellationToken cancellationToken)
        {
            float catchBlendDistance = parameters.HasMigratedTuning ? parameters.CatchBlendDistance : 1.25f;
            float catchDistance = Mathf.Clamp(parameters.ReturnDistance, 0.01f, 0.2f);
            float initialDistance = Mathf.Max(
                Mathf.Abs(shieldSocket.position.x - shieldBody.position.x), catchDistance);
            float elapsed = 0f;
            float returnProgress = 1f;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Vector3 socketPosition = shieldSocket.position;
                float remaining = Mathf.Abs(socketPosition.x - shieldBody.position.x);
                if (remaining <= catchDistance)
                    break;

                float deltaTime = Time.fixedDeltaTime;
                elapsed += deltaTime;

                float t = Mathf.Clamp01(elapsed / Mathf.Max(0.01f, parameters.AccelerationDuration));
                AnimationCurve curve = parameters.AccelerationCurve;
                float acceleration = curve != null ? Mathf.Clamp01(curve.Evaluate(t)) : t;
                float maxSpeed = parameters.ReturnMaxSpeed;
                float speed = Mathf.Lerp(Mathf.Min(parameters.HasMigratedTuning ? parameters.ReturnInitialSpeed : 0.2f, maxSpeed), maxSpeed, acceleration);

                float distanceToCatch = remaining - catchDistance;
                float step = Mathf.Min(speed * deltaTime, distanceToCatch);
                float nextX = Mathf.MoveTowards(shieldBody.position.x, socketPosition.x, step);
                float nextDistance = remaining - step;
                float catchBlend = 1f - Mathf.InverseLerp(catchDistance, catchBlendDistance, nextDistance);
                float nextY = Mathf.Lerp(ResolveGroundHeight(nextX, flightDepth, parameters), socketPosition.y, catchBlend);

                // 受け取り直前の区間まで、プレイヤーと同じ奥行きで判定する。
                MoveShield(new Vector3(nextX, nextY, flightDepth), cancellationToken);
                await UniTask.WaitForFixedUpdate(cancellationToken);
                if (step >= distanceToCatch)
                    break;

                // 右手が離れる姿勢を経由しても、受け取りモーションは巻き戻さない。
                returnProgress = Mathf.Min(returnProgress,
                    Mathf.InverseLerp(catchDistance, initialDistance, nextDistance));
                onReturnProgress?.Invoke(returnProgress);
            }

            onReturnProgress?.Invoke(0f);
        }

        /// <summary>
        /// 指定したX座標の地面の高さを取得し、盾の底面を合わせる。
        /// </summary>
        private float ResolveGroundHeight(float x, float z, BossShieldThrowParameters parameters)
        {
            float currentY = shieldBody.position.y;

            Vector3 rayOrigin = new Vector3(
                x,
                Mathf.Max(currentY, shieldSocket.position.y) + (parameters.HasMigratedTuning ? parameters.GroundRayHeight : groundRayHeight),
                z);

            if (!Physics.Raycast(
                rayOrigin,
                Vector3.down,
                out RaycastHit hit,
                parameters.HasMigratedTuning ? parameters.GroundRayDistance : groundRayDistance,
                stageMask,
                QueryTriggerInteraction.Ignore))
            {
                return currentY;
            }

            return hit.point.y + GetShieldBottomOffset();
        }

        private Vector3 ResolveGroundDestination(Vector3 targetPosition, BossShieldThrowParameters parameters, out Vector3? groundPoint)
        {
            Vector3 rayOrigin = targetPosition + Vector3.up * (parameters.HasMigratedTuning ? parameters.GroundRayHeight : groundRayHeight);

            if (Physics.Raycast(
                    rayOrigin,
                    Vector3.down,
                    out RaycastHit hit,
                    parameters.HasMigratedTuning ? parameters.GroundRayDistance : groundRayDistance,
                    stageMask,
                    QueryTriggerInteraction.Ignore))
            {
                groundPoint = hit.point;
                return new Vector3(targetPosition.x, hit.point.y + GetShieldBottomOffset(), targetPosition.z);
            }

            groundPoint = null;
            return new Vector3(targetPosition.x, shieldBody.position.y, targetPosition.z);
        }

        private float GetShieldBottomOffset() => shieldRoot.position.y - BashImpactAnchorPosition.y;

        private static async UniTask DelayAsync(
            float seconds,
            CancellationToken cancellationToken)
        {
            if (seconds <= 0f) { return; }

            await UniTask.Delay(
                TimeSpan.FromSeconds(seconds),
                cancellationToken: cancellationToken);
        }


        /// <summary>
        /// 盾の投擲へ中断を通知し、直ちに装備位置へ戻す。
        /// </summary>
        public void CancelMotion()
        {
            CancellationTokenSource source = motionCancellation;
            motionCancellation = null;

            if (source != null && !source.IsCancellationRequested)
            {
                source.Cancel();
            }

            sound?.StopShieldRecall();
            attackHitbox?.CloseHitWindow();
            attackVisuals?.SetShieldReturnCue(false);
            SnapToSocket();
        }

        public void SnapToSocket()
        {
            if (returnEffectInstance != null)
                Destroy(returnEffectInstance);
            returnEffectInstance = null;

            if (shieldRoot == null || shieldSocket == null) { return; }

            if (shieldBody != null)
            {
                if (!shieldBody.isKinematic)
                {
                    shieldBody.linearVelocity = Vector3.zero;
                    shieldBody.angularVelocity = Vector3.zero;
                }

                shieldBody.isKinematic = true;
                shieldBody.useGravity = false;
            }

            shieldRoot.SetParent(shieldSocket, false);
            shieldRoot.localPosition = Vector3.zero;
            shieldRoot.localRotation = Quaternion.identity;
            shieldRoot.localScale = equippedShieldScale;
        }

        private void OnDisable()
        {
            CancelMotion();
        }
    }
}
