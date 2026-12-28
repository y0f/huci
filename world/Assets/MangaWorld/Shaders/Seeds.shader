// Seeds on the wind by day, fireflies by night. vertex: place in the box, uv: corner, uv2: random.
Shader "MangaWorld/Seeds"
{
    SubShader
    {
        Tags { "Queue" = "Transparent+5" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Pass
        {
            Blend One OneMinusSrcAlpha ZWrite Off Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "Ink.cginc"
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
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float k = i.k.x, t = _UdonT, day = 1. - _UdonHour.z;
                float3 q = i.p.xyz;
                float2 drift = float2(-.75, .1) * t * (.6 + k);
                float3 s = float3(44., 5., 30.), w = q * s;
                w.xz += drift;
                w.xz = frac(w.xz / s.xz) * s.xz;
                float2 rim = min(w.xz, s.xz - w.xz);
                w += float3(-22., .5, -20.);
                w += float3(sin(q.y * 9. + t * .7), cos(q.x * 40. + t * .9 + k * 20.) * .8, sin(q.x * 31. + t * .5)) *
                     (.25 + .35 * _UdonHour.z);
                w.xz += air(w) * .8;
                float dist = distance(w, middle());
                float blink = pow(max(sin(t * (.6 + k) + k * 60.), 0.), 2.),
                      a = lerp(.95, blink, _UdonHour.z) * smoothstep(.5, 1.4, dist) * smoothstep(0., 2., min(rim.x, rim.y)) *
                          step(k, lerp(1., .55, _UdonHour.z));
                float3 z = normalize(w - middle()), x = normalize(cross(float3(0., 1., 0.), z)), y = cross(z, x);
                float r = max(lerp(.017, .06, _UdonHour.z) * (.6 + k), dist * pixel() * 1.2);
                w += (x * i.u.x + y * i.u.y) * r;
                if (a < .01)
                    w = 0.;
                o.u = float3(i.u, a);
                o.pos = UnityWorldToClipPos(w);
                return o;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float r = length(i.u.xy), an = atan2(i.u.y, i.u.x),
                      tuft = smoothstep(.35, .1, abs(frac(an * 9. / 6.2832) - .5) * r * 3.) * smoothstep(1., .5, r) * .55 +
                             smoothstep(.28, .18, r),
                      glow = exp(-r * r * 7.) * .8 * smoothstep(1., .7, r) + smoothstep(.22, .12, r);
                float a = i.u.z * lerp(tuft, 0., _UdonHour.z), f = glow * i.u.z * _UdonHour.z;
                return float4((a + f).xxx, saturate(a + f * .5));
            }
            ENDCG
        }
    }
}
