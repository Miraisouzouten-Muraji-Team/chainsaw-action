Shader "Muraji/Terrain Scar"
{
    Properties
    {
        _Groove("削り溝", Color) = (0.11,0.085,0.13,1)
        _Burn("焼け跡", Color) = (0.32,0.105,0.065,1)
        [HDR] _Glow("摩擦光", Color) = (1,0.21,0.04,1)
        [HDR] _Bonus("ボーナス光", Color) = (0.098,0.86,1,1)
        _Pixel("画素の幅", Float) = 0.025
        [Enum(UnityEngine.Rendering.CompareFunction)] _Test("深度判定", Float) = 8
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent-50" }
        Pass
        {
            Name "TerrainScar"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest [_Test]
            Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Groove, _Burn, _Glow, _Bonus;
                float _Pixel, _Test;
            CBUFFER_END

            struct Attributes
            {
                float3 pos : POSITION;
                float4 path : TEXCOORD0;
                float4 shape : TEXCOORD1;
                float4 cracks : TEXCOORD2;
                float2 life : TEXCOORD3;
            };

            struct Varyings
            {
                float4 pos : SV_POSITION;
                float4 path : TEXCOORD0;
                float4 shape : TEXCOORD1;
                float2 cracks : TEXCOORD2;
                float2 state : TEXCOORD3;
            };

            // 冷却と消失を生成時刻から区間ごとに求め、期限切れの面を縮退させる。
            Varyings Vert(Attributes v)
            {
                Varyings o;
                float age = max(0.0, _Time.y - v.cracks.z);
                float cold = saturate(age / max(v.cracks.w,0.001));
                float fade = 1.0 - smoothstep(0.0,max(0.001,v.life.y),age-v.cracks.w-v.life.x);
                o.pos = fade > 0.0 ? TransformObjectToHClip(v.pos) : float4(0,0,0,1);
                o.path = v.path;
                o.shape = v.shape;
                o.cracks = v.cracks.xy;
                o.state = float2((1.0-cold)*(1.0-cold),fade);
                return o;
            }

            // 時間を種に含めず、冷却中に模様がちらつかない乱数を作る。
            float HashScar(float2 p)
            {
                float3 q = frac(p.xyx * float3(0.1031,0.1030,0.0973));
                q += dot(q,q.yzx + 33.33);
                return frac((q.x+q.y)*q.z);
            }

            // 道のりに沿ったセル単位で主亀裂と分岐を描く。
            float Fracture(float2 p, float reach, float density, float bonus)
            {
                float span = max(10.0,ceil(reach*1.5));
                float cell = floor(p.x/span);
                float seed = HashScar(float2(cell,37));
                if (seed >= density || reach <= 0.0 || p.y < 0.0) return 0.0;
                float y = floor(p.y);
                float limit = reach * (0.45+0.55*HashScar(float2(cell,19)));
                float dir = HashScar(float2(cell,3)) < 0.5 ? -1.0 : 1.0;
                float dx = p.x - (cell+0.5)*span;
                float bend = floor(HashScar(float2(cell,floor(y*0.5)))*2.0);
                float trunk = floor(y*0.34)*dir + bend;
                float branch = trunk - floor(max(0.0,y-limit*0.32)*0.8)*dir;
                float d = min(abs(dx-trunk), abs(dx-branch));
                return step(y,limit)*step(d,0.54+bonus*0.52*saturate(1.0-y/max(limit,1.0)));
            }

            // 振幅の異なる二つの凹凸、炭化した縁、光る切断面を重ねる。
            half4 Frag(Varyings i) : SV_Target
            {
                float pixel = max(_Pixel,0.005);
                float2 p = floor(i.path.xy/pixel);
                float bonus = i.path.w;
                float noise = HashScar(float2(p.x,13));
                float chip = HashScar(float2(floor(p.x/3.0),7));
                float grit = HashScar(p+14.0);
                float radius = max(1.0, i.shape.x/pixel);
                float edge = max(1.0,floor(radius*(0.6+noise*0.38+chip*0.32+bonus*step(0.7,chip)*0.5)));
                float y = p.y + 0.5;
                float groove = step(y,edge);
                float rim = step(abs(y-edge+0.5),0.51);
                float scorch = saturate(1.0-max(0.0,y-edge)/max(1.0,radius*0.95));
                scorch *= saturate(i.shape.z)*(0.65+grit*0.35);
                float crack = Fracture(float2(p.x,p.y-floor(radius*0.65)),i.cracks.x/pixel,i.cracks.y,bonus);
                float alpha = max(max(groove,crack),scorch);
                clip(alpha-0.001);
                float shade = 1.0-saturate(i.shape.y)*(1.0-saturate(y/edge));
                float3 base = _Groove.rgb*shade*(0.62+grit*0.65);
                base = lerp(_Burn.rgb*scorch,base,max(groove,crack));
                base += _Burn.rgb*rim*scorch*0.6;
                float hotLine = step(abs(y-floor(edge*0.38)-0.5),0.51);
                float heat = max(hotLine,max(0.28*scorch,0.65*crack));
                heat *= (0.6+noise*0.4)*i.state.x*max(0.0,i.shape.w);
                float3 lightColor = lerp(_Glow.rgb,_Bonus.rgb,bonus);
                return half4(base+lightColor*heat,alpha*i.state.y);
            }
            ENDHLSL
        }
    }
}
