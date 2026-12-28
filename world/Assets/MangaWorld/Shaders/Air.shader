// The wind over the hill, 64 metres square, as a texture that feeds itself: gusts wander, people and the train leave wakes.
Shader "MangaWorld/Air"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #include "Ink.cginc"
            #include "UnityCustomRenderTexture.cginc"
            #pragma vertex CustomRenderTextureVertexShader
            #pragma fragment frag
            #pragma target 4.5
            float4 _UdonTrain; // front, back, line, speed
            float4 _UdonGust; // place, strength
            float4 frag(v2f_customrendertexture i) : SV_Target
            {
                float dt = clamp(unity_DeltaTime.x, .001, .05), t = _UdonT, blow = _UdonHour.w;
                float2 uv = i.globalTexcoord.xy, v = tex2D(_SelfTexture2D, uv).xy;
                v = tex2D(_SelfTexture2D, uv - v * dt * 3.2 / AIR_SIZE).xy;
                float2 w = uv * AIR_SIZE + AIR_MIN, q = w / 7.;
                float gust = sin(q.x * 2.1 + t * .9 + sin(q.y * 3. + t * .31) * 1.3) * sin(t * .37 + q.x * .8);
                float2 aim = float2(-.34 - .24 * gust, .11 * sin(q.x * 3.7 + t * 1.3 + q.y * 5.)) * blow;
                v += (aim - v) * (1. - exp(-dt * .8));
                for (int k = 0; k < (int)_UdonPeople; k++)
                {
                    float2 z = w - _UdonFeet[k].xz;
                    float g = exp(-dot(z, z) / .5);
                    v += (_UdonPush[k].xz * .55 + z * .8 * min(_UdonFeet[k].w, 2.)) * g * dt * 5.;
                }
                float2 z = w - _UdonGust.xy;
                float far = length(z);
                v += z / max(far, .3) * exp(-far * far / 9.) * _UdonGust.z * dt * 14.;
                float in_ =
                    smoothstep(_UdonTrain.x - 3., _UdonTrain.x + 2., w.x) * smoothstep(_UdonTrain.y + 3., _UdonTrain.y - 2., w.x);
                v.x += _UdonTrain.w * .09 * in_ * exp(-abs(w.y - _UdonTrain.z) * .16) * dt;
                return float4(clamp(v, -1.6, 1.6), 0., 1.);
            }
            ENDCG
        }
    }
}
