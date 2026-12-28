Shader "Huci/Log" {
    Properties {
        _Picked ("Picked token", 2D) = "black" {}
    }
    SubShader {
        Cull Off ZWrite Off ZTest Always
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Huci.cginc"
            // Keeps the picked token for the script to read: one pixel per position, the id
            // split over two 8-bit channels because the readback is 8-bit.
            Texture2D<float4> _Picked;
            float4 frag(v2f i) : SV_Target {
                if ((int)i.pos.x != (int)round(_UdonHuciPosition)) discard;
                int id = (int)round(AT(_Picked, 0, 0).r);
                return float4((id % 256) / 255.0, (id / 256) / 255.0, 0, 1);
            }
            ENDCG
        }
    }
}
