Shader "Hidden/Muraji/LastEnemyImpactMask"
{
    Properties
    {
        [HideInInspector] _MainTex ("Mask to invert", 2D) = "black" {}
        [HideInInspector] _NearMask ("Near", 2D) = "black" {}
        [HideInInspector] _MiddleMask ("Middle", 2D) = "black" {}
        [HideInInspector] _FarMask ("Far", 2D) = "black" {}
        [HideInInspector] _ChromaticPixels ("Chromatic offset", Float) = 4
        [HideInInspector] _OutlinePixels ("Outline width", Float) = 2
        [HideInInspector] _DomeColor ("Dome color", 2D) = "black" {}
        _ImpactTex ("Source", 2D) = "white" {}
        _ImpactTintAlpha ("Tint alpha", Float) = 1
        _ImpactAlphaCutoff ("Alpha cutoff", Float) = 0
        _ImpactVertexAlpha ("Vertex alpha", Float) = 0
        _ImpactAdditive ("Additive", Float) = 0
        [HideInInspector] _ImpactBoundsMin ("Bounds min", Vector) = (0,0,0,0)
        [HideInInspector] _ImpactBoundsMax ("Bounds max", Vector) = (0,0,0,0)
        _ImpactUseReveal ("Slash reveal", Float) = 0
        _ImpactReveal ("Slash settings", Vector) = (0,0.025,0.45,1)
    }
    SubShader
    {
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_ImpactTex);
            SAMPLER(sampler_ImpactTex);
            float4 _ImpactTex_ST, _ImpactReveal;
            float4 _ImpactBoundsMin, _ImpactBoundsMax;
            float _ImpactTintAlpha, _ImpactAlphaCutoff, _ImpactVertexAlpha, _ImpactAdditive, _ImpactUseReveal;
            float4x4 _ImpactVP;
            struct Attributes { float4 position : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 shapeUV : TEXCOORD1;
                float alpha : TEXCOORD2;
                float3 world : TEXCOORD3;
            };
            // 命中時のカメラ行列でモデルを投影する。
            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.world = TransformObjectToWorld(input.position.xyz);
                output.position = mul(_ImpactVP, float4(output.world, 1));
                output.uv = input.uv * _ImpactTex_ST.xy + _ImpactTex_ST.zw;
                output.shapeUV = input.uv;
                output.alpha = _ImpactTintAlpha * lerp(1.0, input.color.a, _ImpactVertexAlpha);
                return output;
            }

            // プロジェクトの斬撃Shader Graphと同じ角度の範囲だけを残す。
            float SlashCoverage(float2 uv)
            {
                float2 fromPivot = uv - float2(0.25, 0.5);
                float angle = saturate((1.57 - atan2(fromPivot.y, fromPivot.x)) / 3.14);
                float progress = _ImpactReveal.x;
                float softness = max(_ImpactReveal.y, 0.0001);
                float trailEnd = saturate((progress - _ImpactReveal.z) / max(1.0 - _ImpactReveal.z, 0.0001));
                float head = 1.0 - smoothstep(progress - softness, progress + softness, angle);
                float tail = smoothstep(trailEnd - softness, trailEnd + softness, angle);
                float fade = smoothstep(0.0, 0.03, progress) * (1.0 - smoothstep(0.97, 1.0, progress));
                return head * tail * fade * saturate(_ImpactReveal.w);
            }

            // 可視部分はどの対象も純白で書き、透明部分には既存のマスクを残す。
            half4 Frag(Varyings input) : SV_Target
            {
                clip(min(input.world - _ImpactBoundsMin.xyz, _ImpactBoundsMax.xyz - input.world));
                if (_ImpactAlphaCutoff > 0.0)
                {
                    half4 texel = SAMPLE_TEXTURE2D(_ImpactTex, sampler_ImpactTex, input.uv);
                    float coverage = saturate(texel.a * input.alpha);
                    if (_ImpactAdditive > 0.5) coverage *= saturate(max(texel.r, max(texel.g, texel.b)));
                    if (_ImpactUseReveal > 0.5) coverage *= SlashCoverage(input.shapeUV);
                    clip(coverage - _ImpactAlphaCutoff);
                }
                return half4(1, 1, 1, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Invert"
            Cull Off
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Invert
            #include "UnityCG.cginc"
            sampler2D _MainTex;

            // 同じ撮影画像の白黒を各ピクセルで入れ替える。
            half4 Invert(v2f_img input) : SV_Target
            {
                half binary = 1.0 - tex2D(_MainTex, input.uv).r;
                return half4(binary, binary, binary, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Combine"
            Cull Off
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            sampler2D _NearMask, _MiddleMask, _FarMask;

            // 各撮影カメラのマスクを通常のピクセル合成と同じ画面座標で重ねる。
            half4 Frag(v2f_img i) : SV_Target
            {
                half m = max(tex2D(_MainTex, i.uv).r, tex2D(_NearMask, i.uv).r);
                m = max(m, max(tex2D(_MiddleMask, i.uv).r, tex2D(_FarMask, i.uv).r));
                return half4(m, m, m, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Chromatic"
            Cull Off
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _ChromaticPixels;

            // 緑を基準に赤と青を左右にずらし、選択した対象の輪郭に色収差を作る。
            half4 Frag(v2f_img i) : SV_Target
            {
                float2 shift = float2(abs(_MainTex_TexelSize.x) * _ChromaticPixels, 0);
                return half4(tex2D(_MainTex, i.uv - shift).r, tex2D(_MainTex, i.uv).r,
                    tex2D(_MainTex, i.uv + shift).r, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Cull Off
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _OutlinePixels;

            // 8方向を調べ、対象と外側の境界に白い線を引く。
            half4 Frag(v2f_img i) : SV_Target
            {
                float2 delta = abs(_MainTex_TexelSize.xy) * _OutlinePixels;
                half center = tex2D(_MainTex, i.uv).r;
                half inside = center;
                [unroll] for (int y = -1; y <= 1; y++)
                {
                    [unroll] for (int x = -1; x <= 1; x++)
                    {
                        float2 v = float2(x, y);
                        float2 uv = i.uv + delta * v * rsqrt(max(1.0, dot(v, v)));
                        inside = min(inside, tex2D(_MainTex, uv).r);
                    }
                }
                half edge = saturate(center - inside);
                return half4(edge, edge, edge, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DomeCoverage"
            Cull Off
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _MainTex, _DomeColor;
            float _ImpactAlphaCutoff;

            // 通常材質が発光させた範囲を二値化し、既に描いた対象の輪郭と合成する。
            half4 Frag(v2f_img input) : SV_Target
            {
                half3 rgb = tex2D(_DomeColor, input.uv).rgb;
                half visible = step(_ImpactAlphaCutoff, max(rgb.r, max(rgb.g, rgb.b)));
                half mask = max(tex2D(_MainTex, input.uv).r, visible);
                return half4(mask, mask, mask, 1);
            }
            ENDHLSL
        }
    }
}
