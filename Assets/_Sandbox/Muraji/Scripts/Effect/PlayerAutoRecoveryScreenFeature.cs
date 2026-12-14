using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// ゲームカメラのVolume Stackが回復演出を要求する場合に発光と粒子を重ねる。
[DisallowMultipleRendererFeature("Player Auto Recovery Screen")]
public sealed class PlayerAutoRecoveryScreenFeature : ScriptableRendererFeature
{
    private const int MIN_PARTICLE_HEIGHT = 90;
    private const int MAX_PARTICLE_HEIGHT = 720;
    private const int DEFAULT_PARTICLE_HEIGHT = 360;

    [Tooltip("回復中に描画するマテリアルです。同梱の PlayerAutoRecoveryScreen を指定してください。")]
    [SerializeField] private Material effectMaterial;
    [Tooltip("粒子用テクスチャの高さの上限です。実際の画面の半分以下で描きます。高くすると細かい粒子が見えやすくなります。")]
    [SerializeField, Range(MIN_PARTICLE_HEIGHT, MAX_PARTICLE_HEIGHT)]
    private int particleMaxHeight = DEFAULT_PARTICLE_HEIGHT;

    private static readonly int RECOVERY_OPACITY_ID = Shader.PropertyToID("_RecoveryOpacity");
    private static readonly int PARTICLE_STRENGTH_ID = Shader.PropertyToID("_ParticleStrength");
    private static readonly int PARTICLE_TEXTURE_ID = Shader.PropertyToID("_RecoveryParticleTex");
    private static readonly int PARTICLE_ASPECT_ID = Shader.PropertyToID("_RecoveryParticleAspect");
    private static readonly int PARTICLE_PIXEL_RADIUS_ID = Shader.PropertyToID("_RecoveryParticlePixelRadius");
    private static readonly int HAS_PARTICLES_ID = Shader.PropertyToID("_RecoveryHasParticles");

    private RecoveryPass recoveryPass;

    // 回復演出の描画パスを準備する。
    public override void Create()
    {
        recoveryPass = new RecoveryPass();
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
        recoveryPass.ParticleMaxHeight = particleMaxHeight > 0
            ? Mathf.Clamp(particleMaxHeight, MIN_PARTICLE_HEIGHT, MAX_PARTICLE_HEIGHT)
            : DEFAULT_PARTICLE_HEIGHT;

        // 通常は最終出力に直接重ねる。HDR・カメラスタック・キャプチャでは従来の描画順を保つ。
        bool requiresEarlyComposite = cameraData.isHDROutputActive || !cameraData.resolveFinalTarget ||
                                      cameraData.captureActions != null;
        recoveryPass.renderPassEvent = requiresEarlyComposite
            ? RenderPassEvent.AfterRenderingPostProcessing
            : RenderPassEvent.AfterRendering;
        renderer.EnqueuePass(recoveryPass);
    }

    private sealed class RecoveryPass : ScriptableRenderPass
    {
        private const int COMPOSITE_PASS_INDEX = 0;
        private const int PARTICLE_PASS_INDEX = 1;

        internal Material Material;
        internal float Opacity;
        internal int ParticleMaxHeight;

        private readonly MaterialPropertyBlock particleProperties = new();
        private readonly MaterialPropertyBlock compositeProperties = new();

        private sealed class ParticlePassData
        {
            internal Material Material;
            internal MaterialPropertyBlock Properties;
            internal float Aspect;
            internal float PixelRadius;
        }

        private sealed class CompositePassData
        {
            internal Material Material;
            internal MaterialPropertyBlock Properties;
            internal float Opacity;
            internal TextureHandle Particles;
        }

        // 粒子を縮小RTに描き、縁の発光と合わせてカメラ画像へ直接合成する。
        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            TextureHandle color = frameData.Get<UniversalResourceData>().activeColorTexture;
            if (!color.IsValid())
                return;

            TextureHandle particles = default;
            if (Material.passCount > PARTICLE_PASS_INDEX && Material.GetFloat(PARTICLE_STRENGTH_ID) > 0f)
            {
                var descriptor = frameData.Get<UniversalCameraData>().cameraTargetDescriptor;
                particles = RecordParticles(renderGraph, descriptor.width, descriptor.height);
            }

            using var builder = renderGraph.AddRasterRenderPass<CompositePassData>(
                "Player Auto Recovery Screen", out var data);
            data.Material = Material;
            data.Properties = compositeProperties;
            data.Opacity = Opacity;
            data.Particles = particles;
            if (particles.IsValid())
                builder.UseTexture(particles, AccessFlags.Read);

            // アルファブレンドで元の画面を保持し、色バッファのコピーは作らない。
            builder.SetRenderAttachment(color, 0, AccessFlags.Write);
            builder.SetRenderFunc(static (CompositePassData pass, RasterGraphContext context) =>
            {
                bool hasParticles = pass.Particles.IsValid();
                pass.Properties.SetFloat(RECOVERY_OPACITY_ID, pass.Opacity);
                pass.Properties.SetFloat(HAS_PARTICLES_ID, hasParticles ? 1f : 0f);
                pass.Properties.SetTexture(PARTICLE_TEXTURE_ID,
                    hasParticles ? (Texture)pass.Particles : Texture2D.blackTexture);
                context.cmd.DrawProcedural(Matrix4x4.identity, pass.Material, COMPOSITE_PASS_INDEX,
                    MeshTopology.Triangles, 3, 1, pass.Properties);
            });
        }

        // カメラの縦横比を保って、粒子だけを小さい一時テクスチャへ描く。
        private TextureHandle RecordParticles(RenderGraph renderGraph, int cameraWidth, int cameraHeight)
        {
            int height = Mathf.Min(ParticleMaxHeight, Mathf.Max(1, cameraHeight / 2));
            float aspect = (float)Mathf.Max(1, cameraWidth) / Mathf.Max(1, cameraHeight);
            int width = Mathf.Max(1, Mathf.RoundToInt(aspect * height));
            var descriptor = new TextureDesc(width, height)
            {
                name = "Player Auto Recovery Particles",
                format = GraphicsFormat.R8G8B8A8_UNorm,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                clearBuffer = false
            };
            TextureHandle result = renderGraph.CreateTexture(descriptor);
            using var builder = renderGraph.AddRasterRenderPass<ParticlePassData>(
                "Player Auto Recovery Particles (low resolution)", out var data);
            data.Material = Material;
            data.Properties = particleProperties;
            data.Aspect = aspect;
            data.PixelRadius = 1f / height;
            builder.SetRenderAttachment(result, 0, AccessFlags.WriteAll);
            builder.SetRenderFunc(static (ParticlePassData pass, RasterGraphContext context) =>
            {
                pass.Properties.SetFloat(PARTICLE_ASPECT_ID, pass.Aspect);
                pass.Properties.SetFloat(PARTICLE_PIXEL_RADIUS_ID, pass.PixelRadius);
                context.cmd.DrawProcedural(Matrix4x4.identity, pass.Material, PARTICLE_PASS_INDEX,
                    MeshTopology.Triangles, 3, 1, pass.Properties);
            });
            return result;
        }
    }
}
