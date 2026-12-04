using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 死亡したEnemyのHPバーを斜めに2分割した形状で描画し、切断面を中心に回転させる。
/// </summary>
/// <remarks>
/// HP値、Enemyの追従、死亡判定やモデルの切断は担当しない。
/// 共通Canvas上で独立して動作し、演出終了時に自身を破棄する。
/// </remarks>
[DisallowMultipleComponent]
[RequireComponent(typeof(CanvasRenderer))]
public sealed class EnemyHealthBarSplitEffect : MaskableGraphic
{
    private const int CORNER_COUNT = 6;
    private readonly Vector2[] outer = new Vector2[CORNER_COUNT];
    private readonly Vector2[] inner = new Vector2[CORNER_COUNT];

    private float rotationAngle;
    private float gap;
    private float rotationDuration;
    private float holdDuration;
    private float outlineWidth;
    private Color outlineColor;
    private Color fillColor;
    private float elapsed;
    private float progress;
    private bool isPlaying;

    public void Begin(float angle, float separation, float duration, float hold,
        float borderWidth, Color borderColor, Color interiorColor)
    {
        rotationAngle = Mathf.Clamp(angle, -65f, 65f);
        gap = Mathf.Max(0f, separation);
        rotationDuration = Mathf.Max(0f, duration);
        holdDuration = Mathf.Max(0f, hold);
        outlineWidth = Mathf.Max(0f, borderWidth);
        outlineColor = borderColor;
        fillColor = interiorColor;
        elapsed = 0f;
        progress = rotationDuration > 0f ? 0f : 1f;
        raycastTarget = false;
        isPlaying = true;
        SetVerticesDirty();
    }

    private void Update()
    {
        if (!isPlaying)
        {
            return;
        }

        // 既存の死亡処理と同じゲーム時間を使い、ヒットストップ中は回転も停止する。
        elapsed += Time.deltaTime;
        float linearProgress = rotationDuration > 0f
            ? Mathf.Clamp01(elapsed / rotationDuration)
            : 1f;
        float nextProgress = 1f - Mathf.Pow(1f - linearProgress, 3f);
        if (nextProgress != progress)
        {
            progress = nextProgress;
            SetVerticesDirty();
        }

        if (elapsed >= rotationDuration + holdDuration)
        {
            isPlaying = false;
            gameObject.SetActive(false);
            Destroy(gameObject);
        }
    }

    protected override void OnPopulateMesh(VertexHelper vertices)
    {
        vertices.Clear();
        if (!isPlaying)
        {
            return;
        }

        Rect rect = rectTransform.rect;
        float halfWidth = rect.width * 0.5f;
        float halfHeight = rect.height * 0.5f;
        if (halfWidth <= 0f || halfHeight <= 0f)
        {
            return;
        }

        // 切断線は両片で共有する。外端のみ小さく面取りして通常バーに近づける。
        float slant = Mathf.Min(halfHeight * 0.65f, halfWidth * 0.25f);
        float bevel = Mathf.Min(halfHeight * 0.3f, halfWidth * 0.15f);
        float border = Mathf.Min(outlineWidth, Mathf.Min(halfHeight * 0.45f, halfWidth * 0.12f));
        float halfGap = gap * progress * 0.5f;
        float angle = rotationAngle * progress;

        outer[0] = new Vector2(-halfWidth, -halfHeight + bevel);
        outer[1] = new Vector2(-halfWidth, halfHeight - bevel);
        outer[2] = new Vector2(-halfWidth + bevel, halfHeight);
        outer[3] = new Vector2(slant, halfHeight);
        outer[4] = new Vector2(-slant, -halfHeight);
        outer[5] = new Vector2(-halfWidth + bevel, -halfHeight);
        AddPiece(vertices, rect.center + Vector2.left * halfGap, angle, border);

        outer[0] = new Vector2(-slant, -halfHeight);
        outer[1] = new Vector2(slant, halfHeight);
        outer[2] = new Vector2(halfWidth - bevel, halfHeight);
        outer[3] = new Vector2(halfWidth, halfHeight - bevel);
        outer[4] = new Vector2(halfWidth, -halfHeight + bevel);
        outer[5] = new Vector2(halfWidth - bevel, -halfHeight);
        AddPiece(vertices, rect.center + Vector2.right * halfGap, -angle, border);
    }

    private void AddPiece(VertexHelper vertices, Vector2 pivot, float angle, float border)
    {
        // 内側の輪郭は各辺の内向き法線から求め、斜めの切断面も同じ線幅にする。
        for (int index = 0; index < CORNER_COUNT; index++)
        {
            Vector2 point = outer[index];
            Vector2 previous = outer[(index + CORNER_COUNT - 1) % CORNER_COUNT];
            Vector2 next = outer[(index + 1) % CORNER_COUNT];
            Vector2 incoming = (point - previous).normalized;
            Vector2 outgoing = (next - point).normalized;
            Vector2 normalA = new Vector2(incoming.y, -incoming.x);
            Vector2 normalB = new Vector2(outgoing.y, -outgoing.x);
            float denominator = Mathf.Max(0.01f, 1f + Vector2.Dot(normalA, normalB));
            inner[index] = point + (normalA + normalB) * (border / denominator);
        }

        float radians = angle * Mathf.Deg2Rad;
        float sine = Mathf.Sin(radians);
        float cosine = Mathf.Cos(radians);
        int fillStart = vertices.currentVertCount;
        for (int index = 0; index < CORNER_COUNT; index++)
        {
            AddVertex(vertices, inner[index], pivot, sine, cosine, fillColor);
        }
        for (int index = 1; index < CORNER_COUNT - 1; index++)
        {
            vertices.AddTriangle(fillStart, fillStart + index, fillStart + index + 1);
        }

        if (border <= 0f)
        {
            return;
        }

        int outlineStart = vertices.currentVertCount;
        for (int index = 0; index < CORNER_COUNT; index++)
        {
            AddVertex(vertices, outer[index], pivot, sine, cosine, outlineColor);
            AddVertex(vertices, inner[index], pivot, sine, cosine, outlineColor);
        }
        for (int index = 0; index < CORNER_COUNT; index++)
        {
            int a = outlineStart + index * 2;
            int b = outlineStart + ((index + 1) % CORNER_COUNT) * 2;
            vertices.AddTriangle(a, b, b + 1);
            vertices.AddTriangle(a, b + 1, a + 1);
        }
    }

    private static void AddVertex(VertexHelper vertices, Vector2 point, Vector2 pivot,
        float sine, float cosine, Color vertexColor)
    {
        Vector2 rotated = new Vector2(
            point.x * cosine - point.y * sine,
            point.x * sine + point.y * cosine);
        vertices.AddVert((Vector3)(pivot + rotated), vertexColor, Vector2.zero);
    }
}
