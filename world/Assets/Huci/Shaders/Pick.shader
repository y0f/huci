Shader "Huci/Pick" {
    Properties {
        _Logits ("Scores", 2D) = "black" {}
        _Width ("Scores width", Float) = 256
        _Height ("Scores height", Float) = 192
        _Temperature ("Temperature", Float) = 0.3
    }
    SubShader {
        Cull Off ZWrite Off ZTest Always
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Huci.cginc"
            // Samples the next token from the softmax at this temperature: the highest score
            // after adding Gumbel noise. The noise comes from an integer hash of the token
            // id and the seed, so it does not depend on float precision.
            Texture2D<float4> _Logits;
            float _Width, _Height, _Temperature;
            uint hash(uint v) {
                uint s = v * 747796405u + 2891336453u;
                uint w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
                return (w >> 22u) ^ w;
            }
            float4 frag(v2f i) : SV_Target {
                int width = (int)_Width, height = (int)_Height, pick = 0;
                uint seed = hash((uint)(_UdonHuciSeed * 1000) + 1u);
                float best = -1e30;
                [loop] for (int y = 0; y < height; y++) {
                    [loop] for (int x = 0; x < width; x++) {
                        int id = y * width + x;
                        float u = ((hash((uint)id ^ seed) >> 8) + 0.5) / 16777216.0;
                        float s = AT(_Logits, x, y).r - _Temperature * log(-log(u));
                        if (s > best) { best = s; pick = id; }
                    }
                }
                return pick;
            }
            ENDCG
        }
    }
}
