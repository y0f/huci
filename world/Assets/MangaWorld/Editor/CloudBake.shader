// Sphere-traced billow noise around the whole horizon. Red, green: light from the noon and the evening sun, blue: openness, alpha: cover.
Shader "Hidden/MangaWorld/CloudBake"
{
    SubShader { Cull Off ZWrite Off ZTest Always Pass {
        CGPROGRAM
        #pragma vertex vert_img
        #pragma fragment frag
        #pragma target 4.5
        #include "UnityCG.cginc"
        float4 _S[40];
        int _N;
        float _Evo;
        float4 _Rect;
        float3 h3(float3 p)
        {
            p = frac(p * float3(.1031, .1030, .0973));
            p += dot(p, p.yxz + 33.33);
            return frac((p.xxy + p.yxx) * p.zyx);
        }
        float puff(float3 p)
        {
            float3 i = floor(p - .5), f = p - i;
            float d = 9.;
            for (int k = 0; k < 8; k++)
            {
                float3 g = float3(k & 1, (k >> 1) & 1, (k >> 2) & 1), r = g + .18 + .64 * h3(i + g) - f;
                d = min(d, dot(r, r));
            }
            return 1. - min(sqrt(d), 1.);
        }
        float body(float3 p)
        {
            float d = 1e3;
            for (int k = 0; k < _N; k++)
            {
                float s = length((p - _S[k].xyz) * float3(1., 1.12, 1.)) - _S[k].w, h = max(.35 - abs(d - s), 0.) / .35;
                d = min(d, s) - h * h * .0875;
            }
            return d;
        }
        float sdf(float3 p, int oct)
        {
            float d = body(p);
            if (d > 1.1)
                return d - .62;
            float3 q = p + float3(_Evo * .35, -_Evo * .22, _Evo * .5);
            float a = .60, f = 1.1;
            for (int k = 0; k < min(oct, 3); k++)
            {
                d -= a * (puff(q * f) - .18);
                q = q.yzx * 1.03 + 7.1;
                f *= 2.15;
                a *= .40;
            }
            return d;
        }
        float4 frag(v2f_img i) : SV_Target
        {
            float2 uv = _Rect.xy + i.uv * _Rect.zw;
            float az = (uv.x - .5) * UNITY_TWO_PI;
            float3 rd = normalize(float3(sin(az), uv.y * 1.2, -cos(az)));
            float t = 6.5, d = 1., near = 9., nt = t;
            bool hit = false;
            [loop] for (int s = 0; s < 72; s++)
            {
                d = sdf(rd * t, 4);
                if (d < near)
                {
                    near = d;
                    nt = t;
                }
                if (d < .006 * t * .2)
                {
                    hit = true;
                    break;
                }
                t += max(d * .62, .01);
                if (t > 15.)
                    break;
            }
            float cov = hit ? 1. : smoothstep(.055, 0., near);
            if (cov <= 0.)
                return 0;
            float3 p = rd * (hit ? t : nt), n, m;
            float2 e = float2(.13, 0.), h = e * .5;
            n = float3(sdf(p + e.xyy, 1) - sdf(p - e.xyy, 1), sdf(p + e.yxy, 1) - sdf(p - e.yxy, 1),
                       sdf(p + e.yyx, 1) - sdf(p - e.yyx, 1));
            m = float3(sdf(p + h.xyy, 4) - sdf(p - h.xyy, 4), sdf(p + h.yxy, 4) - sdf(p - h.yxy, 4),
                       sdf(p + h.yyx, 4) - sdf(p - h.yyx, 4));
            n = normalize(n + .12 * (m - rd * dot(m, rd)));
            // the light keeps the angle it has in front of you, all the way around
            float2 c;
            sincos(az, c.x, c.y);
            float3 l0 = normalize(float3(.45 * c.y - .45 * c.x, .8, .45 * c.x + .45 * c.y)),
                   l1 = normalize(float3(-.9 * c.y + .05 * c.x, .12, -.9 * c.x - .05 * c.y));
            float2 L = 1.;
            for (int k = 1; k < 6; k++)
            {
                float s = k * .22;
                L.x = min(L.x, .7 + 1.1 * sdf(p + l0 * s, 1) / s);
                L.y = min(L.y, .7 + 1.1 * sdf(p + l1 * s, 1) / s);
            }
            L = saturate(L);
            float ao = saturate(.45 + sdf(p + n * .5, 2) * 1.1);
            return float4((dot(n, l0) * .5 + .5) * (.35 + .65 * L.x) * (.6 + .4 * ao), (dot(n, l1) * .5 + .5) * (.3 + .7 * L.y),
                          ao, cov);
        }
        ENDCG } }
}
