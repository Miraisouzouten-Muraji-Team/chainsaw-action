using UnityEngine;
using UnityEngine.UI;
using System.Collections.Generic;

/// <summary>
/// UI画像を斜めの切断線で右側から非表示にするクラス。
/// 画像のサイズや元のUV座標を維持して描画する。
/// </summary>
[AddComponentMenu("UI/Diagonal Clip Image")]
public class DiagonalClipImage : Image
{
    [Header("斜め設定")]
    [Tooltip("切断線の傾き。右端の斜め部分に合わせて調整してください。")]
    [SerializeField] private float edgeSlope = 0.2f;

    [Tooltip("表示する割合。斜め線の傾きを合わせるため使用します。基本は１(全表示)に設定してください。")]
    [SerializeField, Range(0f, 1f)] private float visibleRatio = 1f;
    public float VisibleRatio => visibleRatio;//読み取り専用プロパティ

    /// <summary>
    /// 表示割合を設定する。
    /// </summary>
    public void SetVisibleRatio(float ratio)
    {
        visibleRatio = Mathf.Clamp01(ratio);
        SetVerticesDirty();
    }

    //protected override void OnPopulateMesh(VertexHelper vh)
    //{
    //    vh.Clear();

    //    if (sprite == null || visibleRatio <= 0f)
    //        return;

    //    // 満タンの場合は切断せず、元画像をそのまま描画する。
    //    if (visibleRatio >= 1f)
    //    {
    //        base.OnPopulateMesh(vh);
    //        return;
    //    }

    //    // 元画像のメッシュを取得する。
    //    var original = new VertexHelper();
    //    base.OnPopulateMesh(original);

    //    var sourceVertices = new List<UIVertex>();

    //    original.GetUIVertexStream(sourceVertices);

    //    // Imageの三角形メッシュを取得する。
    //    for (int i = 0; i < sourceVertices.Count; i += 3)
    //    {
    //        if (i + 2 >= sourceVertices.Count)
    //            break;

    //        ClipTriangle(
    //            sourceVertices[i],
    //            sourceVertices[i + 1],
    //            sourceVertices[i + 2],
    //            vh
    //        );
    //    }

    //    original.Dispose();
    //}

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();

        if (sprite == null || visibleRatio <= 0f)
            return;

        // 満タンの場合は元画像をそのまま描画する。
        if (visibleRatio >= 1f)
        {
            base.OnPopulateMesh(vh);
            return;
        }

        Rect rect = rectTransform.rect;

        // 元画像の透明ではない範囲。
        // 元画像サイズ：800 × 300px
        float alphaMinX = 53f / 800f;
        float alphaMaxX = 745f / 800f;

        float alphaMinY = 109f / 300f;
        float alphaMaxY = 175f / 300f;

        // 透明部分を除いた範囲に変換する。
        float visibleMinX = rect.xMin + rect.width * alphaMinX;
        float visibleMaxX = rect.xMin + rect.width * alphaMaxX;

        float visibleMinY = rect.yMin + rect.height * alphaMinY;
        float visibleMaxY = rect.yMin + rect.height * alphaMaxY;

        float centerY = (visibleMinY + visibleMaxY) * 0.5f;

        // 目標の表示面積になる切断位置を求める。
        float cutX = CalculateCutX(
            visibleMinX,
            visibleMaxX,
            visibleMinY,
            visibleMaxY,
            centerY,
            visibleRatio
        );

        // 元画像のメッシュを取得する。
        var original = new VertexHelper();
        base.OnPopulateMesh(original);

        var sourceVertices = new List<UIVertex>();
        original.GetUIVertexStream(sourceVertices);

        for (int i = 0; i < sourceVertices.Count; i += 3)
        {
            if (i + 2 >= sourceVertices.Count)
                break;

            ClipTriangle(
                sourceVertices[i],
                sourceVertices[i + 1],
                sourceVertices[i + 2],
                vh,
                cutX,
                centerY
            );
        }

        original.Dispose();
    }

    /// <summary>
    /// 指定した表示割合になる切断位置を計算する。
    /// 斜めの切断線を考慮し、色付き部分の面積を基準にする。
    /// </summary>
    private float CalculateCutX(
        float minX,
        float maxX,
        float minY,
        float maxY,
        float centerY,
        float targetRatio)
    {
        const int sampleCount = 128;
        const int searchCount = 24;

        float height = maxY - minY;
        float width = maxX - minX;

        // 切断線の上下端でのずれを求める。
        float offsetMin = (minY - centerY) * edgeSlope;
        float offsetMax = (maxY - centerY) * edgeSlope;

        float minOffset = Mathf.Min(offsetMin, offsetMax);
        float maxOffset = Mathf.Max(offsetMin, offsetMax);

        // 全非表示から全表示までの切断位置を探索範囲にする。
        float low = minX - maxOffset;
        float high = maxX - minOffset;

        // 二分探索で目標面積に近づける。
        for (int i = 0; i < searchCount; i++)
        {
            float middle = (low + high) * 0.5f;

            float visibleArea = 0f;
            float stepHeight = height / sampleCount;

            // 高さ方向に分割して表示面積を近似する。
            for (int j = 0; j < sampleCount; j++)
            {
                float y = minY + (j + 0.5f) * stepHeight;

                float limit = middle + (y - centerY) * edgeSlope;

                float visibleWidth = Mathf.Clamp(
                    limit - minX,
                    0f,
                    width
                );

                visibleArea += visibleWidth * stepHeight;
            }

            float currentRatio = visibleArea / (width * height);

            if (currentRatio < targetRatio)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        return (low + high) * 0.5f;
    }

    private void ClipTriangle(
    UIVertex a,
    UIVertex b,
    UIVertex c,
    VertexHelper vh,
    float cutX,
    float centerY)
    {
        var polygon = new List<UIVertex> { a, b, c };
        var clipped = new List<UIVertex>();

        for (int i = 0; i < polygon.Count; i++)
        {
            UIVertex current = polygon[i];
            UIVertex next = polygon[(i + 1) % polygon.Count];

            float currentLimit =
                cutX + (current.position.y - centerY) * edgeSlope;

            float nextLimit =
                cutX + (next.position.y - centerY) * edgeSlope;

            bool currentInside = current.position.x <= currentLimit;
            bool nextInside = next.position.x <= nextLimit;

            if (currentInside)
                clipped.Add(current);

            if (currentInside != nextInside)
            {
                float t = (currentLimit - current.position.x) /
                          ((next.position.x - current.position.x) -
                           (next.position.y - current.position.y) * edgeSlope);

                t = Mathf.Clamp01(t);

                UIVertex intersection = current;

                intersection.position = Vector3.Lerp(
                    current.position,
                    next.position,
                    t
                );

                intersection.uv0 = Vector4.Lerp(
                    current.uv0,
                    next.uv0,
                    t
                );

                intersection.color = Color32.Lerp(
                    current.color,
                    next.color,
                    t
                );

                clipped.Add(intersection);
            }
        }

        if (clipped.Count < 3)
            return;

        int startIndex = vh.currentVertCount;

        foreach (var vertex in clipped)
            vh.AddVert(vertex);

        for (int i = 1; i < clipped.Count - 1; i++)
        {
            vh.AddTriangle(
                startIndex,
                startIndex + i,
                startIndex + i + 1
            );
        }
    }
}
