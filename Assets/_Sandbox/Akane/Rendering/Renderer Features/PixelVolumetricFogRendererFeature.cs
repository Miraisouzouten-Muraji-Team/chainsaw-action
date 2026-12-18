
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace Project.Rendering.Pixel
{
    /// <summary>
    /// Pixel ON/OFFの両方でVolumetric Fogを描画する。
    /// Pixel ONでは統合Depth、OFFではカメラDepthを使用する。
    /// </summary>
    public sealed class PixelVolumetricFogRendererFeature : ScriptableRendererFeature
    {
        private const string PIXEL_EFFECT_ENABLED = "_PixelEffectEnabled";
        private const string SCENE_NORMAL_PREVIEW_ENABLED = "_SceneNormalPreviewEnabled";

        private static readonly int BLIT_TEXTURE_ID =
            Shader.PropertyToID("_BlitTexture");
        private static readonly int BLIT_SCALE_BIAS_ID =
            Shader.PropertyToID("_BlitScaleBias");
        private static readonly int BLIT_MIP_LEVEL_ID =
            Shader.PropertyToID("_BlitMipLevel");
        private static readonly int COMPOSITE_DEPTH_ID =
            Shader.PropertyToID("_PixelCompositeDepthTex");
        private static readonly int DENSITY_ID = Shader.PropertyToID("_Density");
        private static readonly int DEBUG_MODE_ID = Shader.PropertyToID("_PointLightDebugMode");
        private static readonly int SCATTERING_ID = Shader.PropertyToID("_FogScatteringTexture");
        private static readonly int SCATTERING_SIZE_ID = Shader.PropertyToID("_FogScatteringSize");

        [Header("Fog Material")]
        [SerializeField] private Material _fogMaterial;

        [Header("Depth Source")]
        [SerializeField] private bool _useCompositeDepth = true;

        [Header("Fog Resolution")]
        [SerializeField, Range(1, 4), Tooltip("1は従来の解像度。2以上で散乱計算を縮小して深度を使って合成します。")]
        private int _resolutionDivisor = 1;

        private FogPass _fogPass;

        /// <summary>
        /// Fog用Render Passを生成する。
        /// </summary>
        public override void Create()
        {
            _fogPass = new FogPass(_fogMaterial, _useCompositeDepth, _resolutionDivisor)
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing
            };
        }

        /// <summary>
        /// 対象カメラへFog Passを登録する。
        /// </summary>
        public override void AddRenderPasses(
            ScriptableRenderer renderer,
            ref RenderingData renderingData)
        {
            if (_fogPass == null || _fogMaterial == null)
            {
                return;
            }

            Camera camera = renderingData.cameraData.camera;
            if (camera == null ||
                (camera.cameraType != CameraType.Game &&
                 camera.cameraType != CameraType.SceneView))
            {
                return;
            }

            // Capture Cameraでは二重適用しない。
            if (camera.TryGetComponent<PixelCaptureViewMarker>(out _))
            {
                return;
            }

            bool pixelEnabled =
                _fogMaterial.GetFloat(PIXEL_EFFECT_ENABLED) > 0.5f;

            // 使用するDepthとMaterialの描画モードを一致させる。
            if (pixelEnabled != _useCompositeDepth)
            {
                return;
            }

            // Sceneビューの通常プレビューには統合Fogを適用しない。
            if (_useCompositeDepth &&
                _fogMaterial.GetFloat(SCENE_NORMAL_PREVIEW_ENABLED) > 0.5f)
            {
                return;
            }

            if (_fogMaterial.GetFloat(DENSITY_ID) <= 0f && _fogMaterial.GetFloat(DEBUG_MODE_ID) <= 0.5f)
                return;

            renderer.EnqueuePass(_fogPass);
        }

        /// <summary>
        /// Render Graphで画面色とDepthを参照してFogを適用する。
        /// </summary>
        private sealed class FogPass : ScriptableRenderPass
        {
            private readonly Material _material;
            private readonly bool _useCompositeDepth;
            private readonly int _resolutionDivisor;
            private readonly int _scatteringPass;
            private readonly int _upsamplePass;

            private sealed class PassData
            {
                public Material Material;
                public TextureHandle Color;
                public TextureHandle Depth;
                public TextureHandle Scattering;
                public Vector4 ScatteringSize;
                public int ShaderPass;
                public bool UseCompositeDepth;
            }

            public FogPass(Material material, bool useCompositeDepth, int resolutionDivisor)
            {
                _material = material;
                _useCompositeDepth = useCompositeDepth;
                _resolutionDivisor = Mathf.Clamp(resolutionDivisor, 1, 4);
                _scatteringPass = material != null ? material.FindPass("FogScattering") : -1;
                _upsamplePass = material != null ? material.FindPass("FogUpsample") : -1;
                requiresIntermediateTexture = true;

                // 通常描画では_CameraDepthTextureを使用する。
                if (!_useCompositeDepth)
                {
                    ConfigureInput(ScriptableRenderPassInput.Depth);
                }
            }

            public override void RecordRenderGraph(
                RenderGraph renderGraph,
                ContextContainer frameData)
            {
                if (_material == null)
                {
                    return;
                }

                UniversalResourceData resourceData =
                    frameData.Get<UniversalResourceData>();

                if (resourceData.isActiveTargetBackBuffer)
                {
                    return;
                }

                TextureHandle sourceColor =
                    resourceData.activeColorTexture;

                if (!sourceColor.IsValid())
                {
                    return;
                }

                TextureHandle depth;

                if (_useCompositeDepth)
                {
                    // Pixel ONではNear/Middle/Farの統合Depthを使用。
                    if (!frameData.Contains<PixelOpaqueFrameData>())
                    {
                        return;
                    }

                    PixelOpaqueFrameData opaqueData =
                        frameData.Get<PixelOpaqueFrameData>();

                    depth = opaqueData.Depth;
                }
                else
                {
                    // Pixel OFFではURPのカメラDepthを使用。
                    depth = resourceData.cameraDepthTexture;
                }

                if (!depth.IsValid())
                {
                    return;
                }

                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                TextureDesc descriptor = renderGraph.GetTextureDesc(sourceColor);
                bool replaceCameraColor = cameraData.renderType == CameraRenderType.Base &&
                    cameraData.resolveFinalTarget && cameraData.isDefaultViewport &&
                    !cameraData.xrRendering && !descriptor.useDynamicScale &&
                    descriptor.msaaSamples == MSAASamples.None;
                bool reduced = replaceCameraColor && _resolutionDivisor > 1 &&
                    _scatteringPass >= 0 && _upsamplePass >= 0 &&
                    descriptor.sizeMode == TextureSizeMode.Explicit &&
                    _material.GetFloat(DEBUG_MODE_ID) <= 0.5f;

                descriptor.name = replaceCameraColor ? "Volumetric Fog Color" : "Volumetric Fog Color Copy";
                descriptor.clearBuffer = false;
                descriptor.msaaSamples = MSAASamples.None;
                descriptor.depthBufferBits = DepthBits.None;

                TextureHandle image = renderGraph.CreateTexture(descriptor);
                TextureHandle input = sourceColor;
                TextureHandle output = image;
                if (!replaceCameraColor)
                {
                    renderGraph.AddBlitPass(sourceColor, image, Vector2.one, Vector2.zero,
                        passName: "Volumetric Fog Copy Color");
                    input = image;
                    output = sourceColor;
                }

                if (reduced)
                {
                    descriptor.name = "Volumetric Fog Scattering";
                    descriptor.width = (descriptor.width + _resolutionDivisor - 1) / _resolutionDivisor;
                    descriptor.height = (descriptor.height + _resolutionDivisor - 1) / _resolutionDivisor;
                    descriptor.format = GraphicsFormat.R16G16B16A16_SFloat;
                    descriptor.filterMode = FilterMode.Point;
                    TextureHandle scattering = renderGraph.CreateTexture(descriptor);
                    Vector4 size = new(descriptor.width, descriptor.height, 1f / descriptor.width, 1f / descriptor.height);

                    RecordFogPass(renderGraph, "Volumetric Fog Scattering", _scatteringPass,
                        default, depth, scattering, size);
                    RecordFogPass(renderGraph, "Volumetric Fog Upsample", _upsamplePass,
                        input, depth, output, size, scattering);
                }
                else
                {
                    RecordFogPass(renderGraph, "Volumetric Fog", 0, input, depth, output,
                        preserveAttachment: !replaceCameraColor);
                }

                if (replaceCameraColor) resourceData.cameraColor = output;
            }

            private void RecordFogPass(RenderGraph graph, string name, int shaderPass,
                TextureHandle input, TextureHandle depth, TextureHandle output,
                Vector4 size = default, TextureHandle scattering = default, bool preserveAttachment = false)
            {
                using var builder = graph.AddRasterRenderPass<PassData>(name, out var passData);
                passData.Material = _material;
                passData.Color = input;
                passData.Depth = depth;
                passData.Scattering = scattering;
                passData.ScatteringSize = size;
                passData.ShaderPass = shaderPass;
                passData.UseCompositeDepth = _useCompositeDepth;

                if (input.IsValid()) builder.UseTexture(input, AccessFlags.Read);
                if (scattering.IsValid()) builder.UseTexture(scattering, AccessFlags.Read);
                builder.UseTexture(depth, AccessFlags.Read);

                // URPのScreen Space Shadowも含め、使用中の影と体積照明を保持する。
                builder.UseAllGlobalTextures(true);
                builder.SetRenderAttachment(output, 0,
                    preserveAttachment ? AccessFlags.Write : AccessFlags.WriteAll);
                builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                {
                    if (data.Color.IsValid()) data.Material.SetTexture(BLIT_TEXTURE_ID, data.Color);
                    if (data.UseCompositeDepth) data.Material.SetTexture(COMPOSITE_DEPTH_ID, data.Depth);
                    if (data.Scattering.IsValid()) data.Material.SetTexture(SCATTERING_ID, data.Scattering);
                    data.Material.SetVector(SCATTERING_SIZE_ID, data.ScatteringSize);
                    data.Material.SetVector(BLIT_SCALE_BIAS_ID, new Vector4(1f, 1f, 0f, 0f));
                    data.Material.SetFloat(BLIT_MIP_LEVEL_ID, 0f);
                    context.cmd.DrawProcedural(Matrix4x4.identity, data.Material, data.ShaderPass,
                        MeshTopology.Triangles, 3, 1);
                });
            }
        }
    }
}
