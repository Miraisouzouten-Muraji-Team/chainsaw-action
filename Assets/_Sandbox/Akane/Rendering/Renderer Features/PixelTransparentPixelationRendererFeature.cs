using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Project.Rendering.Pixel
{
    /// <summary>
    /// 透明描画を黒背景・白背景へ分離してピクセル化する。
    /// SpriteはNear/Middle/Far、その他の透明Rendererは従来の解像度を使用する。
    /// </summary>
    public sealed class PixelTransparentPixelationRendererFeature : ScriptableRendererFeature
    {
        [Header("Shader")]
        [SerializeField] private Shader _pixelationShader;

        [Header("Effect Resolution")]
        [SerializeField, Min(1)] private int _textureWidth = 640;
        [SerializeField, Min(1)] private int _textureHeight = 360;

        private Material _material;
        private TransparentPixelationPass _pass;
        private PixelRenderLayerManager _layerManager;

        public override void Create()
        {
            CoreUtils.Destroy(_material);

            _material = _pixelationShader != null
                ? CoreUtils.CreateEngineMaterial(_pixelationShader)
                : null;

            List<ShaderTagId> shaderTags = new()
            {
                new ShaderTagId("UniversalForward"),
                new ShaderTagId("UniversalForwardOnly"),
                new ShaderTagId("SRPDefaultUnlit"),
                new ShaderTagId("LightweightForward")
            };

            _pass = _material != null
                ? new TransparentPixelationPass(_material, shaderTags)
                {
                    renderPassEvent = RenderPassEvent.BeforeRenderingTransparents
                }
                : null;

            _layerManager = null;
        }

        /// <summary>
        /// Pixel Game Cameraに透明ピクセル化処理を登録する。
        /// </summary>
        public override void AddRenderPasses(
            ScriptableRenderer renderer,
            ref RenderingData renderingData)
        {
            if (_material == null ||
                _pass == null ||
                renderingData.cameraData.cameraType != CameraType.Game)
            {
                return;
            }

            Camera camera = renderingData.cameraData.camera;

            if (camera == null ||
                camera.TryGetComponent<PixelCaptureViewMarker>(out _))
            {
                return;
            }

            Vector2Int effectResolution = new(_textureWidth, _textureHeight);

            // メインカメラのControllerを基準に既存の3層解像度を取得する。
            bool hasController =
                camera.TryGetComponent(out PixelLayerRenderController controller) &&
                controller.isActiveAndEnabled &&
                controller.PixelRenderingEnabled;

            if (hasController &&
                (_layerManager == null || !_layerManager.isActiveAndEnabled))
            {
                _layerManager = Object.FindFirstObjectByType<PixelRenderLayerManager>();
            }

            uint spriteGroups =
                hasController &&
                _layerManager != null &&
                _layerManager.isActiveAndEnabled
                    ? _layerManager.GetActiveSpriteGroups(camera)
                    : 0u;

            // Spriteが描画対象に存在しない場合は元の透明描画を維持する。
            // グループ振り分け済みのSpriteがいる場合だけ専用のRendererListを使用する。
            bool useSpriteGroups = hasController && spriteGroups != 0u;

            _pass.SetConfiguration(
                useSpriteGroups ? controller.GetCaptureResolution(0) : effectResolution,
                useSpriteGroups ? controller.GetCaptureResolution(1) : effectResolution,
                useSpriteGroups ? controller.GetCaptureResolution(2) : effectResolution,
                effectResolution,
                spriteGroups,
                useSpriteGroups);

            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(_material);

            _material = null;
            _pass = null;
            _layerManager = null;
        }

        private sealed class TransparentPixelationPass : ScriptableRenderPass
        {
            private static readonly GroupPassNames EFFECT = new("Pixel Effect");
            private static readonly GroupPassNames NEAR = new("Pixel Sprite Near");
            private static readonly GroupPassNames MIDDLE = new("Pixel Sprite Middle");
            private static readonly GroupPassNames FAR = new("Pixel Sprite Far");

            private sealed class GroupPassNames
            {
                public readonly string Black;
                public readonly string White;
                public readonly string DrawBlack;
                public readonly string DrawWhite;
                public readonly string LowResolution;
                public readonly string Extract;
                public readonly string Composite;

                public GroupPassNames(string prefix)
                {
                    Black = $"{prefix} Black";
                    White = $"{prefix} White";
                    DrawBlack = $"{prefix} Draw Black";
                    DrawWhite = $"{prefix} Draw White";
                    LowResolution = $"{prefix} Low Resolution";
                    Extract = $"{prefix} Extract";
                    Composite = $"{prefix} Composite";
                }
            }

            private readonly Material _material;
            private readonly List<ShaderTagId> _shaderTags;

            private readonly int _blackTextureId;
            private readonly int _whiteTextureId;
            private readonly int _effectTextureId;
            private readonly int _texelSizeId;

            private Vector2Int _nearResolution;
            private Vector2Int _middleResolution;
            private Vector2Int _farResolution;
            private Vector2Int _effectResolution;

            private uint _activeSpriteGroups;
            private bool _useSpriteGroups;

            private sealed class DrawPassData
            {
                public RendererListHandle RendererList;
                public Color ClearColor;
            }

            private sealed class ExtractPassData
            {
                public Material Material;

                public TextureHandle BlackColor;
                public TextureHandle WhiteColor;

                public int BlackTextureId;
                public int WhiteTextureId;

                public Vector4 TexelSize;
                public int TexelSizeId;
            }

            private sealed class CompositePassData
            {
                public Material Material;

                public TextureHandle InputColor;
                public TextureHandle EffectColor;

                public int EffectTextureId;
            }

            public TransparentPixelationPass(
                Material material,
                List<ShaderTagId> shaderTags)
            {
                _material = material;
                _shaderTags = shaderTags;

                _blackTextureId = Shader.PropertyToID("_PixelEffectBlackTex");
                _whiteTextureId = Shader.PropertyToID("_PixelEffectWhiteTex");
                _effectTextureId = Shader.PropertyToID("_PixelEffectDataTex");
                _texelSizeId = Shader.PropertyToID("_PixelEffectTexelSize");

                requiresIntermediateTexture = true;
            }

            public void SetConfiguration(
                Vector2Int nearResolution,
                Vector2Int middleResolution,
                Vector2Int farResolution,
                Vector2Int effectResolution,
                uint activeSpriteGroups,
                bool useSpriteGroups)
            {
                _nearResolution = ValidateResolution(nearResolution);
                _middleResolution = ValidateResolution(middleResolution);
                _farResolution = ValidateResolution(farResolution);
                _effectResolution = ValidateResolution(effectResolution);

                _activeSpriteGroups = activeSpriteGroups;
                _useSpriteGroups = useSpriteGroups;
            }

            private static Vector2Int ValidateResolution(Vector2Int resolution)
            {
                return new Vector2Int(
                    Mathf.Max(1, resolution.x),
                    Mathf.Max(1, resolution.y));
            }

            /// <summary>
            /// FarからNearの順にSpriteを合成し、最後に既存エフェクトを合成する。
            /// </summary>
            public override void RecordRenderGraph(
                RenderGraph renderGraph,
                ContextContainer frameData)
            {
                if (_material == null) return;

                UniversalResourceData resources =
                    frameData.Get<UniversalResourceData>();

                if (resources.isActiveTargetBackBuffer) return;

                TextureHandle currentColor = resources.activeColorTexture;
                TextureHandle opaqueDepth = resources.activeDepthTexture;

                if (!currentColor.IsValid() || !opaqueDepth.IsValid()) return;

                // Spriteの振り分けが不要な場合は従来の透明描画を使用する。
                if (!_useSpriteGroups)
                {
                    resources.cameraColor = RecordGroup(
                        renderGraph,
                        frameData,
                        currentColor,
                        opaqueDepth,
                        uint.MaxValue,
                        _effectResolution,
                        EFFECT);

                    return;
                }

                // FarのSpriteを描画する。
                if ((_activeSpriteGroups & PixelRenderingLayerMask.SPRITE_FAR) != 0u)
                {
                    currentColor = RecordGroup(
                        renderGraph,
                        frameData,
                        currentColor,
                        opaqueDepth,
                        PixelRenderingLayerMask.SPRITE_FAR,
                        _farResolution,
                        FAR);
                }

                // MiddleのSpriteを描画する。
                if ((_activeSpriteGroups & PixelRenderingLayerMask.SPRITE_MIDDLE) != 0u)
                {
                    currentColor = RecordGroup(
                        renderGraph,
                        frameData,
                        currentColor,
                        opaqueDepth,
                        PixelRenderingLayerMask.SPRITE_MIDDLE,
                        _middleResolution,
                        MIDDLE);
                }

                // NearのSpriteを描画する。
                if ((_activeSpriteGroups & PixelRenderingLayerMask.SPRITE_NEAR) != 0u)
                {
                    currentColor = RecordGroup(
                        renderGraph,
                        frameData,
                        currentColor,
                        opaqueDepth,
                        PixelRenderingLayerMask.SPRITE_NEAR,
                        _nearResolution,
                        NEAR);
                }

                // 既存の透明エフェクトは従来の解像度で描画する。
                currentColor = RecordGroup(
                    renderGraph,
                    frameData,
                    currentColor,
                    opaqueDepth,
                    PixelRenderingLayerMask.TRANSPARENT_EFFECT,
                    _effectResolution,
                    EFFECT);

                resources.cameraColor = currentColor;
            }

            /// <summary>
            /// 1グループを黒・白背景に描画し、指定解像度に縮小して合成する。
            /// </summary>
            private TextureHandle RecordGroup(
                RenderGraph renderGraph,
                ContextContainer frameData,
                TextureHandle inputColor,
                TextureHandle opaqueDepth,
                uint renderingLayerMask,
                Vector2Int resolution,
                GroupPassNames names)
            {
                UniversalRenderingData renderingData =
                    frameData.Get<UniversalRenderingData>();

                UniversalCameraData cameraData =
                    frameData.Get<UniversalCameraData>();

                UniversalLightData lightData =
                    frameData.Get<UniversalLightData>();

                FilteringSettings filteringSettings = new(
                    RenderQueueRange.transparent,
                    -1,
                    renderingLayerMask);

                DrawingSettings drawingSettings =
                    RenderingUtils.CreateDrawingSettings(
                        _shaderTags,
                        renderingData,
                        cameraData,
                        lightData,
                        SortingCriteria.CommonTransparent);

                RendererListParams rendererListParams = new(
                    renderingData.cullResults,
                    drawingSettings,
                    filteringSettings);

                // URPは同じRenderer Listを複数回実行できないため、各背景用に作成する。
                RendererListHandle blackRendererList =
                    renderGraph.CreateRendererList(rendererListParams);
                RendererListHandle whiteRendererList =
                    renderGraph.CreateRendererList(rendererListParams);

                if (!blackRendererList.IsValid() || !whiteRendererList.IsValid())
                {
                    return inputColor;
                }

                // まずOpaqueと同じ解像度・深度でレンダリングする。
                TextureDesc fullDescriptor =
                    renderGraph.GetTextureDesc(inputColor);

                fullDescriptor.format = GraphicsFormat.R16G16B16A16_SFloat;
                fullDescriptor.msaaSamples = MSAASamples.None;
                fullDescriptor.depthBufferBits = DepthBits.None;
                fullDescriptor.clearBuffer = false;

                // 黒背景用RenderTextureを生成する。
                fullDescriptor.name = names.Black;

                TextureHandle blackColor =
                    renderGraph.CreateTexture(fullDescriptor);

                // 白背景用RenderTextureを生成する。
                fullDescriptor.name = names.White;

                TextureHandle whiteColor =
                    renderGraph.CreateTexture(fullDescriptor);

                AddDrawPass(
                    renderGraph,
                    blackRendererList,
                    opaqueDepth,
                    blackColor,
                    Color.black,
                    names.DrawBlack);

                AddDrawPass(
                    renderGraph,
                    whiteRendererList,
                    opaqueDepth,
                    whiteColor,
                    Color.white,
                    names.DrawWhite);

                // 指定されたグループの解像度に縮小する。
                TextureDesc effectDescriptor = fullDescriptor;

                effectDescriptor.name = names.LowResolution;
                effectDescriptor.width = resolution.x;
                effectDescriptor.height = resolution.y;
                effectDescriptor.filterMode = FilterMode.Point;
                effectDescriptor.clearBuffer = false;

                TextureHandle effectColor =
                    renderGraph.CreateTexture(effectDescriptor);

                AddExtractPass(
                    renderGraph,
                    blackColor,
                    whiteColor,
                    effectColor,
                    resolution,
                    names.Extract);

                // 合成結果を保存するRenderTextureを生成する。
                TextureDesc outputDescriptor =
                    renderGraph.GetTextureDesc(inputColor);

                outputDescriptor.name = names.Composite;
                outputDescriptor.clearBuffer = false;
                outputDescriptor.msaaSamples = MSAASamples.None;
                outputDescriptor.depthBufferBits = DepthBits.None;

                TextureHandle outputColor =
                    renderGraph.CreateTexture(outputDescriptor);

                AddCompositePass(
                    renderGraph,
                    inputColor,
                    effectColor,
                    outputColor,
                    names.Composite);

                return outputColor;
            }

            /// <summary>
            /// 対象のRendererListを元のMaterialとBlend設定で描画する。
            /// </summary>
            private static void AddDrawPass(
                RenderGraph renderGraph,
                RendererListHandle rendererList,
                TextureHandle depth,
                TextureHandle color,
                Color clearColor,
                string passName)
            {
                using var builder =
                    renderGraph.AddRasterRenderPass<DrawPassData>(
                        passName,
                        out var passData);

                passData.RendererList = rendererList;
                passData.ClearColor = clearColor;

                builder.UseRendererList(rendererList);

                builder.SetRenderAttachment(
                    color,
                    0,
                    AccessFlags.WriteAll);

                // Opaque Depthは書き換えずに参照する。
                builder.SetRenderAttachmentDepth(
                    depth,
                    AccessFlags.Read);

                builder.UseAllGlobalTextures(true);
                builder.AllowPassCulling(false);

                builder.SetRenderFunc(
                    static (DrawPassData data, RasterGraphContext context) =>
                    {
                        context.cmd.ClearRenderTarget(
                            RTClearFlags.Color,
                            data.ClearColor,
                            1f,
                            0);

                        context.cmd.DrawRendererList(data.RendererList);
                    });
            }

            /// <summary>
            /// 黒・白背景の差から色の寄与と透過率を復元し、低解像度化する。
            /// </summary>
            private void AddExtractPass(
                RenderGraph renderGraph,
                TextureHandle blackColor,
                TextureHandle whiteColor,
                TextureHandle effectColor,
                Vector2Int resolution,
                string passName)
            {
                using var builder =
                    renderGraph.AddRasterRenderPass<ExtractPassData>(
                        passName,
                        out var passData);

                passData.Material = _material;

                passData.BlackColor = blackColor;
                passData.WhiteColor = whiteColor;

                passData.BlackTextureId = _blackTextureId;
                passData.WhiteTextureId = _whiteTextureId;
                passData.TexelSizeId = _texelSizeId;

                passData.TexelSize = new Vector4(
                    1f / resolution.x,
                    1f / resolution.y,
                    resolution.x,
                    resolution.y);

                builder.UseTexture(
                    blackColor,
                    AccessFlags.Read);

                builder.UseTexture(
                    whiteColor,
                    AccessFlags.Read);

                builder.SetRenderAttachment(
                    effectColor,
                    0,
                    AccessFlags.Write);

                builder.AllowGlobalStateModification(true);

                builder.SetRenderFunc(
                    static (ExtractPassData data, RasterGraphContext context) =>
                    {
                        // 各グループのTextureHandleを明示して別グループとの混線を防ぐ。
                        context.cmd.SetGlobalTexture(
                            data.BlackTextureId,
                            data.BlackColor);

                        context.cmd.SetGlobalTexture(
                            data.WhiteTextureId,
                            data.WhiteColor);

                        data.Material.SetVector(
                            data.TexelSizeId,
                            data.TexelSize);

                        data.Material.SetVector(
                            "_BlitScaleBias",
                            new Vector4(1f, 1f, 0f, 0f));

                        data.Material.SetFloat("_BlitMipLevel", 0f);

                        context.cmd.DrawProcedural(
                            Matrix4x4.identity,
                            data.Material,
                            0,
                            MeshTopology.Triangles,
                            3,
                            1);
                    });
            }

            /// <summary>
            /// Point Samplingで拡大した透明色を直前のColorへ合成する。
            /// </summary>
            private void AddCompositePass(
                RenderGraph renderGraph,
                TextureHandle inputColor,
                TextureHandle effectColor,
                TextureHandle outputColor,
                string passName)
            {
                using var builder =
                    renderGraph.AddRasterRenderPass<CompositePassData>(
                        passName,
                        out var passData);

                passData.Material = _material;
                passData.InputColor = inputColor;
                passData.EffectColor = effectColor;
                passData.EffectTextureId = _effectTextureId;

                builder.UseTexture(
                    inputColor,
                    AccessFlags.Read);

                builder.UseTexture(
                    effectColor,
                    AccessFlags.Read);

                builder.SetRenderAttachment(
                    outputColor,
                    0,
                    AccessFlags.Write);

                builder.AllowGlobalStateModification(true);

                builder.SetRenderFunc(
                    static (CompositePassData data, RasterGraphContext context) =>
                    {
                        context.cmd.SetGlobalTexture(
                            data.EffectTextureId,
                            data.EffectColor);

                        Blitter.BlitTexture(
                            context.cmd,
                            data.InputColor,
                            new Vector4(1f, 1f, 0f, 0f),
                            data.Material,
                            1);
                    });
            }
        }
    }
}
