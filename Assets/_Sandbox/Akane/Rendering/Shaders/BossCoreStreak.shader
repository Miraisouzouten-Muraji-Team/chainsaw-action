Shader "Hidden/Project/Boss Core Streak"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off
        ZTest Always

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        #define CORE_TILE_SIZE 16
        float4 _BossCoreWarningTile; // xy: atlas tile origin, zw: scene pixel origin.
        float4 _BossCoreWarningGrid; // xy: scene grid size, zw: inverse grid size.

        float2 ConvertY(float2 xy)
        {
            #if UNITY_UV_STARTS_AT_TOP
                xy.y = -xy.y;
            #endif
            return xy;
        }
        ENDHLSL

        Pass
        {
            Name "Boss Core Visibility"
            Cull Back
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VisibilityVert
            #pragma fragment VisibilityFrag

            float4x4 _BossCoreWarningVP;
            float2 _BossCoreWarningAtlasSize;
            TEXTURE2D_X_FLOAT(_BossCoreWarningDepth);

            float4 VisibilityVert(float3 positionOS : POSITION) : SV_POSITION
            {
                float4 clip = mul(_BossCoreWarningVP, float4(TransformObjectToWorld(positionOS), 1.0));
                float2 sceneUV = ConvertY(clip.xy) * 0.5 + clip.w * 0.5;
                float2 atlasPixel = sceneUV * _BossCoreWarningGrid.xy
                    + (_BossCoreWarningTile.xy - _BossCoreWarningTile.zw) * clip.w;
                clip.xy = ConvertY(atlasPixel * _BossCoreWarningAtlasSize * 2.0 - clip.w);
                return clip;
            }

            half VisibilityFrag(float4 positionCS : SV_POSITION) : SV_Target
            {
                float2 tilePixel = positionCS.xy - _BossCoreWarningTile.xy;
                clip(min(tilePixel, CORE_TILE_SIZE - tilePixel));
                float2 uv = (tilePixel + _BossCoreWarningTile.zw) * _BossCoreWarningGrid.zw;
                clip(min(uv, 1.0 - uv));

                // 照合するのはコアの実ジオメトリと描画済みの深度。白素材や発光色に依存しない。
                float sceneDepth = SAMPLE_TEXTURE2D_X_LOD(_BossCoreWarningDepth, sampler_PointClamp, uv, 0).r;
                clip(0.000001 - abs(sceneDepth - positionCS.z));
                return 1.0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Boss Core Streak"
            Cull Off
            Blend One One
            ColorMask RGB

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex StreakVert
            #pragma fragment StreakFrag

            TEXTURE2D(_BossCoreWarningAtlas);
            float4 _BossCoreWarningCenter; // xy: scene UV, z: envelope, w: pixel mode.
            float4 _BossCoreWarningShape; // x: half length, y: filament width, z: glow width, w: aspect.
            float3 _BossCoreStreakColor;
            float2 _BossCoreStreakIntensity;

            struct StreakVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            bool CoreVisible()
            {
                int2 origin = int2(_BossCoreWarningTile.xy);
                [loop] for (int y = 0; y < CORE_TILE_SIZE; y++)
                {
                    [loop] for (int x = 0; x < CORE_TILE_SIZE; x++)
                    {
                        if (LOAD_TEXTURE2D(_BossCoreWarningAtlas, origin + int2(x, y)).r > 0)
                            return true;
                    }
                }
                return false;
            }

            StreakVaryings StreakVert(uint vertexID : SV_VertexID)
            {
                StreakVaryings output;
                float2 corner = float2(vertexID == 1 || vertexID == 2 || vertexID == 4,
                                       vertexID == 2 || vertexID == 4 || vertexID == 5) * 2.0 - 1.0;
                float width = max(_BossCoreWarningShape.y, _BossCoreWarningGrid.w * 0.8);
                float glow = max(_BossCoreWarningShape.z, width);
                float aspect = _BossCoreWarningShape.w;
                float2 extent = float2(max(_BossCoreWarningShape.x, glow * 2.5) / aspect, glow * 2.5);
                output.uv = _BossCoreWarningCenter.xy + corner * (extent + _BossCoreWarningGrid.zw);
                output.positionCS = CoreVisible() ? float4(ConvertY(output.uv * 2.0 - 1.0), 0.5, 1.0)
                    : float4(-2.0, -2.0, 0.5, 1.0);
                return output;
            }

            half4 StreakFrag(StreakVaryings input) : SV_Target
            {
                float2 uv = input.uv;
                if (_BossCoreWarningCenter.w > 0.5)
                    uv = (floor(uv * _BossCoreWarningGrid.xy) + 0.5) * _BossCoreWarningGrid.zw;

                float2 offset = abs(uv - _BossCoreWarningCenter.xy) * float2(_BossCoreWarningShape.w, 1.0);
                float x = offset.x / max(_BossCoreWarningShape.x, 0.0001);
                float tip = 1.0 - smoothstep(0.15, 1.0, x);
                float width = max(_BossCoreWarningShape.y * lerp(0.25, 1.0, tip), _BossCoreWarningGrid.w * 0.55);
                float glow = max(_BossCoreWarningShape.z, width);
                float y = offset.y / width;
                float glowY = offset.y / glow;

                float filament = exp2(-3.0 * y * y) * tip * exp2(-1.6 * x);
                float halo = exp2(-2.5 * glowY * glowY) * tip * exp2(-2.8 * x);
                float radial = dot(offset / glow, offset / glow);
                float flash = exp2(-4.0 * radial);
                float surround = exp2(-1.6 * radial) * (1.0 - smoothstep(2.4, 6.0, radial));

                float3 warm = _BossCoreStreakColor;
                float3 hot = lerp(warm, float3(1.0, 0.98, 0.92), 0.85);
                float3 result = hot * ((filament + 0.85 * flash) * _BossCoreStreakIntensity.x)
                    + warm * ((halo + 0.65 * surround) * _BossCoreStreakIntensity.y);
                return half4(result * _BossCoreWarningCenter.z, 0.0);
            }
            ENDHLSL
        }
    }
}
