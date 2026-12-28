// One layer of the model as a sheet of paper: its stored queries, keys and values for the
// conversation so far, printed as screentone. Positive values are dots, negative values
// are diamonds. The sheet turns to its negative while its layer is being computed.
Shader "Huci/Screen"
{
    Properties
    {
        _MainTex ("Store of the layer", 2D) = "black" {}
        _Rows ("Rows in the store", Float) = 512
        _Layer ("Layer", Float) = 0
        _Atlas ("Glyphs, for its number", 2D) = "black" {}
        _Gain ("Gain", Float) = 0.35
        _Size ("Width and height in metres", Vector) = (0.5, 0.75, 0, 0)
    }
    SubShader
    {
        Tags { "Queue" = "Geometry+471" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
        Pass
        {
            Cull Off
            Stencil { Ref 1 Pass Replace } // part of the drawn world for the page pass
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "../../MangaWorld/Shaders/Ink.cginc"
            Texture2D<float4> _MainTex;
            float4 _MainTex_TexelSize, _Size;
            float _Rows, _Layer, _Gain, _UdonHuciPosition, _UdonHuciLayer;
            Texture2D _Atlas;
            struct A
            {
                float4 p : POSITION;
                float2 u : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct V
            {
                float4 pos : SV_POSITION;
                float2 u : TEXCOORD0;
                float3 w : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.w = mul(unity_ObjectToWorld, i.p).xyz;
                o.pos = UnityWorldToClipPos(o.w);
                o.u = i.u;
                return o;
            }
            // Mean of a block of the store: x in texels, y in rows.
            float block(float2 from, float2 size)
            {
                float sum = 0.;
                for (int k = 0; k < 4; k++)
                {
                    float2 at = from + size * (float2(k & 1, k >> 1) * .5 + .25);
                    sum += _MainTex.Load(int3(at, 0)).r;
                }
                return sum * .25;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 p = i.u * _Size.xy, edge = min(p, _Size.xy - p);
                float px = length(fwidth(p));
                // The print: a grid of cells inside a margin, each cell one halftone mark.
                const float margin = .035, foot = .085, cells = 22.;
                float2 inner = _Size.xy - float2(2. * margin, margin + foot), q = (p - float2(margin, foot)) / inner;
                float size = inner.x / cells;
                float2 grid = float2(cells, floor(inner.y / size)), cell = floor(q * grid), local = frac(q * grid) - .5;
                // The rows written so far fill the sheet, the first row at the top.
                float used = max(_UdonHuciPosition + 1., 24.);
                float2 from = float2(cell.x / grid.x * _MainTex_TexelSize.z, (1. - (cell.y + 1.) / grid.y) * used);
                float v = tanh(block(from, float2(_MainTex_TexelSize.z / grid.x, used / grid.y)) * _Gain), t = abs(v);
                // Positive cells are round dots, negative cells are diamonds.
                float r = .62 * sqrt(t), aa = px / size;
                float mark = v > 0. ? length(local) : (abs(local.x) + abs(local.y)) * .78;
                float ink = smoothstep(r + aa, r - aa, mark);
                ink = lerp(ink, t * .8, smoothstep(.35, .8, aa)); // too far away to see the marks: plain grey
                ink *= step(0., min(q.x, q.y)) * step(max(q.x, q.y), 1.);
                // A sheet turns to its negative from the top down while its layer is computed, and
                // back the same way as the next one starts.
                float down = 1. - q.y, lit = step(down, saturate(_UdonHuciLayer - _Layer + 1.)) * step(saturate(_UdonHuciLayer - _Layer), down);
                ink = lerp(ink, 1. - ink, lit * step(0., min(q.x, q.y)) * step(max(q.x, q.y), 1.));
                // Its number in the foot, so the line reads as layers 1 to 30.
                float number = _Layer + 1., em = .042;
                for (int k = 0; k < 2; k++)
                {
                    float digit = k == 0 ? floor(number / 10.) : number - 10. * floor(number / 10.);
                    float2 at = (p - float2(margin + em * (.45 + .62 * k), foot * .5 + .004)) / (em * 1.6) + .5;
                    if (all(at > 0.) && all(at < 1.))
                    {
                        float glyph = 16. + digit, row = floor(glyph / 10.);
                        float d = _Atlas.SampleLevel(sampler_linear_clamp, float2((glyph - row * 10. + at.x) / 10., 1. - (row + 1. - at.y) / 10.), 0).r;
                        ink = max(ink, smoothstep(.5 - .12, .5 + .12, d));
                    }
                }
                float pen_ = .009, frame = smoothstep(pen_ + px, pen_ - px, min(edge.x, edge.y));
                // By day ink on paper, by night light on dark, like the rest of the page.
                float sheet = pal(1., .97, .1), print = pal(.03, .03, .92);
                return paper(lerp(sheet, print, max(ink, frame)));
            }
            ENDCG
        }
    }
}
