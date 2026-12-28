// The sky as a function of direction. Clouds were traced once into two panoramas; every hour reads them differently.
#include "Ink.cginc"
Texture2D _CloudA, _CloudB;
SamplerState sampler_trilinear_repeatU_clampV;
static const float3 SUN = float3(.2, 3.45, -41.);
static const float3 MOON = float3(.095, .425, -.900);
float gInk;
float4 clouds(float3 d)
{
    float flat = length(d.xz);
    float2 uv = float2(atan2(d.x, -d.z) / UNITY_TWO_PI + .5, d.y / max(flat, .01) / 1.2);
    float2 gx = ddx(uv), gy = ddy(uv);
    gx.x -= round(gx.x);
    gy.x -= round(gy.x); // no seam behind you
    float m = smoothstep(0., 1., abs(frac(_UdonT / 120.) * 2. - 1.));
    float4 c = lerp(_CloudA.SampleGrad(sampler_trilinear_repeatU_clampV, uv, gx, gy),
                    _CloudB.SampleGrad(sampler_trilinear_repeatU_clampV, uv, gx, gy), m);
    c.a *= smoothstep(1., .9, uv.y);
    return c;
}
float at(float x, float edge)
{
    float f = max(fwidth(x), .002);
    return 1. - smoothstep(.9, 1.9, abs(x - edge) / f * max(pixel() / .0008, .7));
}
float islands(float2 a, float r, float2 off)
{
    return vn(a * r + off);
}
float sky(float3 d, float px, bool full)
{
    float h = max(d.y, 0.), hor = pal(1., 1., .34),
          c = lerp(lerp(hor, pal(.84, .70, .10), smoothstep(0., .20, h)), pal(.52, .20, 0.), smoothstep(.12, .52, h));
    if (full)
    {
        float2 q = d.xz / (h + .12);
        q.y += .25 * sin(q.x * .8);
        float ci = vn(q * float2(.35, 1.9) + float2(_UdonT * .012, q.x * .4) + 90.) *
                   vn(q * float2(.9, 5.5) + float2(_UdonT * .02, q.x * 1.1) + 90.);
        c = lerp(c, pal(1., .95, .22), smoothstep(.28, .75, ci) * .5 * smoothstep(.12, .3, h));
    }
    float3 sun = normalize(SUN);
    float sd = dot(d, sun);
    c += _UdonHour.y * (pow(max(sd, 0.), 9.) * .35 + pow(max(sd, 0.), 220.) * .6);
    c = lerp(c, .97, _UdonHour.y * smoothstep(.99895 - px * .05, .99895 + px * .05, sd));
    [branch] if (_UdonHour.z > .01)
    {
        float md = dot(d, normalize(MOON));
        if (full)
        {
            float3 b = abs(d);
            float2 s = (b.z > max(b.x, b.y) ? d.xy / b.z : b.x > b.y ? d.zy / b.x + 5. : d.xz / b.y + 9.) * 46.;
            float band = exp(-pow((d.y - .30 - d.x * .55) * 4.2, 2.)), st = 0.;
            for (int k = 0; k < 2; k++)
            {
                float2 i = floor(s), f = frac(s) - .5;
                float r = hash(i + k * 17.);
                float2 o = (float2(hash(i + 3.1), hash(i + 7.7)) - .5) * .7;
                st += smoothstep(.90 - band * .2, 1., r) * (.65 + .35 * sin(_UdonT * (1. + r * 3.) + r * 90.)) *
                      exp(-dot(f - o, f - o) * (260. - k * 120.));
                s = s * 1.9 + 13.;
            }
            float mw = band * (.35 + .65 * vn(d.xy * 9. + 40.)) * (.4 + .6 * vn(d.xy * 23. + 44.));
            c += _UdonHour.z * (st * 1.7 * smoothstep(.02, .18, h) + mw * .16);
        }
        float disc = smoothstep(.99925 - px * .04, .99925 + px * .04, md),
              cut = smoothstep(.9990 - px * .05, .9990 + px * .05, dot(d, normalize(MOON + float3(-.017, .012, 0.))));
        c += _UdonHour.z * .52 * pow(max(md, 0.), 60.) * .28;
        c = lerp(c, .98, _UdonHour.z * disc * (1. - cut));
    }
    float3 f = normalize(site(_UdonFlash.xyz - _WorldSpaceCameraPos));
    c += _UdonFlash.w * .22 * pow(max(dot(d, f), 0.), 24.);
    float4 k = clouds(d);
    float j = full ? (vn(d.xy * 70. + d.z * 31. + 128.) - .5) * .05 : 0.;
    float a0 = smoothstep(.40, .44, k.r + j), a1 = smoothstep(.55, .60, k.r + j), b0 = smoothstep(.33, .38, k.g + j),
          b1 = smoothstep(.55, .61, k.g + j);
    float cc = pal(lerp(.68 + .12 * k.b, 1., a0), lerp(lerp(.30 + .12 * k.b, .66, b0), 1., b1), lerp(.05, .36, a1));
    cc = lerp(cc, hor, .72 * exp(-h * 17.));
    c = lerp(c, cc, k.a);
    gInk = 0.;
    if (full)
    {
        float near = smoothstep(.02, .07, h);
        gInk = near * max(at(k.a, .5) * pal(.0, .55, 1.),
                          step(.5, k.a) * max(at(k.g + j, .575) * _UdonHour.y, at(k.r + j, .575) * _UdonHour.z));
    }
    float flat = max(length(d.xz), .001), y = d.y / flat;
    float2 a = d.xz / flat; // islands on the horizon, two ranges deep
    float r1 = .010 + .034 * vn(a * 3.1 + 60.) * vn(a * 7. + 80.) + .004 * vn(a * 50. + 100.), z = vn(a * 4.3 + 31.),
          r2 = .004 + .026 * z * z + .003 * vn(a * 80. + 130.);
    float i1 = smoothstep(px, -px, y - r1), i2 = smoothstep(px, -px, y - r2);
    c = lerp(c, lerp(hor, pal(.66, .42, .06), .62), i1);
    c = lerp(c, lerp(hor, pal(.42, .20, 0.), .8), i2);
    gInk *= 1. - i1;
    return c;
}
