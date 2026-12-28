// Printed boards and drawn sounds (_Kind 1).
Shader "MangaWorld/Paper"
{
    Properties
    {
        [NoScaleOffset] _MainTex ("Print", 2D) = "white" {}
        _Kind ("Kind", Float) = 0
        _Row ("Row", Float) = 0
        _Age ("Age", Float) = 9
        _Src ("Source", Float) = 1
        _Dst ("Destination", Float) = 0
        _Write ("Depth", Float) = 1
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }
    SubShader
    {
        Tags { "Queue" = "Geometry+490" "IgnoreProjector" = "True" }
        Pass
        {
            Blend [_Src] [_Dst] ZWrite [_Write] Cull [_Cull]
            Stencil { Ref 1 Pass Replace }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "Ink.cginc"
            sampler2D _MainTex;
            float _Kind, _Row, _Age;
            struct V
            {
                float4 pos : SV_POSITION;
                float3 u : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            V vert(appdata_base i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 w = mul(unity_ObjectToWorld, i.vertex).xyz;
                o.u = float3(i.texcoord.xy, 1.);
                if (_Kind > .5)
                {
                    float3 c = float3(unity_ObjectToWorld._m03, unity_ObjectToWorld._m13, unity_ObjectToWorld._m23),
                           z = normalize(c - middle()), x = normalize(cross(float3(0., 1., 0.), z)), y = cross(z, x);
                    float s = smoothstep(0., .12, _Age) * (1. + .35 * exp(-_Age * 9.)),
                          turn = (hash(float2(_Row, floor(c.x))) - .6) * .35;
                    float2 q = i.vertex.xy * s, k;
                    sincos(turn, k.x, k.y);
                    q = float2(q.x * k.y - q.y * k.x, q.x * k.x + q.y * k.y);
                    w = c + (x * q.x + y * (q.y + _Age * .12)) * length(unity_ObjectToWorld._m00_m10_m20);
                    o.u.y = 1. - (_Row + 1. - i.texcoord.y) / 5.;
                    o.u.z = smoothstep(1.5, 1.1, _Age);
                    if (_Age > 1.5)
                        w = 0.;
                }
                o.pos = UnityWorldToClipPos(w);
                return o;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float4 t = tex2D(_MainTex, i.u.xy);
                if (_Kind < .5)
                    return paper(t.r * pal(1., .96, .88));
                float4 o = paper(t.r);
                o.a = t.a * i.u.z;
                clip(o.a - .004);
                return o;
            }
            ENDCG
        }
    }
}
