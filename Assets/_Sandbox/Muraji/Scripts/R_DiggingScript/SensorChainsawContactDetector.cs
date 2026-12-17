using System.Collections.Generic;
using UnityEngine;

// 食い込み先の種別は、プロジェクト内の既存ChainsawSurfaceを使用する。

public struct SensorChainsawContact
{
    public Collider Collider;
    public MonoBehaviour Enemy;
    public ChainsawSurface Surface;
    public Vector3 Point;
    public Vector3 Normal;
    // 天井継続の本体BoxCastが求めた安全な中心位置。通常の床・壁・敵判定では使用しない。
    public bool HasCeilingBodyTarget;
    public bool HasContinuousCeilingPath;
    public Vector3 CeilingBodyTarget;
    // 床継続中の本体BoxCastで求めた、次の横位置に対応する安全な中心位置。
    public bool HasFloorBodyTarget;
    public Vector3 FloorBodyTarget;
}

public class SensorChainsawContactDetector : MonoBehaviour
{
    private const int NORMAL_SAMPLE_COUNT = 7;
    private const float POINT_TOLERANCE = 0.002f;

    [Header("Player本体と、判定専用の親（モデルとは分ける）")]
    [SerializeField] private Transform ownerRoot;

    [Tooltip("上・中央・下の判定をまとめる親です。実行開始前に右向き用の位置・角度へ配置してください。Player本体を中心に、初期位置と初期角度の両方を左右反転します。アニメーションで動かさない専用の親を指定し、Scaleは1にしてください。")]
    [SerializeField] private Transform sensorRoot;

    // Player本体の現在のY回転を重ねないよう、右向き配置をワールド基準で保存する。
    private Quaternion rightSensorWorldRotation;
    private Vector3 rightSensorWorldOffset;

    [Header("正面の上・中央・下。すべて3D Collider / Is Trigger ON")]

    [Tooltip("天井専用の3D Colliderです。Is Triggerをオンにしてください。床・壁・敵には使用しません。")]
    [SerializeField] private Collider upperSensor;

    [Tooltip("敵用の3D Colliderです。Is Triggerをオンにしてください。壁用Triggerの接触確認にも使用します。")]
    [SerializeField] private Collider middleSensor;

    [Tooltip("床専用の3D Colliderです。Is Triggerをオンにしてください。斜面も面の法線で判定します。")]
    [SerializeField] private Collider lowerSensor;

    [Header("接触判定パラメータ")]
    [Tooltip("地形と敵のレイヤー、法線のしきい値、Rayの長さを管理するScriptableObject")]
    [SerializeField] private ContactDetectorParameter contactDetectorParameter;

    [Header("壁専用の前方Ray")]

    [Tooltip("Player直下の胴体位置。モデルやアニメーションする骨には置かない")]
    [SerializeField] private Transform frontRayOrigin;

    [Header("直近の照会結果（再生中の確認用）")]
    [SerializeField] private ChainsawSurface detectedSurface;
    [SerializeField] private Collider detectedCollider;
    [SerializeField] private Vector3 detectedNormal;

    private Collider[] overlapBuffer = new Collider[32];
    private RaycastHit[] movementHitBuffer = new RaycastHit[32];

    private SensorPlayerController playerController;
    private Rigidbody ownerBody;
    private readonly List<Collider> ceilingBodyColliders = new List<Collider>();
    private float ceilingBodyContactOffset;
    private int wallEntryStageLayers;
    private const float WALL_ENTRY_SKIN = 0.005f;
    private const float CEILING_FOLLOW_SKIN = 0.005f;
    private const float CEILING_SEAM_SAMPLE_SPACING = 0.05f;
    private const float CEILING_SEAM_SIDE_PROBE = 0.008f;
    private const int CEILING_PATH_MAX_PASSES = 4;

    // 敵専用センサーの重なりと移動経路を調べ、接触攻撃と通常の敵食い込みの候補を集める。
    public void CollectMovementEnemyContacts(
        List<SensorChainsawContact> destination, Vector3 displacement, Vector3 surfaceNormal,
        List<SensorChainsawContact> diggingDestination = null)
    {
        destination.Clear();
        diggingDestination?.Clear();
        if (!isActiveAndEnabled || !configured ||
            !middleSensor.enabled || !middleSensor.gameObject.activeInHierarchy)
            return;

        Physics.SyncTransforms();
        GetSensorQueryBox(middleSensor, out Vector3 center, out _, out _);
        int count;
        do
        {
            count = OverlapSensor(middleSensor, overlapBuffer, contactDetectorParameter.EnemyLayers.value);
            if (count < overlapBuffer.Length) break;
            System.Array.Resize(ref overlapBuffer, overlapBuffer.Length * 2);
        } while (true);

        for (int i = 0; i < count; i++)
        {
            Collider target = overlapBuffer[i];
            if (target != null && OverlapsSensorShape(middleSensor, target))
                AddMovementEnemyContact(destination, diggingDestination,
                    target, center, target.ClosestPoint(center));
        }

        float distance = displacement.magnitude;
        if (distance <= POINT_TOLERANCE) return;
        Vector3 direction = displacement / distance;

        // 地形を越えた先へ先読み攻撃しないよう、進行方向を塞ぐ面までに限定する。
        do
        {
            count = CastSensor(middleSensor, direction, movementHitBuffer,
                distance, contactDetectorParameter.TerrainLayers.value, QueryTriggerInteraction.Ignore);
            if (count < movementHitBuffer.Length) break;
            System.Array.Resize(ref movementHitBuffer, movementHitBuffer.Length * 2);
        } while (true);
        float allowedDistance = distance;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = movementHitBuffer[i];
            // 張り付き用速度で支持面へ押していても、その面で経路を0に切り詰めない。
            if (hit.collider != null && !IsOwner(hit.collider) &&
                Vector3.Dot(hit.normal, surfaceNormal) < 0.99f &&
                Vector3.Dot(direction, hit.normal) < -0.01f)
                allowedDistance = Mathf.Min(allowedDistance, hit.distance);
        }
        if (allowedDistance <= POINT_TOLERANCE) return;

        do
        {
            count = CastSensor(middleSensor, direction, movementHitBuffer,
                allowedDistance, contactDetectorParameter.EnemyLayers.value, QueryTriggerInteraction.Collide);
            if (count < movementHitBuffer.Length) break;
            System.Array.Resize(ref movementHitBuffer, movementHitBuffer.Length * 2);
        } while (true);
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = movementHitBuffer[i];
            if (hit.collider != null)
                AddMovementEnemyContact(destination, diggingDestination, hit.collider,
                    center + direction * hit.distance, hit.point);
        }
    }

    // 有効な敵で地形に遮られていない接触を、Colliderが許可する用途へ登録する。
    private void AddMovementEnemyContact(List<SensorChainsawContact> destination,
        List<SensorChainsawContact> diggingDestination, Collider target, Vector3 sensorCenter, Vector3 point)
    {
        if (IsOwner(target)) return;
        bool allowsAttack = ChainsawContactZone.AllowsAttack(target);
        bool allowsDigging = diggingDestination != null && AllowsMovementEnemyDigging(target);
        if (!allowsAttack && !allowsDigging) return;

        MonoBehaviour enemy = FindAttackReceiver(target);
        if (!CanReceiveEnemyHit(enemy)) return;

        Vector3 sightOrigin = new Vector3(ownerRoot.position.x, sensorCenter.y, sensorCenter.z);
        if (IsBlocked(sightOrigin, point, target)) return;

        var candidate = new SensorChainsawContact
        {
            Collider = target,
            Enemy = enemy,
            Surface = ChainsawSurface.Enemy,
            Point = point,
            Normal = Vector3.zero
        };

        if (allowsAttack) AddDistinctMovementContact(destination, candidate);
        if (allowsDigging) AddDistinctMovementContact(diggingDestination, candidate);
    }

    // 同じ敵の複数Colliderが当たっても、用途ごとに1件だけ記録する。
    private static void AddDistinctMovementContact(List<SensorChainsawContact> destination,
        SensorChainsawContact candidate)
    {
        for (int i = 0; i < destination.Count; i++)
            if (destination[i].Enemy == candidate.Enemy) return;

        destination.Add(candidate);
    }

    // 通常食い込みを許可する敵の部位だけを使い、盾などの壁専用Triggerを除外する。
    private static bool AllowsMovementEnemyDigging(Collider target)
    {
        ChainsawContactZone zone = ChainsawContactZone.GetZone(target);
        return ChainsawContactZone.AllowsEnemyDigging(target) &&
            (zone == null || !zone.TryGetWallNormal(target, out _));
    }

    // バッファを使う直前に敵の所属、現在距離、地形による遮りを再確認する。
    public bool CanUseBufferedEnemyDiggingContact(SensorChainsawContact candidate, float extraReach)
    {
        Collider target = candidate.Collider;
        if (!isActiveAndEnabled || !configured || !middleSensor.enabled ||
            !middleSensor.gameObject.activeInHierarchy || target == null || !target.enabled ||
            !target.gameObject.activeInHierarchy || IsOwner(target) ||
            (EnemyLayerMask & (1 << target.gameObject.layer)) == 0 ||
            FindAttackReceiver(target) != candidate.Enemy || !AllowsMovementEnemyDigging(target))
            return false;

        GetSensorQueryBox(middleSensor, out Vector3 center, out Vector3 half, out _);
        float reach = half.magnitude + Mathf.Max(0f, extraReach);
        if ((candidate.Point - center).sqrMagnitude > reach * reach) return false;

        Vector3 origin = new Vector3(ownerRoot.position.x, center.y, center.z);
        return !IsBlocked(origin, candidate.Point, target);
    }

    // 所有者のControllerから床・壁分類の共通値を取得する。
    private float ResolvedSurfaceNormalThreshold
    {
        get
        {
            if (playerController == null && ownerRoot != null)
                playerController = ownerRoot.GetComponent<SensorPlayerController>();
            return playerController != null
                ? playerController.GroundNormalThreshold
                : contactDetectorParameter.SurfaceNormalThreshold;
        }
    }

    private bool configured;
    private float facing = 1f;
    /// <summary>敵接触攻撃の検索に使用する、既存設定の敵レイヤー。</summary>
    public int EnemyLayerMask => contactDetectorParameter != null ? contactDetectorParameter.EnemyLayers.value : 0;

    public int TerrainLayerMask => contactDetectorParameter != null ? contactDetectorParameter.TerrainLayers.value : 0;

    // Receiverを変更せず、敵の有効状態と同じオブジェクトのHPから食い込み可能かを調べる。
    // 接触したCollider自身と親階層から、攻撃情報を受信するコンポーネントを取得する。
    public static MonoBehaviour FindAttackReceiver(Component target)
    {
        if (target == null) return null;
        return target.GetComponentInParent<IAttackHitReceiver>() as MonoBehaviour;
    }

    public static bool CanReceiveEnemyHit(MonoBehaviour enemy)
    {
        if (enemy == null || !enemy.isActiveAndEnabled)
        {
            return false;
        }

        // 専用Receiverは有効状態、通常敵は既存のHPも確認する。
        if (!(enemy is IAttackHitReceiver)) return false;
        if (!(enemy is EnemyAttackHitReceiver)) return true;
        EnemyHealth health = enemy.GetComponent<EnemyHealth>();

        return health != null &&
            health.isActiveAndEnabled &&
            !health.IsDead;
    }

    // 移動から敵へ派生する場合、接触攻撃1回で倒せるHPの敵を食い込み候補から外す。
    internal static bool CanSelectEnemyDiggingContact(MonoBehaviour enemy, int movementContactDamage)
    {
        if (!CanReceiveEnemyHit(enemy)) return false;
        if (movementContactDamage <= 0 || !(enemy is EnemyAttackHitReceiver))
            return true;

        return enemy.TryGetComponent(out EnemyHealth health) &&
            health.CurrentHealth > movementContactDamage;
    }

    // 壁の優先順位に隠されないように、Upperだけで天井を調べる。
    public bool TryGetCeilingContact(out SensorChainsawContact contact)
    {
        contact = default;

        if (!isActiveAndEnabled || !configured)
        {
            return false;
        }

        Physics.SyncTransforms();

        float bestScore = float.PositiveInfinity;

        CollectContacts(
            upperSensor,
            null,
            ChainsawSurface.None,
            ref contact,
            ref bestScore
        );

        return contact.Collider != null &&
            contact.Surface == ChainsawSurface.Ceiling;
    }
    // 必須コンポーネントと設定アセットの参照が揃っているかを確認する。
    private void Awake()
    {
        if (contactDetectorParameter == null)
        {
            Debug.LogError("食い込み判定：Contact Detector Parameterを設定してください。", this);
            enabled = false;
            return;
        }

        if (ownerRoot == null)
        {
            ownerRoot = transform;
        }

        // 壁用Triggerへの位置合わせでは、閉じた扉を含むステージ本体を必ず照会する。
        wallEntryStageLayers = LayerMask.GetMask("StageCollider", "StageObject");
        configured =
            sensorRoot != null &&
            sensorRoot != ownerRoot &&
            sensorRoot.IsChildOf(ownerRoot) &&
            IsValidSensor(upperSensor) &&
            IsValidSensor(middleSensor) &&
            IsValidSensor(lowerSensor) &&
            upperSensor != middleSensor &&
            upperSensor != lowerSensor &&
            middleSensor != lowerSensor;

        if (!configured)
        {
            Debug.LogError(
                "食い込み判定：Sensor Rootと、異なる3つの子Collider" +
                "（Is Trigger ON）を設定してください。",
                this
            );

            enabled = false;
        }

        if (configured)
        {
            // 起動時の右向き配置を保存する。以降のPlayer本体の左右反転は基準へ加えない。
            rightSensorWorldRotation = sensorRoot.rotation;
            rightSensorWorldOffset = sensorRoot.position - ownerRoot.position;
        }

        if (frontRayOrigin == null)
        {
            Debug.LogWarning(
                "壁判定用のFront Ray OriginをPlayerの胴体位置に設定してください。" +
                "未設定では壁を検出しません。",
                this
            );
        }
    }

    // Boxでは既存の向き付きサイズを維持し、それ以外の補助照会にはワールド範囲を返す。
    private static void GetSensorQueryBox(Collider sensor, out Vector3 center,
        out Vector3 half, out Quaternion rotation)
    {
        if (sensor is BoxCollider box)
        {
            center = box.transform.TransformPoint(box.center);
            half = Vector3.Scale(box.size * 0.5f, GetAbsoluteScale(box.transform));
            rotation = box.transform.rotation;
            return;
        }
        center = sensor.bounds.center;
        half = sensor.bounds.extents;
        rotation = Quaternion.identity;
    }

    // 左右反転による負のスケールを、照会に使う正の寸法へ変換する。
    private static Vector3 GetAbsoluteScale(Transform target)
    {
        Vector3 scale = target.lossyScale;
        return new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
    }

    // Sphereの中心と、不均等スケールを考慮したワールド半径を取得する。
    private static void GetSphereGeometry(SphereCollider sphere, out Vector3 center, out float radius)
    {
        Vector3 scale = GetAbsoluteScale(sphere.transform);
        center = sphere.transform.TransformPoint(sphere.center);
        radius = sphere.radius * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
    }

    // Capsuleの軸方向・左右反転・スケールを考慮し、両端の球中心と半径を取得する。
    private static void GetCapsuleGeometry(CapsuleCollider capsule,
        out Vector3 pointA, out Vector3 pointB, out float radius)
    {
        Vector3 scale = GetAbsoluteScale(capsule.transform);
        int axisIndex = capsule.direction;
        Vector3 localAxis = axisIndex == 0 ? Vector3.right :
            axisIndex == 1 ? Vector3.up : Vector3.forward;
        float radialScale = axisIndex == 0 ? Mathf.Max(scale.y, scale.z) :
            axisIndex == 1 ? Mathf.Max(scale.x, scale.z) : Mathf.Max(scale.x, scale.y);
        radius = capsule.radius * radialScale;
        float halfSegment = Mathf.Max(0f, capsule.height * scale[axisIndex] * 0.5f - radius);
        Vector3 center = capsule.transform.TransformPoint(capsule.center);
        Vector3 offset = capsule.transform.TransformDirection(localAxis).normalized * halfSegment;
        pointA = center + offset;
        pointB = center - offset;
    }

    // Box・Sphere・Capsuleは各形状で重なりを照会し、その他は範囲で候補を収集する。
    private static int OverlapSensor(Collider sensor, Collider[] results, int layerMask)
    {
        if (sensor is SphereCollider sphere)
        {
            GetSphereGeometry(sphere, out Vector3 center, out float radius);
            return Physics.OverlapSphereNonAlloc(center, radius, results, layerMask,
                QueryTriggerInteraction.Collide);
        }
        if (sensor is CapsuleCollider capsule)
        {
            GetCapsuleGeometry(capsule, out Vector3 pointA, out Vector3 pointB, out float radius);
            return Physics.OverlapCapsuleNonAlloc(pointA, pointB, radius, results, layerMask,
                QueryTriggerInteraction.Collide);
        }
        GetSensorQueryBox(sensor, out Vector3 boxCenter, out Vector3 half, out Quaternion rotation);
        return Physics.OverlapBoxNonAlloc(boxCenter, half, results, rotation, layerMask,
            QueryTriggerInteraction.Collide);
    }

    // Meshの範囲だけに重なる候補を除外し、凸Meshの実形状に重なっていることを確認する。
    private static bool OverlapsSensorShape(Collider sensor, Collider target)
    {
        if (!(sensor is MeshCollider mesh) || !mesh.convex) return true;
        return Physics.ComputePenetration(sensor, sensor.transform.position, sensor.transform.rotation,
            target, target.transform.position, target.transform.rotation, out _, out _);
    }

    // 移動接触をセンサー形状で掃引する。その他のColliderは外接範囲による保守的な掃引を行う。
    private static int CastSensor(Collider sensor, Vector3 direction, RaycastHit[] results,
        float distance, int layerMask, QueryTriggerInteraction triggerInteraction)
    {
        if (sensor is SphereCollider sphere)
        {
            GetSphereGeometry(sphere, out Vector3 center, out float radius);
            return Physics.SphereCastNonAlloc(center, radius, direction, results,
                distance, layerMask, triggerInteraction);
        }
        if (sensor is CapsuleCollider capsule)
        {
            GetCapsuleGeometry(capsule, out Vector3 pointA, out Vector3 pointB, out float radius);
            return Physics.CapsuleCastNonAlloc(pointA, pointB, radius, direction, results,
                distance, layerMask, triggerInteraction);
        }
        GetSensorQueryBox(sensor, out Vector3 boxCenter, out Vector3 half, out Quaternion rotation);
        return Physics.BoxCastNonAlloc(boxCenter, half, direction, results,
            rotation, distance, layerMask, triggerInteraction);
    }

    // Triggerとセンサー専用階層の条件を確認する。Colliderの種類は限定しない。
    private bool IsValidSensor(Collider sensor)
    {
        return
            sensor != null &&
            sensor.isTrigger &&
            sensor.transform != sensorRoot &&
            sensor.transform.IsChildOf(sensorRoot);
    }

    // Playerの位置だけに追従し、向きは初期配置から一度だけ反転して二重回転を防ぐ。
    public void SetFacingDirection(float direction)
    {
        if (!configured || !isActiveAndEnabled)
        {
            return;
        }

        if (Mathf.Abs(direction) > 0.01f)
        {
            facing = Mathf.Sign(direction);
        }

        if (sensorRoot != null)
        {
            Quaternion facingRotation = Quaternion.Euler(
                0f,
                facing < 0f ? 180f : 0f,
                0f
            );
            // Player本体も180度回る構成なので、現在のownerRoot.rotationを掛けると
            // 左向きの180度が二重に入り、ワールドで右向きへ戻ってしまう。
            Vector3 position = ownerRoot.position + facingRotation * rightSensorWorldOffset;
            Quaternion rotation = facingRotation * rightSensorWorldRotation;
            // 最終ワールド姿勢を指定し、親の回転分はUnityのTransform変換で相殺する。
            sensorRoot.SetPositionAndRotation(position, rotation);
        }
    }

    // 食い込み開始は各センサーで調べ、天井継続中は今回の移動先を支える本体幅の照会で面を確定する。
    public bool TryGetContact(
        Collider preferred,
        out SensorChainsawContact contact,
        ChainsawSurface currentSurface = ChainsawSurface.None,
        float facingDirection = 0f,
        float ceilingMoveSpeed = 0f,
        float ceilingDeltaTime = 0f,
        Vector3 ceilingPreviousNormal = default,
        bool allowEnemyDigging = true,
        Transform heldTerrainTip = null,
        float terrainTipInset = 0f,
        int movementContactDamage = 0,
        SensorChainsawContact previousCeiling = default)
    {
        contact = default;

        detectedSurface = ChainsawSurface.None;
        detectedCollider = null;
        detectedNormal = Vector3.zero;

        if (!isActiveAndEnabled || !configured)
        {
            return false;
        }

        SetFacingDirection(facingDirection);

        // 向き変更直後のColliderも入力時に正しく照会する。
        Physics.SyncTransforms();

        float bestScore = float.PositiveInfinity;

        // 天井継続中は有効な支持面を候補へ登録し、その後に他の種別と比較する。
        // 選択後に天井で上書きすると、優先度の高い敵の候補が失われるため先に登録する。
        if (currentSurface == ChainsawSurface.Ceiling)
        {
            if (TryGetCeilingBodySupport(ceilingMoveSpeed, ceilingDeltaTime,
                ceilingPreviousNormal, out SensorChainsawContact support, heldTerrainTip, previousCeiling))
            {
                Consider(support.Collider, support.Enemy, support.Surface,
                    support.Point, support.Normal, preferred, currentSurface,
                    ref contact, ref bestScore);
                // 天井追従で使う本体の目標位置も維持する。
                contact = support;
            }
        }
        else
        {
            CollectContacts(
                upperSensor,
                preferred,
                currentSurface,
                ref contact,
                ref bestScore
            );
        }

        // 中央センサーは壁用Triggerの継続確認にも使用する。
        // 移動食い込み中も、通常食い込みが可能な敵をこのセンサーから優先する。
        CollectContacts(
            middleSensor,
            preferred,
            currentSurface,
            ref contact,
            ref bestScore,
            allowEnemyDigging,
            movementContactDamage
        );

        CollectContacts(
            lowerSensor,
            preferred,
            currentSurface,
            ref contact,
            ref bestScore
        );

        CollectWallContact(
            preferred,
            currentSurface,
            ref contact,
            ref bestScore
        );

        // 刃先合わせで本体が前方Rayの外に出ても、先端に壁面が残っている間は壁登りを続ける。
        if (currentSurface == ChainsawSurface.Wall && heldTerrainTip != null &&
            (contact.Collider == null || contact.Surface == ChainsawSurface.Floor))
        {
            CollectWallTipContact(heldTerrainTip.position, preferred, ceilingPreviousNormal,
                terrainTipInset, ref contact, ref bestScore);
        }

        // 床候補は通常移動と同じ支持面へそろえる。
        // 敵・壁・天井の優先順位は既存どおり維持する。
        ApplyPlayerGroundSupport(currentSurface, ref contact);

        // 床の開始条件は変えず、継続時だけ移動先の本体幅で実際の床高さを確定する。
        // 正面の壁は既存の床→壁遷移を優先する。
        if (currentSurface == ChainsawSurface.Floor &&
            (contact.Collider == null || contact.Surface == ChainsawSurface.Floor))
        {
            if (TryGetFloorBodySupport(ceilingMoveSpeed, ceilingDeltaTime,
                ceilingPreviousNormal, out SensorChainsawContact floorSupport))
                contact = floorSupport;
            else
                contact = default;
        }

        detectedSurface = contact.Surface;
        detectedCollider = contact.Collider;
        detectedNormal = contact.Normal;

        return contact.Collider != null;
    }

    // 同じRigidbodyに属する有効な非Triggerの本体形状だけを集め、ワールド範囲を求める。
    private bool TryGetCeilingBodyBounds(out Bounds bounds)
    {
        bounds = default;
        ceilingBodyContactOffset = 0f;
        if (ownerBody == null) ownerBody = ownerRoot.GetComponent<Rigidbody>();
        if (ownerBody == null) return false;
        ownerBody.GetComponentsInChildren<Collider>(true, ceilingBodyColliders);
        bool found = false;
        foreach (Collider bodyCollider in ceilingBodyColliders)
        {
            if (bodyCollider == null || !bodyCollider.enabled || bodyCollider.isTrigger ||
                !bodyCollider.gameObject.activeInHierarchy || bodyCollider.attachedRigidbody != ownerBody)
                continue;
            if (!found) bounds = bodyCollider.bounds;
            else bounds.Encapsulate(bodyCollider.bounds);
            ceilingBodyContactOffset = Mathf.Max(ceilingBodyContactOffset, bodyCollider.contactOffset);
            found = true;
        }
        return found;
    }

    // 本体中央の真上に実在する下面を確認し、BoxCastが角だけを拾う支持を除外する。
    private bool TryGetCeilingCenterFace(Collider target, Bounds bodyBounds, float centerX,
        float extraHeight, out RaycastHit face)
    {
        face = default;
        if (target == null || target.isTrigger || IsOwner(target)) return false;
        float backoff = Mathf.Max(0.01f, contactDetectorParameter.NormalRayBackoff);
        Vector3 origin = new Vector3(centerX, bodyBounds.min.y - backoff, bodyBounds.center.z);
        float distance = bodyBounds.size.y + backoff * 2f + Mathf.Max(0f, extraHeight);
        if (!target.Raycast(new Ray(origin, Vector3.up), out face, distance)) return false;
        if (face.point.y < bodyBounds.center.y || Mathf.Abs(face.normal.z) > 0.5f) return false;
        Vector3 normal = new Vector3(face.normal.x, face.normal.y, 0f).normalized;
        return normal.y <= -ResolvedSurfaceNormalThreshold;
    }

    // 次の横位置の本体幅を上向きにBoxCastし、頭が通れる高さを決める実際の天井を取得する。
    // 平面・斜面・凸の継ぎ目を同じ方法で調べ、Upperから一瞬外れても本体の支持を維持する。
    public bool TryGetCeilingBodySupport(float moveSpeed, float deltaTime,
        Vector3 previousNormal, out SensorChainsawContact contact, Transform heldTip = null,
        SensorChainsawContact previousCeiling = default)
    {
        contact = default;
        if (!isActiveAndEnabled || !configured) return false;
        if (!TryGetCeilingBodyBounds(out Bounds bounds)) return false;
        float travel = Mathf.Abs(moveSpeed) * Mathf.Max(0f, deltaTime);
        float probeDistance = Mathf.Max(bounds.extents.y,
            Mathf.Max(0.01f, contactDetectorParameter.NormalRayBackoff)) + travel + CEILING_FOLLOW_SKIN;
        if (heldTip != null)
        {
            // 刃が本体より上へ届く分も探し、本体中央の下面を確認してから支持を決める。
            Vector3 tip = heldTip.position;
            float slope = previousNormal.y < -POINT_TOLERANCE
                ? Mathf.Abs(previousNormal.x / previousNormal.y) : 0f;
            float tipReach = tip.y - bounds.max.y + Mathf.Abs(tip.x - bounds.center.x) * slope;
            probeDistance += Mathf.Max(0f, tipReach);
        }
        Vector3 half = new Vector3(
            Mathf.Max(0.001f, bounds.extents.x),
            Mathf.Max(0.001f, bounds.extents.y),
            Mathf.Max(0.001f, bounds.extents.z));
        // 接線上の移動距離がtravelなので、横方向の先読みも最大travelに限定する。
        float horizontalRatio = previousNormal.sqrMagnitude > 0.01f
            ? Mathf.Abs(previousNormal.normalized.y) : 1f;
        float nextCenterX = bounds.center.x + moveSpeed * Mathf.Max(0f, deltaTime) * horizontalRatio;
        if (heldTip != null && previousCeiling.Surface == ChainsawSurface.Ceiling &&
            previousCeiling.HasCeilingBodyTarget && previousCeiling.Collider != null)
        {
            // 支持面の連続性を先に確認する。同じ軌跡を使って、本体が通れる高さを決める。
            return TryFollowContinuousCeiling(previousCeiling, bounds, half, nextCenterX, probeDistance,
                heldTip.position.x, out contact);
        }

        Vector3 origin = new Vector3(nextCenterX, bounds.center.y - probeDistance, bounds.center.z);
        float nearestDistance = float.PositiveInfinity;
        RaycastHit nearestBodyHit = default;
        foreach (RaycastHit hit in Physics.BoxCastAll(origin, half, Vector3.up,
            Quaternion.identity, probeDistance * 2f,
            contactDetectorParameter.TerrainLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider == null || IsOwner(hit.collider) || hit.distance <= POINT_TOLERANCE ||
                hit.point.y < bounds.center.y || Mathf.Abs(hit.normal.z) > 0.5f)
                continue;

            // V字の頂点で形状同士が接する高さは、中心の支持面とは別に記録する。
            if (hit.normal.y < -POINT_TOLERANCE &&
                (nearestBodyHit.collider == null || hit.distance < nearestBodyHit.distance))
                nearestBodyHit = hit;

            Vector3 normal = new Vector3(hit.normal.x, hit.normal.y, 0f).normalized;
            if (normal.y > -ResolvedSurfaceNormalThreshold) continue;
            // 次の本体中央が天井の外へ出ているなら、幅の端だけを支えに接続し続けない。
            if (!TryGetCeilingCenterFace(hit.collider, bounds, origin.x,
                probeDistance * 2f, out RaycastHit centerFace)) continue;
            normal = new Vector3(centerFace.normal.x, centerFace.normal.y, 0f).normalized;
            if (hit.distance > nearestDistance) continue;
            if (hit.distance == nearestDistance && contact.Collider != null &&
                hit.collider.GetInstanceID() >= contact.Collider.GetInstanceID()) continue;
            nearestDistance = hit.distance;
            contact = new SensorChainsawContact
            {
                Collider = hit.collider,
                Surface = ChainsawSurface.Ceiling,
                Point = centerFace.point,
                Normal = normal,
                HasCeilingBodyTarget = true,
                // 本体を縮めずに調べ、両Colliderの接触余白も確保する。
                // 角で法線が真下になっても、許容する斜面側の余白を失わない高さへ下げる。
                CeilingBodyTarget = new Vector3(origin.x,
                    origin.y + hit.distance - GetCeilingClearance(hit.collider) /
                    Mathf.Max(0.01f, ResolvedSurfaceNormalThreshold), bounds.center.z)
            };
        }

        // 本体幅で先に当たる側と、中央にある支持面が別ColliderになるV字の継ぎ目を補う。
        if (contact.Collider == null && heldTip != null && nearestBodyHit.collider != null)
        {
            float normalThreshold = Mathf.Clamp(ResolvedSurfaceNormalThreshold, 0.01f, 1f);
            float rayBottom = bounds.min.y - Mathf.Max(0.01f, contactDetectorParameter.NormalRayBackoff);
            float rayTop = bounds.max.y + probeDistance;
            Vector3 centerOrigin = new Vector3(origin.x, rayBottom, bounds.center.z);
            if (TryReadCeilingFace(centerOrigin, rayTop - rayBottom, normalThreshold,
                    out RaycastHit face, out Vector3 normal) && face.point.y >= bounds.center.y)
            {
                contact = new SensorChainsawContact
                {
                    Collider = face.collider,
                    Surface = ChainsawSurface.Ceiling,
                    Point = face.point,
                    Normal = normal,
                    HasCeilingBodyTarget = true,
                    CeilingBodyTarget = new Vector3(origin.x,
                        origin.y + nearestBodyHit.distance - GetCeilingClearance(nearestBodyHit.collider) / normalThreshold,
                        bounds.center.z)
                };
            }
        }

        detectedSurface = contact.Surface;
        detectedCollider = contact.Collider;
        detectedNormal = contact.Normal;
        return contact.Collider != null;
    }

    // 接続中の実際の下面から、本体中央と刃先の行き先まで連続する天井を確認する。
    private bool TryFollowContinuousCeiling(SensorChainsawContact previous, Bounds bounds, Vector3 half,
        float nextCenterX, float probeDistance, float tipX, out SensorChainsawContact support)
    {
        support = default;
        float threshold = Mathf.Clamp(ResolvedSurfaceNormalThreshold, 0.01f, 1f);
        float maxSlope = Mathf.Sqrt(Mathf.Max(0f, 1f - threshold * threshold)) / threshold;
        float depth = bounds.center.z;
        Vector3 nextCenter = new Vector3(nextCenterX, 0f, depth);
        float nextTipX = tipX + nextCenterX - bounds.center.x;
        Vector3 nextTip = new Vector3(nextTipX, 0f, depth);

        if (!TryTraceCeilingFace(previous, nextCenter, threshold, maxSlope, out RaycastHit centerFace) ||
            centerFace.point.y > bounds.max.y + probeDistance ||
            centerFace.point.y < bounds.min.y - probeDistance ||
            !TryTraceCeilingFace(previous, nextTip, threshold, maxSlope, out _))
            return false;

        Vector3 normal = new Vector3(centerFace.normal.x, centerFace.normal.y, 0f).normalized;

        // 先に確定した下面の高さを基準に、本体幅が先に当たる角や反対側の斜面を確認する。
        // 現在の本体位置からではなく、次の下面より下から掃引するため下り斜面でも開始位置が重ならない。
        float footprintDrop = maxSlope * half.x;
        float clearance = GetCeilingClearance(centerFace.collider) / threshold;
        float rayStartY = centerFace.point.y - half.y - footprintDrop - clearance - CEILING_FOLLOW_SKIN;
        Vector3 origin = new Vector3(nextCenterX, rayStartY, depth);
        float castDistance = footprintDrop + clearance + CEILING_FOLLOW_SKIN;
        float targetY = centerFace.point.y - half.y - footprintDrop - clearance;
        float nearestDistance = float.PositiveInfinity;
        foreach (RaycastHit hit in Physics.BoxCastAll(origin, half, Vector3.up, Quaternion.identity,
            castDistance, contactDetectorParameter.TerrainLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider == null || IsOwner(hit.collider) || hit.distance <= POINT_TOLERANCE ||
                hit.distance >= nearestDistance || hit.normal.y >= -POINT_TOLERANCE ||
                Mathf.Abs(hit.normal.z) > 0.5f)
                continue;

            nearestDistance = hit.distance;
            targetY = origin.y + hit.distance - GetCeilingClearance(hit.collider) / threshold;
        }

        support = new SensorChainsawContact
        {
            Collider = centerFace.collider,
            Surface = ChainsawSurface.Ceiling,
            Point = centerFace.point,
            Normal = normal,
            HasCeilingBodyTarget = true,
            HasContinuousCeilingPath = true,
            CeilingBodyTarget = new Vector3(nextCenterX, targetY, depth)
        };
        detectedSurface = support.Surface;
        detectedCollider = support.Collider;
        detectedNormal = support.Normal;
        return true;
    }

    // 本体と天井の接触生成範囲に入らないよう、双方の接触余白と小さな安全距離を合計する。
    private float GetCeilingClearance(Collider ceilingCollider)
    {
        return ceilingBodyContactOffset + Mathf.Max(0f, ceilingCollider.contactOffset) + CEILING_FOLLOW_SKIN;
    }

    // 移動経路を本体サイズで掃引し、途中で当たる天井の面から離れる高さへ補正する。
    // 移動先だけが安全でも角を横切る途中で接触するため、Xを維持したままYを下げて再検査する。
    private void ResolveCeilingPath(Bounds bounds, float pathClearance, ref Vector3 displacement)
    {
        // 実体がめり込む手前の接触生成範囲も掃引する。支持位置側には残り半分のskinを残す。
        Vector3 castHalf = bounds.extents;
        castHalf.y += Mathf.Max(0f, pathClearance - CEILING_FOLLOW_SKIN * 0.5f) /
            Mathf.Max(0.01f, ResolvedSurfaceNormalThreshold);
        for (int pass = 0; pass < CEILING_PATH_MAX_PASSES; pass++)
        {
            float distance = displacement.magnitude;
            if (distance <= POINT_TOLERANCE) return;
            float safeY = displacement.y;
            foreach (RaycastHit hit in Physics.BoxCastAll(bounds.center, castHalf,
                displacement / distance, Quaternion.identity, distance,
                contactDetectorParameter.TerrainLayers, QueryTriggerInteraction.Ignore))
            {
                // 開始時の重なりは支持面から求めた目標高さで解消する。
                if (hit.collider == null || IsOwner(hit.collider) || hit.distance <= 0f ||
                    hit.normal.y > -ResolvedSurfaceNormalThreshold || Mathf.Abs(hit.normal.z) > 0.5f)
                    continue;
                Vector3 normal = hit.normal.normalized;
                float radius = Mathf.Abs(normal.x) * bounds.extents.x +
                    Mathf.Abs(normal.y) * bounds.extents.y + Mathf.Abs(normal.z) * bounds.extents.z;
                float gap = Vector3.Dot(bounds.center - hit.point, normal) - radius;
                // 実際に経路へ当たった面に対し、本体全体が接触余白の外側に残るYを求める。
                float requiredY = (GetCeilingClearance(hit.collider) - gap -
                    normal.x * displacement.x - normal.z * displacement.z) / normal.y;
                safeY = Mathf.Min(safeY, requiredY);
            }
            if (safeY >= displacement.y - 0.00001f) return;
            displacement.y = safeY;
        }
    }

    // 天井に沿う移動速度を求め、経路上の角を避ける上下補正だけを加える。
    public bool TryGetCeilingFollowVelocity(SensorChainsawContact support, float moveSpeed,
        float stickSpeed, float deltaTime, out Vector3 velocity, Transform heldTip = null,
        float tipInset = 0f, float tipContactTolerance = 0.05f)
    {
        velocity = default;
        if (deltaTime <= 0f || support.Collider == null ||
            support.Surface != ChainsawSurface.Ceiling || !support.HasCeilingBodyTarget ||
            !TryGetCeilingBodyBounds(out Bounds bounds)) return false;
        Vector3 displacement = support.CeilingBodyTarget - bounds.center;
        if (heldTip != null)
        {
            Vector3 nextTip = heldTip.position + Vector3.right * displacement.x;
            if (TryGetTerrainTipFace(support, nextTip, Vector3.down, out RaycastHit face))
            {
                // 刃先を下面の奥へ入れ、本体が接触余白を越えない高さに制限する。
                float insetY = GetTerrainTipInsetAlongAxis(face.normal, Vector3.down, tipInset);
                displacement.y = Mathf.Min(displacement.y, face.point.y - nextTip.y + insetY);
            }
        }

        // Xは直前の接線から求めた移動先をそのまま使い、押し付け速度のX成分を加算しない。
        float correctionLimit = Mathf.Max(Mathf.Abs(moveSpeed), Mathf.Max(0f, stickSpeed));
        displacement.y = Mathf.Min(displacement.y, correctionLimit * deltaTime);
        ResolveCeilingPath(bounds, GetCeilingClearance(support.Collider), ref displacement);

        // 下面を連続してたどれた場合、角回避後に刃先の見た目だけが離れても解除しない。
        if (heldTip != null && !support.HasContinuousCeilingPath &&
            !CanFollowCeilingTip(support, bounds, heldTip.position, displacement, tipInset, tipContactTolerance))
            return false;

        velocity.x = displacement.x / deltaTime;
        // 角を避ける下向き補正まで制限すると、本体が角に残り続けるため再制限しない。
        velocity.y = displacement.y / deltaTime;
        // 一定の上向き押し付けを重ねない。角で接触反力が横移動を阻害することを防ぐ。
        return true;
    }

    // 刃先の近接を優先し、斜面では本体の安全補正で生まれる一時的な隙間を判定する。
    private bool CanFollowCeilingTip(SensorChainsawContact support, Bounds bounds, Vector3 tip,
        Vector3 displacement, float tipInset, float tolerance)
    {
        Vector3 nextTip = tip + displacement;
        float normalThreshold = Mathf.Clamp(ResolvedSurfaceNormalThreshold, 0.01f, 1f);
        float maxSlope = Mathf.Sqrt(Mathf.Max(0f, 1f - normalThreshold * normalThreshold)) / normalThreshold;
        float clearance = Mathf.Max(0f, tolerance) + POINT_TOLERANCE;

        // 平らな天井など、刃先が接したまま移動できる箇所では追加照会を省く。
        if (Mathf.Abs(displacement.y) <= Mathf.Abs(displacement.x) * maxSlope + clearance &&
            HasCeilingTipContact(nextTip, tipInset, tolerance))
            return true;

        // 次の本体中央から、移動前後の刃先まで下面をたどる。壁や段差をまたいで別の下面を拾わない。
        Vector3 collisionTip = new Vector3(nextTip.x, nextTip.y, bounds.center.z);
        if (!TryTraceCeilingFace(support, collisionTip, normalThreshold, maxSlope, out RaycastHit face))
            return false;

        // 初回の固定姿勢では、実際の下面と本体の移動先がつながっていれば追従へ引き継ぐ。
        float gap = face.point.y - nextTip.y;
        float insetY = GetTerrainTipInsetAlongAxis(face.normal, Vector3.down, tipInset);
        float horizontalReach = bounds.extents.x + Mathf.Abs(nextTip.x - support.Point.x);
        return gap >= -insetY - clearance && gap <= clearance + maxSlope * horizontalReach;
    }

    // 実際に当たった下面を順番につなぎ、面が途切れたり高さが急に飛んだら打ち切る。
    private bool TryTraceCeilingFace(SensorChainsawContact support, Vector3 target,
        float normalThreshold, float maxSlope, out RaycastHit face)
    {
        face = default;
        Vector3 previousPoint = support.Point;
        Vector3 previousNormal = support.Normal;
        float span = target.x - previousPoint.x;
        float seamSkin = CEILING_FOLLOW_SKIN + POINT_TOLERANCE;
        int sampleCount = Mathf.Max(1, Mathf.CeilToInt(Mathf.Abs(span) / CEILING_SEAM_SAMPLE_SPACING));
        for (int sample = 1; sample <= sampleCount; sample++)
        {
            float x = support.Point.x + span * (sample / (float)sampleCount);
            float dx = x - previousPoint.x;
            float heightRange = Mathf.Abs(dx) * maxSlope + seamSkin;
            Vector3 origin = new Vector3(x, previousPoint.y - heightRange, target.z);
            if (!TryReadCeilingFace(origin, heightRange * 2f, normalThreshold, out face, out Vector3 normal) ||
                !AreCeilingFacesConnected(previousPoint, previousNormal, face.point, normal))
                return false;

            previousPoint = face.point;
            previousNormal = normal;
        }

        return true;
    }

    // 継ぎ目の真下のRayだけで下面が取れない場合は、ごく近い両側の下面がつながっていることを確認する。
    private bool TryReadCeilingFace(Vector3 origin, float distance, float normalThreshold,
        out RaycastHit face, out Vector3 normal)
    {
        if (RaycastCeilingFace(origin, distance, normalThreshold, out face, out normal))
            return true;

        Vector3 sideOffset = Vector3.right * CEILING_SEAM_SIDE_PROBE;
        float sideHeight = CEILING_SEAM_SIDE_PROBE / normalThreshold;
        Vector3 sideOrigin = origin - Vector3.up * sideHeight;
        float sideDistance = distance + sideHeight * 2f;
        if (!RaycastCeilingFace(sideOrigin - sideOffset, sideDistance, normalThreshold,
                out RaycastHit left, out Vector3 leftNormal) ||
            !RaycastCeilingFace(sideOrigin + sideOffset, sideDistance, normalThreshold,
                out RaycastHit right, out Vector3 rightNormal) ||
            !AreCeilingFacesConnected(left.point, leftNormal, right.point, rightNormal))
            return false;

        // 実際のサンプル位置を保持し、次のサンプルでも正しい水平距離で比較する。
        face = left.point.y <= right.point.y ? left : right;
        normal = left.point.y <= right.point.y ? leftNormal : rightNormal;
        return true;
    }

    // 上向きのRayで、地形レイヤーにある許容斜面の下面を読む。
    private bool RaycastCeilingFace(Vector3 origin, float distance, float normalThreshold,
        out RaycastHit face, out Vector3 normal)
    {
        normal = default;
        if (!Physics.Raycast(origin, Vector3.up, out face, distance,
                contactDetectorParameter.TerrainLayers, QueryTriggerInteraction.Ignore) ||
            face.collider == null || IsOwner(face.collider) || Mathf.Abs(face.normal.z) > 0.5f)
            return false;

        normal = new Vector3(face.normal.x, face.normal.y, 0f).normalized;
        return normal.y <= -normalThreshold;
    }

    // 高さの差が両面の傾きの範囲に収まる場合だけ、下面が連続しているとみなす。
    private static bool AreCeilingFacesConnected(Vector3 firstPoint, Vector3 firstNormal,
        Vector3 secondPoint, Vector3 secondNormal)
    {
        float dx = secondPoint.x - firstPoint.x;
        float rise = secondPoint.y - firstPoint.y;
        float firstRise = -firstNormal.x / firstNormal.y * dx;
        float secondRise = -secondNormal.x / secondNormal.y * dx;
        float seamSkin = CEILING_FOLLOW_SKIN + POINT_TOLERANCE;
        return rise >= Mathf.Min(firstRise, secondRise) - seamSkin &&
            rise <= Mathf.Max(firstRise, secondRise) + seamSkin;
    }

    // 刃先のすぐ上に、壁ではなく天井の下面が残っているかを確認する。
    private bool HasCeilingTipContact(Vector3 tipPosition, float tipInset, float tolerance)
    {
        float threshold = Mathf.Clamp(ResolvedSurfaceNormalThreshold, 0.01f, 1f);
        float clearance = Mathf.Max(0f, tolerance) + POINT_TOLERANCE;
        // 許容斜面で縦方向に換算した刺し込み量だけ、Rayの始点を刃先より下に戻す。
        float startOffset = Mathf.Max(0f, tipInset) / threshold + clearance;
        Vector3 origin = tipPosition - Vector3.up * startOffset;
        if (!Physics.Raycast(origin, Vector3.up, out RaycastHit hit, startOffset + clearance,
                contactDetectorParameter.TerrainLayers, QueryTriggerInteraction.Ignore) ||
            hit.collider == null || IsOwner(hit.collider) || Mathf.Abs(hit.normal.z) > 0.5f)
            return false;

        Vector3 normal = new Vector3(hit.normal.x, hit.normal.y, 0f).normalized;
        if (normal.y > -threshold)
            return false;

        // 同じColliderの遠い面や、最大刺し込み位置より下の別の面を刃先接触として扱わない。
        float gap = hit.point.y - tipPosition.y;
        float insetY = GetTerrainTipInsetAlongAxis(normal, Vector3.down, tipInset);
        return gap >= -insetY - clearance && gap <= clearance;
    }

    // 壁登りの上昇量を保ち、先端が当たる横位置を本体の安全範囲内で求める。
    public bool TryGetWallTipFollowVelocity(SensorChainsawContact support, Vector3 tip,
        Vector3 tangentVelocity, float deltaTime, out Vector3 velocity, float tipInset = 0f)
    {
        velocity = default;
        if (deltaTime <= 0f || support.Collider == null || support.Collider.isTrigger ||
            support.Surface != ChainsawSurface.Wall || !TryGetCeilingBodyBounds(out Bounds bounds))
            return false;

        Vector3 outward = Vector3.right * Mathf.Sign(support.Normal.x);
        Vector3 displacement = tangentVelocity * deltaTime;
        Vector3 nextTip = tip + displacement;
        if (!TryGetTerrainTipFace(support, nextTip, outward, out RaycastHit face))
            return false;

        Vector3 normal = face.normal;
        float normalAlongAxis = Vector3.Dot(normal, outward);
        float bodyRadius = Vector3.Dot(bounds.extents,
            new Vector3(Mathf.Abs(normal.x), Mathf.Abs(normal.y), Mathf.Abs(normal.z)));
        float bodyGap = Vector3.Dot(bounds.center + displacement - face.point, normal) - bodyRadius;
        float minimumCorrection = (GetCeilingClearance(support.Collider) - bodyGap) / normalAlongAxis;
        float insetX = GetTerrainTipInsetAlongAxis(normal, outward, tipInset);
        float tipCorrection = Vector3.Dot(face.point - nextTip, outward) - insetX;
        displacement += outward * Mathf.Max(tipCorrection, minimumCorrection);
        velocity = displacement / deltaTime;
        return true;
    }

    // XY平面で面に垂直な深さを、壁では横方向、天井では上下方向の移動量に換算する。
    private static float GetTerrainTipInsetAlongAxis(Vector3 normal, Vector3 axis, float inset)
    {
        Vector3 planarNormal = new Vector3(normal.x, normal.y, 0f).normalized;
        return Mathf.Max(0f, inset) / Mathf.Max(0.1f, Vector3.Dot(planarNormal, axis));
    }

    // 先端の移動先から、平面の延長ではなく、接続しているColliderの実際の面を取得する。
    private bool TryGetTerrainTipFace(SensorChainsawContact support, Vector3 tip,
        Vector3 outward, out RaycastHit face)
    {
        face = default;
        float alignment = Vector3.Dot(support.Normal, outward);
        if (alignment <= POINT_TOLERANCE) return false;
        float shift = Vector3.Dot(support.Point - tip, support.Normal) / alignment;
        float backoff = Mathf.Max(0.01f, contactDetectorParameter.NormalRayBackoff);
        Vector3 start = tip + outward * (Mathf.Max(0f, shift) + backoff);
        if (!support.Collider.Raycast(new Ray(start, -outward), out face, Mathf.Abs(shift) + backoff * 2f))
            return false;

        if (Mathf.Abs(face.normal.z) > 0.5f) return false;
        Vector3 planarNormal = new Vector3(face.normal.x, face.normal.y, 0f).normalized;
        if (support.Surface == ChainsawSurface.Ceiling)
            return planarNormal.y <= -ResolvedSurfaceNormalThreshold;

        return Mathf.Abs(planarNormal.y) < ResolvedSurfaceNormalThreshold &&
            Vector3.Dot(planarNormal, outward) > 0.1f;
    }

    // 床食い込みの移動先を本体サイズで下向きに掃引し、坂の継ぎ目でも支持位置を取得する。
    public bool TryGetFloorBodySupport(float moveSpeed, float deltaTime,
        Vector3 previousNormal, out SensorChainsawContact contact)
    {
        contact = default;
        if (!isActiveAndEnabled || !configured || deltaTime <= 0f ||
            !TryGetCeilingBodyBounds(out Bounds bounds)) return false;

        float travel = Mathf.Abs(moveSpeed) * deltaTime;
        float threshold = Mathf.Clamp(ResolvedSurfaceNormalThreshold, 0.01f, 1f);
        float maxSlope = Mathf.Sqrt(Mathf.Max(0f, 1f - threshold * threshold)) / threshold;
        float backoff = Mathf.Max(0.01f, contactDetectorParameter.NormalRayBackoff);
        float verticalRange = travel * maxSlope + backoff +
            (ceilingBodyContactOffset + CEILING_FOLLOW_SKIN) * 2f / threshold;
        float horizontalRatio = previousNormal.sqrMagnitude > 0.01f
            ? Mathf.Abs(previousNormal.normalized.y) : 1f;
        Vector3 origin = bounds.center + Vector3.right * (moveSpeed * deltaTime * horizontalRatio)
            + Vector3.up * verticalRange;
        float nearestDistance = float.PositiveInfinity;
        foreach (RaycastHit hit in Physics.BoxCastAll(origin, bounds.extents, Vector3.down,
            Quaternion.identity, verticalRange * 2f,
            contactDetectorParameter.TerrainLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider == null || IsOwner(hit.collider) || hit.distance <= POINT_TOLERANCE ||
                Mathf.Abs(hit.normal.z) > 0.5f) continue;
            Vector3 normal = new Vector3(hit.normal.x, hit.normal.y, 0f).normalized;
            if (normal.y < threshold || hit.distance > nearestDistance) continue;
            if (hit.distance == nearestDistance && contact.Collider != null &&
                hit.collider.GetInstanceID() >= contact.Collider.GetInstanceID()) continue;
            // 本体を縮めずに照会し、接触余白の分だけ床から上へ離す。
            float targetY = origin.y - hit.distance + GetCeilingClearance(hit.collider) / threshold;
            if (Mathf.Abs(targetY - bounds.center.y) > verticalRange) continue;
            nearestDistance = hit.distance;
            contact = new SensorChainsawContact
            {
                Collider = hit.collider,
                Surface = ChainsawSurface.Floor,
                Point = hit.point,
                Normal = normal,
                HasFloorBodyTarget = true,
                FloorBodyTarget = new Vector3(origin.x, targetY, bounds.center.z)
            };
        }
        return contact.Collider != null;
    }

    // 床へ向かう経路上の角も掃引し、横移動を打ち消さずに必要な上方向の補正を行う。
    private void ResolveFloorPath(Bounds bounds, float pathClearance, ref Vector3 displacement)
    {
        float threshold = Mathf.Max(0.01f, ResolvedSurfaceNormalThreshold);
        Vector3 castHalf = bounds.extents;
        castHalf.y += Mathf.Max(0f, pathClearance - CEILING_FOLLOW_SKIN * 0.5f) / threshold;
        for (int pass = 0; pass < CEILING_PATH_MAX_PASSES; pass++)
        {
            float distance = displacement.magnitude;
            if (distance <= POINT_TOLERANCE) return;
            float safeY = displacement.y;
            foreach (RaycastHit hit in Physics.BoxCastAll(bounds.center, castHalf,
                displacement / distance, Quaternion.identity, distance,
                contactDetectorParameter.TerrainLayers, QueryTriggerInteraction.Ignore))
            {
                if (hit.collider == null || IsOwner(hit.collider) || hit.distance <= 0f ||
                    hit.normal.y < ResolvedSurfaceNormalThreshold || Mathf.Abs(hit.normal.z) > 0.5f)
                    continue;
                Vector3 normal = hit.normal.normalized;
                float radius = Mathf.Abs(normal.x) * bounds.extents.x +
                    Mathf.Abs(normal.y) * bounds.extents.y + Mathf.Abs(normal.z) * bounds.extents.z;
                float gap = Vector3.Dot(bounds.center - hit.point, normal) - radius;
                float requiredY = (GetCeilingClearance(hit.collider) - gap -
                    normal.x * displacement.x - normal.z * displacement.z) / normal.y;
                safeY = Mathf.Max(safeY, requiredY);
            }
            if (safeY <= displacement.y + 0.00001f) return;
            displacement.y = safeY;
        }
    }

    // 床の支持高さへ到達する速度を返し、頂点での浮き上がりと下り坂での離脱を防ぐ。
    public bool TryGetFloorFollowVelocity(SensorChainsawContact support,
        float deltaTime, out Vector3 velocity)
    {
        velocity = default;
        if (deltaTime <= 0f || support.Collider == null ||
            support.Surface != ChainsawSurface.Floor || !support.HasFloorBodyTarget ||
            !TryGetCeilingBodyBounds(out Bounds bounds)) return false;
        Vector3 displacement = support.FloorBodyTarget - bounds.center;
        ResolveFloorPath(bounds, GetCeilingClearance(support.Collider), ref displacement);
        velocity = displacement / deltaTime;
        // 法線方向の押し付け速度は重ねない。斜面でXが減速し、継ぎ目で衝突するのを防ぐ。
        return true;
    }

    // 床を検出した場合、または床食い込み継続中だけ、実際の支持面を共有する。
    private void ApplyPlayerGroundSupport(
        ChainsawSurface currentSurface,
        ref SensorChainsawContact contact)
    {
        if (playerController == null && ownerRoot != null)
            playerController = ownerRoot.GetComponent<SensorPlayerController>();

        bool canReplaceFloor = contact.Surface == ChainsawSurface.Floor ||
            (contact.Collider == null && currentSurface == ChainsawSurface.Floor);

        if (!canReplaceFloor || playerController == null ||
            !playerController.TryGetGroundSupport(out SensorChainsawContact ground) ||
            (TerrainLayerMask & (1 << ground.Collider.gameObject.layer)) == 0 ||
            ground.Normal.y < ResolvedSurfaceNormalThreshold)
        {
            return;
        }

        contact = ground;
    }

    // センサー形状で接触候補を集め、用途と優先順位に従って対象を選ぶ。
    private void CollectContacts(
        Collider sensor,
        Collider preferred,
        ChainsawSurface currentSurface,
        ref SensorChainsawContact contact,
        ref float bestScore,
        bool allowEnemyDigging = true,
        int movementContactDamage = 0)
    {
        if (!sensor.enabled || !sensor.gameObject.activeInHierarchy)
        {
            return;
        }

        GetSensorQueryBox(sensor, out Vector3 center, out _, out _);

        int count;

        // バッファ満杯時に候補を黙って捨てない。
        while (true)
        {
            count = OverlapSensor(sensor, overlapBuffer,
                sensor == middleSensor
                    ? contactDetectorParameter.EnemyLayers.value | contactDetectorParameter.TerrainLayers.value
                    : contactDetectorParameter.TerrainLayers.value);

            if (count < overlapBuffer.Length)
            {
                break;
            }

            System.Array.Resize(
                ref overlapBuffer,
                overlapBuffer.Length * 2
            );
        }

        for (int i = 0; i < count; i++)
        {
            Collider target = overlapBuffer[i];

            if (target == null || IsOwner(target) || !OverlapsSensorShape(sensor, target))
            {
                continue;
            }

            // 盾などの壁専用Triggerは、敵本体の受信コンポーネントより先に用途を確認する。
            if (sensor == middleSensor && TryConsiderWallZone(target, center,
                preferred, currentSurface, ref contact, ref bestScore))
                continue;

            bool isEnemyLayer =
                (contactDetectorParameter.EnemyLayers.value & (1 << target.gameObject.layer)) != 0;

            // 敵はMiddleだけで検出する。
            if (sensor == middleSensor)
            {
                if (!allowEnemyDigging || !isEnemyLayer || currentSurface == ChainsawSurface.Enemy ||
                    !ChainsawContactZone.AllowsEnemyDigging(target))
                {
                    continue;
                }

                MonoBehaviour enemy =
                    FindAttackReceiver(target);

                if (!CanSelectEnemyDiggingContact(enemy, movementContactDamage))
                {
                    continue;
                }

                Vector3 point = target.ClosestPoint(center);

                Vector3 sightOrigin = new Vector3(
                    ownerRoot.position.x,
                    center.y,
                    center.z
                );

                if (IsBlocked(sightOrigin, point, target))
                {
                    continue;
                }

                Consider(
                    target,
                    enemy,
                    ChainsawSurface.Enemy,
                    point,
                    Vector3.zero,
                    preferred,
                    currentSurface,
                    ref contact,
                    ref bestScore
                );

                continue;
            }

            if (target.isTrigger ||
                (contactDetectorParameter.TerrainLayers.value & (1 << target.gameObject.layer)) == 0)
            {
                continue;
            }

            // 床はLowerだけ、天井はUpperだけで検出する。
            // 壁は別の前方Rayで検出する。
            if (sensor == lowerSensor)
            {
                SampleSurface(
                    sensor,
                    target,
                    Vector3.down,
                    ChainsawSurface.Floor,
                    preferred,
                    currentSurface,
                    ref contact,
                    ref bestScore
                );
            }
            else if (sensor == upperSensor)
            {
                SampleSurface(
                    sensor,
                    target,
                    Vector3.up,
                    ChainsawSurface.Ceiling,
                    preferred,
                    currentSurface,
                    ref contact,
                    ref bestScore
                );
            }
        }
    }

    // センサー内の接触点から地形の法線を取得し、床・天井の担当範囲を確認する。
    private void SampleSurface(
        Collider sensor,
        Collider target,
        Vector3 direction,
        ChainsawSurface expectedSurface,
        Collider preferred,
        ChainsawSurface currentSurface,
        ref SensorChainsawContact contact,
        ref float bestScore)
    {
        Bounds bounds = sensor.bounds;

        bool vertical = Mathf.Abs(direction.y) > 0.5f;
        float backoff = Mathf.Max(0.01f, contactDetectorParameter.NormalRayBackoff);

        for (int i = 0; i < NORMAL_SAMPLE_COUNT; i++)
        {
            float fraction = Mathf.Lerp(
                0.001f,
                0.999f,
                i / (float)(NORMAL_SAMPLE_COUNT - 1)
            );

            Vector3 origin = bounds.center;
            float distance;

            if (vertical)
            {
                origin.x = Mathf.Lerp(
                    bounds.min.x,
                    bounds.max.x,
                    fraction
                );

                origin.y = direction.y < 0f
                    ? bounds.max.y + backoff
                    : bounds.min.y - backoff;

                distance = bounds.size.y + backoff * 2f;
            }
            else
            {
                origin.y = Mathf.Lerp(
                    bounds.min.y,
                    bounds.max.y,
                    fraction
                );

                origin.x = direction.x > 0f
                    ? bounds.min.x - backoff
                    : bounds.max.x + backoff;

                distance = bounds.size.x + backoff * 2f;
            }

            // センサーが斜面に深く重なっていても、
            // Ray始点が対象Collider内部にならないようにする。
            Vector3 visibilityOrigin = origin;
            Bounds targetBounds = target.bounds;
            float padding = Mathf.Max(0.001f, backoff);

            if (vertical)
            {
                origin.y = direction.y < 0f
                    ? Mathf.Max(origin.y, targetBounds.max.y + padding)
                    : Mathf.Min(origin.y, targetBounds.min.y - padding);

                distance = direction.y < 0f
                    ? origin.y - bounds.min.y + POINT_TOLERANCE
                    : bounds.max.y - origin.y + POINT_TOLERANCE;
            }
            else
            {
                origin.x = direction.x > 0f
                    ? Mathf.Min(origin.x, targetBounds.min.x - padding)
                    : Mathf.Max(origin.x, targetBounds.max.x + padding);

                distance = direction.x > 0f
                    ? bounds.max.x - origin.x + POINT_TOLERANCE
                    : origin.x - bounds.min.x + POINT_TOLERANCE;
            }

            if (!target.Raycast(
                    new Ray(origin, direction),
                    out RaycastHit hit,
                    distance))
            {
                continue;
            }

            // Rayは法線取得用。
            // 担当センサーの範囲外にある面は採用しない。
            if (!ContainsPoint(sensor, hit.point) ||
                Mathf.Abs(hit.normal.z) > 0.5f)
            {
                continue;
            }

            Vector3 normal = new Vector3(
                hit.normal.x,
                hit.normal.y,
                0f
            ).normalized;

            ChainsawSurface surface =
                normal.y >= ResolvedSurfaceNormalThreshold
                    ? ChainsawSurface.Floor
                    : normal.y <= -ResolvedSurfaceNormalThreshold
                        ? ChainsawSurface.Ceiling
                        : ChainsawSurface.Wall;

            if (surface != expectedSurface)
            {
                continue;
            }

            // 初回接触でも、センサーだけが角に届いている候補を天井として採用しない。
            if (surface == ChainsawSurface.Ceiling)
            {
                if (!TryGetCeilingBodyBounds(out Bounds bodyBounds)) continue;
                float threshold = Mathf.Clamp(ResolvedSurfaceNormalThreshold, 0.01f, 1f);
                float maxSlope = Mathf.Sqrt(Mathf.Max(0f, 1f - threshold * threshold)) / threshold;
                float extraHeight = Mathf.Abs(hit.point.y - bodyBounds.max.y) + bodyBounds.extents.x * maxSlope;
                if (!TryGetCeilingCenterFace(target, bodyBounds, bodyBounds.center.x,
                    extraHeight, out RaycastHit centerFace)) continue;
                normal = new Vector3(centerFace.normal.x, centerFace.normal.y, 0f).normalized;
            }

            if (IsBlocked(visibilityOrigin, hit.point, target))
            {
                continue;
            }

            Consider(
                target,
                null,
                surface,
                hit.point,
                normal,
                preferred,
                currentSurface,
                ref contact,
                ref bestScore
            );
        }
    }

    // 中央センサーと重なる壁用Triggerを、指定した面の向きで壁候補へ追加する。
    private bool TryConsiderWallZone(Collider target, Vector3 sensorCenter,
        Collider preferred, ChainsawSurface currentSurface,
        ref SensorChainsawContact contact, ref float bestScore)
    {
        ChainsawContactZone zone = ChainsawContactZone.GetZone(target);
        if (zone == null || !zone.TryGetWallNormal(target, out Vector3 normal)) return false;
        if (normal.x * facing >= -0.1f) return true;
        Vector3 point = target.ClosestPoint(sensorCenter);
        Vector3 origin = new Vector3(ownerRoot.position.x, sensorCenter.y, sensorCenter.z);
        if (!IsBlocked(origin, point, target) &&
            TryGetSafeWallEntryPosition(target, zone, normal, out _))
            Consider(target, null, ChainsawSurface.Wall, point, normal,
                preferred, currentSurface, ref contact, ref bestScore);
        return true;
    }

    // 食い込み開始時と盾の追従時に、直前の姿勢で再確認してから本体を移動する。
    public void ApplyWallEntryPosition(Collider target)
    {
        ChainsawContactZone zone = ChainsawContactZone.GetZone(target);
        if (zone == null || !zone.TryGetWallNormal(target, out Vector3 normal) ||
            !TryGetSafeWallEntryPosition(target, zone, normal, out Vector3 position))
            return;

        ownerBody.position = position;
        Physics.SyncTransforms();
    }

    // 専用マーカーと盾の自動位置合わせの両方で、本体が通れる候補だけを返す。
    private bool TryGetSafeWallEntryPosition(Collider target, ChainsawContactZone zone,
        Vector3 normal, out Vector3 position)
    {
        position = default;
        if (ownerRoot == null || !TryGetCeilingBodyBounds(out Bounds bodyBounds)) return false;

        Vector3 currentPosition = ownerBody.position;
        if (!zone.TryGetEntryPosition(currentPosition, out position))
        {
            // メッシュ原点ではなく、盾とプレイヤー本体の実際のCollider範囲から外側の位置を求める。
            // 移動先が未設定・盾自身・プレイヤー自身でも、盾の中心へ埋まらせない。
            Bounds wallBounds = target.bounds;
            float wallFaceX = normal.x < 0f ? wallBounds.min.x : wallBounds.max.x;
            float bodyFaceX = bodyBounds.center.x - normal.x * bodyBounds.extents.x;
            float clearance = Mathf.Max(WALL_ENTRY_SKIN, ceilingBodyContactOffset);
            position = currentPosition;
            position.x += wallFaceX - bodyFaceX + normal.x * clearance;
        }
        return IsWallEntryPathClear(bodyBounds, position - currentPosition);
    }

    // 盾が横に倒れて目標点が扉の反対側へ飛んでも、途中の地形を越えさせない。
    private bool IsWallEntryPathClear(Bounds body, Vector3 delta)
    {
        int layers = TerrainLayerMask | wallEntryStageLayers;
        if (layers == 0) return false;
        Vector3 half = body.extents;
        // 接地したまま横に動けるよう、上下の接触余白だけを除く。
        half.y = Mathf.Max(POINT_TOLERANCE, half.y - WALL_ENTRY_SKIN);
        Vector3 end = body.center + delta;
        if (delta.y == 0f)
        {
            // 横移動では始点の中心から移動先の全幅までを一度に照会する。
            // 扉に接した状態からの移動でも、開始時の重なりでCastが抜けない。
            float left = Mathf.Min(body.center.x, end.x - half.x);
            float right = Mathf.Max(body.center.x, end.x + half.x);
            end.x = (left + right) * 0.5f;
            half.x = (right - left) * 0.5f;
        }
        else
        {
            // 高さも指定するマーカーでは、斜めの経路と到達位置を別々に調べる。
            if (Physics.BoxCast(body.center, half, delta.normalized, Quaternion.identity,
                delta.magnitude, layers, QueryTriggerInteraction.Ignore))
                return false;
        }
        return !Physics.CheckBox(end, half, Quaternion.identity, layers, QueryTriggerInteraction.Ignore);
    }

    private void CollectWallContact(
        Collider preferred,
        ChainsawSurface currentSurface,
        ref SensorChainsawContact contact,
        ref float bestScore)
    {
        if (frontRayOrigin == null)
        {
            return;
        }

        Vector3 origin = frontRayOrigin.position;
        Vector3 direction = Vector3.right * facing;
        float distance = Mathf.Max(0.01f, contactDetectorParameter.FrontRayDistance);

        Debug.DrawRay(
            origin,
            direction * distance,
            Color.red
        );

        // 手前の地形が坂や床なら、その奥の壁を拾わない。
        RaycastHit nearestHit = default;
        float nearestDistance = float.PositiveInfinity;

        foreach (RaycastHit hit in Physics.RaycastAll(
            origin,
            direction,
            distance,
            contactDetectorParameter.TerrainLayers.value | contactDetectorParameter.EnemyLayers.value,
            QueryTriggerInteraction.Collide))
        {
            if (hit.collider == null || IsOwner(hit.collider))
            {
                continue;
            }

            ChainsawContactZone zone = ChainsawContactZone.GetZone(hit.collider);
            bool isWallZone = zone != null &&
                zone.TryGetWallNormal(hit.collider, out Vector3 zoneOutward) &&
                TryGetSafeWallEntryPosition(hit.collider, zone, zoneOutward, out _);
            if (hit.collider.isTrigger ? !isWallZone :
                (contactDetectorParameter.TerrainLayers.value & (1 << hit.collider.gameObject.layer)) == 0)
                continue;

            if (hit.distance > nearestDistance)
            {
                continue;
            }

            if (hit.distance == nearestDistance &&
                nearestHit.collider != null &&
                hit.collider.GetInstanceID() >=
                nearestHit.collider.GetInstanceID())
            {
                continue;
            }

            nearestHit = hit;
            nearestDistance = hit.distance;
        }

        if (nearestHit.collider == null ||
            Mathf.Abs(nearestHit.normal.z) > 0.5f)
        {
            return;
        }

        Vector3 normal = new Vector3(
            nearestHit.normal.x,
            nearestHit.normal.y,
            0f
        ).normalized;
        ChainsawContactZone wallZone = ChainsawContactZone.GetZone(nearestHit.collider);
        if (wallZone != null && wallZone.TryGetWallNormal(nearestHit.collider, out Vector3 zoneNormal))
            normal = zoneNormal;


        // 床・天井に分類される面は、壁として採用しない。
        if (Mathf.Abs(normal.y) >= ResolvedSurfaceNormalThreshold)
        {
            return;
        }

        // プレイヤー正面に向いた壁だけを採用する。
        if (normal.x * facing >= -0.1f)
        {
            return;
        }

        Consider(
            nearestHit.collider,
            null,
            ChainsawSurface.Wall,
            nearestHit.point,
            normal,
            preferred,
            currentSurface,
            ref contact,
            ref bestScore
        );
    }

    // 本体のRayが届かない場合に、既に食い込んでいる刃先の近くで壁面を探す。
    private void CollectWallTipContact(Vector3 tip, Collider preferred, Vector3 wallNormal,
        float tipInset, ref SensorChainsawContact contact, ref float bestScore)
    {
        float backoff = Mathf.Max(0.01f, contactDetectorParameter.NormalRayBackoff);
        Vector3 direction = Vector3.right * facing;
        // 既に壁へ入った先端から測るため、指定した深さの分だけRayの始点を外へ戻す。
        float startOffset = backoff + GetTerrainTipInsetAlongAxis(wallNormal, -direction, tipInset);
        if (!Physics.Raycast(tip - direction * startOffset, direction, out RaycastHit hit,
                startOffset + backoff, contactDetectorParameter.TerrainLayers, QueryTriggerInteraction.Ignore) ||
            IsOwner(hit.collider) || Mathf.Abs(hit.normal.z) > 0.5f)
            return;
        Vector3 normal = new Vector3(hit.normal.x, hit.normal.y, 0f).normalized;
        if (Mathf.Abs(normal.y) >= ResolvedSurfaceNormalThreshold || normal.x * facing >= -0.1f)
            return;

        Consider(hit.collider, null, ChainsawSurface.Wall, hit.point, normal, preferred,
            ChainsawSurface.Wall, ref contact, ref bestScore);
    }

    // Boxは既存のローカル範囲判定を維持し、それ以外はColliderの実形状から範囲内か調べる。
    private bool ContainsPoint(Collider sensor, Vector3 point)
    {
        if (sensor is BoxCollider box)
        {
            Vector3 local = box.transform.InverseTransformPoint(point) - box.center;
            Vector3 half = box.size * 0.5f;
            return Mathf.Abs(local.x) <= half.x + POINT_TOLERANCE &&
                Mathf.Abs(local.y) <= half.y + POINT_TOLERANCE &&
                Mathf.Abs(local.z) <= half.z + POINT_TOLERANCE;
        }

        return (sensor.ClosestPoint(point) - point).sqrMagnitude <=
            POINT_TOLERANCE * POINT_TOLERANCE;
    }

    private bool IsBlocked(
        Vector3 origin,
        Vector3 point,
        Collider target)
    {
        Vector3 delta = point - origin;
        float distance = delta.magnitude;

        if (distance <= POINT_TOLERANCE)
        {
            return false;
        }

        foreach (RaycastHit hit in Physics.RaycastAll(
            origin,
            delta / distance,
            distance - POINT_TOLERANCE,
            contactDetectorParameter.TerrainLayers,
            QueryTriggerInteraction.Ignore))
        {
            if (hit.collider != target && !IsOwner(hit.collider))
            {
                return true;
            }
        }

        return false;
    }

    // 種別の優先順位を最初に比較し、同じ種別の中だけで盾・継続対象・距離を比較する。
    private void Consider(
        Collider target,
        MonoBehaviour enemy,
        ChainsawSurface surface,
        Vector3 point,
        Vector3 normal,
        Collider preferred,
        ChainsawSurface currentSurface,
        ref SensorChainsawContact contact,
        ref float bestScore)
    {
        if (contact.Collider != null)
        {
            int candidatePriority = GetSurfacePriority(surface);
            int selectedPriority = GetSurfacePriority(contact.Surface);
            if (candidatePriority > selectedPriority)
            {
                return;
            }

            if (candidatePriority < selectedPriority)
            {
                bestScore = float.PositiveInfinity;
            }
        }

        float distance = Vector3.Distance(
            ownerRoot.position,
            point
        );

        float score = distance / (1f + distance);

        // 同じ壁候補の中では、明示した壁用Triggerの優先を維持する。
        // 種別比較を済ませているため、盾が敵や天井より優先されることはない。
        ChainsawContactZone zone = ChainsawContactZone.GetZone(target);
        if (surface == ChainsawSurface.Wall && zone != null &&
            zone.TryGetWallNormal(target, out _))
            score -= 500f;

        if (surface == ChainsawSurface.Enemy)
        {
            score -= target == preferred ? 400f : 300f;
        }
        else if (surface == ChainsawSurface.Wall &&
                 currentSurface != ChainsawSurface.Ceiling)
        {
            score -= 200f;
        }
        else if (surface == currentSurface)
        {
            score -= 100f;
        }

        if (surface != ChainsawSurface.Enemy &&
            target == preferred)
        {
            score -= 0.25f;
        }

        if (score > bestScore)
        {
            return;
        }

        if (score == bestScore &&
            contact.Collider != null &&
            target.GetInstanceID() >= contact.Collider.GetInstanceID())
        {
            return;
        }

        bestScore = score;

        contact = new SensorChainsawContact
        {
            Collider = target,
            Enemy = enemy,
            Surface = surface,
            Point = point,
            Normal = normal
        };
    }

    // 数字が小さい種別ほど優先する。候補との距離や現在の食い込み先には依存しない。
    private static int GetSurfacePriority(ChainsawSurface surface)
    {
        switch (surface)
        {
            case ChainsawSurface.Enemy: return 0;
            case ChainsawSurface.Ceiling: return 1;
            case ChainsawSurface.Wall: return 2;
            case ChainsawSurface.Floor: return 3;
            default: return 4;
        }
    }

    private bool IsOwner(Collider target)
    {
        return
            target.transform == ownerRoot ||
            target.transform.IsChildOf(ownerRoot);
    }

    private void OnDrawGizmosSelected()
    {
        DrawSensor(upperSensor, Color.cyan);
        DrawSensor(middleSensor, Color.yellow);
        DrawSensor(lowerSensor, Color.green);

        if (frontRayOrigin != null)
        {
            Color previousColor = Gizmos.color;
            Gizmos.color = Color.red;

            Vector3 direction =
                Vector3.right *
                (Application.isPlaying ? facing : 1f);

            Gizmos.DrawLine(
                frontRayOrigin.position,
                frontRayOrigin.position +
                direction * Mathf.Max(0.01f, contactDetectorParameter.FrontRayDistance)
            );

            Gizmos.color = previousColor;
        }
    }

    // Boxは従来の向き付き枠、それ以外はワールド範囲の枠を描く。実形状はColliderのギズモで確認する。
    private static void DrawSensor(Collider sensor, Color color)
    {
        if (sensor == null) return;
        Matrix4x4 previousMatrix = Gizmos.matrix;
        Color previousColor = Gizmos.color;
        Gizmos.color = color;
        if (sensor is BoxCollider box)
        {
            Gizmos.matrix = box.transform.localToWorldMatrix;
            Gizmos.DrawWireCube(box.center, box.size);
        }
        else
        {
            Gizmos.matrix = Matrix4x4.identity;
            Gizmos.DrawWireCube(sensor.bounds.center, sensor.bounds.size);
        }
        Gizmos.matrix = previousMatrix;
        Gizmos.color = previousColor;
    }
}
