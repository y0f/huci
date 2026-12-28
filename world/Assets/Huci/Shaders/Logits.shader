Shader "Huci/Logits" {
    Properties {
        _Tok ("Embedding table", 2D) = "black" {}
        _X ("Input", 2D) = "black" {}
        _PerRow ("Rows side by side", Float) = 1
        _Width ("Row width in texels", Float) = 1
        _Across ("Output width", Float) = 256
    }
    SubShader {
        Cull Off ZWrite Off ZTest Always
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Huci.cginc"
            // A score for every token: the embedding table times x, one pixel per token.
            Texture2D<float4> _Tok, _X;
            float _PerRow, _Width, _Across;
            float4 frag(v2f i) : SV_Target {
                int v = (int)i.pos.y * (int)_Across + (int)i.pos.x, perRow = (int)_PerRow, width = (int)_Width;
                int col = (v % perRow) * width, r = v / perRow;
                float s = 0;
                [loop] for (int j = 0; j < width; j++) s += dot(AT(_Tok, col + j, r), AT(_X, j, 0));
                return s;
            }
            ENDCG
        }
    }
}
