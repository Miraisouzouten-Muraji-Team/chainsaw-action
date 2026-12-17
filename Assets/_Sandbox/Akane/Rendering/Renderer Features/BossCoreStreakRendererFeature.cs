using Project.InGame.Boss;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace Project.Rendering.Pixel
{
    /// <summary>
    /// 攻撃予告中に、描画済みのコアのHDR色から横方向へ光をにじませる。
    /// </summary>
    public sealed class BossCoreStreakRendererFeature : ScriptableRendererFeature
    {
        [SerializeField] private Shader streakShader;
        [SerializeField, Range(0.02f, 0.2f)] private float streakLength = 0.085f;
        [SerializeField, Min(0f)] private float streakIntensity = 2.2f;

        private Material material;
        private StreakPass pass;

        public override void Create()
        {
            CoreUtils.Destroy(material);
            material = streakShader != null ? CoreUtils.CreateEngineMaterial(streakShader) : null;
            pass = material != null ? new StreakPass(material, streakLength, streakIntensity) : null;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var cameraData = renderingData.cameraData;
            if (pass == null || !cameraData.postProcessEnabled || cameraData.cameraType != CameraType.Game ||
                !cameraData.camera.CompareTag("MainCamera") || !pass.CollectRegions(cameraData.camera))
                return;

            renderer.EnqueuePass(pass);
        }

        protected override void Dispose(bool disposing) => CoreUtils.Destroy(material);

        private sealed class StreakPass : ScriptableRenderPass
        {
            private readonly int regionsId = Shader.PropertyToID("_CoreRegions");
            private readonly int regionCountId = Shader.PropertyToID("_CoreRegionCount");
            private readonly int lengthId = Shader.PropertyToID("_StreakLength");
            private readonly int intensityId = Shader.PropertyToID("_StreakIntensity");
            private readonly Vector4[] regions = new Vector4[8];
            private readonly Material material;
            private readonly float length;
            private readonly float intensity;
            private int regionCount;

            public StreakPass(Material material, float length, float intensity)
            {
                this.material = material;
                this.length = length;
                this.intensity = intensity;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                requiresIntermediateTexture = true;
            }

            public bool CollectRegions(Camera camera)
            {
                regionCount = BossAttackTelegraph.CollectWarningCoreRegions(camera, regions);
                return regionCount > 0;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                TextureHandle source = resources.activeColorTexture;
                if (resources.isActiveTargetBackBuffer || !source.IsValid())
                    return;

                TextureDesc description = renderGraph.GetTextureDesc(source);
                description.name = "Boss Core Streak Color";
                description.clearBuffer = false;
                description.depthBufferBits = DepthBits.None;
                TextureHandle destination = renderGraph.CreateTexture(description);

                var properties = new MaterialPropertyBlock();
                properties.SetVectorArray(regionsId, regions);
                properties.SetFloat(regionCountId, regionCount);
                properties.SetFloat(lengthId, Mathf.Max(0.01f, length));
                properties.SetFloat(intensityId, intensity);
                var parameters = new RenderGraphUtils.BlitMaterialParameters(source, destination, material, 0)
                {
                    propertyBlock = properties
                };
                renderGraph.AddBlitPass(parameters, "Boss Core Streak");
                resources.cameraColor = destination;
            }
        }
    }
}
