Shader "Hidden/Project/Boss Core Streak"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always
        Cull Off

        Pass
        {
            Name "Boss Core Streak"

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            #define MAX_CORE_REGIONS 8
            float4 _CoreRegions[MAX_CORE_REGIONS];
            float _CoreRegionCount;
            float _StreakLength;
            float _StreakIntensity;

            float3 ReadHighlight(float2 uv)
            {
                float3 color = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp,
                    DYNAMIC_SCALING_APPLY_SCALEBIAS(uv), 0).rgb;
                float warmHighlight = smoothstep(2.8, 7.5, color.r - 0.55 * color.b) *
                    smoothstep(0.45, 2.1, color.r - color.b);
                return saturate(color / max(1.0, color.r)) * warmHighlight;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float4 color = SAMPLE_TEXTURE2D_X(_BlitTexture, sampler_PointClamp, input.texcoord);
                float2 viewport = (input.texcoord - _BlitScaleBias.zw) / _BlitScaleBias.xy;

                int count = clamp((int)_CoreRegionCount, 0, MAX_CORE_REGIONS);
                for (int i = 0; i < count; i++)
                {
                    float4 region = _CoreRegions[i];
                    #if UNITY_UV_STARTS_AT_TOP
                        region.y = 1.0 - region.y;
                    #endif
                    float2 delta = abs(viewport - region.xy);
                    float lineWidth = max(1.15 * abs(_BlitTexture_TexelSize.y), 0.16 * region.w);
                    float horizontal = delta.x / _StreakLength;
                    float vertical = delta.y / lineWidth;
                    if (horizontal >= 1.0 || vertical >= 3.0 || region.x + region.z < 0.0 || region.x - region.z > 1.0)
                        continue;

                    // 実際に見えているHDRコアだけを横へ広げる。遮蔽物で隠れたコアからは光を足さない。
                    float2 sampleUV = float2(region.x, viewport.y);
                    float2 tapOffset = float2(region.z * 0.33, 0.0);
                    float3 highlight = (ReadHighlight(sampleUV - 2.0 * tapOffset) + ReadHighlight(sampleUV - tapOffset) +
                        ReadHighlight(sampleUV) + ReadHighlight(sampleUV + tapOffset) + ReadHighlight(sampleUV + 2.0 * tapOffset)) * 0.2;
                    float falloff = exp2(-3.7 * horizontal - 2.0 * vertical * vertical) *
                        (1.0 - smoothstep(0.55, 1.0, horizontal));
                    color.rgb += highlight * (_StreakIntensity * falloff);
                }

                return color;
            }
            ENDHLSL
        }
    }
}
