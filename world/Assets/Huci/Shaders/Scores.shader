Shader "Huci/Scores" {
    Properties {
        _KV ("Store", 2D) = "black" {}
        _Half4 ("Half a head in texels", Float) = 8
        _Group ("Heads per key head", Float) = 3
        _Keys ("Column where the keys start", Float) = 144
        _Theta ("Rotary base", Float) = 100000
    }
    SubShader {
        Cull Off ZWrite Off ZTest Always
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Huci.cginc"
            // Attention scores: one pixel per (earlier position t, head). Query and key are
            // stored unrotated; rotating both by their positions equals rotating the pair
            // (first half, second half) of the key by the distance t - position.
            Texture2D<float4> _KV;
            float _Half4, _Group, _Keys, _Theta;
            float4 frag(v2f i) : SV_Target {
                int t = (int)i.pos.x, h = (int)i.pos.y, position = (int)round(_UdonHuciPosition), half4 = (int)_Half4;
                if (t > position) discard;
                int q = h * 2 * half4, k = (int)_Keys + (h / (int)_Group) * 2 * half4;
                float pairs = 4 * half4, s = 0;
                [loop] for (int j = 0; j < half4; j++) {
                    float4 qa = AT(_KV, q + j, position), qb = AT(_KV, q + half4 + j, position);
                    float4 ka = AT(_KV, k + j, t), kb = AT(_KV, k + half4 + j, t);
                    float4 angle = (t - position) * pow(_Theta, -(4 * j + float4(0, 1, 2, 3)) / pairs);
                    s += dot(qa * ka + qb * kb, cos(angle)) + dot(qb * ka - qa * kb, sin(angle));
                }
                return s * rsqrt(2 * pairs);
            }
            ENDCG
        }
    }
}
