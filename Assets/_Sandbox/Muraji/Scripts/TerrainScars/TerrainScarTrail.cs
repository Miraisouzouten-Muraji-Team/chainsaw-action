using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using System.Runtime.InteropServices;
using System.Collections.Generic;

namespace Muraji.TerrainScars
{
    // 食い込みの状態を読み取るだけの描画コンポーネント。物理やアニメーションには書き込まない。
    [DisallowMultipleComponent, RequireComponent(typeof(SensorChainsawDigging))]
    public sealed class TerrainScarTrail : MonoBehaviour
    {
        [SerializeField, Tooltip("削り跡の設定アセットです。")] private TerrainScarSettings settings;
        [SerializeField, Tooltip("火花の放出位置と同じ Tip を指定します。")] private Transform tip;
        [SerializeField, Tooltip("プレイヤーのアクセル管理コンポーネントを指定します。")] private ChainsawAccelerator accelerator;

        private const float MIN_STEP = 0.02f;
        private const float MIN_NORMAL_DOT = 0.5f;
        // 実際に食い込んでいる面との法線のずれを制限し、角の別面を拾わない。
        private const float CONTACT_NORMAL_DOT = 0.7f;
        private const float SURFACE_SKIN = 0.015f;
        private const float SUPPORT_TRACE_STEP = 0.10f;
        private const float MIN_MOTION = 0.0001f;
        // 地形の継ぎ目でRayが頂点を外す誤差だけを吸収する。実際の段差や穴を埋めない。
        private const float SLOPE_SEAM_SKIN = 0.007f;
        private const float SLOPE_SEAM_SIDE = 0.002f;
        private const float SAME_SLOPE_DOT = 0.999f;
        // 描画1～数フレームの欠測だけを保留する。解除やワープには適用しない。
        private const float SLOPE_RECOVERY_SECONDS = 0.15f;
        private const float SLOPE_RECOVERY_MAX_DISTANCE = 4f;
        private const string SHADER_PATH = "TerrainScar";
        private SensorChainsawDigging digging;
        private Rigidbody body;
        private SensorPlayerController playerController;
        private readonly List<Sample> slopePath = new List<Sample>(128);
        private readonly List<Sample> slopeDrawPath = new List<Sample>(128);
        // 同じ食い込み中に通過した角の手前の実接触点。姿勢が追いつくまでの近距離だけ利用する。
        private bool hasSlopeReference;
        private Sample slopeReference;
        private GameObject view;
        private Material material;
        private Mesh mesh;
        private Vertex[] buffer;
        private int cursor, pending;
        private Bounds currentBounds, previousBounds;
        private bool hasPreviousBounds;
        private uint entry;
        private Vector3 lastRoot, lastTip, lastAxis, lastBodyCenter;
        private SensorChainsawContact lastSupport;
        private float lastInset;
        private bool tracking, connected;
        private bool slopeRecoveryPending;
        private Sample anchor, lastSample;
        private float distance, lastTime, lastRatio, expiresAt;
        private bool lastBonus;

        private struct Sample
        {
            public Vector3 point, normal;
            public Collider surface;
            // 描画Zの異なるColliderがつながる場所では、同じ帯で跨がずここから描画を分ける。
            public bool depthBreakBefore;
        }

        // 各区間の4頂点に生成時刻・アクセル比・ボーナスと計算済みの見た目を固定する。
        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex
        {
            public Vector3 position;
            public Vector4 path;    // 道のり、内向きの距離、アクセル比、ボーナス
            public Vector4 shape;   // 幅、深さ、焦げ、発光
            public Vector4 cracks;  // 長さ、密度、生成時刻、冷却秒数
            public Vector2 life;    // 残留秒数、消失秒数
        }

        // 子階層の参照を一度だけ解決し、専用の描画先を作る。
        private void Awake()
        {
            digging = GetComponent<SensorChainsawDigging>();
            body = GetComponent<Rigidbody>();
            playerController = GetComponent<SensorPlayerController>();
            if (!accelerator) accelerator = GetComponentInChildren<ChainsawAccelerator>(true);
            if (!tip)
            {
                foreach (var child in GetComponentsInChildren<Transform>(true))
                {
                    if (child.name != "Tip") continue;
                    if (tip) { tip = null; break; }
                    tip = child;
                }
            }

            var shader = Resources.Load<Shader>(SHADER_PATH);
            if (!settings || !tip || !accelerator || !shader || !shader.isSupported)
            {
                Debug.LogError("削り跡を開始できません。設定、Tip、アクセル、専用シェーダーを確認してください。", this);
                enabled = false;
                return;
            }

            material = new Material(shader) { name = "Terrain scars (runtime)" };
            mesh = new Mesh { name = "Terrain scars (ring)" };
            mesh.MarkDynamic();
            Allocate(Mathf.Clamp(settings.capacity, 16, 16000));
            view = new GameObject("Terrain scars (runtime)") { layer = gameObject.layer };
            SceneManager.MoveGameObjectToScene(view, gameObject.scene);
            view.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = view.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            ApplyStyle();
            view.SetActive(false);
        }

        // 全区間の頂点領域と三角形を初期化し、未使用部分は面積ゼロにする。
        private void Allocate(int capacity)
        {
            buffer = new Vertex[capacity * 4];
            mesh.SetVertexBufferParams(buffer.Length,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 4),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord2, VertexAttributeFormat.Float32, 4),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord3, VertexAttributeFormat.Float32, 2));
            mesh.SetVertexBufferData(buffer, 0, 0, buffer.Length);
            int[] indices = new int[capacity * 6];
            for (int i = 0; i < capacity; i++)
            {
                int j = 6 * i, v = 4 * i;
                indices[j] = v;
                indices[j + 1] = v + 1;
                indices[j + 2] = v + 2;
                indices[j + 3] = v + 2;
                indices[j + 4] = v + 1;
                indices[j + 5] = v + 3;
            }
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, false);
            mesh.bounds = new Bounds(transform.position, Vector3.one);
        }

        // 共有の色と画素サイズを反映する。各区間の発光量などは頂点に保持する。
        private void ApplyStyle()
        {
            material.SetColor("_Groove", settings.grooveColor);
            material.SetColor("_Burn", settings.burnColor);
            material.SetColor("_Glow", settings.glowColor);
            material.SetColor("_Bonus", settings.bonusColor);
            material.SetFloat("_Pixel", Mathf.Max(0.005f, settings.pixelSize));
        }

        // アニメーション評価後のTipと、食い込み処理が確定した地形を使って切削経路を更新する。
        private void LateUpdate()
        {
            bool visible = settings && settings.showScars;
            if (view.activeSelf && (!visible || Time.time >= expiresAt)) view.SetActive(false);
            else if (!view.activeSelf && visible && Time.time < expiresAt) view.SetActive(true);
            if (!visible || !digging || !tip || !tip.gameObject.activeInHierarchy || !accelerator)
            {
                ResetPath();
                return;
            }

            // ヒットストップ中は経路を伸ばさない。同じ床・天井食い込みなら有効な始点を維持する。
            if (Time.deltaTime <= 0f)
            {
                if (!CanKeepSlopeRecovery(transform.position, tip.position, Time.time) ||
                    Vector2.Distance(transform.position, lastRoot) > Mathf.Max(settings.pixelSize, SURFACE_SKIN))
                    ResetPath();
                return;
            }

            Vector3 root = transform.position;
            Vector3 end = tip.position;
            float now = Time.time;

            // SensorChainsawDiggingの現在の支持面を取得する。未取得の値は使わない。
            SensorChainsawContact support = default;
            float tipInset = 0f;
            if (!digging.TryGetTerrainScarSupport(out support, out tipInset))
            {
                KeepSlopeRecoveryOrReset(root, end, now);
                return;
            }

            Vector3 axis = PlanarNormal(support.Normal);
            if (axis.sqrMagnitude < 0.01f)
            {
                KeepSlopeRecoveryOrReset(root, end, now);
                return;
            }

            // Rigidbody補間の表示位置と、アニメーション評価後のTipの座標を揃える。
            Vector3 bodyCenter = body != null
                ? body.worldCenterOfMass + (root - body.position) : root;
            float ratio = accelerator.SpeedRatio;
            bool bonus = digging.HasBonus;

            // Tipの実接触を優先する。斜面の角では、現在の支持面からたどれる実面だけ補助する。
            if (!Probe(end, axis, bodyCenter, support, tipInset, out Sample current) &&
                !TryProbeSlopeTransition(end, bodyCenter, support, tipInset, out current))
            {
                // 欠測の瞬間には描画せず、次の実接触が取れるまで短時間だけ前の始点を残す。
                KeepSlopeRecoveryOrReset(root, end, now);
                return;
            }

            Vector3 motion = root - lastRoot;
            float travel = Vector2.Distance(lastTip, end);
            float step = Mathf.Max(MIN_STEP, settings.spacing);
            float teleport = Mathf.Max(1f, settings.teleportDistance);
            bool followsSlope = IsHeightSurface(support.Surface);
            bool restart = !tracking || entry != digging.TerrainDiggingEntryVersion ||
                lastSupport.Surface != support.Surface ||
                (!followsSlope && Vector3.Dot(axis, lastAxis) < MIN_NORMAL_DOT) ||
                travel > teleport || motion.sqrMagnitude > teleport * teleport ||
                (slopeRecoveryPending && !CanKeepSlopeRecovery(root, end, now));

            // 本体は動いていないのに刃先だけが別の位置へ飛ぶ、または接触面が大きく飛ぶ場合は、
            // アニメーションの切替や壁上端での位置合わせとみなし、移動経路を作らない。
            if (!restart && !IsContinuousMotion(root, end, current, axis, step))
            {
                // 斜面の姿勢補正による僅かなTipのずれは、本体が実際に移動し、
                // 現在の接触点がその移動量に近い場合だけ許容する。描画前には実面を再検証する。
                if (!followsSlope || !CanRecoverSlopeMotion(root, end, current, axis, step, now))
                    restart = true;
            }

            Vector3 averageAxis = (lastAxis + axis).normalized;
            Vector3 tangent = new Vector3(averageAxis.y, -averageAxis.x, 0f);
            float tangentMotion = followsSlope ? Mathf.Abs(motion.x) : Mathf.Abs(Vector3.Dot(motion, tangent));
            if (restart)
            {
                entry = digging.TerrainDiggingEntryVersion;
                tracking = true;
                slopeRecoveryPending = false;
                hasSlopeReference = false;
                StartPath(current);
            }
            else if (tangentMotion < MIN_MOTION)
            {
                // その場での姿勢変更や法線方向だけの押し戻しは、切削による移動ではない。
                if (followsSlope)
                {
                    // Rigidbodyの更新間隔より描画が速い場合など、小さな揺れだけで未描画の始点を捨てない。
                    // 本当に刃先の位置が大きく変わったときだけ新しい始点にする。
                    float hold = Mathf.Max(step, Mathf.Max(0f, settings.tolerance));
                    if (!connected || Vector2.Distance(anchor.point, current.point) > hold ||
                        !AreSlopeSamplesConnected(anchor, current))
                        StartPath(current);
                }
                else if (!connected || Vector2.Distance(lastSample.point, current.point) > MIN_MOTION ||
                    travel > MIN_MOTION)
                    StartPath(current);
            }
            else if (followsSlope)
            {
                // 床・天井では角の前後を直線で結ばず、実際の高さを順番にたどって帯を作る。
                if (!connected || !TryAppendSlopePath(current, support.Surface, now, ratio, bonus, step))
                {
                    // 全経路の実面確認に失敗した場合は何も描かない。一時的な継ぎ目の検出漏れなら次回再試行する。
                    if (CanKeepSlopeRecovery(root, end, now))
                    {
                        slopeRecoveryPending = true;
                        return;
                    }
                    StartPath(current);
                }
                if (pending > 0) Upload();
            }
            else
            {
                // 壁では従来どおり、前フレームの接触が確認済みの場合だけ、その間を補間する。
                // 接触が途切れた箇所を、古いTipへの再Raycastで埋め直さない。
                float surfaceTravel = Vector2.Distance(lastSample.point, current.point);
                int count = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(travel, surfaceTravel) / step));
                for (int i = 1; i <= count; i++)
                {
                    float t = (float)i / count;
                    Sample next = current;
                    if (i != count)
                    {
                        Vector3 normal = PlanarNormal(Vector3.Lerp(lastAxis, axis, t));
                        Vector3 sampleTip = Vector3.Lerp(lastTip, end, t);
                        Vector3 sampleBody = Vector3.Lerp(lastBodyCenter, bodyCenter, t);
                        // 地形の継ぎ目では、確認済みの前後の接触先のどちらかにつながる面だけを使う。
                        SensorChainsawContact reference = t < 0.5f ? lastSupport : support;
                        float inset = t < 0.5f ? lastInset : tipInset;
                        if (!Probe(sampleTip, normal, sampleBody, reference, inset, out next) &&
                            !Probe(sampleTip, normal, sampleBody, t < 0.5f ? support : lastSupport,
                                t < 0.5f ? tipInset : lastInset, out next))
                        {
                            connected = false;
                            continue;
                        }
                    }

                    if (connected)
                    {
                        float length = Vector2.Distance(anchor.point, next.point);
                        // 極小区間は次へ持ち越すが、面の切替や不連続な区間は絶対につなげない。
                        if (length < step * 0.5f && i == count && bonus == lastBonus &&
                            anchor.surface == next.surface && length > MIN_MOTION)
                        {
                            if (Supported(anchor, next, length)) continue;
                            StartPath(next);
                            continue;
                        }

                        if (length > MIN_MOTION && length <= step * 2.5f && Supported(anchor, next, length))
                        {
                            Append(anchor, next, length, Mathf.Lerp(lastTime, now, t),
                                Mathf.Lerp(lastRatio, ratio, t), i == count ? bonus : lastBonus);
                        }
                        else if (length > MIN_MOTION)
                        {
                            // 空隙・別の高さ・別方向の面へ飛んだ場合は、この点から新しい跡を開始する。
                            StartPath(next);
                            continue;
                        }
                    }
                    else
                    {
                        StartPath(next);
                        continue;
                    }
                    anchor = next;
                    connected = true;
                }
                if (pending > 0) Upload();
            }

            slopeRecoveryPending = false;
            lastTip = end;
            lastRoot = root;
            lastAxis = axis;
            lastBodyCenter = bodyCenter;
            lastSupport = support;
            lastInset = tipInset;
            lastSample = current;
            lastTime = now;
            lastRatio = ratio;
            lastBonus = bonus;
        }

        // 食い込みを解除・再接続していない、同じ床または天井の経路だけを保留できる。
        private bool IsSameSlopeDigging()
        {
            return tracking && connected && digging != null &&
                digging.IsMovementDigging && digging.IsParticleFrameActive &&
                !digging.IsWaitingForTerrainReattach &&
                entry == digging.TerrainDiggingEntryVersion &&
                lastSupport.Surface == digging.Surface && IsHeightSurface(digging.Surface) &&
                IsTerrain(anchor.surface);
        }

        // 欠測の保留は最後に確認できた時刻から最大0.15秒・最大4ワールド単位とし、
        // 全フレームで延長し続けない。ワープの設定値を超える場合も保留しない。
        private bool CanKeepSlopeRecovery(Vector3 root, Vector3 end, float now)
        {
            if (!IsSameSlopeDigging() || now - lastTime > SLOPE_RECOVERY_SECONDS) return false;
            float limit = Mathf.Min(SLOPE_RECOVERY_MAX_DISTANCE, Mathf.Max(1f, settings.teleportDistance));
            return (root - lastRoot).sqrMagnitude <= limit * limit &&
                (end - lastTip).sqrMagnitude <= limit * limit;
        }

        // 読み取り失敗中は以前の接触点を使って新たな描画をしない。
        // 次の正常なフレームで実地形がつながる場合だけ、その区間を復元する。
        private void KeepSlopeRecoveryOrReset(Vector3 root, Vector3 end, float now)
        {
            if (CanKeepSlopeRecovery(root, end, now))
            {
                slopeRecoveryPending = true;
                return;
            }
            ResetPath();
        }

        // 刃先のアニメーション補正だけではなく、本体の横移動と実際の接触点の差を確認する。
        // 急な飛び・逆方向の移動・食い込み解除は従来同様に接続しない。
        private bool CanRecoverSlopeMotion(Vector3 root, Vector3 end, Sample current, Vector3 axis,
            float step, float now)
        {
            if (!CanKeepSlopeRecovery(root, end, now) || !IsTerrain(current.surface)) return false;
            float moveX = root.x - lastRoot.x;
            float contactX = current.point.x - lastSample.point.x;
            if (Mathf.Abs(moveX) <= MIN_MOTION ||
                (Mathf.Abs(contactX) > MIN_MOTION && moveX * contactX < 0f)) return false;

            float reach = Mathf.Max(Vector2.Distance(root, end), Vector2.Distance(lastRoot, lastTip));
            float turn = Mathf.Max(Vector2.Distance(axis, lastAxis),
                Vector2.Distance(lastSample.normal, current.normal));
            if (hasSlopeReference && Vector2.Distance(slopeReference.point, current.point) <= reach + step)
                turn = Mathf.Max(turn, Vector2.Distance(slopeReference.normal, current.normal));

            float margin = Mathf.Max(step, Mathf.Max(0f, settings.tolerance));
            // 同じ坂の位置合わせ時は最大0.35の相対ずれを許す。角度変化は武器の長さに応じた従来の範囲。
            float allowance = margin + Mathf.Min(0.35f, reach * 0.25f) + reach * turn;
            return Mathf.Abs(contactX - moveX) <= allowance &&
                Mathf.Abs(end.x - lastTip.x - moveX) <= allowance &&
                Vector2.Distance(lastSample.point, current.point) <=
                    Mathf.Min(SLOPE_RECOVERY_MAX_DISTANCE, Mathf.Max(1f, settings.teleportDistance));
        }

        // 切削経路の前回状態だけを捨てる。既に描いた跡の寿命には触れない。
        private void ResetPath()
        {
            tracking = false;
            connected = false;
            slopeRecoveryPending = false;
            anchor = default;
            lastSample = default;
            lastSupport = default;
            hasSlopeReference = false;
            slopeReference = default;
            slopePath.Clear();
            slopeDrawPath.Clear();
            distance = 0f;
        }

        // 有効な接触点を新しい始点として保存する。この時点ではメッシュを生成しない。
        private void StartPath(Sample sample)
        {
            anchor = sample;
            connected = true;
            slopeRecoveryPending = false;
            hasSlopeReference = false;
            distance = 0f;
        }

        // Tipの相対移動と接触位置の変化が本体の移動に見合っているかを確認する。
        // 通常の斜面に沿う姿勢変化だけは、法線の変化量と武器の長さに応じて許容する。
        private bool IsContinuousMotion(Vector3 root, Vector3 end, Sample current, Vector3 axis, float step)
        {
            Vector2 rootDelta = root - lastRoot;
            Vector2 tipDelta = end - lastTip;
            float turn = Vector2.Distance(axis, lastAxis);
            float bladeReach = Mathf.Max(Vector2.Distance(root, end), Vector2.Distance(lastRoot, lastTip));
            if (IsHeightSurface(lastSupport.Surface))
            {
                // 本体側の支持法線が先に切り替わっても、実際の切削面の角度変化は別に評価する。
                turn = Mathf.Max(turn, Vector2.Distance(lastSample.normal, current.normal));
                if (hasSlopeReference && Vector2.Distance(slopeReference.point, current.point) <= bladeReach + step)
                    turn = Mathf.Max(turn, Vector2.Distance(slopeReference.normal, current.normal));
            }
            float margin = Mathf.Max(step, Mathf.Max(SURFACE_SKIN, settings.tolerance));
            float allowance = margin + bladeReach * turn;
            if ((tipDelta - rootDelta).magnitude > allowance) return false;
            float contactTravel = Vector2.Distance(lastSample.point, current.point);
            return contactTravel <= Mathf.Max(rootDelta.magnitude, tipDelta.magnitude) + allowance;
        }

        // XY面で使用する法線を作る。奥行きだけに向いた面は切削面として採用しない。
        private static Vector3 PlanarNormal(Vector3 normal)
        {
            normal.z = 0f;
            return normal.normalized;
        }

        // 実在し、有効な地形Colliderだけを確認する。
        private bool IsTerrain(Collider surface)
        {
            return surface != null && surface.enabled && surface.gameObject.activeInHierarchy &&
                !surface.isTrigger && (digging.TerrainLayerMask & (1 << surface.gameObject.layer)) != 0;
        }

        // 本体の外側からTipへ向けて照会する。Rayの始点を固定の深さにしない。
        // 実際の食い込み先と同じ面、またはそこから途切れずにつながる面以外には跡を作らない。
        private bool Probe(Vector3 position, Vector3 axis, Vector3 bodyCenter,
            SensorChainsawContact support, float tipInset, out Sample sample)
        {
            sample = default;
            if (!IsTerrain(support.Collider) || axis.sqrMagnitude < 0.01f) return false;

            float tolerance = Mathf.Max(0f, settings.tolerance);
            float maxDepth = Mathf.Max(0.01f, settings.probeDepth);
            if (support.Surface == ChainsawSurface.Wall || support.Surface == ChainsawSurface.Ceiling)
                maxDepth = Mathf.Min(maxDepth, tipInset + tolerance + SURFACE_SKIN);

            // 実際の接触面と本体より外側から、先端の手前までを確認する。
            bodyCenter.z = position.z;
            float outside = Mathf.Max(Vector3.Dot(bodyCenter - position, axis),
                Vector3.Dot(support.Point - position, axis));
            float back = Mathf.Max(SURFACE_SKIN, outside + SURFACE_SKIN);
            if (!Physics.Raycast(position + axis * back, -axis, out RaycastHit hit,
                back + tolerance, digging.TerrainLayerMask, QueryTriggerInteraction.Ignore) ||
                !IsTerrain(hit.collider) || Mathf.Abs(hit.normal.z) > 0.5f)
                return false;

            Vector3 face = PlanarNormal(hit.normal);
            Vector3 supportNormal = PlanarNormal(support.Normal);
            if (Vector3.Dot(face, axis) < CONTACT_NORMAL_DOT ||
                Vector3.Dot(face, supportNormal) < CONTACT_NORMAL_DOT) return false;

            // 実際の面への法線方向の距離を測る。食い込み量以上のめり込みや、空中のTipは不採用。
            float penetration = Vector3.Dot(hit.point - position, face);
            if (penetration < -tolerance || penetration > maxDepth + SURFACE_SKIN) return false;

            // 本体から見て最初に出会う面でなければ、地形の内部や反対側の面を拾った可能性がある。
            if (!IsExposedToBody(bodyCenter, hit, face)) return false;

            // 同じMeshColliderでも離れた地形が含まれる場合があるため、
            // 現在の支持点から離れた面は、同一Colliderでも表面の連続性を確認する。
            float planeGap = Mathf.Abs(Vector3.Dot(hit.point - support.Point, supportNormal));
            float supportSpan = Vector2.Distance(hit.point, support.Point);
            if ((hit.collider != support.Collider || planeGap > SURFACE_SKIN * 2f ||
                    supportSpan > SUPPORT_TRACE_STEP) &&
                !MeetsSupportSurface(support, hit.point, face) &&
                !MeetsSlopedSupport(support, hit.point, face, hit.collider)) return false;

            sample = new Sample { point = hit.point, normal = face, surface = hit.collider };
            return true;
        }

        // 実際の本体側から物理Rayを通し、最初の接触点が採用した切削面と一致するかを確かめる。
        private bool IsExposedToBody(Vector3 bodyCenter, RaycastHit candidate, Vector3 face)
        {
            Vector3 delta = candidate.point - bodyCenter;
            float length = delta.magnitude;
            if (length <= MIN_MOTION || Vector3.Dot(-delta, face) <= 0f) return false;
            if (!Physics.Raycast(bodyCenter, delta / length, out RaycastHit first,
                length + SURFACE_SKIN * 2f, digging.TerrainLayerMask, QueryTriggerInteraction.Ignore))
                return false;

            if (Mathf.Abs(first.normal.z) > 0.5f ||
                Vector3.Dot(PlanarNormal(first.normal), face) < CONTACT_NORMAL_DOT)
                return false;

            // 分割されたColliderが全く同じ表面を共有する継ぎ目だけは許容する。
            float tolerance = first.collider == candidate.collider ? SURFACE_SKIN * 2f : SURFACE_SKIN;
            return (first.point - candidate.point).sqrMagnitude <= tolerance * tolerance;
        }

        // Colliderの同一性だけに頼らず、現在の支持点から同じ向きの実面が続く場合だけ投影する。
        private bool MeetsSupportSurface(SensorChainsawContact support, Vector3 point, Vector3 face)
        {
            Vector3 start = support.Point;
            start.z = point.z;
            Vector3 normal = (PlanarNormal(support.Normal) + face).normalized;
            float span = Vector2.Distance(start, point);
            if (span > Mathf.Max(1f, settings.teleportDistance)) return false;
            float margin = Mathf.Max(SURFACE_SKIN, Mathf.Min(settings.pixelSize, 0.04f));
            int checks = Mathf.Max(1, Mathf.CeilToInt(span / SUPPORT_TRACE_STEP));
            for (int i = 0; i < checks; i++)
            {
                Vector3 p = Vector3.Lerp(start, point, (float)i / checks);
                if (!Physics.Raycast(p + normal * margin, -normal, out RaycastHit hit, margin * 2f,
                    digging.TerrainLayerMask, QueryTriggerInteraction.Ignore) ||
                    Mathf.Abs(hit.normal.z) > 0.5f ||
                    Vector3.Dot(PlanarNormal(hit.normal), normal) < CONTACT_NORMAL_DOT ||
                    (hit.point - p).sqrMagnitude > margin * margin)
                    return false;
                // 同じ位置に複数の面がある継ぎ目では、支持Collider自体にも同じ表面があるか確認する。
                if (i == 0 && hit.collider != support.Collider &&
                    (!support.Collider.Raycast(new Ray(p + normal * margin, -normal),
                        out RaycastHit original, margin * 2f) ||
                        (original.point - p).sqrMagnitude > margin * margin ||
                        Vector3.Dot(PlanarNormal(original.normal), normal) < CONTACT_NORMAL_DOT))
                    return false;
            }
            return true;
        }

        // 区間内部を画素間隔で確認し、段差・空隙・別の面・描画深度の飛びをまたぐ帯を作らない。
        private bool Supported(Sample a, Sample b, float length)
        {
            if (!IsTerrain(a.surface) || !IsTerrain(b.surface) ||
                Vector3.Dot(a.normal, b.normal) < CONTACT_NORMAL_DOT) return false;
            Vector3 normal = (a.normal + b.normal).normalized;
            if (Mathf.Abs(Vector3.Dot(b.point - a.point, normal)) > length * 0.55f) return false;

            float pixel = Mathf.Max(0.005f, settings.pixelSize);
            float margin = Mathf.Max(SURFACE_SKIN, Mathf.Min(pixel, 0.04f));
            if (Mathf.Abs(a.point.z - b.point.z) > margin * 2f ||
                Mathf.Abs(GetSurfaceDrawDepth(a.surface) - GetSurfaceDrawDepth(b.surface)) > margin * 2f)
                return false;

            int checks = Mathf.Max(2, Mathf.CeilToInt(length / Mathf.Min(pixel, 0.05f)));
            for (int i = 1; i < checks; i++)
            {
                Vector3 p = Vector3.Lerp(a.point, b.point, (float)i / checks);
                if (!Physics.Raycast(p + normal * margin, -normal, out RaycastHit hit, 2f * margin,
                    digging.TerrainLayerMask, QueryTriggerInteraction.Ignore) ||
                    (hit.collider != a.surface && hit.collider != b.surface) ||
                    Mathf.Abs(hit.normal.z) > 0.5f ||
                    Vector3.Dot(PlanarNormal(hit.normal), normal) < CONTACT_NORMAL_DOT ||
                    (hit.point - p).sqrMagnitude > margin * margin)
                    return false;
            }
            return true;
        }


        // 床と天井だけを高さ方向でたどる。壁食い込みでは前回の厳密な検証を維持する。
        private static bool IsHeightSurface(ChainsawSurface surface)
        {
            return surface == ChainsawSurface.Floor || surface == ChainsawSurface.Ceiling;
        }

        // 移動側と同じ斜面の角度制限を使用する。床面は上向き、天井面は下向きだけを許可する。
        private float SlopeThreshold => playerController != null
            ? Mathf.Clamp(playerController.GroundNormalThreshold, 0.1f, 1f) : CONTACT_NORMAL_DOT;

        // 検証間隔はピクセル幅以下（最大5cm）にし、斜面の途中を飛び越えない。
        private float SlopeTraceStep => Mathf.Clamp(settings.pixelSize, 0.005f, 0.05f);

        // 画素より小さいColliderの継ぎ目の高さ誤差と横幅だけを対象とする。
        private float SlopeSeamSkin => Mathf.Clamp(settings.pixelSize * 0.5f, SLOPE_SEAM_SKIN, 0.02f);
        private float SlopeSeamSide => Mathf.Clamp(settings.pixelSize * 0.4f, SLOPE_SEAM_SIDE, 0.01f);

        // 指定位置の一番外側にある床・天井の実面を取得する。裏面・壁・Triggerを選ばない。
        private bool ReadSlopeFace(Vector3 origin, float sign, float range, out Sample sample)
        {
            sample = default;
            if (!Physics.Raycast(origin, Vector3.down * sign, out RaycastHit hit, range,
                digging.TerrainLayerMask, QueryTriggerInteraction.Ignore) ||
                !IsTerrain(hit.collider) || Mathf.Abs(hit.normal.z) > 0.5f)
                return false;
            Vector3 normal = PlanarNormal(hit.normal);
            if (normal.y * sign + MIN_MOTION < SlopeThreshold) return false;
            sample = new Sample { point = hit.point, normal = normal, surface = hit.collider };
            return true;
        }

        // 実際の支持点に重なる面を始点とする。遠くの別のColliderを始点にしない。
        private bool TryReadSlopeStart(SensorChainsawContact support, float z, out Sample sample)
        {
            sample = default;
            if (!IsHeightSurface(support.Surface) || !IsTerrain(support.Collider)) return false;
            float sign = support.Surface == ChainsawSurface.Floor ? 1f : -1f;
            Vector3 normal = PlanarNormal(support.Normal);
            if (normal.y * sign + MIN_MOTION < SlopeThreshold) return false;

            Vector3 expected = support.Point;
            expected.z = z;
            float skin = SURFACE_SKIN * 2f / SlopeThreshold;
            Vector3 origin = expected + Vector3.up * (sign * skin);
            if (!ReadSlopeFace(origin, sign, skin * 2f, out sample) ||
                Vector3.Dot(sample.normal, normal) < CONTACT_NORMAL_DOT ||
                Mathf.Abs(sample.point.y - expected.y) > skin)
            {
                // 支持点自体がちょうど角に重なるフレームも、両側の実面と元のColliderを確認する。
                float side = SlopeSeamSide;
                float extra = side / SlopeThreshold;
                Vector3 sideOrigin = origin + Vector3.up * (sign * extra);
                float range = (skin + extra) * 2f;
                if (!ReadSlopeFace(sideOrigin - Vector3.right * side, sign, range, out Sample left) ||
                    !ReadSlopeFace(sideOrigin + Vector3.right * side, sign, range, out Sample right) ||
                    !AreSlopeSamplesConnected(left, right)) return false;
                if (left.surface == support.Collider && Vector3.Dot(left.normal, normal) >= CONTACT_NORMAL_DOT)
                    sample = left;
                else if (right.surface == support.Collider && Vector3.Dot(right.normal, normal) >= CONTACT_NORMAL_DOT)
                    sample = right;
                else return false;
                return Mathf.Abs(sample.point.y - expected.y) <= skin + extra;
            }

            if (sample.surface == support.Collider) return true;
            // 別Colliderが共有する継ぎ目は、元の支持Colliderにも同じ表面が実在するときだけ許す。
            return support.Collider.Raycast(new Ray(origin, Vector3.down * sign),
                out RaycastHit original, skin * 2f) &&
                Vector3.Distance(original.point, sample.point) <= SURFACE_SKIN &&
                Vector3.Dot(PlanarNormal(original.normal), sample.normal) >= CONTACT_NORMAL_DOT;
        }

        // 傾きが変わる区間では、両端の接線から予測される高さの間に収まるかを検査する。
        // 平坦面同士の段差・接続していない斜面・物理的な奥行きの飛びはここで切る。
        // 描画用Zは物理的な接続とは別のため、後で実面ごとに分割する。
        private bool AreSlopeSamplesConnected(Sample a, Sample b)
        {
            if (!IsTerrain(a.surface) || !IsTerrain(b.surface) ||
                Mathf.Abs(a.normal.y) + MIN_MOTION < SlopeThreshold ||
                Mathf.Abs(b.normal.y) + MIN_MOTION < SlopeThreshold ||
                a.normal.y * b.normal.y <= 0f) return false;

            float dx = b.point.x - a.point.x;
            float rise = b.point.y - a.point.y;
            float riseA = -a.normal.x / a.normal.y * dx;
            float riseB = -b.normal.x / b.normal.y * dx;
            if (rise < Mathf.Min(riseA, riseB) - SlopeSeamSkin ||
                rise > Mathf.Max(riseA, riseB) + SlopeSeamSkin) return false;

            float depthMargin = Mathf.Max(SURFACE_SKIN, Mathf.Min(settings.pixelSize, 0.04f)) * 2f;
            return Mathf.Abs(a.point.z - b.point.z) <= depthMargin;
        }

        // 直前の実面の高さを基準に、移動可能な斜面の高さの範囲だけを検索する。
        private bool ReadSlopeStep(Sample previous, float x, float z, float sign, out Sample next)
        {
            float threshold = SlopeThreshold;
            float maxSlope = Mathf.Sqrt(Mathf.Max(0f, 1f - threshold * threshold)) / threshold;
            float height = Mathf.Abs(x - previous.point.x) * maxSlope + SlopeSeamSkin;
            Vector3 origin = new Vector3(x, previous.point.y + sign * height, z);
            return ReadSlopeFace(origin, sign, height * 2f, out next) &&
                AreSlopeSamplesConnected(previous, next);
        }

        // 頂点または画素未満の継ぎ目でRayが外れた場合にだけ、両側の実面を確認する。
        // 最大2cm幅の探索で両側が連続しなければ、その先を描画しない。
        private bool TryReadSlopeStep(Sample previous, float x, float z, float sign, out Sample next)
        {
            if (ReadSlopeStep(previous, x, z, sign, out next)) return true;
            if (TryReadSlopeSeam(previous, x, z, sign, SLOPE_SEAM_SIDE, out next)) return true;
            float side = SlopeSeamSide;
            return side > SLOPE_SEAM_SIDE &&
                TryReadSlopeSeam(previous, x, z, sign, side, out next);
        }

        // 片側だけのヒットや離れた地形を許さない。高さと描画深度の検証も維持する。
        private bool TryReadSlopeSeam(Sample previous, float x, float z, float sign, float side, out Sample next)
        {
            next = default;
            float direction = x >= previous.point.x ? 1f : -1f;
            if (!ReadSlopeStep(previous, x - direction * side, z, sign, out Sample before) ||
                !ReadSlopeStep(before, x + direction * side, z, sign, out Sample after) ||
                !AreSlopeSamplesConnected(previous, after))
                return false;
            next = after;
            return true;
        }

        // 直線の補間点を使わず、各Xの実面を取得する。経路のすべてが有効になるまでメッシュは作らない。
        // collectは描画経路の作成時だけtrueとし、支持面検証ではリストへの書き込みを省く。
        private bool TraceSlope(Sample start, Vector3 target, ChainsawSurface surface, bool collect,
            out Sample end, out float turn)
        {
            end = start;
            turn = 0f;
            if (collect) slopePath.Clear();
            if (!IsHeightSurface(surface) || !IsTerrain(start.surface)) return false;
            float sign = surface == ChainsawSurface.Floor ? 1f : -1f;
            if (start.normal.y * sign + MIN_MOTION < SlopeThreshold) return false;
            float span = target.x - start.point.x;
            float teleport = Mathf.Max(1f, settings.teleportDistance);
            if (Mathf.Abs(span) > teleport || Mathf.Abs(target.z - start.point.z) > teleport) return false;

            // TipのZ位置が変化しても、1回で前の奥行きから離れた面へ飛ばないよう分割する。
            int count = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(Mathf.Abs(span),
                Mathf.Abs(target.z - start.point.z)) / SlopeTraceStep));
            for (int i = 1; i <= count; i++)
            {
                float t = (float)i / count;
                float x = Mathf.Lerp(start.point.x, target.x, t);
                float z = Mathf.Lerp(start.point.z, target.z, t);
                if (!TryReadSlopeStep(end, x, z, sign, out Sample next)) return false;
                turn = Mathf.Max(turn, Vector2.Distance(start.normal, next.normal));
                end = next;
                if (collect) slopePath.Add(next);
            }
            return true;
        }

        // 既に確認済みの実面と同じ地点に到達したか判定する。内部や別の高さでは一致しない。
        private bool IsSameSlopePoint(Sample a, Sample b)
        {
            float separation = Vector3.Distance(a.point, b.point);
            if (separation > SURFACE_SKIN * 2f) return false;
            if (Vector3.Dot(a.normal, b.normal) >= CONTACT_NORMAL_DOT) return true;
            // ちょうど折れ曲がる頂点では法線がどちらの面を指すか変わる。実位置が一致する場合だけ許す。
            return separation <= SlopeSeamSkin && AreSlopeSamplesConnected(a, b);
        }

        // 支持面とTipの間に角がある場合は、元の直線検証に代えて実際の斜面をたどる。
        private bool MeetsSlopedSupport(SensorChainsawContact support, Vector3 point, Vector3 face, Collider surface)
        {
            return TryReadSlopeStart(support, point.z, out Sample start) &&
                TraceSlope(start, point, support.Surface, false, out Sample end, out _) &&
                IsSameSlopePoint(end, new Sample { point = point, normal = face, surface = surface });
        }

        // 斜面の角で刃先が一時的に浮いた場合だけ、実際の支持面につながる刃先直下/直上へ投影する。
        // 許容する浮きは、武器の長さと実測した斜面の角度変化による範囲に限定する。
        private bool TryProbeSlopeTransition(Vector3 position, Vector3 bodyCenter,
            SensorChainsawContact support, float tipInset, out Sample sample)
        {
            sample = default;
            if (!TryReadSlopeStart(support, position.z, out Sample start) ||
                !TraceSlope(start, position, support.Surface, false, out Sample candidate, out float turn))
                return false;

            // いつも実際の支持面を起点にする。前回の接触点は角度差を求める場合にだけ利用する。
            float reach = Vector2.Distance(bodyCenter, position);
            float margin = Mathf.Max(SURFACE_SKIN, settings.tolerance);
            bool sameEntry = tracking && connected && entry == digging.TerrainDiggingEntryVersion &&
                lastSupport.Surface == support.Surface;
            if (sameEntry)
            {
                // 支持点が先に角を越えた後も、近傍に確認済みの斜面が連続する場合だけ補正を続ける。
                Sample previous = hasSlopeReference ? slopeReference : lastSample;
                if (Vector2.Distance(previous.point, candidate.point) <= reach + margin &&
                    TraceSlope(previous, candidate.point, support.Surface, false, out Sample reached, out float priorTurn) &&
                    IsSameSlopePoint(reached, candidate))
                    turn = Mathf.Max(turn, priorTurn);
            }

            float tolerance = Mathf.Max(0f, settings.tolerance);
            float maxDepth = Mathf.Max(0.01f, settings.probeDepth);
            if (support.Surface == ChainsawSurface.Ceiling)
                maxDepth = Mathf.Min(maxDepth, tipInset + tolerance + SURFACE_SKIN);
            float penetration = Vector3.Dot(candidate.point - position, candidate.normal);
            // 通常時の接触距離は変更しない。角度差のない平坦面で遠くの跡を作らない。
            float allowedGap = tolerance + Mathf.Min(Mathf.Max(0f, settings.probeDepth), reach * turn);
            if (penetration < -allowedGap || penetration > maxDepth + SURFACE_SKIN) return false;
            bodyCenter.z = candidate.point.z;
            // 基本は前回と同じ遮蔽検証。坂の頂点だけは、手前の面も同じ実地形に属するか確認する。
            if (!IsExposedSlopeToBody(bodyCenter, start, candidate, support.Surface, reach + margin, turn))
                return false;
            sample = candidate;
            return true;
        }

        // 追加の斜面探索でも遮蔽チェックを省かない。
        // 凸の角の手前をRayが横切るときだけ、その最初の接触点も同じ連続斜面上にあることを検証する。
        private bool IsExposedSlopeToBody(Vector3 bodyCenter, Sample supportStart, Sample candidate,
            ChainsawSurface surface, float reach, float turn)
        {
            Vector3 delta = candidate.point - bodyCenter;
            float length = delta.magnitude;
            if (length <= MIN_MOTION ||
                !Physics.Raycast(bodyCenter, delta / length, out RaycastHit first,
                    length + SURFACE_SKIN * 2f, digging.TerrainLayerMask, QueryTriggerInteraction.Ignore) ||
                !IsTerrain(first.collider) || Mathf.Abs(first.normal.z) > 0.5f)
                return false;

            Vector3 normal = PlanarNormal(first.normal);
            float tolerance = first.collider == candidate.surface ? SURFACE_SKIN * 2f : SURFACE_SKIN;
            if (Vector3.Distance(first.point, candidate.point) <= tolerance &&
                Vector3.Dot(-delta, candidate.normal) > 0f &&
                Vector3.Dot(normal, candidate.normal) >= CONTACT_NORMAL_DOT)
                return true;

            // 遮る面が壁/別の高さ/離れた地形なら失敗する。角度変化のない道でも例外は使わない。
            float sign = surface == ChainsawSurface.Floor ? 1f : -1f;
            if (turn <= MIN_MOTION || normal.y * sign + MIN_MOTION < SlopeThreshold ||
                Vector3.Dot(normal, candidate.normal) >= SAME_SLOPE_DOT ||
                Vector2.Distance(first.point, candidate.point) > reach) return false;
            Sample firstSample = new Sample { point = first.point, normal = normal, surface = first.collider };
            return TraceSlope(supportStart, first.point, surface, false, out Sample onSupport, out _) &&
                IsSameSlopePoint(onSupport, firstSample) &&
                TraceSlope(firstSample, candidate.point, surface, false, out Sample onCandidate, out float cornerTurn) &&
                cornerTurn > MIN_MOTION && IsSameSlopePoint(onCandidate, candidate);
        }

        // 検証した斜面の経路を描画する。角では区間を分割し、前後で同じ頂点を使って隙間を防ぐ。
        // 直線上では設定の生成間隔までまとめるため、検証用のRayの数だけメッシュを増やさない。
        private bool TryAppendSlopePath(Sample current, ChainsawSurface surface, float now, float ratio,
            bool bonus, float step)
        {
            if (Mathf.Abs(current.point.x - anchor.point.x) <= MIN_MOTION)
                return Vector2.Distance(anchor.point, current.point) <= SLOPE_SEAM_SKIN;
            if (!TraceSlope(anchor, current.point, surface, true, out Sample reached, out _) ||
                !IsSameSlopePoint(reached, current))
            {
                // 頂点から出るRayが片側で失敗する場合は、両端が確認済みの経路を反対側から調べ直す。
                // 本当に穴があれば逆方向でもつながらないので描画しない。
                if (!TraceSlope(current, anchor.point, surface, true, out reached, out _) ||
                    !IsSameSlopePoint(reached, anchor) || slopePath.Count == 0) return false;
                slopePath.Reverse();
                slopePath.RemoveAt(0);
                slopePath.Add(current);
            }

            // 最終点はTipから確認した実接触点そのものに揃える。
            int last = slopePath.Count - 1;
            slopePath[last] = current;
            if (!TryBuildSlopeDrawPath(surface, out float total)) return false;
            last = slopeDrawPath.Count - 1;

            Sample edge = anchor;
            Sample previous = anchor;
            float traversed = 0f;
            float segment = 0f;
            for (int i = 0; i <= last; i++)
            {
                Sample next = slopeDrawPath[i];
                if (next.depthBreakBefore)
                {
                    // 左右の地形の描画深度を混ぜない。それぞれの実面上の継ぎ目まで描く。
                    if (segment > MIN_MOTION)
                    {
                        float fraction = total > MIN_MOTION ? Mathf.Clamp01(traversed / total) : 1f;
                        Append(edge, previous, segment, Mathf.Lerp(lastTime, now, fraction),
                            Mathf.Lerp(lastRatio, ratio, fraction), lastBonus);
                    }
                    float seam = Vector2.Distance(previous.point, next.point);
                    distance += seam;
                    traversed += seam;
                    edge = next;
                    previous = next;
                    segment = 0f;
                    continue;
                }
                bool sameFace = previous.surface == next.surface &&
                    Vector3.Dot(previous.normal, next.normal) >= SAME_SLOPE_DOT;
                // 角より手前の実面までを確定させてから、次の斜面へ入る。
                if (!sameFace && segment > MIN_MOTION)
                {
                    float fraction = total > MIN_MOTION ? Mathf.Clamp01(traversed / total) : 1f;
                    Append(edge, previous, segment, Mathf.Lerp(lastTime, now, fraction),
                        Mathf.Lerp(lastRatio, ratio, fraction), lastBonus);
                    edge = previous;
                    segment = 0f;
                }

                if (Vector3.Dot(previous.normal, next.normal) < SAME_SLOPE_DOT)
                {
                    hasSlopeReference = true;
                    slopeReference = previous;
                }

                float advance = Vector2.Distance(previous.point, next.point);
                segment += advance;
                traversed += advance;
                bool final = i == last;
                if (segment >= step || !sameFace || (final && bonus != lastBonus) ||
                    (final && segment >= Mathf.Min(step * 0.5f, Mathf.Max(0.005f, settings.pixelSize * 0.5f))))
                {
                    if (segment > MIN_MOTION)
                    {
                        float fraction = total > MIN_MOTION ? Mathf.Clamp01(traversed / total) : 1f;
                        Append(edge, next, segment, Mathf.Lerp(lastTime, now, fraction),
                            Mathf.Lerp(lastRatio, ratio, fraction), final ? bonus : lastBonus);
                        edge = next;
                        segment = 0f;
                    }
                }

                previous = next;
            }
            anchor = edge;
            connected = true;
            return true;
        }

        // 地形の表面が連続していても描画Zが異なる場合は、実際のCollider境界の両側まで別々に描画する。
        // 深度を斜めに補間する帯を作らず、前景への誤描画を防ぎながら継ぎ目の取りこぼしを防ぐ。
        private bool TryBuildSlopeDrawPath(ChainsawSurface surface, out float total)
        {
            total = 0f;
            slopeDrawPath.Clear();
            Sample previous = anchor;
            for (int i = 0; i < slopePath.Count; i++)
            {
                Sample next = slopePath[i];
                if (!AreSlopeSamplesConnected(previous, next)) return false;

                if (previous.surface != next.surface &&
                    Mathf.Abs(GetSurfaceDrawDepth(previous.surface) - GetSurfaceDrawDepth(next.surface)) > SURFACE_SKIN)
                {
                    if (!TryFindSlopeDepthSeam(previous, next, surface, out Sample firstEdge, out Sample secondEdge))
                        return false;
                    slopeDrawPath.Add(firstEdge);
                    secondEdge.depthBreakBefore = true;
                    slopeDrawPath.Add(secondEdge);
                }
                slopeDrawPath.Add(next);
                previous = next;
            }

            previous = anchor;
            for (int i = 0; i < slopeDrawPath.Count; i++)
            {
                Sample next = slopeDrawPath[i];
                if (!AreSlopeSamplesConnected(previous, next)) return false;
                total += Vector2.Distance(previous.point, next.point);
                previous = next;
            }
            return slopeDrawPath.Count > 0;
        }

        // 判定済みの隣接2点の範囲だけを調べ、それぞれのColliderの実在する端を二分探索する。
        // 途中に大きな空隙・別の地形があれば接続させない。
        private bool TryFindSlopeDepthSeam(Sample a, Sample b, ChainsawSurface surface,
            out Sample firstEdge, out Sample secondEdge)
        {
            firstEdge = FindSlopeColliderEdge(a, b, surface);
            secondEdge = FindSlopeColliderEdge(b, a, surface);
            float gap = Vector2.Distance(firstEdge.point, secondEdge.point);
            // 2cm以下かつほぼ1画素以内の隣接だけ許す。隙間そのものには帯を作らない。
            float limit = Mathf.Max(SlopeSeamSkin, SlopeSeamSide * 2f);
            return gap <= limit && AreSlopeSamplesConnected(firstEdge, secondEdge);
        }

        // 始点のColliderの外側に向けて、有効な実面が存在する最後の地点を取得する。
        private Sample FindSlopeColliderEdge(Sample start, Sample end, ChainsawSurface surface)
        {
            Sample edge = start;
            float lo = 0f, hi = 1f;
            float sign = surface == ChainsawSurface.Floor ? 1f : -1f;
            float threshold = SlopeThreshold;
            float maxSlope = Mathf.Sqrt(Mathf.Max(0f, 1f - threshold * threshold)) / threshold;
            float height = Mathf.Abs(end.point.x - start.point.x) * maxSlope + SlopeSeamSkin;
            for (int pass = 0; pass < 7; pass++)
            {
                float t = (lo + hi) * 0.5f;
                Vector3 point = Vector3.Lerp(start.point, end.point, t);
                Vector3 origin = point + Vector3.up * (height * sign);
                // Collider個別Rayではなく、最初に見つかる地形を使って隠れた内側を除外する。
                if (ReadSlopeFace(origin, sign, height * 2f, out Sample read) &&
                    read.surface == start.surface && AreSlopeSamplesConnected(start, read) &&
                    AreSlopeSamplesConnected(read, end))
                {
                    edge = read;
                    lo = t;
                }
                else
                    hi = t;
            }
            return edge;
        }

        // 生成時の出力で幅・焦げ・発光・ひびを確定し、空き領域へ書き込む。
        private void Append(Sample a, Sample b, float length, float birth, float power, bool bonus)
        {
            var s = settings;
            float width = s.width * (bonus ? s.bonusWidth : Mathf.Max(0, s.widthCurve.Evaluate(power)));
            float cracks = bonus ? s.bonusCracks : Mathf.Clamp01(s.crackCurve.Evaluate(power));
            float reach = s.crackLength * cracks;
            float extent = width * 2.4f + reach + s.pixelSize * 2;
            var vertex = new Vertex
            {
                path = new Vector4(distance, 0, power, bonus ? 1 : 0),
                shape = new Vector4(width, s.depth * (bonus ? 1 : s.depthCurve.Evaluate(power)),
                    bonus ? 1 : s.burnCurve.Evaluate(power), bonus ? s.bonusGlow : s.glow * s.glowCurve.Evaluate(power)),
                cracks = new Vector4(reach, Mathf.Clamp01(s.crackDensity * cracks), birth,
                    s.cooling * (bonus ? s.bonusCooling : 1)),
                life = new Vector2(s.retention, s.fade)
            };
            expiresAt = Mathf.Max(expiresAt, birth + vertex.cracks.w + vertex.life.x + vertex.life.y);
            if (cursor == 0) currentBounds = new Bounds(a.point, Vector3.one * 0.01f);
            WriteEdge(a, vertex, extent);
            distance += length;
            vertex.path.x = distance;
            WriteEdge(b, vertex, extent);
            pending = Mathf.Min(buffer.Length, pending + 4);
            if (cursor == buffer.Length)
            {
                previousBounds = currentBounds;
                hasPreviousBounds = true;
                cursor = 0;
            }
        }

        // 横視点用にXY面で法線の内側へ帯を作る。薄い板では裏側までの距離に制限する。
        private void WriteEdge(Sample sample, Vertex vertex, float extent)
        {
            Vector3 inward = -sample.normal;
            float full = extent + settings.inset;
            if (sample.surface.Raycast(new Ray(sample.point + inward * (full + 0.001f), -inward),
                out RaycastHit back, full + 0.001f) && Vector3.Dot(back.normal, inward) > 0.1f)
                full = Mathf.Clamp(full + 0.001f - back.distance, 0, full);
            float start = Mathf.Min(settings.inset, full);
            vertex.position = sample.point + inward * start;
            vertex.position.z = GetSurfaceDrawDepth(sample.surface);
            buffer[cursor++] = vertex;
            currentBounds.Encapsulate(vertex.position);
            vertex.path.y = full - start;
            vertex.position += inward * vertex.path.y;
            buffer[cursor++] = vertex;
            currentBounds.Encapsulate(vertex.position);
        }

        // 横視点の地形のカメラ側に重ねる。同じ地形に描画メッシュがあれば、その面を優先する。
        private float GetSurfaceDrawDepth(Collider surface)
        {
            Bounds bounds = surface.bounds;
            if (surface.TryGetComponent<MeshRenderer>(out var terrainRenderer) && terrainRenderer.enabled)
                bounds = terrainRenderer.bounds;

            return bounds.min.z + settings.zOffset;
        }

        // 変更された範囲だけを転送する。循環した場合も転送は最大2回。
        private void Upload()
        {
            int first = (cursor - pending + buffer.Length) % buffer.Length;
            int size = Mathf.Min(pending, buffer.Length - first);
            mesh.SetVertexBufferData(buffer, first, first, size, 0, MeshUpdateFlags.DontRecalculateBounds);
            if (size < pending)
                mesh.SetVertexBufferData(buffer, 0, 0, pending - size, 0, MeshUpdateFlags.DontRecalculateBounds);
            Bounds bounds = currentBounds;
            if (hasPreviousBounds) bounds.Encapsulate(previousBounds);
            mesh.bounds = bounds;
            if (!view.activeSelf) view.SetActive(true);
            pending = 0;
#if UNITY_EDITOR
            ApplyStyle();
#endif
        }

        // 同一描画フレーム内で解除して再接続した場合も、前回の経路が残らないよう通知を受ける。
        private void OnEnable()
        {
            if (digging == null) return;
            digging.MovementDiggingReleased += OnMovementDiggingReleased;
            digging.DiggingParticleFrameChanged += OnDiggingParticleFrameChanged;
        }

        // 食い込み解除時は、次回の接続へ古い位置を引き継がない。
        private void OnMovementDiggingReleased(Vector3 normal)
        {
            ResetPath();
        }

        // 面の切り替えで停止キーフレームが解除された瞬間に切削経路を破棄する。
        private void OnDiggingParticleFrameChanged()
        {
            if (!digging.IsMovementDigging || !digging.IsParticleFrameActive)
                ResetPath();
        }

        // 無効化を挟んだ前後の位置をつなげない。残留中の跡はシェーダーで冷却する。
        private void OnDisable()
        {
            if (digging != null)
            {
                digging.MovementDiggingReleased -= OnMovementDiggingReleased;
                digging.DiggingParticleFrameChanged -= OnDiggingParticleFrameChanged;
            }
            ResetPath();
        }

        // 自分が作ったランタイム資源だけを破棄する。
        private void OnDestroy()
        {
            if (view) Destroy(view);
            if (material) Destroy(material);
            if (mesh) Destroy(mesh);
        }

        // 水色は接触法線、黄色は通常区間、紫色はボーナス区間を示す。
        private void OnDrawGizmos()
        {
            if (!settings || !settings.debugView || buffer == null) return;
            if (connected)
            {
                Gizmos.color = Color.cyan;
                Gizmos.DrawSphere(anchor.point, 0.04f);
                Gizmos.DrawRay(anchor.point, anchor.normal * 0.5f);
            }
            for (int i = 0; i < buffer.Length; i += 4)
            {
                Vertex v = buffer[i];
                if (v.life.y <= 0 || Time.time > v.cracks.z + v.cracks.w + v.life.x + v.life.y) continue;
                Gizmos.color = v.path.w > 0 ? Color.magenta : Color.yellow;
                Gizmos.DrawLine(v.position, buffer[i + 2].position);
            }
        }
    }
}
