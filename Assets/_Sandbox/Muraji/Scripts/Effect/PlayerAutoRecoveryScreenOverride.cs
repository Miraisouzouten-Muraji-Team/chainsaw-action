using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// 回復エフェクトの最大濃さを専用のVolume Profileで設定する。
[Serializable]
[SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
[VolumeComponentMenu("Post-processing/Player Auto Recovery Screen")]
public sealed class PlayerAutoRecoveryScreenOverride : VolumeComponent
{
    [Tooltip("回復演出が最大になったときの光と粒子の濃さです。")]
    public ClampedFloatParameter intensity = new(0f, 0f, 1f);
}
