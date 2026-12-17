using System.Collections.Generic;
using Project.InGame.Boss;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Project.Rendering.Pixel
{
    /// <summary>
    /// 合成後の深度でコアの可視性を確認し、Bloomの前に予告光を加算する。
    /// </summary>
    public sealed class BossCoreStreakRendererFeature : ScriptableRendererFeature
    {
        [SerializeField] private Shader streakShader;
        [Header("Streak")]
        [SerializeField, ColorUsage(false, true)] private Color streakColor = new(1f, 0.27f, 0.045f);
        [SerializeField, Range(0.02f, 0.2f)]
        [Tooltip("16:9表示での画面幅に対する、ストリークの片側の長さ。")]
        private float streakLength = 0.085f;
        [SerializeField, Min(0.0001f)] private float streakWidth = 0.0022f;
        [SerializeField, Min(0f)] private float streakIntensity = 2.2f;
        [SerializeField, Min(0.0001f)] private float glowWidth = 0.009f;
        [SerializeField, Min(0f)] private float glowIntensity = 0.9f;
        [SerializeField, Tooltip("横軸は演出全体の進行度、縦軸はストリーク長さの倍率です。")]
        private AnimationCurve streakExpansionCurve = new(
            new Keyframe(0f, 0.12f), new Keyframe(0.34f, 1f), new Keyframe(1f, 0.35f));

        private Material material;
        private StreakPass pass;

        public override void Create()
        {
            CoreUtils.Destroy(material);
            material = streakShader != null ? CoreUtils.CreateEngineMaterial(streakShader) : null;
            pass = material != null ? new StreakPass(material, this) : null;
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var cameraData = renderingData.cameraData;
            if (pass == null || cameraData.cameraType != CameraType.Game ||
                !cameraData.camera.CompareTag("MainCamera") || !pass.CollectRegions(cameraData.camera))
                return;

            renderer.EnqueuePass(pass);
        }

        protected override void Dispose(bool disposing) => CoreUtils.Destroy(material);

        private sealed class StreakPass : ScriptableRenderPass
        {
            // シェーダーのCORE_TILE_SIZEと同じ値。周辺の可視ピクセルをコアごとに格納する。
            private const int TileSize = 16;
            private const int AtlasColumns = 8;
            private static readonly int DepthId = Shader.PropertyToID("_BossCoreWarningDepth");
            private static readonly int ViewProjectionId = Shader.PropertyToID("_BossCoreWarningVP");
            private static readonly int AtlasSizeId = Shader.PropertyToID("_BossCoreWarningAtlasSize");
            private static readonly int TileId = Shader.PropertyToID("_BossCoreWarningTile");
            private static readonly int GridId = Shader.PropertyToID("_BossCoreWarningGrid");
            private static readonly int AtlasId = Shader.PropertyToID("_BossCoreWarningAtlas");
            private static readonly int CenterId = Shader.PropertyToID("_BossCoreWarningCenter");
            private static readonly int ShapeId = Shader.PropertyToID("_BossCoreWarningShape");
            private static readonly int ColorId = Shader.PropertyToID("_BossCoreStreakColor");
            private static readonly int IntensityId = Shader.PropertyToID("_BossCoreStreakIntensity");

            private readonly List<BossAttackTelegraph.CoreRegion> regions = new(AtlasColumns);
            private readonly List<CoreDraw> draws = new(AtlasColumns);
            private readonly MaterialPropertyBlock properties = new();
            private readonly Material material;
            private readonly BossCoreStreakRendererFeature settings;

            private struct CoreDraw
            {
                public Renderer Renderer;
                public int SubMeshCount;
                public Vector4 Tile;
                public Vector4 Grid;
                public Vector4 Center;
                public Vector4 Shape;
            }

            private sealed class MaskData
            {
                public Material Material;
                public TextureHandle Depth;
                public RenderTextureSubElement DepthElement;
                public Matrix4x4 ViewProjection;
                public Vector4 AtlasSize;
                public List<CoreDraw> Draws;
            }

            private sealed class StreakData
            {
                public Material Material;
                public TextureHandle Atlas;
                public List<CoreDraw> Draws;
                public MaterialPropertyBlock Properties;
                public Color Color;
                public Vector4 Intensity;
            }

            public StreakPass(Material material, BossCoreStreakRendererFeature settings)
            {
                this.material = material;
                this.settings = settings;
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                requiresIntermediateTexture = true;
            }

            public bool CollectRegions(Camera camera)
            {
                BossAttackTelegraph.CollectWarningCoreRegions(camera, regions);
                return regions.Count > 0;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                TextureHandle color = resources.activeColorTexture;
                if (resources.isActiveTargetBackBuffer || !color.IsValid())
                    return;

                var opaque = frameData.Contains<PixelOpaqueFrameData>() ? frameData.Get<PixelOpaqueFrameData>() : null;
                bool pixelated = opaque != null && opaque.Depth.IsValid();
                TextureHandle depth = pixelated ? opaque.Depth : resources.activeDepthTexture;
                if (!depth.IsValid())
                    return;

                UniversalCameraData camera = frameData.Get<UniversalCameraData>();
                var size = new Vector2Int(camera.cameraTargetDescriptor.width, camera.cameraTargetDescriptor.height);
                // Camera Colorは中間RTなので、深度を描画したときと同じGPU投影を使う。
                Matrix4x4 viewProjection = GL.GetGPUProjectionMatrix(camera.GetProjectionMatrix(), true) * camera.GetViewMatrix();
                PrepareDraws(pixelated ? opaque : null, size, viewProjection);
                if (draws.Count == 0)
                    return;

                int columns = Mathf.Min(draws.Count, AtlasColumns);
                int rows = (draws.Count + AtlasColumns - 1) / AtlasColumns;
                int atlasWidth = columns * TileSize;
                int atlasHeight = rows * TileSize;
                TextureHandle atlas = renderGraph.CreateTexture(new TextureDesc(atlasWidth, atlasHeight)
                {
                    name = "Boss Core Visibility Atlas",
                    colorFormat = GraphicsFormat.R8_UNorm,
                    clearBuffer = true,
                    clearColor = Color.clear
                });

                using (var builder = renderGraph.AddRasterRenderPass<MaskData>("Boss Core Visibility", out var data))
                {
                    data.Material = material;
                    data.Depth = depth;
                    data.DepthElement = pixelated ? RenderTextureSubElement.Color : RenderTextureSubElement.Depth;
                    data.ViewProjection = viewProjection;
                    data.AtlasSize = new Vector4(1f / atlasWidth, 1f / atlasHeight);
                    data.Draws = draws;
                    builder.UseTexture(depth, AccessFlags.Read);
                    builder.SetRenderAttachment(atlas, 0, AccessFlags.Write);
                    builder.AllowGlobalStateModification(true);
                    builder.SetRenderFunc(static (MaskData passData, RasterGraphContext context) =>
                    {
                        var cmd = context.cmd;
                        cmd.SetGlobalTexture(DepthId, passData.Depth, passData.DepthElement);
                        cmd.SetGlobalMatrix(ViewProjectionId, passData.ViewProjection);
                        cmd.SetGlobalVector(AtlasSizeId, passData.AtlasSize);
                        foreach (CoreDraw draw in passData.Draws)
                        {
                            cmd.SetGlobalVector(TileId, draw.Tile);
                            cmd.SetGlobalVector(GridId, draw.Grid);
                            for (int submesh = 0; submesh < draw.SubMeshCount; submesh++)
                                cmd.DrawRenderer(draw.Renderer, passData.Material, submesh, 0);
                        }
                    });
                }

                using (var builder = renderGraph.AddRasterRenderPass<StreakData>("Boss Core Streak", out var data))
                {
                    data.Material = material;
                    data.Atlas = atlas;
                    data.Draws = draws;
                    data.Properties = properties;
                    data.Color = settings.streakColor;
                    data.Intensity = new Vector4(settings.streakIntensity, settings.glowIntensity);
                    builder.UseTexture(atlas, AccessFlags.Read);
                    // 加算ブレンドで合成済みのCamera Colorをその場で更新する。
                    builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
                    builder.SetRenderFunc(static (StreakData passData, RasterGraphContext context) =>
                    {
                        var block = passData.Properties;
                        block.SetTexture(AtlasId, passData.Atlas);
                        block.SetColor(ColorId, passData.Color);
                        block.SetVector(IntensityId, passData.Intensity);
                        foreach (CoreDraw draw in passData.Draws)
                        {
                            block.SetVector(TileId, draw.Tile);
                            block.SetVector(GridId, draw.Grid);
                            block.SetVector(CenterId, draw.Center);
                            block.SetVector(ShapeId, draw.Shape);
                            context.cmd.DrawProcedural(Matrix4x4.identity, passData.Material, 1,
                                MeshTopology.Triangles, 6, 1, block);
                        }
                    });
                }
            }

            private void PrepareDraws(PixelOpaqueFrameData opaque, Vector2Int size, Matrix4x4 viewProjection)
            {
                draws.Clear();
                float uvYSign = SystemInfo.graphicsUVStartsAtTop ? -1f : 1f;
                float aspect = (float)size.x / size.y;
                foreach (var region in regions)
                {
                    Renderer renderer = region.Renderer;
                    Vector2Int grid = size;
                    if (opaque != null)
                    {
                        uint layers = renderer.renderingLayerMask;
                        if ((layers & PixelRenderingLayerMask.NEAR) != 0)
                            grid = opaque.NearResolution;
                        else if ((layers & PixelRenderingLayerMask.MIDDLE) != 0)
                            grid = opaque.MiddleResolution;
                        else if ((layers & PixelRenderingLayerMask.FAR) != 0)
                            grid = opaque.FarResolution;
                        else
                            continue;
                    }

                    Vector3 center = region.Center;
                    Vector4 clip = viewProjection * new Vector4(center.x, center.y, center.z, 1f);
                    Vector2 uv = new(0.5f + 0.5f * clip.x / clip.w, 0.5f + uvYSign * 0.5f * clip.y / clip.w);
                    Vector2Int pixel = new(Mathf.FloorToInt(uv.x * grid.x), Mathf.FloorToInt(uv.y * grid.y));
                    int index = draws.Count;
                    var expansion = settings.streakExpansionCurve;
                    float scale = expansion == null || expansion.length == 0 ? 1f : Mathf.Max(0f, expansion.Evaluate(region.Progress));
                    if (opaque != null)
                        uv = new Vector2((pixel.x + 0.5f) / grid.x, (pixel.y + 0.5f) / grid.y);

                    draws.Add(new CoreDraw
                    {
                        Renderer = renderer,
                        SubMeshCount = region.SubMeshCount,
                        Tile = new Vector4(index % AtlasColumns * TileSize, index / AtlasColumns * TileSize,
                            pixel.x - TileSize / 2, pixel.y - TileSize / 2),
                        Grid = new Vector4(grid.x, grid.y, 1f / grid.x, 1f / grid.y),
                        Center = new Vector4(uv.x, uv.y, region.Strength, opaque != null ? 1f : 0f),
                        Shape = new Vector4(settings.streakLength * (16f / 9f) * scale,
                            settings.streakWidth, settings.glowWidth, aspect)
                    });
                }
            }
        }
    }
}
