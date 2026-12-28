Shader "Huci/Norm" {
    Properties {
        _X ("Input", 2D) = "black" {}
        _G ("Gain", 2D) = "black" {}
        _N ("Width in texels", Float) = 1
    }
    SubShader {
        Cull Off ZWrite Off ZTest Always
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Huci.cginc"
            // The final RMS norm, with its gain.
            Texture2D<float4> _X, _G;
            float _N;
            float4 frag(v2f i) : SV_Target {
                int n = (int)_N, x = (int)i.pos.x;
                float squares = 0;
                [loop] for (int j = 0; j < n; j++) { float4 v = AT(_X, j, 0); squares += dot(v, v); }
                return AT(_X, x, 0) * rsqrt(squares / (4 * n) + 1e-5) * AT(_G, x, 0);
            }
            ENDCG
        }
    }
}
