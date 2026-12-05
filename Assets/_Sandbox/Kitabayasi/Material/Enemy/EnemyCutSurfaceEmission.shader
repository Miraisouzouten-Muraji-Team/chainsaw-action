Shader "Kitabayasi/Enemy Cut Surface Emission"
{
    Properties
    {
        _CenterColor("Center Color", Color) = (1, 1, 1, 1)
        _InnerColor("Inner Color", Color) = (1, 0.964706, 0.690196, 1)
        _HotColor("Hot Color", Color) = (1, 0.854902, 0, 1)
        _MiddleColor("Middle Color", Color) = (1, 0.521569, 0, 1)
        _OuterColor("Outer Color", Color) = (1, 0.133333, 0, 1)
        _BoundaryColor("Boundary Color", Color) = (0.650980, 0.035294, 0, 1)
        _EmissionIntensity("Emission Intensity", Range(0, 16)) = 4
        [HDR] _EdgeEmissionColor("Edge Emission Color", Color) = (1, 0.682353, 0.149020, 1)
        _EdgeEmissionIntensity("Edge Emission Intensity", Range(0, 16)) = 5
        _EdgeWidth("Edge Width (fraction of interior depth)", Range(0, 1)) = 0.1
        _NoiseScale("Noise Scale", Range(0, 64)) = 12
        _NoiseStrength("Noise Strength", Range(0, 0.5)) = 0.18
        [HideInInspector] [PerRendererData] _CutBoundaryData("Cut Boundary Data", 2D) = "black" {}
        [HideInInspector] _HasCutBoundaryData("Has Cut Boundary Data", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }
        Cull Back
        ZWrite On

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _CenterColor, _InnerColor, _HotColor, _MiddleColor, _OuterColor, _BoundaryColor;
            float4 _EdgeEmissionColor;
            float _EmissionIntensity, _EdgeEmissionIntensity, _EdgeWidth, _NoiseScale, _NoiseStrength;
            float _HasCutBoundaryData;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "CutSurfaceEmission"
            Tags { "LightMode" = "UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex CutVertex
            #pragma fragment CutFragment
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            TEXTURE2D(_CutBoundaryData);

            struct CutAttributes
            {
                float4 positionOS : POSITION;
                float3 emissionUv : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct CutVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 planePosition : TEXCOORD0;
                nointerpolation uint region : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CutVaryings CutVertex(CutAttributes input)
            {
                CutVaryings output = (CutVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.planePosition = input.emissionUv.xy;
                output.region = (uint)input.emissionUv.z;
                return output;
            }

            float4 ReadBoundary(uint index)
            {
                // CutSurfaceEmissionData.TextureWidth = 256。小さい1行テクスチャでも論理索引は同じ。
                return LOAD_TEXTURE2D(_CutBoundaryData, int2(index & 255u, index >> 8u));
            }

            float BoundaryDistance(float2 planePosition, uint2 treeRange, float distanceScale, float saturationDistance)
            {
                uint node = treeRange.x;
                uint end = treeRange.y;
                float planeLimit = saturationDistance / distanceScale;
                // 二乗と正規化の丸めで閾値内の辺を落とさないよう、上限を外側へ広げる。
                float best = min(1e30, max(1e-30, planeLimit * planeLimit) * 1.000002);
                [loop]
                while (node < end)
                {
                    int control = (int)ReadBoundary(node++).x;
                    if (control > 0)
                    {
                        float4 bounds = ReadBoundary(node++);
                        float2 delta = max(0.0, max(bounds.xy - planePosition, planePosition - bounds.zw));
                        if (dot(delta, delta) >= best)
                            node = (uint)control;
                        continue;
                    }

                    [loop]
                    for (int i = 0; i < -control; i++)
                    {
                        float4 endpoints = ReadBoundary(node++);
                        float2 relative = planePosition - endpoints.xy;
                        float2 edge = endpoints.zw - endpoints.xy;
                        float t = saturate(dot(relative, edge) / max(dot(edge, edge), 1e-30));
                        float2 delta = relative - t * edge;
                        best = min(best, dot(delta, delta));
                    }
                }
                return min(saturationDistance, sqrt(best) * distanceScale);
            }

            float2 NoiseGradient(float xHash, float y)
            {
                // Shader GraphのGradient Noiseと同じ格子ハッシュを使う。
                float hash = xHash + y;
                hash = (34.0 * hash + 1.0) * hash;
                hash -= floor(hash / 289.0) * 289.0;
                hash = frac(hash / 41.0) * 2.0 - 1.0;
                return normalize(float2(hash - floor(hash + 0.5), abs(hash) - 0.5));
            }

            float GradientNoise(float2 noisePosition)
            {
                float2 cell = floor(noisePosition);
                float2 local = noisePosition - cell;
                // 4隅で共有する2列・2行の折り返しと、列ごとの第1段ハッシュを先に求める。
                float2 x = cell.xx + float2(0.0, 1.0);
                float2 y = cell.yy + float2(0.0, 1.0);
                x -= floor(x / 289.0) * 289.0;
                y -= floor(y / 289.0) * 289.0;
                float2 xHash = (34.0 * x + 1.0) * x;
                xHash -= floor(xHash / 289.0) * 289.0;
                float2 blend = local * local * local * (local * (local * 6.0 - 15.0) + 10.0);
                float a = dot(NoiseGradient(xHash.x, y.x), local);
                float b = dot(NoiseGradient(xHash.y, y.x), local - float2(1, 0));
                float c = dot(NoiseGradient(xHash.x, y.y), local - float2(0, 1));
                float d = dot(NoiseGradient(xHash.y, y.y), local - float2(1, 1));
                return lerp(lerp(a, b, blend.x), lerp(c, d, blend.x), blend.y);
            }

            float3 HeatGradient(float gradient)
            {
                float stop = 5.0 * gradient;
                float t = smoothstep(0.0, 1.0, stop - min(floor(stop), 4.0));
                if (stop < 2.0)
                {
                    if (stop < 1.0) return lerp(_CenterColor.rgb, _InnerColor.rgb, t);
                    return lerp(_InnerColor.rgb, _HotColor.rgb, t);
                }
                if (stop < 4.0)
                {
                    if (stop < 3.0) return lerp(_HotColor.rgb, _MiddleColor.rgb, t);
                    return lerp(_MiddleColor.rgb, _OuterColor.rgb, t);
                }
                return lerp(_OuterColor.rgb, _BoundaryColor.rgb, t);
            }

            void CutFragment(CutVaryings input, out float4 color : SV_Target0
                #ifdef _WRITE_RENDERING_LAYERS
                , out uint renderingLayers : SV_Target1
                #endif
            )
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                #ifdef _WRITE_RENDERING_LAYERS
                    renderingLayers = EncodeMeshRenderingLayer();
                #endif

                float3 heat = _OuterColor.rgb;
                if (input.region != 0u && _HasCutBoundaryData > 0.5)
                {
                    uint header = input.region * 2u - 1u;
                    float4 region = ReadBoundary(header);
                    if (!isfinite(region.z) || region.z <= 0.0)
                    {
                        color = float4(heat, 1.0);
                        return;
                    }

                    uint2 treeRange = (uint2)ReadBoundary(header + 1u).xy;
                    float edgeWidth = max(_EdgeWidth, 1e-5);
                    float distance = BoundaryDistance(input.planePosition, treeRange, region.z, max(1.0, edgeWidth));
                    float gradient = saturate(1.0 - distance);
                    float2 noiseUv = (input.planePosition - region.xy) * (region.w * _NoiseScale);
                    float noise = GradientNoise(noiseUv) + 0.45 * GradientNoise(noiseUv * 2.37 + float2(13.7, 4.1));
                    float variation = noise * _NoiseStrength;
                    // ムラは中間帯を主に変化させ、中心色と境界色を保つ。
                    gradient = saturate(gradient + 4.0 * gradient * (1.0 - gradient) * variation);
                    float hot = 1.0 - gradient;
                    float emission = _EmissionIntensity * (0.02 + 0.98 * hot * hot * hot);
                    heat = HeatGradient(gradient) * (1.0 + emission * (1.0 + variation));
                    float rim = _EdgeWidth > 0.0 ? 1.0 - smoothstep(0.0, edgeWidth, distance) : 0.0;
                    heat += _EdgeEmissionColor.rgb * (_EdgeEmissionIntensity * rim);
                }
                // HDR値を保持し、カメラの既存Bloomとトーンマッピングに渡す。
                color = float4(heat, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R

            HLSLPROGRAM
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        // Deferredとピクセル合成で使用する深度・法線を、発光計算なしで供給する。
        Pass
        {
            Name "DepthNormalsOnly"
            Tags { "LightMode" = "DepthNormalsOnly" }

            HLSLPROGRAM
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/UnlitDepthNormalsPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }
    }
}
