// The girl, the cat and the stone. Colour: light tone, shade tone, way along a strand, how much it swings. uv: strand length, phase.
Shader "MangaWorld/Body"
{
    Properties
    {
        _Rim ("White line around it (metres)", Float) = 0
    }
    CGINCLUDE
    #pragma target 4.5
    #pragma multi_compile_instancing
    #include "Ink.cginc"
    struct A
    {
        float4 p : POSITION;
        float3 n : NORMAL;
        float4 c : COLOR;
        float2 u : TEXCOORD0;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };
    struct V
    {
        float4 pos : SV_POSITION;
        float3 w : TEXCOORD0;
        float3 n : TEXCOORD1;
        float2 c : COLOR;
        float2 q : TEXCOORD2;
        UNITY_VERTEX_INPUT_INSTANCE_ID UNITY_VERTEX_OUTPUT_STEREO
    };
    float _Rim; // Huci: width of a white line around the figure, 0 for none
    float3 swing(A i)
    {
        float3 w = mul(unity_ObjectToWorld, float4(i.p.xyz, 1.)).xyz;
        float s = i.c.b, k = i.c.a;
        if (k * s < .002)
            return w;
        float3 at = float3(unity_ObjectToWorld._m03, 0., unity_ObjectToWorld._m23);
        float2 v = air(at) * lerp(.35, 1., _UdonHour.w);
        float speed = length(v);
        float2 dir = v / max(speed, .001);
        float t = _UdonT,
              a = k * (speed * 1.9 / (1. + speed * .9) + .13 * sin(t * 2.1 + i.u.y * 3. - s * 2.5) +
                       .09 * (.4 + speed) * sin(t * 5.3 + i.u.y * 6. - s * 6.)) +
                  1e-3,
              L = i.u.x;
        w.xz += dir * L * (1. - cos(a * s)) / a;
        w.y += L * (s - sin(a * s) / a);
        w.xz += float2(-dir.y, dir.x) * L * k * s * s * .07 * sin(t * 3.1 + i.u.y * 5. - s * 4.);
        return w;
    }
    V make(A i, float grow, float extra)
    {
        V o;
        UNITY_SETUP_INSTANCE_ID(i);
        UNITY_INITIALIZE_OUTPUT(V, o);
        UNITY_TRANSFER_INSTANCE_ID(i, o);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        float3 w = swing(i);
        o.n = UnityObjectToWorldNormal(i.n);
        o.c = i.c.rg;
        float3 at = float3(unity_ObjectToWorld._m03, unity_ObjectToWorld._m13, unity_ObjectToWorld._m23),
               to = at - middle();
        to.y = 0.;
        to = normalize(to + float3(0., 0., 1e-4));
        o.q = float2(dot(w - at, float3(to.z, 0., -to.x)), w.y);
        float boil = .8 + .5 * vn(w.xy * 9. + floor(_UdonT * 8.) * 5.3);
        w += o.n * (grow * boil * min(distance(w, middle()) * PEN * 1.8, .012) + extra);
        o.w = w;
        o.pos = UnityWorldToClipPos(w);
        return o;
    }
    ENDCG
    SubShader
    {
        Tags { "Queue" = "Geometry+480" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
        Stencil { Ref 1 Pass Replace }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            V vert(A i)
            {
                return make(i, 0., 0.);
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 n = normalize(i.n), m = site(n);
                float l = _UdonHour.x * smoothstep(.12, .16, dot(m, normalize(float3(.5, .75, .45)))) +
                          _UdonHour.y * .55 * smoothstep(.1, .16, dot(m, normalize(float3(-.8, .35, -.35)))) +
                          _UdonHour.z * .55 * smoothstep(.2, .26, dot(m, normalize(float3(.45, .8, -.1))));
                float v = (lerp(i.c.y, i.c.x, l) + flash(i.w, n) * .35 * i.c.x) * pal(1., .86, .62),
                      dist = distance(i.w, _WorldSpaceCameraPos);
                float rim = smoothstep(.55, .62, 1. - abs(dot(n, normalize(_WorldSpaceCameraPos - i.w)))) *
                            smoothstep(.35, .5, dot(m, normalize(float3(-.6, .5, -.6))));
                v = lerp(v, 1., rim * step(.2, i.c.x) * pal(0., .9, .5));
                v = lerp(v, 1., step(.97, i.c.x) * step(1e-5, _Rim)); // her eyes stay white at night
                return paper(tone(v, surfacedots(i.q, dist, darkness(v))));
            }
            ENDCG
        }
        Pass
        {
            Cull Front
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            V vert(A i)
            {
                return make(i, 1., 0.);
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return paper(line_(0., i.c.x * pal(1., .5, .4), 1.));
            }
            ENDCG
        }
        Pass // Huci: the white line, outside the ink one and behind it, swinging with the figure
        {
            Cull Front
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            V vert(A i)
            {
                V o = make(i, 1., _Rim);
                if (_Rim <= 0.)
                    o.pos = 0.;
                return o;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return paper(.99);
            }
            ENDCG
        }
    }
}
