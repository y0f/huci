// A card of paper with a pen frame: the board Huci is typed to on.
Shader "Huci/Card"
{
    Properties
    {
        _Size ("Width and height in metres", Vector) = (1, 0.6, 0, 0)
    }
    SubShader
    {
        Tags { "Queue" = "Geometry+480" "RenderType" = "Opaque" "IgnoreProjector" = "True" }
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
            float4 _Size;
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
                UNITY_VERTEX_OUTPUT_STEREO
            };
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(i.p);
                o.u = i.u;
                return o;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 p = i.u * _Size.xy, edge = min(p, _Size.xy - p);
                float d = min(edge.x, edge.y), w = fwidth(d);
                return paper(lerp(.03, .99 * pal(1., 1., .95), smoothstep(.009 - w, .009 + w, d)));
            }
            ENDCG
        }
    }
}
