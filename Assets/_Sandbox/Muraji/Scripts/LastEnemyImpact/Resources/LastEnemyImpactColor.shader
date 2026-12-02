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
    }
}
