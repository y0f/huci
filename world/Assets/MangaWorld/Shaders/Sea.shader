// The sea. First pass of the page: the water itself. Second material (_Top 1): crests over the reflections, and the depth of the surface.
Shader "MangaWorld/Sea"
{
    Properties
    {
        [NoScaleOffset] _CloudA ("Clouds", 2D) = "black" {}
        [NoScaleOffset] _CloudB ("Clouds later", 2D) = "black" {}
        _Top ("Crests", Float) = 0
        _Write ("Write depth", Float) = 0
        _Src ("Source", Float) = 1
        _Dst ("Destination", Float) = 0
        _Mark ("Stencil", Float) = 2
    }
    SubShader
    {
        Tags { "Queue" = "Geometry+460" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
        Pass
        {
            ZWrite [_Write] Blend [_Src] [_Dst] Offset [_Write], [_Write]
            Stencil { Ref [_Mark] Pass Replace }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "Heaven.cginc"
            #include "Ground.cginc"
            float _Top;
            struct V
            {
                float4 pos : SV_POSITION;
                float3 w : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID UNITY_VERTEX_OUTPUT_STEREO
            };
            V vert(appdata_base i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_TRANSFER_INSTANCE_ID(i, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.w = mul(unity_ObjectToWorld, i.vertex).xyz;
                o.pos = UnityWorldToClipPos(o.w);
                return o;
            }
            float wave(float2 p)
            {
                float t = _UdonT;
                return vn(p * float2(.42, 1.5) + float2(t * .35, t * .55)) * .6 +
                       vn(p * float2(1.1, 3.6) - float2(t * .5, -t * .7)) * .28 + vn(p * float2(2.7, 8.) + float2(t * .9, t)) * .12;
            }
            float rings(float2 w) // around everybody who wades
            {
                float s = 0.;
                for (int k = 0; k < (int)_UdonPeople; k++)
                    if (_UdonFeet[k].y < .12)
                    {
                        float r = distance(w, _UdonFeet[k].xz);
                        s += sin(r * 15. - _Time.y * 9.) * exp(-r * 1.5) * (.12 + min(_UdonFeet[k].w, 2.) * .5);
                    }
                return s;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                if (_Top > 1.5)
                    return 0.;
                float3 to = site(i.w - _WorldSpaceCameraPos), d = normalize(to);
                d.y = min(d.y, -1e-4);
                float2 p = site(i.w).xz;
                float t = length(to), calm = 1. / (1. + t * .022), ring = rings(i.w.xz), h0 = wave(p) + ring * .35;
                float shore = ground(p) + .115,
                      foam = smoothstep(.075, .1, shore + .05 * sin(_UdonT * .8 + p.x * .35) * vn(p * .7) + .018 * vn(p * 6.)) +
                             smoothstep(.012, 0.,
                                        abs(shore - .035 - .02 * sin(_UdonT * .6 + p.x * .2) + .02 * vn(p * 3. + _UdonT * .1))) *
                                 step(.004, shore);
                float crest = smoothstep(.70, .74, h0 + .02) * exp(-t * .02), v;
                if (_Top > .5)
                {
                    clip(max(crest, foam) - .5);
                    return paper(pal(1., .95, .6));
                }
                float2 e = float2(.05, 0.) * (1. + t * .05), g = float2(wave(p + e) - h0, wave(p + e.yx) - h0) / e.x * .8;
                g += ring * 2.;
                float3 n = normalize(float3(-g.x * .035 * calm, 1., -g.y * .05 * calm)), r = reflect(d, n);
                r.y = abs(r.y) + .002;
                r = normalize(r);
                float c = sky(r, .003, false), fr = .42 + .58 * pow(1. - max(dot(-d, n), 0.), 4.);
                float deep = lerp(pal(.60, .22, .02), pal(.95, .55, .10), smoothstep(28., 6., t) * .8 + .2 * h0);
                v = lerp(deep, c, fr);
                v += crest * pal(.4, .4, .3);
                float path = pow(max(dot(r, normalize(SUN)), 0.), 90.);
                v += _UdonHour.y * .74 * smoothstep(.10, .5, path * (.4 + h0)) * .75;
                float mp = pow(max(dot(r, normalize(MOON)), 0.), 120.);
                v += _UdonHour.z * .74 * smoothstep(.2, .7, mp * (.5 + h0)) * .6;
                v = lerp(v, pal(1., .95, .6), foam);
                return paper(tone(v, skydots(float3(d.x, -d.y, d.z), darkness(v))));
            }
            ENDCG
        }
    }
}
