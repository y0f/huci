// Shared by every surface: light by the hour, screentone dots and pen lines, all in grey.
// Dots and lines belong to the surface they are printed on, so both eyes see the same print.
#ifndef INK_INCLUDED
#define INK_INCLUDED
#include "UnityCG.cginc"

float4 _UdonHour; // weights of noon, sunset, midnight; w: 1 while the wind blows
float _UdonT; // seconds, stands still when the wind does
float4 _UdonFlash; // place and strength of the last firework
float4 _UdonFeet[8]; // where people stand; w: how fast they move
float4 _UdonPush[8]; // their speed in x and z
float _UdonPeople;
Texture2D _UdonNoise, _UdonAir;
SamplerState sampler_linear_repeat, sampler_linear_clamp;

#define PEN .00115 // half a pen line, in radians
static const float2 AIR_MIN = float2(-32., -34.);
static const float AIR_SIZE = 64.;

float pal(float d, float k, float n)
{
    return dot(_UdonHour.xyz, float3(d, k, n));
}
float3 site(float3 w)
{
    return float3(w.xy, -w.z);
} // the page looks down -z, Unity down +z
float pixel()
{
    return 2. / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
} // radians
float cell()
{
    return max(.0047, 6. * pixel());
} // from dot to dot, in radians
float vn(float2 p)
{
    float2 i = floor(p), f = p - i;
    f = f * f * (3. - 2. * f);
    return _UdonNoise.SampleLevel(sampler_linear_repeat, (i + f + .5) / 256., 0).r;
}
float hash(float2 p)
{
    float3 q = frac(p.xyx * .1031);
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}
float haze(float c, float dist)
{
    return lerp(c, pal(1., .8, .25), 1. - exp(-dist * .0065));
}
float3 middle() // between the eyes
{
#ifdef USING_STEREO_MATRICES
    return .5 * (unity_StereoWorldSpaceCameraPos[0] + unity_StereoWorldSpaceCameraPos[1]);
#else
    return _WorldSpaceCameraPos;
#endif
}
float2 air(float3 w)
{
    return _UdonAir.SampleLevel(sampler_linear_clamp, (w.xz - AIR_MIN) / AIR_SIZE, 0).xy;
} // wind in x and z

// 45 degree dots that keep their size in the eye at any distance. p, size and px share one unit.
// Every second dot of a grid lies on the next coarser grid: those grow while the others shrink away, so nothing pops.
float dots(float2 p, float size, float px, float t)
{
    float o = log2(size), f = frac(o), s = exp2(floor(o));
    float2 g = float2(p.x + p.y, p.x - p.y) * .70711 / s, i = round(g), c = g - 2. * round(g * .5);
    float w = max(px / s * .75, .02), r = .62 * sqrt(t);
    g -= i;
    float big = smoothstep(w, -w, length(c) - r * sqrt(1. + 3. * f));
    float2 odd = abs(i - 2. * round(i * .5));
    float small = smoothstep(w, -w, length(g) - r * sqrt(1. - f)) * saturate(odd.x + odd.y);
    return lerp(max(big, small), saturate(1.2 * t), smoothstep(.35, .7, px / s));
}
// Directions are printed on a Mercator map: dots stay round, and the size steps hide the poles.
float skydots(float3 d, float t)
{
    const float k = 1024. / (UNITY_TWO_PI * .70711);
    float flat = max(length(d.xz), .02);
    float2 m = float2(atan2(d.x, -d.z), .5 * log((1. + d.y + 1e-4) / (1. - d.y + 1e-4))) * k;
    return lerp(dots(m, cell() * k / flat, pixel() * k / flat, t), saturate(1.2 * t),
                smoothstep(.95, .99, d.y)); // plain grey straight above, where the grid would swirl
}
float2 plate(float3 p, float3 n)
{
    n = abs(n);
    return n.y > max(n.x, n.z) ? p.xz : n.x > n.z ? p.zy : p.xy;
}
float surfacedots(float2 p, float dist, float t)
{
    float px = sqrt(length(ddx(p)) * length(ddy(p)));
    return dots(p, cell() * dist, px, t);
}

float darkness(float v)
{
    return 1. - saturate(v);
}
// Paper and solid ink stay clean, only the tones between them get dots.
float tone(float v, float d)
{
    float t = darkness(v), g = lerp(lerp(v, 1., lerp(.62, .12, _UdonHour.z)), v * .42, d);
    g = lerp(g, 1., smoothstep(.17, .09, t));
    return lerp(g, .03, smoothstep(.70, .79, t));
}
// By night the page is scratchboard: lines through darkness are white.
float line_(float g, float v, float e)
{
    return lerp(g, lerp(.03, .86, smoothstep(.52, .36, v) * smoothstep(.45, .9, _UdonHour.y + _UdonHour.z)), e);
}
float pen(float angle)
{
    float a = pixel();
    return 1. - smoothstep(PEN - .55 * a, PEN + .55 * a, angle);
}
float4 paper(float g)
{
    g = saturate(g) * .985 + .008;
    return float4(GammaToLinearSpace(g.xxx), 1.);
}
float flash(float3 w, float3 n)
{
    float3 d = _UdonFlash.xyz - w;
    return _UdonFlash.w * saturate(dot(n, normalize(d)) * .8 + .2);
}

struct Eye
{
    UNITY_VERTEX_INPUT_INSTANCE_ID
};
#endif
