using System;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal.Internal
{
    /// <summary>
    /// Renders a shadow map for the main Light.
    /// </summary>
    public partial class MainLightShadowCasterPass : ScriptableRenderPass
    {
        // Internal
        internal RTHandle m_MainLightShadowmapTexture;

        // Private
        private int m_RenderTargetWidth;
        private int m_RenderTargetHeight;
        private int m_ShadowCasterCascadesCount;
        private bool m_CreateEmptyShadowmap;
        private bool m_SetKeywordForEmptyShadowmap;
        private float m_CascadeBorder;
        private float m_MaxShadowDistanceSq;
        private RenderTextureDescriptor m_MainLightShadowDescriptor;
        private readonly Vector4[] m_CascadeSplitDistances;
        private readonly Matrix4x4[] m_MainLightShadowMatrices;
        private readonly ProfilingSampler m_ProfilingSetupSampler = new("Setup Main Shadowmap");
        private readonly ShadowSliceData[] m_CascadeSlices;

        // Constants and Statics
        private const int k_EmptyShadowMapDimensions = 1;
        private const int k_MaxCascades = 4;
        private const int k_ShadowmapBufferBits = 16;
        private const string k_MainLightShadowMapTextureName = "_MainLightShadowmapTexture";
        private static Vector4 s_EmptyShadowParams = new(0f, 0f, 1f, 0f);
        private static readonly Vector4 s_EmptyShadowmapSize = new(k_EmptyShadowMapDimensions, 1f / k_EmptyShadowMapDimensions, k_EmptyShadowMapDimensions, k_EmptyShadowMapDimensions);

#if URP_COMPATIBILITY_MODE
        private bool m_EmptyShadowmapNeedsClear;
        private RTHandle m_EmptyMainLightShadowmapTexture;
        private const string k_EmptyMainLightShadowMapTextureName = "_EmptyMainLightShadowmapTexture";
        private PassData m_PassData;
#endif


        // RenderGraph textures are camera-local. Only an imported, renderer-owned RTHandle
        // can be shared across the explicitly registered cameras in one frame.
        private RTHandle m_PixelSharedShadowmap;
        private static readonly ProfilingSampler s_ReusePixelShadowSampler = new("Reuse Pixel Main Light Shadowmap");
        private static readonly ShadowSliceData[] s_PixelSharedSlices = new ShadowSliceData[k_MaxCascades];
        private static readonly Vector4[] s_PixelSharedBiases = new Vector4[k_MaxCascades];
        private static RTHandle s_PixelSharedTexture;
        private static Camera s_PixelSharedCamera;
        private static Light s_PixelSharedLight;
        private static Matrix4x4 s_PixelSharedCullMatrix;
        private static Matrix4x4 s_PixelSharedLightMatrix;
        private static int s_PixelSharedLightCullingMask;
        private static uint s_PixelSharedLightRenderingLayers;
        private static LightShadows s_PixelSharedLightShadows;
        private static float s_PixelSharedLightNearPlane;
        private static bool s_PixelSharedUseRenderingLayers;
        private static float[] s_PixelSharedLayerCullDistances;
        private static int s_PixelSharedCullingMask;
        private static bool s_PixelSharedLayerCullSpherical;
        private static bool s_PixelSharedOcclusion;
        private static int s_PixelSharedWidth;
        private static int s_PixelSharedHeight;
        private static int s_PixelSharedCascadeCount;
        private static float s_PixelSharedMaxDistanceSq;
        private static float s_PixelSharedCascadeBorder;
        private static bool s_PixelSharedSoftShadows;

        internal static void ResetPixelShadowCache()
        {
            s_PixelSharedTexture = null;
            s_PixelSharedCamera = null;
            s_PixelSharedLight = null;
            s_PixelSharedLayerCullDistances = null;
        }

        private bool CanSharePixelShadow(UniversalCameraData cameraData, UniversalLightData lightData)
        {
            return !m_CreateEmptyShadowmap && !cameraData.xrRendering &&
                cameraData.cameraType == CameraType.Game && cameraData.renderType == CameraRenderType.Base &&
                PixelMainLightShadowSharing.CanShare(cameraData.camera) &&
                lightData.mainLightIndex >= 0 &&
                lightData.visibleLights[lightData.mainLightIndex].lightType == LightType.Directional &&
                lightData.visibleLights[lightData.mainLightIndex].light != null;
        }

        private static bool MatchingCullDistances(float[] a, float[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
                return false;

            for (int i = 0; i < a.Length; ++i)
                if (a[i] != b[i])
                    return false;

            return true;
        }

        private static bool MatchingShadowSlice(in ShadowSliceData a, in ShadowSliceData b)
        {
            if (!a.viewMatrix.Equals(b.viewMatrix) || !a.projectionMatrix.Equals(b.projectionMatrix) ||
                !a.shadowTransform.Equals(b.shadowTransform) ||
                a.offsetX != b.offsetX || a.offsetY != b.offsetY || a.resolution != b.resolution ||
                !a.splitData.cullingSphere.Equals(b.splitData.cullingSphere) ||
                a.splitData.shadowCascadeBlendCullingFactor != b.splitData.shadowCascadeBlendCullingFactor ||
                a.splitData.cullingPlaneCount != b.splitData.cullingPlaneCount)
                return false;

            for (int i = 0; i < a.splitData.cullingPlaneCount; ++i)
            {
                Plane planeA = a.splitData.GetCullingPlane(i);
                Plane planeB = b.splitData.GetCullingPlane(i);
                if (!planeA.normal.Equals(planeB.normal) || planeA.distance != planeB.distance)
                    return false;
            }

            return true;
        }

        private bool CanReusePixelShadow(UniversalCameraData cameraData, UniversalLightData lightData, UniversalShadowData shadowData)
        {
            if (s_PixelSharedTexture == null || s_PixelSharedCamera == null ||
                s_PixelSharedCamera == cameraData.camera || s_PixelSharedTexture.rt == null ||
                !s_PixelSharedTexture.rt.IsCreated())
                return false;

            Camera camera = cameraData.camera;
            int lightIndex = lightData.mainLightIndex;
            VisibleLight light = lightData.visibleLights[lightIndex];

            if (light.light != s_PixelSharedLight || !light.localToWorldMatrix.Equals(s_PixelSharedLightMatrix) ||
                light.light.cullingMask != s_PixelSharedLightCullingMask ||
                (uint)light.light.renderingLayerMask != s_PixelSharedLightRenderingLayers ||
                light.light.shadows != s_PixelSharedLightShadows ||
                light.light.shadowNearPlane != s_PixelSharedLightNearPlane ||
                UniversalRenderPipeline.asset.useRenderingLayers != s_PixelSharedUseRenderingLayers ||
                !camera.cullingMatrix.Equals(s_PixelSharedCullMatrix) ||
                camera.cullingMask != s_PixelSharedCullingMask ||
                camera.layerCullSpherical != s_PixelSharedLayerCullSpherical ||
                camera.useOcclusionCulling != s_PixelSharedOcclusion ||
                camera.scene != s_PixelSharedCamera.scene ||
                !MatchingCullDistances(camera.layerCullDistances, s_PixelSharedLayerCullDistances) ||
                m_RenderTargetWidth != s_PixelSharedWidth || m_RenderTargetHeight != s_PixelSharedHeight ||
                m_ShadowCasterCascadesCount != s_PixelSharedCascadeCount ||
                m_MaxShadowDistanceSq != s_PixelSharedMaxDistanceSq || m_CascadeBorder != s_PixelSharedCascadeBorder ||
                shadowData.supportsSoftShadows != s_PixelSharedSoftShadows)
                return false;

            // Reuse only if URP independently computed identical cascade layout and shadow biases.
            // Even within the same group, divergence must fall back to a regular shadow pass.
            for (int i = 0; i < m_ShadowCasterCascadesCount; ++i)
            {
                if (!MatchingShadowSlice(in m_CascadeSlices[i], in s_PixelSharedSlices[i]))
                    return false;

                Vector4 bias = ShadowUtils.GetShadowBias(ref light, lightIndex, shadowData,
                    m_CascadeSlices[i].projectionMatrix, m_CascadeSlices[i].resolution);
                if (!bias.Equals(s_PixelSharedBiases[i]))
                    return false;
            }

            return true;
        }

        private void PublishPixelShadow(PassData data)
        {
            Camera camera = data.cameraData.camera;
            int lightIndex = data.lightData.mainLightIndex;
            VisibleLight light = data.lightData.visibleLights[lightIndex];

            s_PixelSharedCamera = camera;
            s_PixelSharedLight = light.light;
            s_PixelSharedLightMatrix = light.localToWorldMatrix;
            s_PixelSharedLightCullingMask = light.light.cullingMask;
            s_PixelSharedLightRenderingLayers = (uint)light.light.renderingLayerMask;
            s_PixelSharedLightShadows = light.light.shadows;
            s_PixelSharedLightNearPlane = light.light.shadowNearPlane;
            s_PixelSharedUseRenderingLayers = UniversalRenderPipeline.asset.useRenderingLayers;
            s_PixelSharedCullMatrix = camera.cullingMatrix;
            s_PixelSharedCullingMask = camera.cullingMask;
            s_PixelSharedLayerCullSpherical = camera.layerCullSpherical;
            s_PixelSharedOcclusion = camera.useOcclusionCulling;
            s_PixelSharedLayerCullDistances = camera.layerCullDistances;
            s_PixelSharedWidth = m_RenderTargetWidth;
            s_PixelSharedHeight = m_RenderTargetHeight;
            s_PixelSharedCascadeCount = m_ShadowCasterCascadesCount;
            s_PixelSharedMaxDistanceSq = m_MaxShadowDistanceSq;
            s_PixelSharedCascadeBorder = m_CascadeBorder;
            s_PixelSharedSoftShadows = data.shadowData.supportsSoftShadows;

            for (int i = 0; i < m_ShadowCasterCascadesCount; ++i)
            {
                s_PixelSharedSlices[i] = m_CascadeSlices[i];
                s_PixelSharedBiases[i] = ShadowUtils.GetShadowBias(ref light, lightIndex, data.shadowData,
                    m_CascadeSlices[i].projectionMatrix, m_CascadeSlices[i].resolution);
            }

            // Publish only from the executed producer pass, never from graph recording alone.
            s_PixelSharedTexture = m_PixelSharedShadowmap;
        }

        // Classes
        private static class MainLightShadowConstantBuffer
        {
            public static readonly int _WorldToShadow = Shader.PropertyToID("_MainLightWorldToShadow");
            public static readonly int _ShadowParams = Shader.PropertyToID("_MainLightShadowParams");
            public static readonly int _CascadeShadowSplitSpheres0 = Shader.PropertyToID("_CascadeShadowSplitSpheres0");
            public static readonly int _CascadeShadowSplitSpheres1 = Shader.PropertyToID("_CascadeShadowSplitSpheres1");
            public static readonly int _CascadeShadowSplitSpheres2 = Shader.PropertyToID("_CascadeShadowSplitSpheres2");
            public static readonly int _CascadeShadowSplitSpheres3 = Shader.PropertyToID("_CascadeShadowSplitSpheres3");
            public static readonly int _CascadeShadowSplitSphereRadii = Shader.PropertyToID("_CascadeShadowSplitSphereRadii");
            public static readonly int _ShadowOffset0 = Shader.PropertyToID("_MainLightShadowOffset0");
            public static readonly int _ShadowOffset1 = Shader.PropertyToID("_MainLightShadowOffset1");
            public static readonly int _ShadowmapSize = Shader.PropertyToID("_MainLightShadowmapSize");
            public static readonly int _MainLightShadowmapID = Shader.PropertyToID(k_MainLightShadowMapTextureName);
        }

        private class PassData
        {
            internal bool emptyShadowmap;
            internal bool setKeywordForEmptyShadowmap;
            internal bool reusePixelShadow;
            internal bool producePixelShadow;
            internal UniversalRenderingData renderingData;
            internal UniversalCameraData cameraData;
            internal UniversalLightData lightData;
            internal UniversalShadowData shadowData;
            internal MainLightShadowCasterPass pass;
            internal TextureHandle shadowmapTexture;
            internal readonly RendererList[] shadowRendererLists = new RendererList[k_MaxCascades];
            internal readonly RendererListHandle[] shadowRendererListsHandle = new RendererListHandle[k_MaxCascades];
        }

        /// <summary>
        /// Creates a new <c>MainLightShadowCasterPass</c> instance.
        /// </summary>
        /// <param name="evt">The <c>RenderPassEvent</c> to use.</param>
        /// <seealso cref="RenderPassEvent"/>
        public MainLightShadowCasterPass(RenderPassEvent evt)
        {
            profilingSampler = new ProfilingSampler("Draw Main Light Shadowmap");
            renderPassEvent = evt;

            m_MainLightShadowMatrices = new Matrix4x4[k_MaxCascades + 1];
            m_CascadeSlices = new ShadowSliceData[k_MaxCascades];
            m_CascadeSplitDistances = new Vector4[k_MaxCascades];

#if URP_COMPATIBILITY_MODE
            m_PassData = new PassData();
            m_EmptyShadowmapNeedsClear = true;
#endif
        }

        /// <summary>
        /// Cleans up resources used by the pass.
        /// </summary>
        public void Dispose()
        {
            m_MainLightShadowmapTexture?.Release();
            if (s_PixelSharedTexture == m_PixelSharedShadowmap)
                ResetPixelShadowCache();
            m_PixelSharedShadowmap?.Release();
            m_PixelSharedShadowmap = null;

#if URP_COMPATIBILITY_MODE
            m_EmptyMainLightShadowmapTexture?.Release();
#endif
        }

        /// <summary>
        /// Sets up the pass.
        /// </summary>
        /// <param name="renderingData"></param>
        /// <returns>True if the pass should be enqueued, otherwise false.</returns>
        /// <seealso cref="RenderingData"/>
        public bool Setup(ref RenderingData renderingData)
        {
            ContextContainer frameData = renderingData.frameData;
            UniversalRenderingData universalRenderingData = frameData.Get<UniversalRenderingData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalLightData lightData = frameData.Get<UniversalLightData>();
            UniversalShadowData shadowData = frameData.Get<UniversalShadowData>();
            return Setup(universalRenderingData, cameraData, lightData, shadowData);
        }

        /// <summary>
        /// Sets up the pass.
        /// </summary>
        /// <param name="renderingData">Data containing rendering settings.</param>
        /// <param name="cameraData">Data containing camera settings.</param>
        /// <param name="lightData">Data containing light settings.</param>
        /// <param name="shadowData">Data containing shadow settings.</param>
        /// <returns>True if the pass should be enqueued, otherwise false.</returns>
        /// <seealso cref="RenderingData"/>
        public bool Setup(UniversalRenderingData renderingData, UniversalCameraData cameraData, UniversalLightData lightData, UniversalShadowData shadowData)
        {
            bool shadowsEnabled = shadowData.mainLightShadowsEnabled;
            bool shadowsSupported = shadowData.supportsMainLightShadows;

#if UNITY_EDITOR
            if (CoreUtils.IsSceneLightingDisabled(cameraData.camera))
                return false;
#endif

            using var profScope = new ProfilingScope(m_ProfilingSetupSampler);

            bool stripShadowsOffVariants = cameraData.renderer.stripShadowsOffVariants;

            Clear();
            int shadowLightIndex = lightData.mainLightIndex;
            if (shadowLightIndex == -1 || (cameraData.camera.targetTexture != null && cameraData.camera.targetTexture.format == RenderTextureFormat.Depth))
            {
                if (shadowsEnabled)
                    return SetupForEmptyRendering(stripShadowsOffVariants, shadowsEnabled, null, cameraData, shadowData);
                else
                    return false;
            }

            VisibleLight shadowLight = lightData.visibleLights[shadowLightIndex];
            Light light = shadowLight.light;
            if (shadowsSupported && light.shadows == LightShadows.None)
                return SetupForEmptyRendering(stripShadowsOffVariants, shadowsEnabled, light, cameraData, shadowData);

            if (!shadowsEnabled)
            {
                // If (realtime) shadows are disabled, but the light casts baked shadows, we need to do empty rendering to setup the _MainLightShadowParams uniform,
                // which is also used when sampling baked shadows. This allows for using baked shadows even when realtime shadows are completely disabled.
                if (light.shadows != LightShadows.None &&
                    light.bakingOutput.isBaked &&
                    light.bakingOutput.mixedLightingMode != MixedLightingMode.IndirectOnly &&
                    light.bakingOutput.lightmapBakeType == LightmapBakeType.Mixed)
                {
                    return SetupForEmptyRendering(stripShadowsOffVariants, shadowsEnabled, light, cameraData, shadowData);
                }

                return false;
            }

            if (!shadowsSupported)
                return SetupForEmptyRendering(stripShadowsOffVariants, shadowsEnabled, null, cameraData, shadowData);

            if (shadowLight.lightType != LightType.Directional)
            {
                Debug.LogWarning("Only directional lights are supported as main light.");
            }

            if (!renderingData.cullResults.GetShadowCasterBounds(shadowLightIndex, out Bounds _))
                return SetupForEmptyRendering(stripShadowsOffVariants, shadowsEnabled, light, cameraData, shadowData);

            m_ShadowCasterCascadesCount = shadowData.mainLightShadowCascadesCount;
            m_RenderTargetWidth = shadowData.mainLightRenderTargetWidth;
            m_RenderTargetHeight = shadowData.mainLightRenderTargetHeight;

            ref readonly URPLightShadowCullingInfos shadowCullingInfos = ref shadowData.visibleLightsShadowCullingInfos.UnsafeElementAt(shadowLightIndex);

            for (int cascadeIndex = 0; cascadeIndex < m_ShadowCasterCascadesCount; ++cascadeIndex)
            {
                ref readonly ShadowSliceData sliceData = ref shadowCullingInfos.slices.UnsafeElementAt(cascadeIndex);
                m_CascadeSplitDistances[cascadeIndex] = sliceData.splitData.cullingSphere;
                m_CascadeSlices[cascadeIndex] = sliceData;

                if (!shadowCullingInfos.IsSliceValid(cascadeIndex))
                    return SetupForEmptyRendering(stripShadowsOffVariants, shadowsEnabled, light, cameraData, shadowData);
            }

            UpdateTextureDescriptorIfNeeded();

            m_MaxShadowDistanceSq = cameraData.maxShadowDistance * cameraData.maxShadowDistance;
            m_CascadeBorder = shadowData.mainLightShadowCascadeBorder;
            m_CreateEmptyShadowmap = false;
#if URP_COMPATIBILITY_MODE
            useNativeRenderPass = true;
#endif

            return true;
        }

        private void UpdateTextureDescriptorIfNeeded()
        {
            if (   m_MainLightShadowDescriptor.width != m_RenderTargetWidth
                || m_MainLightShadowDescriptor.height != m_RenderTargetHeight
                || m_MainLightShadowDescriptor.depthBufferBits != k_ShadowmapBufferBits
                || m_MainLightShadowDescriptor.colorFormat != RenderTextureFormat.Shadowmap)
            {
                m_MainLightShadowDescriptor = new RenderTextureDescriptor(m_RenderTargetWidth, m_RenderTargetHeight, RenderTextureFormat.Shadowmap, k_ShadowmapBufferBits);
            }
        }

        bool SetupForEmptyRendering(bool stripShadowsOffVariants, bool shadowsEnabled, Light light, UniversalCameraData cameraData, UniversalShadowData shadowData)
        {
            if (!stripShadowsOffVariants)
                return false;

            m_CreateEmptyShadowmap = true;
#if URP_COMPATIBILITY_MODE
            useNativeRenderPass = false;
#endif

            m_SetKeywordForEmptyShadowmap = shadowsEnabled;

            // Even though there are not real-time shadows, the light might be using shadowmasks,
            // which is why we need to update the shadow parameters, for example so shadow strength can be used.

            if (light == null)
            {
                s_EmptyShadowParams = new Vector4(0, 0, 1, 0);
            }
            else
            {
                bool supportsSoftShadows = shadowData.supportsSoftShadows;
                float maxShadowDistanceSq = cameraData.maxShadowDistance;
                float mainLightShadowCascadeBorder = shadowData.mainLightShadowCascadeBorder;

                bool softShadows = light.shadows == LightShadows.Soft && supportsSoftShadows;
                float softShadowsProp = ShadowUtils.SoftShadowQualityToShaderProperty(light, softShadows);
                ShadowUtils.GetScaleAndBiasForLinearDistanceFade(maxShadowDistanceSq, mainLightShadowCascadeBorder, out float shadowFadeScale, out float shadowFadeBias);
                s_EmptyShadowParams =  new Vector4(light.shadowStrength, softShadowsProp, shadowFadeScale, shadowFadeBias);
            }

            return true;
        }

#if URP_COMPATIBILITY_MODE
        /// <inheritdoc />
        [Obsolete(DeprecationMessage.CompatibilityScriptingAPIObsoleteFrom2023_3)]
        public override void Configure(CommandBuffer cmd, RenderTextureDescriptor cameraTextureDescriptor)
        {
            // Disable obsolete warning for internal usage
            #pragma warning disable CS0618

            if (m_CreateEmptyShadowmap)
            {
                // Required for scene view camera(URP renderer not initialized)
                if (ShadowUtils.ShadowRTReAllocateIfNeeded(ref m_EmptyMainLightShadowmapTexture, k_EmptyShadowMapDimensions, k_EmptyShadowMapDimensions, k_ShadowmapBufferBits, name: k_EmptyMainLightShadowMapTextureName))
                    m_EmptyShadowmapNeedsClear = true;

                if (!m_EmptyShadowmapNeedsClear)
                    return;

                ConfigureTarget(m_EmptyMainLightShadowmapTexture);
                m_EmptyShadowmapNeedsClear = false;
            }
            else
            {
                ShadowUtils.ShadowRTReAllocateIfNeeded(ref m_MainLightShadowmapTexture, m_RenderTargetWidth, m_RenderTargetHeight, k_ShadowmapBufferBits, name: k_MainLightShadowMapTextureName);
                ConfigureTarget(m_MainLightShadowmapTexture);
            }

            ConfigureClear(ClearFlag.All, Color.black);

            #pragma warning restore CS0618
        }

        /// <inheritdoc/>
        [Obsolete(DeprecationMessage.CompatibilityScriptingAPIObsoleteFrom2023_3)]
        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            ContextContainer frameData = renderingData.frameData;
            UniversalRenderingData universalRenderingData = frameData.Get<UniversalRenderingData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalLightData lightData = frameData.Get<UniversalLightData>();
            UniversalShadowData shadowData = frameData.Get<UniversalShadowData>();

            RasterCommandBuffer rasterCommandBuffer = CommandBufferHelpers.GetRasterCommandBuffer(renderingData.commandBuffer);
            if (m_CreateEmptyShadowmap)
            {
                if (m_SetKeywordForEmptyShadowmap)
                    rasterCommandBuffer.EnableKeyword(ShaderGlobalKeywords.MainLightShadows);
                SetShadowParamsForEmptyShadowmap(rasterCommandBuffer);
                universalRenderingData.commandBuffer.SetGlobalTexture(MainLightShadowConstantBuffer._MainLightShadowmapID, m_EmptyMainLightShadowmapTexture.nameID);
                return;
            }

            InitPassData(ref m_PassData, universalRenderingData, cameraData, lightData, shadowData);
            InitRendererLists(ref m_PassData, context, default(RenderGraph), false);

            RenderMainLightCascadeShadowmap(rasterCommandBuffer, ref m_PassData, false);
            universalRenderingData.commandBuffer.SetGlobalTexture(MainLightShadowConstantBuffer._MainLightShadowmapID, m_MainLightShadowmapTexture.nameID);
        }
#endif

        void Clear()
        {
            for (int i = 0; i < m_MainLightShadowMatrices.Length; ++i)
                m_MainLightShadowMatrices[i] = Matrix4x4.identity;

            for (int i = 0; i < m_CascadeSplitDistances.Length; ++i)
                m_CascadeSplitDistances[i] = new Vector4(0.0f, 0.0f, 0.0f, 0.0f);

            for (int i = 0; i < m_CascadeSlices.Length; ++i)
                m_CascadeSlices[i].Clear();
        }

        internal static void SetShadowParamsForEmptyShadowmap(RasterCommandBuffer rasterCommandBuffer)
        {
            rasterCommandBuffer.SetGlobalVector(MainLightShadowConstantBuffer._ShadowmapSize, s_EmptyShadowmapSize);
            rasterCommandBuffer.SetGlobalVector(MainLightShadowConstantBuffer._ShadowParams, s_EmptyShadowParams);
        }

        void RenderMainLightCascadeShadowmap(RasterCommandBuffer cmd, ref PassData data, bool isRenderGraph)
        {
            var lightData = data.lightData;

            int shadowLightIndex = lightData.mainLightIndex;
            if (shadowLightIndex == -1)
                return;

            VisibleLight shadowLight = lightData.visibleLights[shadowLightIndex];

            using (new ProfilingScope(cmd, ProfilingSampler.Get(URPProfileId.MainLightShadow)))
            {
                // Need to start by setting the Camera position and worldToCamera Matrix as that is not set for passes executed before normal rendering
                ShadowUtils.SetCameraPosition(cmd, data.cameraData.worldSpaceCameraPos);

                // For non-RG, need set the worldToCamera Matrix as that is not set for passes executed before normal rendering,
                // otherwise shadows will behave incorrectly when Scene and Game windows are open at the same time (UUM-63267).
                if (!isRenderGraph)
                    ShadowUtils.SetWorldToCameraAndCameraToWorldMatrices(cmd, data.cameraData.GetViewMatrix());

                for (int cascadeIndex = 0; cascadeIndex < m_ShadowCasterCascadesCount; ++cascadeIndex)
                {
                    Vector4 shadowBias = ShadowUtils.GetShadowBias(ref shadowLight, shadowLightIndex, data.shadowData, m_CascadeSlices[cascadeIndex].projectionMatrix, m_CascadeSlices[cascadeIndex].resolution);
                    ShadowUtils.SetupShadowCasterConstantBuffer(cmd, ref shadowLight, shadowBias);
                    cmd.SetKeyword(ShaderGlobalKeywords.CastingPunctualLightShadow, false);
                    RendererList shadowRendererList = isRenderGraph? data.shadowRendererListsHandle[cascadeIndex] : data.shadowRendererLists[cascadeIndex];
                    ShadowUtils.RenderShadowSlice(cmd, ref m_CascadeSlices[cascadeIndex], ref shadowRendererList, m_CascadeSlices[cascadeIndex].projectionMatrix, m_CascadeSlices[cascadeIndex].viewMatrix);
                }

                SetMainLightShadowKeywordsAndConstants(cmd, ref shadowLight, data.shadowData);
            }
        }

        private void SetMainLightShadowKeywordsAndConstants(RasterCommandBuffer cmd, ref VisibleLight shadowLight, UniversalShadowData shadowData)
        {
            shadowData.isKeywordSoftShadowsEnabled = shadowLight.light.shadows == LightShadows.Soft && shadowData.supportsSoftShadows;
            cmd.SetKeyword(ShaderGlobalKeywords.MainLightShadows, shadowData.mainLightShadowCascadesCount == 1);
            cmd.SetKeyword(ShaderGlobalKeywords.MainLightShadowCascades, shadowData.mainLightShadowCascadesCount > 1);
            ShadowUtils.SetSoftShadowQualityShaderKeywords(cmd, shadowData);
            SetupMainLightShadowReceiverConstants(cmd, ref shadowLight, shadowData);
        }

        void SetupMainLightShadowReceiverConstants(RasterCommandBuffer cmd, ref VisibleLight shadowLight, UniversalShadowData shadowData)
        {
            Light light = shadowLight.light;
            bool softShadows = shadowLight.light.shadows == LightShadows.Soft && shadowData.supportsSoftShadows;

            int cascadeCount = m_ShadowCasterCascadesCount;
            for (int i = 0; i < cascadeCount; ++i)
                m_MainLightShadowMatrices[i] = m_CascadeSlices[i].shadowTransform;

            // We setup and additional a no-op WorldToShadow matrix in the last index
            // because the ComputeCascadeIndex function in Shadows.hlsl can return an index
            // out of bounds. (position not inside any cascade) and we want to avoid branching
            Matrix4x4 noOpShadowMatrix = Matrix4x4.zero;
            noOpShadowMatrix.m22 = (SystemInfo.usesReversedZBuffer) ? 1.0f : 0.0f;
            for (int i = cascadeCount; i <= k_MaxCascades; ++i)
                m_MainLightShadowMatrices[i] = noOpShadowMatrix;

            float invShadowAtlasWidth = 1.0f / m_RenderTargetWidth;
            float invShadowAtlasHeight = 1.0f / m_RenderTargetHeight;
            float invHalfShadowAtlasWidth = 0.5f * invShadowAtlasWidth;
            float invHalfShadowAtlasHeight = 0.5f * invShadowAtlasHeight;
            float softShadowsProp = ShadowUtils.SoftShadowQualityToShaderProperty(light, softShadows);

            ShadowUtils.GetScaleAndBiasForLinearDistanceFade(m_MaxShadowDistanceSq, m_CascadeBorder, out float shadowFadeScale, out float shadowFadeBias);

            cmd.SetGlobalMatrixArray(MainLightShadowConstantBuffer._WorldToShadow, m_MainLightShadowMatrices);
            cmd.SetGlobalVector(MainLightShadowConstantBuffer._ShadowParams,
                new Vector4(light.shadowStrength, softShadowsProp, shadowFadeScale, shadowFadeBias));

            if (m_ShadowCasterCascadesCount > 1)
            {
                cmd.SetGlobalVector(MainLightShadowConstantBuffer._CascadeShadowSplitSpheres0,
                    m_CascadeSplitDistances[0]);
                cmd.SetGlobalVector(MainLightShadowConstantBuffer._CascadeShadowSplitSpheres1,
                    m_CascadeSplitDistances[1]);
                cmd.SetGlobalVector(MainLightShadowConstantBuffer._CascadeShadowSplitSpheres2,
                    m_CascadeSplitDistances[2]);
                cmd.SetGlobalVector(MainLightShadowConstantBuffer._CascadeShadowSplitSpheres3,
                    m_CascadeSplitDistances[3]);
                cmd.SetGlobalVector(MainLightShadowConstantBuffer._CascadeShadowSplitSphereRadii, new Vector4(
                    m_CascadeSplitDistances[0].w * m_CascadeSplitDistances[0].w,
                    m_CascadeSplitDistances[1].w * m_CascadeSplitDistances[1].w,
                    m_CascadeSplitDistances[2].w * m_CascadeSplitDistances[2].w,
                    m_CascadeSplitDistances[3].w * m_CascadeSplitDistances[3].w));
            }

            // Inside shader soft shadows are controlled through global keyword.
            // If any additional light has soft shadows it will force soft shadows on main light too.
            // As it is not trivial finding out which additional light has soft shadows, we will pass main light properties if soft shadows are supported.
            // This workaround will be removed once we will support soft shadows per light.
            if (shadowData.supportsSoftShadows)
            {
                cmd.SetGlobalVector(MainLightShadowConstantBuffer._ShadowOffset0,
                    new Vector4(-invHalfShadowAtlasWidth, -invHalfShadowAtlasHeight,
                        invHalfShadowAtlasWidth, -invHalfShadowAtlasHeight));
                cmd.SetGlobalVector(MainLightShadowConstantBuffer._ShadowOffset1,
                    new Vector4(-invHalfShadowAtlasWidth, invHalfShadowAtlasHeight,
                        invHalfShadowAtlasWidth, invHalfShadowAtlasHeight));

                cmd.SetGlobalVector(MainLightShadowConstantBuffer._ShadowmapSize, new Vector4(invShadowAtlasWidth,
                    invShadowAtlasHeight,
                    m_RenderTargetWidth, m_RenderTargetHeight));
            }
        }

        private void InitPassData(
            ref PassData passData,
            UniversalRenderingData renderingData,
            UniversalCameraData cameraData,
            UniversalLightData lightData,
            UniversalShadowData shadowData)
        {
            passData.pass = this;
            passData.emptyShadowmap = m_CreateEmptyShadowmap;
            passData.setKeywordForEmptyShadowmap = m_SetKeywordForEmptyShadowmap;
            passData.renderingData = renderingData;
            passData.cameraData = cameraData;
            passData.lightData = lightData;
            passData.shadowData = shadowData;
        }

        private void InitRendererLists(ref PassData passData, ScriptableRenderContext context, RenderGraph renderGraph, bool useRenderGraph)
        {
            int shadowLightIndex = passData.lightData.mainLightIndex;
            if (!m_CreateEmptyShadowmap && shadowLightIndex != -1)
            {
                ShadowDrawingSettings settings = new (passData.renderingData.cullResults, shadowLightIndex) {
                    useRenderingLayerMaskTest = UniversalRenderPipeline.asset.useRenderingLayers
                };

                for (int cascadeIndex = 0; cascadeIndex < m_ShadowCasterCascadesCount; ++cascadeIndex)
                {
                    if (useRenderGraph)
                        passData.shadowRendererListsHandle[cascadeIndex] = renderGraph.CreateShadowRendererList(ref settings);
                    else
                        passData.shadowRendererLists[cascadeIndex] = context.CreateShadowRendererList(ref settings);
                }
            }
        }

        internal TextureHandle Render(RenderGraph graph, ContextContainer frameData)
        {
            UniversalRenderingData renderingData = frameData.Get<UniversalRenderingData>();
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            UniversalLightData lightData = frameData.Get<UniversalLightData>();
            UniversalShadowData shadowData = frameData.Get<UniversalShadowData>();

            bool canShare = CanSharePixelShadow(cameraData, lightData);
            bool reuse = canShare && CanReusePixelShadow(cameraData, lightData, shadowData);
            bool produce = canShare && PixelMainLightShadowSharing.CanProduce(cameraData.camera) &&
                s_PixelSharedTexture == null;
            TextureHandle shadowTexture;

            using (var builder = graph.AddRasterRenderPass<PassData>(
                reuse ? "Reuse Pixel Main Light Shadowmap" : passName, out var passData,
                reuse ? s_ReusePixelShadowSampler : profilingSampler))
            {
                InitPassData(ref passData, renderingData, cameraData, lightData, shadowData);
                passData.reusePixelShadow = reuse;
                passData.producePixelShadow = produce;

                if (reuse)
                {
                    // Keep the producer's depth contents. Rebind the resource and receiver
                    // constants for this camera; do not submit any shadow renderer lists.
                    shadowTexture = graph.ImportTexture(s_PixelSharedTexture, new ImportResourceParams
                    {
                        clearOnFirstUse = false,
                        discardOnLastUse = false
                    });
                    builder.UseTexture(shadowTexture, AccessFlags.Read);
                }
                else if (!m_CreateEmptyShadowmap)
                {
                    InitRendererLists(ref passData, default(ScriptableRenderContext), graph, true);
                    for (int cascadeIndex = 0; cascadeIndex < m_ShadowCasterCascadesCount; ++cascadeIndex)
                        builder.UseRendererList(passData.shadowRendererListsHandle[cascadeIndex]);

                    if (produce)
                    {
                        ShadowUtils.ShadowRTReAllocateIfNeeded(ref m_PixelSharedShadowmap,
                            m_RenderTargetWidth, m_RenderTargetHeight, k_ShadowmapBufferBits,
                            name: k_MainLightShadowMapTextureName + "_PixelShared");
                        shadowTexture = graph.ImportTexture(m_PixelSharedShadowmap, new ImportResourceParams
                        {
                            clearOnFirstUse = true,
                            discardOnLastUse = false
                        });
                        builder.AllowPassCulling(false);
                    }
                    else
                    {
                        shadowTexture = UniversalRenderer.CreateRenderGraphTexture(graph, m_MainLightShadowDescriptor,
                            k_MainLightShadowMapTextureName, true,
                            ShadowUtils.m_ForceShadowPointSampling ? FilterMode.Point : FilterMode.Bilinear);
                    }

                    builder.SetRenderAttachmentDepth(shadowTexture, AccessFlags.Write);
                }
                else
                {
                    shadowTexture = graph.defaultResources.defaultShadowTexture;
                }

                builder.AllowGlobalStateModification(true);

                if (shadowTexture.IsValid())
                    builder.SetGlobalTextureAfterPass(shadowTexture, MainLightShadowConstantBuffer._MainLightShadowmapID);

                builder.SetRenderFunc((PassData data, RasterGraphContext context) =>
                {
                    RasterCommandBuffer rasterCommandBuffer = context.cmd;
                    if (data.reusePixelShadow)
                    {
                        ShadowUtils.SetCameraPosition(rasterCommandBuffer, data.cameraData.worldSpaceCameraPos);
                        VisibleLight light = data.lightData.visibleLights[data.lightData.mainLightIndex];
                        data.pass.SetMainLightShadowKeywordsAndConstants(rasterCommandBuffer, ref light, data.shadowData);
                    }
                    else if (!data.emptyShadowmap)
                    {
                        data.pass.RenderMainLightCascadeShadowmap(rasterCommandBuffer, ref data, true);
                        if (data.producePixelShadow)
                            data.pass.PublishPixelShadow(data);
                    }
                    else
                    {
                        if (data.setKeywordForEmptyShadowmap)
                            rasterCommandBuffer.EnableKeyword(ShaderGlobalKeywords.MainLightShadows);
                        SetShadowParamsForEmptyShadowmap(rasterCommandBuffer);
                    }
                });
            }

            return shadowTexture;
        }
    };
}
