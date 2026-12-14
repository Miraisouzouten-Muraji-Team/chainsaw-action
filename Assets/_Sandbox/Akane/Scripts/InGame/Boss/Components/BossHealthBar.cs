using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Project.InGame.Boss
{
    /// <summary>ボスHPのSliderを更新し、被弾時の閃光と火花を描画する。</summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public sealed class BossHealthBar : MaskableGraphic
    {
        private const float TrackHalfWidth = 12f;
        private const float TrackHalfHeight = 152f;
        private static readonly Vector2 ReferenceSize = new(TrackHalfWidth * 2f, TrackHalfHeight * 2f);
        private const float DamageHold = .24f;
        private const float DamageDrain = .55f;
        private const float HitFlashDuration = .32f;
        private const int SparkCapacity = 48;

        private struct Spark
        {
            public Vector2 Position;
            public Vector2 Velocity;
            public float Age;
            public float Lifetime;
            public float Width;
        }

        private readonly Spark[] sparks = new Spark[SparkCapacity];
        private readonly System.Random sparkRandom = new();
        [SerializeField] private CanvasGroup visibility;
        [SerializeField] private TextMeshProUGUI valueText;
        [SerializeField] private Slider healthSlider;
        [SerializeField] private Slider damageSlider;

        private BossHealth health;
        private float current = 1f;
        private float trail = 1f;
        private float fromTrail;
        private float elapsed = DamageHold + DamageDrain;
        private float deathTime;
        private int sparkCount;

        protected override void Awake()
        {
            base.Awake();
            useLegacyMeshGeneration = false;
        }

        internal static BossHealthBar Create(Canvas prefab, BossHealth source)
        {
            Canvas canvas = Instantiate(prefab);
            GameObject root = canvas.gameObject;
            root.name = prefab.name;
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, source.gameObject.scene);
            var bar = root.GetComponentInChildren<BossHealthBar>();
            if (bar == null || bar.visibility == null || bar.valueText == null
                || bar.healthSlider == null || bar.damageSlider == null)
            {
                Debug.LogError("Boss HP HUD: HPとダメージのSliderおよび表示の参照を設定してください。", prefab);
                Destroy(root);
                return null;
            }

            bar.Bind(source);
            return bar;
        }

        private void Bind(BossHealth source)
        {
            health = source;
            fromTrail = trail = current = Mathf.Clamp01(source.CurrentHealth / source.MaxHealth);
            UpdateHealthSlider();
            SetValue(source.CurrentHealth, source.MaxHealth);
            SetVerticesDirty();
            source.HealthChanged += OnHealthChanged;
        }

        internal void Remove()
        {
            if (visibility == null) return;
            var root = visibility.gameObject;
            root.SetActive(false);
            Destroy(root);
        }

        protected override void OnDestroy()
        {
            if (health != null)
                health.HealthChanged -= OnHealthChanged;
            base.OnDestroy();
        }

        private void SetValue(float remaining, float maximum)
        {
            valueText.SetText("{0:0} / {1:0}", Mathf.Ceil(remaining), Mathf.Ceil(maximum));
        }

        private void OnHealthChanged(float remaining, float maximum)
        {
            float next = Mathf.Clamp01(remaining / maximum);
            if (next < current)
            {
                fromTrail = trail = Mathf.Max(current, trail);
                elapsed = 0f;
                EmitSparks(next, current);
            }
            else
            {
                fromTrail = trail = next;
                elapsed = DamageHold + DamageDrain;
            }
            current = next;
            UpdateHealthSlider();
            SetValue(remaining, maximum);
            SetVerticesDirty();
        }

        private void UpdateHealthSlider()
        {
            SetSliderRatio(healthSlider, current);
            var damageTrack = (RectTransform)damageSlider.transform;
            // 減った区間だけにダメージ素材を表示し、その区間内でグラデーションを保つ。
            damageTrack.anchorMin = new Vector2(damageTrack.anchorMin.x, current);
            UpdateDamageSlider();
        }

        private void UpdateDamageSlider()
        {
            float fraction = current < 1f ? (trail - current) / (1f - current) : 0f;
            SetSliderRatio(damageSlider, fraction);
        }

        private static void SetSliderRatio(Slider slider, float fraction)
        {
            slider.SetValueWithoutNotify(Mathf.Lerp(slider.minValue, slider.maxValue, fraction));
        }

        private void EmitSparks(float end, float before)
        {
            int count = Mathf.Clamp(Mathf.CeilToInt((before - end) * 140f), 8, 28);
            for (int i = 0; i < count; i++)
            {
                int index = sparkCount < SparkCapacity ? sparkCount++ : i;
                sparks[index] = new Spark
                {
                    Position = new Vector2(Next(-7f, 8f), LevelY(Next(end, Mathf.Lerp(end, before, .65f)))),
                    Velocity = new Vector2(Next(-124f, 36f), Next(-36f, 104f)),
                    Lifetime = Next(.28f, .65f),
                    Width = Next(.75f, 2.3f)
                };
            }
        }

        private float Next(float min, float max) => Mathf.Lerp(min, max, (float)sparkRandom.NextDouble());

        private void Update()
        {
            if (health == null)
                return;

            float dt = Time.unscaledDeltaTime;
            bool redraw = elapsed < DamageHold + DamageDrain || sparkCount > 0;
            if (elapsed < DamageHold + DamageDrain)
            {
                elapsed += dt;
                float t = Mathf.Clamp01((elapsed - DamageHold) / DamageDrain);
                trail = Mathf.Lerp(fromTrail, current, t * t);
                UpdateDamageSlider();
            }
            for (int i = sparkCount - 1; i >= 0; i--)
            {
                Spark spark = sparks[i];
                spark.Age += dt;
                if (spark.Age >= spark.Lifetime)
                {
                    sparks[i] = sparks[--sparkCount];
                    continue;
                }
                spark.Position += spark.Velocity * dt;
                spark.Velocity.y -= 165f * dt;
                sparks[i] = spark;
            }
            if (current <= 0f)
            {
                deathTime += dt;
                visibility.alpha = 1f - Mathf.Clamp01((deathTime - 1.1f) / .45f);
            }
            if (redraw)
                SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            DrawImpact(mesh);
            for (int i = 0; i < sparkCount; i++)
            {
                Spark spark = sparks[i];
                float alpha = 1f - spark.Age / spark.Lifetime;
                Vector2 end = spark.Position - spark.Velocity * .025f;
                Vector2 side = new Vector2(-spark.Velocity.y, spark.Velocity.x).normalized * spark.Width;
                Quad(mesh, end - side, spark.Position - side, spark.Position + side, end + side,
                    new Color(1f, .38f, .09f, alpha), new Color(1f, .91f, .61f, alpha));
            }

            Rect rect = rectTransform.rect;
            if (rect.size == ReferenceSize && rect.center == Vector2.zero)
                return;

            // ゲージの寸法に合わせて閃光や火花の位置と大きさを調整する。
            var scale = new Vector2(rect.width / ReferenceSize.x, rect.height / ReferenceSize.y);
            UIVertex vertex = default;
            for (int i = 0; i < mesh.currentVertCount; i++)
            {
                mesh.PopulateUIVertex(ref vertex, i);
                vertex.position = Vector2.Scale(vertex.position, scale) + rect.center;
                mesh.SetUIVertex(vertex, i);
            }
        }

        private static float LevelY(float value) => Mathf.Lerp(-TrackHalfHeight, TrackHalfHeight, value);

        private void DrawImpact(VertexHelper mesh)
        {
            Vector2 center = new Vector2(0, LevelY(current));
            if (current > 0f)
                Glow(mesh, center, new Vector2(22f, 8f), new Color(.16f, 1f, .69f, .28f));

            float remaining = 1f - Mathf.Clamp01(elapsed / HitFlashDuration);
            if (remaining <= 0f)
                return;

            float strength = remaining;
            Glow(mesh, center, new Vector2(53f, 41f), new Color(1f, .49f, .17f, strength * .78f));
            Glow(mesh, center, new Vector2(18f, 15f), new Color(1f, .85f, .38f, strength));
            var white = new Color(1f, .97f, .76f, strength);
            Ray(mesh, center, new Vector2(-58f, 33f), 4.3f, white);
            Ray(mesh, center, new Vector2(32f, -23f), 3.6f, white);
            Ray(mesh, center, new Vector2(-14f, -40f), 1.9f, white);
            Ray(mesh, center, new Vector2(10f, 31f), 1.6f, white);
            Glow(mesh, center, new Vector2(7f, 6f), new Color(1f, 1f, .92f, Mathf.Clamp01(strength * 1.6f)));
        }

        private static void Glow(VertexHelper mesh, Vector2 center, Vector2 radii, Color color)
        {
            const int segments = 20;
            int start = mesh.currentVertCount;
            mesh.AddVert(center, color, Vector2.zero);
            color.a = 0f;
            for (int i = 0; i < segments; i++)
            {
                float angle = 2f * Mathf.PI * i / segments;
                var offset = new Vector2(Mathf.Cos(angle) * radii.x, Mathf.Sin(angle) * radii.y);
                mesh.AddVert(center + offset, color, Vector2.zero);
                mesh.AddTriangle(start, start + 1 + (i + 1) % segments, start + 1 + i);
            }
        }

        private static void Ray(VertexHelper mesh, Vector2 center, Vector2 travel, float thickness, Color color)
        {
            Vector2 wing = new Vector2(-travel.y, travel.x).normalized * thickness;
            Color fade = color;
            fade.a = 0f;
            Quad(mesh, center - wing, center + wing, center + travel, center + travel, color, fade);
        }

        private static void Quad(VertexHelper mesh, Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color low, Color high)
        {
            int start = mesh.currentVertCount;
            mesh.AddVert(a, low, Vector2.zero);
            mesh.AddVert(b, low, Vector2.zero);
            mesh.AddVert(c, high, Vector2.one);
            mesh.AddVert(d, high, Vector2.one);
            mesh.AddTriangle(start, start + 2, start + 1);
            mesh.AddTriangle(start, start + 3, start + 2);
        }
    }
}
