using UnityEngine;

// バトルシーンごとに差し替えられる、インパクトフレームの描画と再生の設定。
[CreateAssetMenu(fileName = "LastEnemyImpactSettings", menuName = "Muraji/Last Enemy Impact Settings")]
public sealed class LastEnemyImpactSettings : ScriptableObject
{
    internal const float DEFAULT_OPACITY_THRESHOLD = 0.1f;
    internal const float DEFAULT_MAX_EFFECT_VIEWPORT_SPAN = 0.5f;

    [Header("閾値変換")]
    [Tooltip("半透明エフェクトの輪郭に使うしきい値です。値を上げると薄い部分が消えます。")]
    [Range(0f, 1f), SerializeField] private float opacityThreshold = DEFAULT_OPACITY_THRESHOLD;
    [Tooltip("画面の幅または高さに対して、どこまで大きなエフェクトを描くかの割合です。0.5なら半分まで描きます。")]
    [Range(0.01f, 1f), SerializeField] private float maxEffectViewportSpan = DEFAULT_MAX_EFFECT_VIEWPORT_SPAN;

    [Header("再生")]
    [Tooltip("致死打から先頭のコマまで待つ描画フレーム数です。0なら命中した画面から開始します。")]
    [Min(0), SerializeField] private int delayFrames;
    [Tooltip("上から順に再生します。各コマの種類と表示フレーム数を設定できます。")]
    [SerializeField] private LastEnemyImpactDisplay.Step[] sequence = CreateDefaultSequence();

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
