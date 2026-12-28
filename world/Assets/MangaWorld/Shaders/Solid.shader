// Railway, station, train and boards. uv: metres from the first corner of the face, uv2: its size.
Shader "MangaWorld/Solid"
{
    Properties
    {
        _Flip ("Mirror in the water", Float) = 1
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        _Ref ("Stencil", Float) = 1
        [Enum(UnityEngine.Rendering.CompareFunction)] _Comp ("Compare", Float) = 8
    }
    SubShader
    {
        Tags { "Queue" = "Geometry+470" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
        Pass
        {
            Cull [_Cull]
            Stencil { Ref [_Ref] Comp [_Comp] Pass Replace }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "Ink.cginc"
            float _Flip;
            struct A
            {
                float4 p : POSITION;
                float3 n : NORMAL;
                float4 c : COLOR;
                float2 u : TEXCOORD0;
                float2 s : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct V
            {
                float4 pos : SV_POSITION;
                float3 w : TEXCOORD0;
                float3 n : TEXCOORD1;
                float4 c : COLOR;
                float4 u : TEXCOORD2;
                float3 o : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID UNITY_VERTEX_OUTPUT_STEREO
            };
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 w = mul(unity_ObjectToWorld, i.p).xyz;
                o.o = i.p.xyz;
                o.n = UnityObjectToWorldNormal(i.n);
                o.c = i.c;
                o.u = float4(i.u, i.s);
                float far = max(distance(w.xz, middle().xz) - 170., 0.);
                w.y -= far * far * .00022; // far things sail below the horizon
                o.w = w;
                w.y *= _Flip;
                o.pos = UnityWorldToClipPos(w);
                return o;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                clip(i.w.y);
                float3 p = site(i.w), n = normalize(i.n), m = site(n);
                if (_Flip < 0.)
                    clip(vn(float2(p.x * .5 + p.z * .3, p.y * 5. - _UdonT * 1.1)) +
                         vn(float2(p.x * 1.7, p.y * 13. + _UdonT * 2.)) * .5 - .32 - .035 * p.y); // broken up by the ripples
                float l = _UdonHour.x * smoothstep(.28, .32, dot(m, normalize(float3(.5, .75, .45)))) +
                          _UdonHour.y * smoothstep(.12, .18, dot(m, normalize(float3(-.8, .25, -.35)))) +
                          _UdonHour.z * smoothstep(.45, .5, dot(m, normalize(float3(.45, .8, -.1))));
                float c = i.c.r;
                float v = min(c * 1.12, 1.) * (lerp(pal(.62, .10, .05), pal(1.08, 1.15, .42), l) + flash(i.w, n) * .5) *
                          (1. - .10 * vn(p.xy * float2(.5, .12) + 9.));
                float wet = smoothstep(.55, 0., p.y + .12 * vn(p.xz * 3. + _UdonT * .6));
                v *= 1. - .35 * wet;
                v += pal(.10, .08, .03) * wet * vn(p.xy * 3. + _UdonT);
                float dist = distance(i.w, _WorldSpaceCameraPos);
                v = haze(v, dist * .3);
                v = lerp(v, c * 1.15, i.c.g * max(_UdonHour.y * .75 + _UdonHour.z, step(.95, c) * _UdonHour.x));
                float g = tone(v, surfacedots(plate(i.o, i.n), dist, darkness(v)));
                // the pen follows the edges of the face, and is redrawn eight times a second
                float a = pixel(), k = floor(_UdonT * 8.), shake = (vn(p.xy * 2.3 + p.zz * 1.7 + k * 7.3) - .5) * PEN * 1.1;
                float2 fw = max(fwidth(i.u.xy), 1e-6), size = i.u.zw / fw * a, one = i.u.xy / fw * a,
                       two = (i.u.zw - i.u.xy) / fw * a;
                float2 e = min(lerp(1e3, one, float2(1., i.c.b)), lerp(1e3, two, float2(1., i.c.a)));
                float full = min(size.x, size.y), edge = i.u.z < -1.5 ? 1. : pen(min(e.x, e.y) + shake + max(PEN - .24 * full, 0.));
                return paper(line_(g, i.u.z < -1.5 ? 0. : v, edge * (1. - .6 * smoothstep(60., 260., dist))));
            }
            ENDCG
        }
    }
}
