using UnityEngine;

// バトルシーンごとに差し替えられる、インパクトフレームの描画と再生の設定。
[CreateAssetMenu(fileName = "LastEnemyImpactSettings", menuName = "Muraji/Last Enemy Impact Settings")]
public sealed class LastEnemyImpactSettings : ScriptableObject
{
    internal const float DEFAULT_OPACITY_THRESHOLD = 0.1f;
    internal const float DEFAULT_MAX_EFFECT_VIEWPORT_SPAN = 0.5f;

    internal const float DEFAULT_CHROMATIC_PIXELS = 4f;
    internal const float DEFAULT_OUTLINE_PIXELS = 2f;

    internal const float DEFAULT_BLUR_PIXELS = 4f;
    internal const float DEFAULT_SHAKE_DISTANCE = 0.12f;

    [Header("画面効果")]
    [Range(0f, 16f), Tooltip("ブラーが周囲の色を取り込む半径（画面ピクセル）です。")]
    [SerializeField] private float blurPixels = DEFAULT_BLUR_PIXELS;
    [Min(0f), Tooltip("シェイク時にカメラを左右にずらす距離（ワールド単位）です。")]
    [SerializeField] private float shakeDistance = DEFAULT_SHAKE_DISTANCE;
    internal float BlurPixels => Mathf.Clamp(blurPixels, 0f, 16f);
    internal float ShakeDistance => Mathf.Max(0f, shakeDistance);
    [Range(0f, 32f), Tooltip("色収差で赤と青を中央から左右にずらす距離です。画面のピクセル数で指定します。")]
    [SerializeField] private float chromaticPixels = DEFAULT_CHROMATIC_PIXELS;
    [Range(1f, 16f), Tooltip("アウトラインで描く白い輪郭の幅です。画面のピクセル数で指定します。")]
    [SerializeField] private float outlinePixels = DEFAULT_OUTLINE_PIXELS;

    [Header("閾値変換")]
    [Tooltip("半透明エフェクトの輪郭に使うしきい値です。値を上げると薄い部分が消えます。")]
    [Range(0f, 1f), SerializeField] private float opacityThreshold = DEFAULT_OPACITY_THRESHOLD;
    [Tooltip("画面の幅または高さに対して、どこまで大きなエフェクトを描くかの割合です。0.5なら半分まで描きます。")]
    [Range(0.01f, 1f), SerializeField] private float maxEffectViewportSpan = DEFAULT_MAX_EFFECT_VIEWPORT_SPAN;

    internal const int DEFAULT_REFERENCE_FPS = 60;

    [Header("再生")]
    [Min(1), InspectorName("基準FPS"), Tooltip("1秒に進める演出コマ数です。60なら6コマで0.1秒です。大きくすると待ち時間と演出が短くなります。")]
    [SerializeField] private int referenceFps = DEFAULT_REFERENCE_FPS;
    internal int ReferenceFps => Mathf.Max(1, referenceFps);

    [Tooltip("致死打から先頭のコマまで待つ基準FPS換算のコマ数です。0なら命中した画面から開始します。")]
    [Min(0), SerializeField] private int delayFrames;
    [Tooltip("上から順に再生します。各区間の種類と基準FPS換算のコマ数を設定できます。")]
    [SerializeField] private LastEnemyImpactDisplay.Step[] sequence = CreateDefaultSequence();

    internal float ChromaticPixels => Mathf.Clamp(chromaticPixels, 0f, 32f);
    internal float OutlinePixels => Mathf.Clamp(outlinePixels, 1f, 16f);
    internal float OpacityThreshold => Mathf.Clamp01(opacityThreshold);
    internal float MaxEffectViewportSpan => Mathf.Clamp(maxEffectViewportSpan, 0.01f, 1f);
    internal int DelayFrames => Mathf.Max(0, delayFrames);
    internal LastEnemyImpactDisplay.Step[] Sequence => sequence;

    // 新規アセットと旧シーンの初期値を同じにする。
    internal static LastEnemyImpactDisplay.Step[] CreateDefaultSequence()
    {
        return new[]
        {
            new LastEnemyImpactDisplay.Step { kind = LastEnemyImpactDisplay.FrameKind.Threshold, frames = 2 },
            new LastEnemyImpactDisplay.Step { kind = LastEnemyImpactDisplay.FrameKind.White, frames = 1 },
            new LastEnemyImpactDisplay.Step { kind = LastEnemyImpactDisplay.FrameKind.Black, frames = 1 }
        };
    }
}
