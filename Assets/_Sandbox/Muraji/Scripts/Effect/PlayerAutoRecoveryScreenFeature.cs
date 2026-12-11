using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// ゲームカメラのVolume Stackが回復演出を要求する場合に発光と粒子を重ねる。
[DisallowMultipleRendererFeature("Player Auto Recovery Screen")]
public sealed class PlayerAutoRecoveryScreenFeature : ScriptableRendererFeature
{
    [Tooltip("回復中に描画するマテリアルです。同梱の PlayerAutoRecoveryScreen を指定してください。")]
    [SerializeField] private Material effectMaterial;

    private static readonly int RECOVERY_OPACITY_ID = Shader.PropertyToID("_RecoveryOpacity");
    private RecoveryPass recoveryPass;

    // URP標準のポスト処理後に実行する描画パスを準備する。
    public override void Create()
    {
        recoveryPass = new RecoveryPass
        {
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing
        };
    }

    // カメラ対象のVolumeをURPが合成した濃さで、回復パスを登録する。
    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        var cameraData = renderingData.cameraData;
        if (!Application.isPlaying || recoveryPass == null || effectMaterial == null ||
            cameraData.cameraType != CameraType.Game || cameraData.renderType != CameraRenderType.Base ||
            !cameraData.postProcessEnabled || !cameraData.camera.CompareTag("MainCamera"))
            return;

        VolumeStack stack = VolumeManager.instance.stack;
        var recovery = stack?.GetComponent<PlayerAutoRecoveryScreenOverride>();
        if (recovery == null || !recovery.active || recovery.intensity.value <= 0f)
            return;

        recoveryPass.Material = effectMaterial;
        recoveryPass.Opacity = recovery.intensity.value;
        renderer.EnqueuePass(recoveryPass);
    }

    private sealed class RecoveryPass : ScriptableRenderPass
    {
        internal Material Material;
        internal float Opacity;
        private readonly MaterialPropertyBlock properties = new();

        private sealed class PassData
        {
            internal Material Material;
            internal MaterialPropertyBlock Properties;
            internal float Opacity;
        }

        // ハードウェアのアルファブレンドで重ね、カメラ画像のコピーを省く。
        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            TextureHandle color = frameData.Get<UniversalResourceData>().activeColorTexture;
            if (!color.IsValid())
                return;

            using var builder = renderGraph.AddRasterRenderPass<PassData>("Player Auto Recovery Screen", out var data);
            data.Material = Material;
            data.Properties = properties;
            data.Opacity = Opacity;
            builder.SetRenderAttachment(color, 0, AccessFlags.Write);
            builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
            {
                pass.Properties.SetFloat(RECOVERY_OPACITY_ID, pass.Opacity);
                context.cmd.DrawProcedural(Matrix4x4.identity, pass.Material, 0, MeshTopology.Triangles, 3, 1, pass.Properties);
            });
        }
    }
}
