Shader "MangaWorld/Sky"
{
    Properties
    {
        [NoScaleOffset] _CloudA ("Clouds", 2D) = "black" {}
        [NoScaleOffset] _CloudB ("Clouds later", 2D) = "black" {}
    }
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            Stencil { Ref 1 Pass Replace }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Heaven.cginc"
            struct A
            {
                float4 p : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct V
            {
                float4 pos : SV_POSITION;
                float3 d : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };
            V vert(A i)
            {
                V o;
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_INITIALIZE_OUTPUT(V, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(i.p);
                o.d = i.p.xyz;
                return o;
            }
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 d = site(normalize(i.d));
                float v = sky(d, pixel() * .8, true);
                return paper(line_(tone(v, skydots(d, darkness(v))), v, gInk));
            }
            ENDCG
        }
    }
}
