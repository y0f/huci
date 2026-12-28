Shader "Huci/Linear" {
    Properties {
        _W ("Weights", 2D) = "black" {}
        _X ("Input", 2D) = "black" {}
        _Add ("Residual", 2D) = "black" {}
        _N ("Input width in texels", Float) = 1
        _Norm ("1: RMS-normalise the input", Float) = 0
        _Mode ("1: add the residual", Float) = 0
        _Store ("1: write only the row of this position", Float) = 0
    }
    SubShader {
        Cull Off ZWrite Off ZTest Always
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Huci.cginc"
            // y = W x for four rows per pixel. With _Norm the input is RMS-normalised first
            // (the gain is already in W). With _Mode a residual is added. With _Store the
            // result goes to one row of the target, the store of a layer, and every
            // other pixel keeps its value.
            Texture2D<float4> _W, _X, _Add;
            float _N, _Norm, _Mode, _Store;
            float4 frag(v2f i) : SV_Target {
                if (_Store > 0.5 && (int)i.pos.y != (int)round(_UdonHuciPosition)) discard;
                int n = (int)_N, o = (int)i.pos.x, r = 4 * o;
                float4 sum = 0;
                float squares = 0;
                [loop] for (int j = 0; j < n; j++) {
                    float4 v = AT(_X, j, 0);
                    squares += dot(v, v);
                    sum += float4(dot(AT(_W, j, r), v), dot(AT(_W, j, r + 1), v), dot(AT(_W, j, r + 2), v), dot(AT(_W, j, r + 3), v));
                }
                if (_Norm > 0.5) sum *= rsqrt(squares / (4 * n) + 1e-5);
                if (_Mode > 0.5) sum += AT(_Add, o, 0);
                return sum;
            }
            ENDCG
        }
    }
}
