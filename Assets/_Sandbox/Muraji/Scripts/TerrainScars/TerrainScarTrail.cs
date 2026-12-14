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
        private const string SHADER_PATH = "TerrainScar";
        private SensorChainsawDigging digging;
        private GameObject view;
        private Material material;
        private Mesh mesh;
        private Vertex[] buffer;
        private int cursor, pending;
        private Bounds currentBounds, previousBounds;
        private bool hasPreviousBounds;
        private uint entry;
        private Vector3 lastRoot, lastTip, lastAxis;
        private bool tracking, connected;
        private Sample anchor;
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

        // アニメーション評価後の先端を使う。停止中の揺れと食い込みの再開を区別する。
        private void LateUpdate()
        {
            bool visible = settings && settings.showScars;
            if (view.activeSelf && (!visible || Time.time >= expiresAt)) view.SetActive(false);
            else if (!view.activeSelf && visible && Time.time < expiresAt) view.SetActive(true);
            if (!visible || !digging || !tip || !tip.gameObject.activeInHierarchy || !accelerator || !digging.IsMovementDigging ||
                !digging.IsParticleFrameActive || digging.IsWaitingForTerrainReattach || Time.deltaTime <= 0f)
            {
                tracking = connected = false;
                return;
            }

            Vector3 axis = digging.SurfaceNormal;
            axis.z = 0;
            if (axis.sqrMagnitude < 0.01f) { tracking = connected = false; return; }
            axis.Normalize();
            Vector3 root = transform.position;
            Vector3 end = tip.position;
            float now = Time.time;
            float ratio = accelerator.SpeedRatio;
            bool bonus = digging.HasBonus;
            Vector3 motion = root - lastRoot;
            float travel = Vector2.Distance(lastTip, end);
            if (!tracking || entry != digging.TerrainDiggingEntryVersion ||
                Vector3.Dot(axis, lastAxis) < MIN_NORMAL_DOT || travel > settings.teleportDistance ||
                motion.sqrMagnitude > settings.teleportDistance * settings.teleportDistance)
            {
                entry = digging.TerrainDiggingEntryVersion;
                tracking = true;
                connected = Probe(end, axis, out anchor);
                distance = 0;
            }
            else if (Mathf.Abs(motion.x * axis.y - motion.y * axis.x) < 0.0001f)
            {
                // 同じ場所での姿勢変化を次回の移動として描かない。
                if (travel > 0.0001f || (connected && Mathf.Abs(Vector3.Dot(end - anchor.point, new Vector3(axis.y, -axis.x, 0))) > settings.spacing))
                    connected = false;
            }
            else
            {
                if (!connected) connected = Probe(lastTip, lastAxis, out anchor);
                float step = Mathf.Max(MIN_STEP, settings.spacing);
                int count = Mathf.Max(1, Mathf.CeilToInt(travel / step));
                for (int i = 1; i <= count; i++)
                {
                    float t = (float)i / count;
                    Vector3 normal = Vector3.Lerp(lastAxis, axis, t).normalized;
                    if (!Probe(Vector3.Lerp(lastTip, end, t), normal, out Sample next))
                    {
                        connected = false;
                        continue;
                    }
                    if (connected)
                    {
                        float length = Vector3.Distance(anchor.point, next.point);
                        // 短い移動はアンカーを保持し、次のフレームへ持ち越す。
                        if (length < step * 0.5f && i == count && bonus == lastBonus && anchor.surface == next.surface) continue;
                        if (length > 0.0001f && length <= step * 2.5f && Supported(anchor, next, length))
                        {
                            Append(anchor, next, length, Mathf.Lerp(lastTime, now, t),
                                Mathf.Lerp(lastRatio, ratio, t), i == count ? bonus : lastBonus);
                        }
                    }
                    anchor = next;
                    connected = true;
                }
                if (pending > 0) Upload();
            }
            lastTip = end;
            lastRoot = root;
            lastAxis = axis;
            lastTime = now;
            lastRatio = ratio;
            lastBonus = bonus;
        }

        // 壁・天井の刺し込み分だけ外から探し、実際に当たった地形の表面に投影する。
        private bool Probe(Vector3 position, Vector3 normal, out Sample sample)
        {
            sample = default;
            float back = settings.probeDepth + 0.01f;
            if (!Physics.Raycast(position + normal * back, -normal, out RaycastHit hit,
                back + settings.tolerance, digging.TerrainLayerMask, QueryTriggerInteraction.Ignore))
                return false;
            Vector3 face = hit.normal;
            face.z = 0;
            face.Normalize();
            if (Vector3.Dot(face, normal) < MIN_NORMAL_DOT) return false;
            sample = new Sample { point = hit.point, normal = face, surface = hit.collider };
            return true;
        }

        // 段差や空隙を跨がないよう、両端に加え画素間隔で区間内部の支持面を検査する。
        private bool Supported(Sample a, Sample b, float length)
        {
            if (!a.surface || !b.surface || Vector3.Dot(a.normal, b.normal) < MIN_NORMAL_DOT) return false;
            Vector3 normal = (a.normal + b.normal).normalized;
            if (Mathf.Abs(Vector3.Dot(b.point - a.point, normal)) > length * 0.55f) return false;
            float pixel = Mathf.Max(0.005f, settings.pixelSize);
            float margin = Mathf.Max(0.015f, Mathf.Min(pixel, 0.04f));
            int checks = Mathf.Max(2, Mathf.CeilToInt(length / Mathf.Min(pixel, 0.05f)));
            for (int i = 1; i < checks; i++)
            {
                Vector3 p = Vector3.Lerp(a.point, b.point, (float)i / checks);
                if (!Physics.Raycast(p + normal * margin, -normal, out RaycastHit hit, 2f * margin,
                    digging.TerrainLayerMask, QueryTriggerInteraction.Ignore) ||
                    Vector3.Dot(hit.normal, normal) < MIN_NORMAL_DOT) return false;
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

        // 無効化を挟んだ前後の位置をつなげない。残留中の跡はシェーダーで冷却する。
        private void OnDisable() => tracking = connected = false;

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
