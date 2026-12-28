Shader "Huci/Embed" {
    Properties {
        _Tok ("Embedding table", 2D) = "black" {}
        _Picked ("Picked token", 2D) = "black" {}
        _PerRow ("Rows side by side", Float) = 1
        _Width ("Row width in texels", Float) = 1
    }
    SubShader {
        Cull Off ZWrite Off ZTest Always
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Huci.cginc"
            // The embedding row of a token. The table holds several rows side by side.
            Texture2D<float4> _Tok, _Picked;
            float _PerRow, _Width;
            float4 frag(v2f i) : SV_Target {
                int token = _UdonHuciMode > 0.5 ? (int)round(AT(_Picked, 0, 0).r) : (int)round(_UdonHuciToken);
                int perRow = (int)_PerRow;
                return AT(_Tok, (token % perRow) * (int)_Width + (int)i.pos.x, token / perRow);
            }
            ENDCG
        }
    }
}
