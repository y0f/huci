Shader "Huci/Mix" {
    Properties {
        _S ("Scores", 2D) = "black" {}
        _KV ("Store", 2D) = "black" {}
        _Head4 ("Head width in texels", Float) = 16
        _Group ("Heads per key head", Float) = 3
        _Values ("Column where the values start", Float) = 192
    }
    SubShader {
        Cull Off ZWrite Off ZTest Always
        Pass {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            #include "Huci.cginc"
            // Softmax over the scores of one head, then the weighted sum of the stored values.
            Texture2D<float4> _S, _KV;
            float _Head4, _Group, _Values;
            float4 frag(v2f i) : SV_Target {
                int x = (int)i.pos.x, head4 = (int)_Head4, h = x / head4;
                int v = (int)_Values + (h / (int)_Group) * head4 + x % head4, count = (int)round(_UdonHuciPosition) + 1;
                float top = -1e30;
                [loop] for (int t = 0; t < count; t++) top = max(top, AT(_S, t, h).r);
                float total = 0;
                float4 sum = 0;
                [loop] for (int u = 0; u < count; u++) { float e = exp(AT(_S, u, h).r - top); total += e; sum += e * AT(_KV, v, u); }
                return sum / total;
            }
            ENDCG
        }
    }
}
