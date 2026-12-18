using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using System.Runtime.InteropServices;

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
        private const string SHADER_PATH = "TerrainScar";
        private SensorChainsawDigging digging;
        private Rigidbody body;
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
        private Sample anchor, lastSample;
        private float distance, lastTime, lastRatio, expiresAt;
        private bool lastBonus;

        private struct Sample
        {
            public Vector3 point, normal;
            public Collider surface;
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
            if (!visible || !digging || !tip || !tip.gameObject.activeInHierarchy || !accelerator ||
                Time.deltaTime <= 0f ||
                !digging.TryGetTerrainScarSupport(out SensorChainsawContact support, out float tipInset))
            {
                ResetPath();
                return;
            }

            Vector3 axis = PlanarNormal(support.Normal);
            if (axis.sqrMagnitude < 0.01f)
            {
                ResetPath();
                return;
            }

            Vector3 root = transform.position;
            // Rigidbody補間の表示位置と、アニメーション評価後のTipの座標を揃える。
            Vector3 bodyCenter = body != null
                ? body.worldCenterOfMass + (root - body.position) : root;
            Vector3 end = tip.position;
            float now = Time.time;
            float ratio = accelerator.SpeedRatio;
            bool bonus = digging.HasBonus;

            // 現在のTipに本物の接触がなければ、過去のTipから仮に跡を作ることも禁止する。
            if (!Probe(end, axis, bodyCenter, support, tipInset, out Sample current))
            {
                ResetPath();
                return;
            }

            Vector3 motion = root - lastRoot;
            float travel = Vector2.Distance(lastTip, end);
            float step = Mathf.Max(MIN_STEP, settings.spacing);
            float teleport = Mathf.Max(1f, settings.teleportDistance);
            bool restart = !tracking || entry != digging.TerrainDiggingEntryVersion ||
                lastSupport.Surface != support.Surface || Vector3.Dot(axis, lastAxis) < MIN_NORMAL_DOT ||
                travel > teleport || motion.sqrMagnitude > teleport * teleport;

            // 本体は動いていないのに刃先だけが別の位置へ飛ぶ、または接触面が大きく飛ぶ場合は、
            // アニメーションの切替や壁上端での位置合わせとみなし、移動経路を作らない。
            if (!restart && !IsContinuousMotion(root, end, current, axis, step))
                restart = true;

            Vector3 averageAxis = (lastAxis + axis).normalized;
            Vector3 tangent = new Vector3(averageAxis.y, -averageAxis.x, 0f);
            float tangentMotion = Mathf.Abs(Vector3.Dot(motion, tangent));
            if (restart)
            {
                entry = digging.TerrainDiggingEntryVersion;
                tracking = true;
                StartPath(current);
            }
            else if (tangentMotion < MIN_MOTION)
            {
                // その場での姿勢変更や法線方向だけの押し戻しは、切削による移動ではない。
                if (!connected || Vector2.Distance(lastSample.point, current.point) > MIN_MOTION ||
                    travel > MIN_MOTION)
                    StartPath(current);
            }
            else
            {
                // 前フレームの接触が確認済みの場合だけ、その間を補間する。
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

        // 切削経路の前回状態だけを捨てる。既に描いた跡の寿命には触れない。
        private void ResetPath()
        {
            tracking = false;
            connected = false;
            anchor = default;
            lastSample = default;
            lastSupport = default;
            distance = 0f;
        }

        // 有効な接触点を新しい始点として保存する。この時点ではメッシュを生成しない。
        private void StartPath(Sample sample)
        {
            anchor = sample;
            connected = true;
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
                !MeetsSupportSurface(support, hit.point, face)) return false;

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
