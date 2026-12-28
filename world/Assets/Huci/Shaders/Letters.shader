// The lettering in a balloon. Every letter is a quad that finds its own place: a small
// texture holds, per letter, where it stands, which glyph it is and when it was written,
// and the glyphs are distance fields in one atlas. So a line of text is one draw call, is
// sharp at any distance, and each letter is inked in as the model picks it.
Shader "Huci/Letters"
{
    Properties
    {
        _Atlas ("Glyphs (distance fields, 10 x 10)", 2D) = "black" {}
        _Glyphs ("Letters: x, y in ems, glyph, time written; second row: where they settle", 2D) = "black" {}
        _Slots ("Letters in the mesh", Float) = 128
        _Block ("Text: widest line in ems, lines", Vector) = (8, 2, 0, 0)
        _BlockTo ("The same once the lines have settled", Vector) = (8, 2, 0, 0)
        _Settled ("When they began to settle", Float) = -1000
        _At ("To the near lower corner of the text (m)", Vector) = (0.4, 0.2, 0, 0)
        _Side ("1: grows to the right, -1: to the left", Float) = 1
        _Em ("Size of the lettering (m)", Float) = 0.06
        _Leading ("Line height in ems", Float) = 1.25
        _Cell ("A glyph's cell in ems", Float) = 1.6
        _Show ("Shown (0 to 1)", Float) = 1
    }
    SubShader
    {
        Tags { "Queue" = "Geometry+481" "RenderType" = "Transparent" "IgnoreProjector" = "True" "DisableBatching" = "True" }
        Pass
        {
            Cull Off ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #pragma multi_compile_instancing
            #include "Balloon.cginc"
            Texture2D _Atlas, _Glyphs;
            SamplerState sampler_trilinear_clamp;
            float _Slots, _Cell;
            struct A
            {
                float4 p : POSITION;  // corner, -0.5 to 0.5
                float2 u : TEXCOORD0; // corner, 0 to 1
                float2 k : TEXCOORD1; // which letter
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct V
            {
                float4 pos : SV_POSITION;
                float3 u : TEXCOORD0; // place in the atlas, how far written
                UNITY_VERTEX_OUTPUT_STEREO
            };
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float4 letter = _Glyphs.Load(int3(i.k.x, 0, 0));
                if (letter.b < 0. || _Show <= 0.)
                    return o; // a space, or nothing yet
                letter.xy = lerp(letter.xy, _Glyphs.Load(int3(i.k.x, 1, 0)).xy, settled());
                Plane p = plane();
                float2 mid, axes;
                shape(p.scale, mid, axes);
                float written = saturate((_UdonNow - letter.a) / .16), grow = lerp(.55, 1., written * (2. - written));
                float2 at = mid + (letter.xy + i.p.xy * _Cell * grow) * _Em * p.scale;
                o.pos = place(p, at, .33);
                float glyph = floor(letter.b + .5), row = floor(glyph / 10.);
                o.u = float3((glyph - row * 10. + i.u.x) / 10., 1. - (row + 1. - i.u.y) / 10., written);
                return o;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                // No coarser than a quarter: past that the cells of the atlas run into each other.
                float level = min(_Atlas.CalculateLevelOfDetail(sampler_trilinear_clamp, i.u.xy), 2.);
                float d = _Atlas.SampleLevel(sampler_trilinear_clamp, i.u.xy, level).r, w = max(fwidth(d), .004);
                float4 o = paper(.03);
                // Small in the eye, the strokes are drawn a little heavier so they do not drop out.
                o.a = smoothstep(.5 - w, .5 + w, d + .6 * saturate(w - .03)) * i.u.z;
                return o;
            }
            ENDCG
        }
    }
}
