Shader "Huci/Gated" {
    Properties {
        _Gate ("Gate weights", 2D) = "black" {}
        _Up ("Up weights", 2D) = "black" {}
        _X ("Input", 2D) = "black" {}
        _N ("Input width in texels", Float) = 1
    }
    SubShader {
        Cull Off ZWrite Off ZTest Always
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Huci.cginc"
            // silu(gate n) * (up n), where n is the input RMS-normalised (gains are in the weights).
            Texture2D<float4> _Gate, _Up, _X;
            float _N;
            float4 frag(v2f i) : SV_Target {
                int n = (int)_N, r = 4 * (int)i.pos.x;
                float4 a = 0, b = 0;
                float squares = 0;
                [loop] for (int j = 0; j < n; j++) {
                    float4 v = AT(_X, j, 0);
                    squares += dot(v, v);
                    a += float4(dot(AT(_Gate, j, r), v), dot(AT(_Gate, j, r + 1), v), dot(AT(_Gate, j, r + 2), v), dot(AT(_Gate, j, r + 3), v));
                    b += float4(dot(AT(_Up, j, r), v), dot(AT(_Up, j, r + 1), v), dot(AT(_Up, j, r + 2), v), dot(AT(_Up, j, r + 3), v));
                }
                float scale = rsqrt(squares / (4 * n) + 1e-5);
                a *= scale;
                return a / (1 + exp(-a)) * (b * scale);
            }
            ENDCG
        }
    }
}
