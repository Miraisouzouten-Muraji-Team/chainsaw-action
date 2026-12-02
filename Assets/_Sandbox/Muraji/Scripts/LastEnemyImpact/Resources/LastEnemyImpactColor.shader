Shader "Hidden/Muraji/LastEnemyImpactColor"
{
    Properties { _MainTex ("Camera color", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #include "UnityCG.cginc"
        sampler2D _MainTex;
        float4 _RadiusUV;

        // 中心と周囲の画素を加重平均してカメラ映像をぼかす。
        half4 BlurColor(v2f_img input) : SV_Target
        {
            half3 color = 0;
            [unroll] for (int y = -2; y <= 2; y++)
            {
                [unroll] for (int x = -2; x <= 2; x++)
                {
                    float weight = (3 - abs(x)) * (3 - abs(y));
                    color += weight * tex2D(_MainTex, saturate(input.uv + float2(x,y) * _RadiusUV.xy * 0.5)).rgb;
                }
            }
            return half4(color / 81.0, 1);
        }

        // 表示色のRGBを反転する。リニアプロジェクトでは表示色に変換してから処理する。
        half4 InvertColor(v2f_img input) : SV_Target
        {
            half3 color = saturate(tex2D(_MainTex, input.uv).rgb);
            #if defined(UNITY_COLORSPACE_GAMMA)
                return half4(1 - color, 1);
            #else
                return half4(GammaToLinearSpace(saturate(1 - LinearToGammaSpace(color))), 1);
            #endif
        }
        float4 _MainTex_TexelSize;
        float _ChromaticPixels;
        float _OutlinePixels;

        // 通常画面の色を保ちながら赤と青の位置を左右にずらす。
        half4 ChromaticColor(v2f_img input) : SV_Target
        {
            float2 delta = float2(abs(_MainTex_TexelSize.x) * _ChromaticPixels, 0);
            return half4(tex2D(_MainTex, saturate(input.uv - delta)).r,
                tex2D(_MainTex, input.uv).g, tex2D(_MainTex, saturate(input.uv + delta)).b, 1);
        }

        // 周囲の画素との色差から通常画面の輪郭を白線で強調する。
        half4 OutlineColor(v2f_img input) : SV_Target
        {
            half3 center = tex2D(_MainTex, input.uv).rgb;
            float2 d = abs(_MainTex_TexelSize.xy) * _OutlinePixels;
            half3 edge = max(abs(center - tex2D(_MainTex, saturate(input.uv + float2(d.x, 0))).rgb),
                             abs(center - tex2D(_MainTex, saturate(input.uv + float2(0, d.y))).rgb));
            return half4(lerp(center, half3(1,1,1), smoothstep(0.05, 0.25, max(edge.r, max(edge.g, edge.b)))), 1);
        }
        ENDCG
        Pass
        {
            Name "Blur"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment BlurColor
            ENDCG
        }
        Pass
        {
            Name "ColorInvert"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment InvertColor
            ENDCG
        }
        Pass
        {
            Name "Outline"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment OutlineColor
            ENDCG
        }
        Pass
        {
            Name "Chromatic"
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment ChromaticColor
            ENDCG
        }
    }
}
