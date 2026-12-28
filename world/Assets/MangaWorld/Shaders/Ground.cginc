// Height of the hill. WorldBuilder.Ground in the builder is the same formula.
float ground(float2 p)
{
    float g = (1. + .34 * smoothstep(-5., 3., p.x) + .1 * sin(p.x * .7 + 1.)) * smoothstep(-3.6, 2.4, p.y) -
              .3 * smoothstep(4., 10., p.y);
    float2 k = float2(p.x + 8., p.y - 16.);
    g += .55 * exp(-dot(k, k) / 40.);
    k = float2(p.x / 25., (p.y - 7.) / 17.);
    k *= k;
    float r = sqrt(sqrt(dot(k, k)));
    return g * (1. - smoothstep(.68, 1., r)) - .12;
}
