// Last thing on the page: whatever brought its own colours (people, menus) is drawn in grey too.
Shader "MangaWorld/Page"
{
    SubShader
    {
        Tags { "Queue" = "Transparent+900" "RenderType" = "Transparent" "IgnoreProjector" = "True" "ForceNoShadowCasting" = "True" }
        GrabPass { "_MangaPage" }
        CGINCLUDE
        #pragma target 4.5
        #pragma multi_compile_instancing
        #include "Ink.cginc"
        UNITY_DECLARE_SCREENSPACE_TEXTURE(_MangaPage);
        struct V
        {
            float4 pos : SV_POSITION;
            float4 g : TEXCOORD0;
            UNITY_VERTEX_OUTPUT_STEREO
        };
        V vert(appdata_base i)
        {
            V o;
            UNITY_SETUP_INSTANCE_ID(i);
            UNITY_INITIALIZE_OUTPUT(V, o);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
            o.pos = float4(i.vertex.xy, UNITY_NEAR_CLIP_VALUE, 1.);
            o.g = ComputeGrabScreenPos(o.pos);
            return o;
        }
        float grey(V i)
        {
            float3 c = UNITY_SAMPLE_SCREENSPACE_TEXTURE(_MangaPage, i.g.xy / i.g.w).rgb;
            return dot(c, float3(.2126, .7152, .0722));
        }
        ENDCG
        Cull Off ZWrite Off ZTest Always
        Pass // the world itself is grey already; this catches see-through things in front of it
        {
            Stencil { Ref 0 Comp NotEqual }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                return float4(grey(i).xxx, 1.);
            }
            ENDCG
        }
        Pass // people: clean paper, clean ink, few tones between
        {
            Stencil { Ref 0 Comp Equal }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(V i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float v = LinearToGammaSpace(grey(i).xxx).r, s = v * 5., f = frac(s);
                v = (floor(s) + smoothstep(.35, .65, f)) / 5.;
                return float4(GammaToLinearSpace(lerp(v, smoothstep(0., 1., v), .5).xxx), 1.);
            }
            ENDCG
        }
    }
}
