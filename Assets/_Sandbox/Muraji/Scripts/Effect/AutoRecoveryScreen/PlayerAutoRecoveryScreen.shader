Shader "Muraji/Player Auto Recovery Screen"
{
    Properties
    {
        _MintColor ("縁の緑", Color) = (0.16, 0.82, 0.50, 1)
        _AquaColor ("光の水色", Color) = (0.32, 0.94, 0.92, 1)
        _GlowStrength ("縁の発光の濃さ", Range(0, 1)) = 0.52
        _ParticleStrength ("粒子の濃さ", Range(0, 1)) = 0.85
        _ParticleSpeed ("粒子が流れる速さ", Range(0.05, 1.5)) = 0.34
        [HideInInspector][NoScaleOffset] _RecoveryParticleTex ("Recovery Particles", 2D) = "black" {}
        [HideInInspector] _RecoveryOpacity ("Recovery Opacity", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always
        ZWrite Off
        Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _MintColor;
            half4 _AquaColor;
            half _GlowStrength;
            half _ParticleStrength;
            half _ParticleSpeed;
            half _RecoveryOpacity;
            half _RecoveryHasParticles;
            float _RecoveryParticleAspect;
            float _RecoveryParticlePixelRadius;
        CBUFFER_END

        TEXTURE2D(_RecoveryParticleTex);
        SAMPLER(sampler_RecoveryParticleTex);

        struct ScreenVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        struct CompositeVaryings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
            nointerpolation float4 phases : TEXCOORD1;
        };

        // 低解像度の粒子用テクスチャ全体を覆う。
        ScreenVaryings ParticleVertex(uint vertexId : SV_VertexID)
        {
            ScreenVaryings output;
            output.positionCS = GetFullScreenTriangleVertexPosition(vertexId);
            output.uv = GetFullScreenTriangleTexCoord(vertexId);
            return output;
        }

        // 時間だけで決まる三角関数は、全画面三角形の頂点で計算する。
        CompositeVaryings CompositeVertex(uint vertexId : SV_VertexID)
        {
            CompositeVaryings output;
            output.positionCS = GetFullScreenTriangleVertexPosition(vertexId);
            output.uv = GetFullScreenTriangleTexCoord(vertexId);
            float sinGlow, cosGlow, sinTint, cosTint;
            sincos(_Time.y * 1.9, sinGlow, cosGlow);
            sincos(_Time.y * 0.72, sinTint, cosTint);
            output.phases = float4(sinGlow, cosGlow, sinTint, cosTint);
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
            // 縮小先の1画素にも届かない粒子は、少し広げて明るさを補正する。
            float pixelRadius = max(0.0001, _RecoveryParticlePixelRadius);
            float coverage = saturate(shortSide / pixelRadius) * saturate(longSide / pixelRadius);
            float along = abs(dot(offset, radial)) / max(longSide, pixelRadius);
            float across = abs(dot(offset, tangent)) / max(shortSide, pixelRadius);
            float shape = max(along, across);
            float core = 1.0 - smoothstep(0.62, 1.15, shape);
            float halo = (1.0 - smoothstep(0.8, 2.1, shape)) * 0.29;
            float fade = smoothstep(0.03, 0.22, life) * (1.0 - smoothstep(0.58, 0.96, life));
            return saturate(core + halo) * fade * coverage;
        }

        // 重い角度・乱数・粒子形状の計算を低解像度側だけで行う。
        half4 ParticleFragment(ScreenVaryings input) : SV_Target
        {
            float2 screenPoint = input.uv * 2.0 - 1.0;
            float radiusSquared = dot(screenPoint, screenPoint);
            if (radiusSquared <= 0.58 * 0.58 || radiusSquared >= 1.34 * 1.34)
                return 0.0;

            float angle = atan2(screenPoint.y, screenPoint.x + 0.000001) * 0.15915494;
            float time = _Time.y * _ParticleSpeed;
            half mint = ParticleBand(screenPoint, angle, 32.0, 0.0, time, _RecoveryParticleAspect);
            half aqua = ParticleBand(screenPoint, angle, 23.0, 0.38, time, _RecoveryParticleAspect);
            return half4(mint, aqua, 0.0, 0.0);
        }

        // 縁の発光を全解像度で保ち、粒子だけを補間して重ねる。
        half4 CompositeFragment(CompositeVaryings input) : SV_Target
        {
            float2 screenPoint = input.uv * 2.0 - 1.0;
            float radiusSquared = dot(screenPoint, screenPoint);
            if (radiusSquared <= 0.58 * 0.58)
                return 0.0;
            float invRadius = rsqrt(radiusSquared);
            float2 axis = screenPoint * invRadius;
            float radius = radiusSquared * invRadius;

            // sin(a+b)から輪郭の色を再現し、全画面でのatan2とsinを省く。
            half wave = 0.93 + 0.07 * dot(float2(axis.x, axis.y), input.phases.xy);
            half blendColor = 0.42 + 0.26 * dot(
                float2(axis.x * axis.x - axis.y * axis.y, 2.0 * axis.x * axis.y), input.phases.zw);
            half glow = smoothstep(0.70, 1.20, radius) * _GlowStrength * wave;
            half3 color = lerp(_MintColor.rgb, _AquaColor.rgb, blendColor);

            half particles = 0.0;
            UNITY_BRANCH
            if (_RecoveryHasParticles > 0.5)
            {
                half2 weights = SAMPLE_TEXTURE2D(_RecoveryParticleTex, sampler_RecoveryParticleTex, input.uv).rg;
                half sum = weights.x + weights.y;
                particles = saturate(sum * _ParticleStrength);
                half3 mintLight = lerp(_MintColor.rgb, half3(1, 1, 1), 0.46);
                half3 aquaLight = lerp(_AquaColor.rgb, half3(1, 1, 1), 0.60);
                half3 particleColor = lerp(mintLight, aquaLight, weights.y / max(0.001, sum));
                color = lerp(color, particleColor, saturate(particles * 1.8));
            }
            half opacity = (glow + particles * (1.0 - glow)) * saturate(_RecoveryOpacity);
            return half4(color, opacity);
        }
        ENDHLSL

        Pass
        {
            Name "Auto Recovery Edge and Particles"
            Blend SrcAlpha OneMinusSrcAlpha, Zero One

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex CompositeVertex
            #pragma fragment CompositeFragment
            ENDHLSL
        }

        Pass
        {
            Name "Auto Recovery Particles Low Resolution"
            Blend Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ParticleVertex
            #pragma fragment ParticleFragment
            ENDHLSL
        }
    }
}
