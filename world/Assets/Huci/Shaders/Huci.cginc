// Shared by every pass of the model. A vector of n values is a texture n/4 wide; a weight
// matrix [out, in] is a texture in/4 wide and `out` high: four values per texel.
#ifndef HUCI_INCLUDED
#define HUCI_INCLUDED
#include "UnityCG.cginc"

// Set once per word piece by the script that orders the passes.
float _UdonHuciPosition; // index of the piece being processed
float _UdonHuciToken;    // its id, when the script supplies it
float _UdonHuciMode;     // 1: take the id the model picked last
float _UdonHuciSeed;     // changes every piece, for sampling

struct v2f { float4 pos : SV_POSITION; };
v2f vert(appdata_base v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); return o; }

#define AT(t, x, y) t.Load(int3(x, y, 0))
#endif
