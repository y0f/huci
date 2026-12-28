// Where a speech balloon is, shared by its paper and its lettering.
//
// A balloon hangs from an anchor (the object's origin, the cat's head) in a plane that faces
// the viewer, so it is placed in the vertex shader and no script has to turn it. The plane
// is found from the point between the eyes, the same for both, or the balloon would lie at
// a different angle in each eye. It grows and shrinks with distance, so the lettering keeps
// its size in the eye from an arm's length to across the meadow.
#ifndef HUCI_BALLOON
#define HUCI_BALLOON
#include "../../MangaWorld/Shaders/Ink.cginc"

float4 _Block, _BlockTo; // the text: widest line in ems, number of lines; as it was and as it settles
float4 _At;              // from the anchor to the near lower corner of the text, in metres
float _Em, _Leading, _Show, _Side, _Settled;
float _UdonNow;          // the script's clock
float _VRChatMirrorMode;
float3 _VRChatMirrorCameraPos;

struct Plane
{
    float3 anchor, right, up, front, eye;
    float scale;
};
Plane plane()
{
    Plane o;
    o.anchor = mul(unity_ObjectToWorld, float4(0., 0., 0., 1.)).xyz;
    o.eye = _VRChatMirrorMode > 0. ? _VRChatMirrorCameraPos : middle();
    float3 d = o.eye - o.anchor;
    float flat = max(length(d.xz), 1e-3);
    // It leans back a little for someone standing over Huci, never flat on its back.
    float3 f = normalize(float3(d.x, clamp(d.y, -.5 * flat, .5 * flat) * .6, d.z));
    // Right above Huci the way to the viewer has no direction to speak of: there the plane
    // follows the head instead, or it would spin with every sway.
    float3 right = lerp(UNITY_MATRIX_V[0].xyz, float3(-f.z, 0., f.x), smoothstep(.15, .6, flat));
    o.right = normalize(float3(right.x, 0., right.z) + 1e-5);
    o.up = normalize(cross(o.right, f));
    o.front = cross(o.up, o.right);
    o.scale = max(clamp(length(d) / 2.4, .5, 3.2) * _Show * (1. + .12 * sin(_Show * 3.14159)), 1e-3); // pops open
    return o;
}
// How far the lettering has settled into its final lines, 0 to 1.
float settled()
{
    float t = saturate((_UdonNow - _Settled) / .4);
    return t * t * (3. - 2. * t);
}
// The middle and the half axes of the balloon, in metres in its plane. It grows away from
// Huci: the edge of the text nearest to Huci stays where it is.
void shape(float scale, out float2 mid, out float2 axes)
{
    float2 block = lerp(_Block.xy, _BlockTo.xy, settled());
    float2 text = float2(block.x, block.y * _Leading) * _Em * scale;
    axes = max(text * float2(.6, .7) + float2(.06, .05) * scale, float2(.12, .085) * scale);
    // It stays by the cat's head as it grows: the gap grows less than the balloon does.
    mid = _At.xy * lerp(1., scale, .4) + float2(_Side * text.x * .5, axes.y);
}
// A point of the plane in clip space. It is drawn as if `near` metres closer, so grass and
// Huci's own ears do not cut through it, without moving it in either eye.
float4 place(Plane p, float2 at, float near)
{
    float3 w = p.anchor + p.right * at.x + p.up * at.y;
    float4 pos = UnityWorldToClipPos(w), closer = UnityWorldToClipPos(w + normalize(p.eye - w) * near);
    pos.z = closer.z / closer.w * pos.w;
    return pos;
}
#endif
