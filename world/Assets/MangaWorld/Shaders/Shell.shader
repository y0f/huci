// A firework needs no simulation: with drag, a spark's place is a formula of its age. uv: side and way along the streak, uv2: number.
Shader "MangaWorld/Shell"
{
    Properties
    {
        _Flip ("Mirror in the water", Float) = 1
        _Ref ("Stencil", Float) = 0
        [Enum(UnityEngine.Rendering.CompareFunction)] _Comp ("Compare", Float) = 8
        [Enum(UnityEngine.Rendering.CompareFunction)] _Z ("Depth", Float) = 4
        _Age ("Age", Float) = -9
        _Seed ("Seed", Float) = 1
        _Hang ("Willow", Float) = 0
        _Shape ("Drawn shape", Float) = 0
        _Grey ("Late tone", Float) = .5
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+10" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Blend One One ZWrite Off ZTest [_Z] Cull Off
            Stencil { Ref [_Ref] Comp [_Comp] }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "Ink.cginc"
            float _Flip, _Age, _Seed, _Hang, _Shape, _Grey;
            struct A
            {
                float4 p : POSITION;
                float2 u : TEXCOORD0;
                float2 k : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct V
            {
                float4 pos : SV_POSITION;
                float3 u : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            float3 place(float3 o, float3 dir, float r, float a)
            {
                a = max(a, 0.);
                float drag = 1.9 - _Hang * .7, e = (1. - exp(-drag * a)) / drag;
                float3 p = o + dir * (.97 + .06 * r) * e * 15.;
                p.y -= (1.1 + _Hang * .9) * (a - e) * 2.2;
                return p;
            }
            float3 climb(float3 o, float s)
            {
                return float3(o.x + sin(s * 19.) * .09, o.y * (1. - pow(1. - s, 2.2)), o.z);
            }
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 c = float3(unity_ObjectToWorld._m03, unity_ObjectToWorld._m13, unity_ObjectToWorld._m23),
                       dir = mul((float3x3)unity_ObjectToWorld, i.p.xyz), a, b;
                float id = i.k.x, r = hash(float2(id, _Seed)), glow, wide = .13;
                if (_Age < 0.)
                {
                    float s = saturate(1. + _Age / .95);
                    a = climb(c, s);
                    b = climb(c, saturate(s - .22));
                    glow = id < .5 && _Age > -.95 ? .9 : 0.;
                    wide = .09;
                }
                else
                {
                    float life = 1.9 + _Hang * 1.5 + r * .7, f = saturate(1. - _Age / life),
                          tw = _Age > life * .62 ? step(.45, hash(float2(id, floor(_Time.y * 18.)))) : 1.;
                    a = place(c, dir, r, _Age);
                    b = place(c, dir, r, _Age - lerp(.27, .035, _Shape));
                    glow = lerp(_Grey, 1., smoothstep(.15, .7, f)) * pow(f, .8) * tw + exp(-_Age * 7.) * .8;
                }
                a.y *= _Flip;
                b.y *= _Flip;
                float3 way = a - b;
                float l = length(way);
                way = l > 1e-4 ? way / l : float3(0., 1., 0.);
                float3 side = normalize(cross(way, a - middle()));
                float3 w = lerp(b - way * wide, a + way * wide, i.u.y) + side * i.u.x * wide * lerp(.35, 1., i.u.y);
                if (glow < .02)
                    w = 0.;
                o.u = float3(i.u, glow * smoothstep(.1, .6, _UdonHour.z));
                o.pos = UnityWorldToClipPos(w);
                return o;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float g = i.u.z * smoothstep(1., .35, abs(i.u.x)) * smoothstep(0., .9, i.u.y) * smoothstep(1., .93, i.u.y);
                if (_Flip < 0.)
                    g *= .55;
                return float4(GammaToLinearSpace(saturate(g).xxx), 1.);
            }
            ENDCG
        }
    }
}
