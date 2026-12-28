// A speech balloon: paper inside a pen line that swells and thins like a drawn one, with
// a tail that curves to whoever speaks. One quad; the shape is a distance field, so the
// line is as sharp from a hand's width as from across the meadow.
Shader "Huci/Bubble"
{
    Properties
    {
        _Block ("Text: widest line in ems, lines", Vector) = (8, 2, 0, 0)
        _BlockTo ("The same once the lines have settled", Vector) = (8, 2, 0, 0)
        _Settled ("When they began to settle", Float) = -1000
        _At ("To the near lower corner of the text (m)", Vector) = (0.4, 0.2, 0, 0)
        _Side ("1: grows to the right, -1: to the left", Float) = 1
        _Tip ("To the tip of the tail (m); z = 1: from the middle, towards whoever asked", Vector) = (0.1, 0.1, 0, 0)
        _Em ("Size of the lettering (m)", Float) = 0.06
        _Leading ("Line height in ems", Float) = 1.25
        _Bend ("How much the tail curves", Float) = 0.5
        _Show ("Shown (0 to 1)", Float) = 1
    }
    SubShader
    {
        Tags { "Queue" = "Geometry+480" "RenderType" = "Opaque" "IgnoreProjector" = "True" "DisableBatching" = "True" }
        Pass
        {
            Cull Off
            AlphaToMask On // the outer edge is smooth where the headset samples more than once a pixel
            Stencil { Ref 1 Pass Replace } // part of the drawn world for the page pass
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "Balloon.cginc"
            float _Bend;
            float4 _Tip, _UdonHuciAsker; // where the one who asked is; w = 0: nobody
            struct A
            {
                float4 p : POSITION;
                float2 u : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct V
            {
                float4 pos : SV_POSITION;
                float2 at : TEXCOORD0;
                float4 body : TEXCOORD1; // middle, half axes
                float3 tip : TEXCOORD2;  // tip of the tail, scale
                UNITY_VERTEX_OUTPUT_STEREO
            };
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                Plane p = plane();
                float2 mid, axes;
                shape(p.scale, mid, axes);
                float2 tip = _Tip.xy * lerp(1., p.scale, .3);
                if (_Tip.z > .5)
                {
                    // The visitor's line points at the visitor: down and out to the viewer when it is
                    // theirs, towards the other player when it is not.
                    float3 asker = _UdonHuciAsker.xyz - p.anchor;
                    float2 to = float2(dot(asker, p.right), dot(asker, p.up)) - mid;
                    bool other = _UdonHuciAsker.w > .5 && distance(_UdonHuciAsker.xyz, p.eye) > .4 && length(to) > .05;
                    tip = mid + (other ? normalize(to) * min(length(to), axes.y + length(_Tip.xy) * p.scale) : _Tip.xy * p.scale);
                }
                // The quad covers the balloon and its tail, with room for the line.
                float2 lo = min(mid - axes, tip) - .03 * p.scale, hi = max(mid + axes, tip) + .03 * p.scale;
                o.at = lerp(lo, hi, i.u);
                o.body = float4(mid, axes);
                o.tip = float3(tip, p.scale);
                o.pos = _Show > 0. ? place(p, o.at, .3) : 0.;
                return o;
            }
            // Distance to |x/a|^n + |y/b|^n = 1: the level divided by its slope.
            float oval(float2 p, float2 axes, float n)
            {
                float2 e = abs(p / axes) + 1e-4;
                float s = pow(e.x, n) + pow(e.y, n), f = pow(s, 1. / n);
                float2 g = pow(e, n - 1.) * pow(s, 1. / n - 1.) / axes;
                return (f - 1.) / max(length(g), 1e-3);
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float s = i.tip.z;
                float2 mid = i.body.xy, axes = i.body.zw, p = i.at;
                // The line is redrawn a few times a second and never quite the same, like the rest of the page.
                float boil = floor(_UdonT * 6.) * 5.3;
                p += (float2(vn(p * 7. / s + boil), vn(p * 7. / s + boil + 31.7)) - .5) * .008 * s;
                float body = oval(p - mid, axes, 2.2);
                // The tail: a tapering stroke from inside the balloon to its tip, bent to one side.
                float2 way = i.tip.xy - mid, dir = normalize(way + float2(1e-4, -1e-4));
                float reach = 1. / pow(pow(abs(dir.x / axes.x) + 1e-4, 2.2) + pow(abs(dir.y / axes.y) + 1e-4, 2.2), 1. / 2.2);
                float2 root = mid + dir * reach * .8, along = i.tip.xy - root;
                float len = max(length(along), 1e-3);
                along /= len;
                float2 q = float2(dot(p - root, along), dot(p - root, float2(-along.y, along.x)));
                float t = saturate(q.x / len), side = _Bend * len * .16 * sin(t * 3.14159) * sign(dir.x + 1e-4);
                float tail = max(abs(q.y - side) - .03 * s * (1. - t) * (1. - .4 * t), q.x - len);
                tail = max(tail, -q.x);
                float k = .035 * s, h = saturate(.5 + .5 * (tail - body) / k);
                float d = lerp(tail, body, h) - k * h * (1. - h);
                // Heavier below and to the right, as a nib leaves it.
                float pen = .0085 * s * (1. + .5 * dot(normalize(p - mid + 1e-4), float2(.45, -.89))) * (.85 + .3 * vn(p * 5. / s + 9.));
                float halo = .006 * s; // a rim of paper outside the line keeps it clear of whatever is behind
                float w = fwidth(d);
                float ink = smoothstep(-pen - w, -pen + w, d) * (1. - smoothstep(-w, w, d));
                float4 o = paper(lerp(.99 * pal(1., 1., .95), .03, ink));
                o.a = saturate(.5 - (d - halo) / max(w, 1e-5));
                clip(o.a - .01);
                return o;
            }
            ENDCG
        }
    }
}
