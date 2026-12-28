// Plain ink for lines and posts: black by day, light by night, like the pen lines of the world.
Shader "Huci/Ink"
{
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
            struct A
            {
                float4 p : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct V
            {
                float4 pos : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(i.p);
                return o;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return paper(pal(.03, .03, .86));
            }
            ENDCG
        }
    }
}
