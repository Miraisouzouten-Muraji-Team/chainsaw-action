Shader "Muraji/Player Auto Recovery Screen"
{
    Properties
    {
        _MintColor ("縁の緑", Color) = (0.16, 0.82, 0.50, 1)
        _AquaColor ("光の水色", Color) = (0.32, 0.94, 0.92, 1)
        _GlowStrength ("縁の発光の濃さ", Range(0, 1)) = 0.52
        _ParticleStrength ("粒子の濃さ", Range(0, 1)) = 0.85
        _ParticleSpeed ("粒子が流れる速さ", Range(0.05, 1.5)) = 0.34
        [HideInInspector] _RecoveryOpacity ("Recovery Opacity", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "Auto Recovery Edge and Particles"
            ZTest Always
            ZWrite Off
            Cull Off
            Blend SrcAlpha OneMinusSrcAlpha, Zero One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _MintColor;
                half4 _AquaColor;
                half _GlowStrength;
                half _ParticleStrength;
                half _ParticleSpeed;
                half _RecoveryOpacity;
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            // 画面全体を覆う三角形と正規化された画面座標を作る。
            Varyings Vertex(uint vertexId : SV_VertexID)
            {
                Varyings output;
                output.positionCS = GetFullScreenTriangleVertexPosition(vertexId);
                output.uv = GetFullScreenTriangleTexCoord(vertexId);
                return output;
            }

            // 粒子ごとの寿命・形・色に、固定された乱数を割り当てる。
            float Random01(float seed)
            {
                return frac(sin(seed * 127.1 + 17.7) * 43758.5453);
            }

            // 周囲を区切って粒子を置き、発光帯から画面内側へ流す。
            half ParticleBand(float2 screenPoint, float angle, float lanes, float seed, float time, float aspect)
            {
                const float TAU = 6.2831853;
                float lane = floor(frac(angle + seed) * lanes);
                float id = lane + seed * 113.0;
                float variation = Random01(id + 3.0);
                float direction = ((lane + lerp(0.23, 0.77, Random01(id))) / lanes - seed) * TAU;
                float2 axis = float2(cos(direction), sin(direction));
                float life = frac(time * lerp(0.7, 1.3, variation) + Random01(id + 7.0));
                float radius = lerp(lerp(1.02, 1.16, variation), lerp(0.65, 0.81, variation), life);
                float2 offset = (screenPoint - axis * radius) * float2(aspect, 1.0);
                float2 radial = normalize(axis * float2(aspect, 1.0));
                float2 tangent = float2(-radial.y, radial.x);
                float shortSide = lerp(0.003, 0.009, variation);
                float longSide = shortSide * lerp(0.9, 4.0, step(0.55, Random01(id + 11.0)));
                float along = abs(dot(offset, radial)) / longSide;
                float across = abs(dot(offset, tangent)) / shortSide;
                float shape = max(along, across);
                float core = 1.0 - smoothstep(0.62, 1.15, shape);
                float halo = (1.0 - smoothstep(0.8, 2.1, shape)) * 0.29;
                float fade = smoothstep(0.03, 0.22, life) * (1.0 - smoothstep(0.58, 0.96, life));
                return saturate(core + halo) * fade;
            }

            // 緑と水色の楕円状の光に粒子を重ね、中央にはゲーム画面を表示する。
            half4 Fragment(Varyings input) : SV_Target
            {
                float2 screenPoint = input.uv * 2.0 - 1.0;
                float radius = length(screenPoint);
                float time = _Time.y;
                float angle = atan2(screenPoint.y, screenPoint.x + 0.000001) * 0.15915494;
                half wave = 0.93 + 0.07 * sin(time * 1.9 + angle * 6.2831853);
                half blendColor = 0.42 + 0.26 * sin(angle * 12.56637 + time * 0.72);
                half glow = smoothstep(0.70, 1.20, radius) * _GlowStrength * wave;
                half3 color = lerp(_MintColor.rgb, _AquaColor.rgb, blendColor);

                half particles = 0.0;
                if (radius > 0.58 && radius < 1.34)
                {
                    float aspect = _ScreenParams.x / max(1.0, _ScreenParams.y);
                    float travelTime = time * _ParticleSpeed;
                    half mint = ParticleBand(screenPoint, angle, 32.0, 0.0, travelTime, aspect);
                    half aqua = ParticleBand(screenPoint, angle, 23.0, 0.38, travelTime, aspect);
                    particles = saturate((mint + aqua) * _ParticleStrength);
                    half3 mintLight = lerp(_MintColor.rgb, half3(1, 1, 1), 0.46);
                    half3 aquaLight = lerp(_AquaColor.rgb, half3(1, 1, 1), 0.60);
                    half3 particleColor = lerp(mintLight, aquaLight, aqua / max(0.001, mint + aqua));
                    color = lerp(color, particleColor, saturate(particles * 1.8));
                }
                half opacity = (glow + particles * (1.0 - glow)) * saturate(_RecoveryOpacity);
                return half4(color, opacity);
            }
            ENDHLSL
        }
    }
}
