// The hill, its grass and its flowers. _Kind 0: ground, 1: grass, 2: flowers.
Shader "MangaWorld/Meadow"
{
    Properties
    {
        _Kind ("Kind", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
        [Toggle] _Cut ("Alpha to coverage", Float) = 0
    }
    CGINCLUDE
    #pragma target 4.5
    #pragma multi_compile_instancing
    #include "Ink.cginc"
    float _Kind;
    // grass   vertex: root, normal: (height, lean, random), uv: (way up, side), uv2: (tone, only near)
    // flowers vertex: root, normal: facing, colour: (tone, random, lean), uv: place on the head or (9, way up), uv2:
    // (height, side or radius)
    struct A
    {
        float4 p : POSITION;
        float3 n : NORMAL;
        float4 c : COLOR;
        float2 u : TEXCOORD0;
        float2 k : TEXCOORD1;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };
    struct V
    {
        float4 pos : SV_POSITION;
        float3 w : TEXCOORD0;
        float4 d : TEXCOORD1;
        float2 q : TEXCOORD2;
        UNITY_VERTEX_INPUT_INSTANCE_ID UNITY_VERTEX_OUTPUT_STEREO
    };
    float3 arc(float3 root, float h, float s, float a, float2 dir)
    {
        float k = abs(a) < .02 ? .02 : a;
        return root + h * float3(dir.x * (1. - cos(k * s)) / k, sin(k * s) / k, dir.y * (1. - cos(k * s)) / k);
    }
    float bend(float3 r, float2 w, float rnd)
    {
        float g = vn(r.xz * float2(.8, 1.1) + float2(_UdonT * 1.5, _UdonT * .3)), l = length(w);
        return clamp(l * 2.1 + g * .5 - .12 + .07 * sin(_UdonT * (3. + rnd * 3.) + rnd * 40.) * (1. + l * 2.), -.2, 1.9);
    }
    float3 across(float3 p)
    {
        float3 d = p - middle();
        return normalize(float3(d.z, 0., -d.x) + 1e-5);
    }
    V vert(A i)
    {
        V o;
        UNITY_SETUP_INSTANCE_ID(i);
        UNITY_INITIALIZE_OUTPUT(V, o);
        UNITY_TRANSFER_INSTANCE_ID(i, o);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        float3 r = i.p.xyz, w = r;
        [branch] if (_Kind > 1.5)
        {
            float h = i.k.x, rnd = i.c.g, lean = i.c.b * 6.283;
            float2 v = air(r);
            float a = bend(r, v, rnd) * .6 + (rnd - .5) * .7; // each has its own lean
            float2 dir = normalize(v * 2. + float2(cos(lean), sin(lean)) * .9);
            bool stem = i.u.x > 5.;
            w = arc(r, h, stem ? i.u.y : 1., a, dir);
            if (stem && i.u.x < 8.) // a leaf: a thread from the stem, its tip carried by the normal
                w = arc(r, h, i.u.y, a, dir) + i.n * h + across(r) * i.k.y * max(.004, distance(r, middle()) * .0005);
            else if (stem)
                w += across(r) * i.k.y * max(.006, distance(r, middle()) * .0008);
            else
            {
                float3 n = normalize(i.n + float3(dir.x, 0., dir.y) * a * .8), t = normalize(cross(n, float3(.1, 1., .2))),
                       b = cross(t, n);
                w += (t * i.u.x + b * i.u.y + n * .22 * dot(i.u, i.u)) * i.k.y;
            }
            o.d = float4(i.c.r, i.c.g, 0., distance(w, middle()));
            o.q = i.u;
        }
        else if (_Kind > .5)
        {
            float h = i.n.x, s = i.u.x, rnd = i.n.z, dist = distance(r, middle());
            float2 v = air(r);
            float a = bend(r, v, rnd);
            float2 dir = normalize(v * 2. + float2(cos(i.n.y), sin(i.n.y)) * float2(.22, .35) + 1e-4);
            float thin = smoothstep(9., 13., dist);
            h *= 1. - i.k.y * thin; // two in three blades sink away before the coarse mesh takes over
            float tread = 0.;
            for (int k = 0; k < (int)_UdonPeople; k++)
            {
                float2 z = r.xz - _UdonFeet[k].xz;
                tread = max(tread, smoothstep(.42, .1, length(z)) * step(abs(_UdonFeet[k].y - r.y), .6));
            }
            a = lerp(a, 1.75, tread * .8);
            h *= 1. - .45 * tread;
            w = arc(r, h, s, a, dir) + across(r) * i.u.y * max(.0105, dist * .0011) * (1. - s * s) * (s < .01 ? .25 : 1.) *
                                           (1. + .5 * rnd) * (1. + .9 * thin);
            o.d = float4(s, smoothstep(.75, 1.45, a), i.k.x, dist);
        }
        else o.d.w = distance(w, middle());
        o.w = w;
        o.pos = UnityWorldToClipPos(w);
        return o;
    }
    float4 frag(V i, fixed face : VFACE) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
        [branch] if (_Kind > 1.5)
        {
            if (i.q.x > 5.)
                return paper(pal(.1, .02, .5));
            // A cosmos: eight petals, narrow at the base, each ending in small teeth at its own
            // length, a vein down the middle, and a seeded heart. Three kinds: paper, hatched and ink.
            float r = length(i.q), turn = atan2(i.q.y, i.q.x) * 8. / 6.2832 + i.d.y * 8., petal = floor(turn),
                  k = abs(frac(turn) - .5) * 2., own = frac(sin(petal * 12.9898 + i.d.y * 78.233) * 43758.5453);
            float px = fwidth(r) + 1e-5, arc = r * .3927, w = max(.06, px * 1.6);
            float end = .9 + .14 * own - .05 * abs(sin(k * 4.71)), wide = lerp(.4, .95, smoothstep(.16, .6, r)),
                  fine = smoothstep(.09, .03, px); // veins and hatching fade where the flower is small in the eye
            float d = max(min((wide - k) * arc, end - r), .2 - r); // how far inside the flower
            float ink = 1. - smoothstep(w - px, w, d);
            ink = max(ink, fine * (1. - smoothstep(px * .4, px * 1.2, k * arc)) * step(.3, r) * step(r, .5 + .25 * own));
            ink = max(ink, fine * (1. - smoothstep(px * .4, px * 1.1, abs(k - .4) * arc)) * step(.27, r) * step(r, .38 + .1 * own));
            if (i.d.x < .6) // one in four is still a bud: a closed drop on its stem, two sepals drawn up it
            {
                float2 b = float2(i.q.x * 1.7, i.q.y - .08 * (1. - i.q.y));
                d = .46 - length(b);
                ink = 1. - smoothstep(w - px, w, d);
                ink = max(ink, fine * (1. - smoothstep(px * .5, px * 1.3, abs(abs(i.q.x) - .1 * (1. - i.q.y)))) * step(i.q.y, .1));
            }
            else if (r < .2)
            {
                ink = max(1. - smoothstep(px * .6, px * 1.6, .2 - r), step(length(frac(i.q * 21.) - .5), .3) * fine + (1. - fine) * .5);
            }
            // Petals are paper with an ink line at any hour.
            float4 o = paper(lerp(pal(.99, .97, .85), .04, ink));
            o.a = saturate(d / px + .5);
            clip(o.a - .02);
            return o;
        }
        if (_Kind > .5)
        {
            float s = i.d.x, t = pal(1., .62, .42);
            // Paper blades over roots in a light screentone, each blade's tone ending at its own height.
            float root = .14 + .26 * frac(i.d.z * 37.31), soft = fwidth(s) + 1e-4;
            float c = lerp(pal(.74, 0., 0.), pal(.97, .16, .03), smoothstep(root - soft, root + soft, s));
            c = lerp(c, t, smoothstep(.55, 1., s) * (.2 + .8 * step(.55, i.d.z)));
            c = lerp(c, lerp(t, 1., .35), i.d.y * smoothstep(.35, .9, s) * .65); // the pale wave of a gust passing
            c += flash(i.w, float3(0., 1., 0.)) * .35 * s;
            c = haze(c, i.d.w * .6);
            return paper(tone(c, surfacedots(float2(i.w.x + i.w.z, i.w.y), i.d.w, darkness(c))));
        }
        clip(i.w.y);
        float3 p = site(i.w);
        float c = pal(.92, .05, 0.) * (.85 + .3 * vn(p.xz * 5.));
        c += flash(i.w, float3(0., 1., 0.)) * .25;
        c = lerp(pal(1., .8, .2), c, smoothstep(.05, .13, p.y + .04 * vn(p.xz * 4.)));
        return paper(tone(c, surfacedots(p.xz, i.d.w, darkness(c))));
    }
    ENDCG
    SubShader
    {
        Tags { "Queue" = "Geometry+475" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
        Pass { Cull [_Cull] AlphaToMask [_Cut] Stencil { Ref 1 Pass Replace } CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            ENDCG }
    }
}
