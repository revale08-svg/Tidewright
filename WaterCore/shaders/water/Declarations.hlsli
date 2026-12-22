// HOPELESS WATER -- the water surface material. Written for Hopeless Water by ToothlessOneX (Hopeless
// Engineering), 2026. The engine compiles this file itself, through its own material-shader path, with
// the same pass templates as its stock materials (see ShaderBridge.cs for how it is reached).

struct MaterialConstants
{
    // NOTE: If material constant is empty, NO constant buffer for material will be binded in the render pass
    #define MATERIAL_CONSTANTS_IS_EMPTY
};

struct MaterialVertexPayload
{
#ifndef DEPTH_ONLY
    float3 positionw : POSITION1;   // camera-relative world position (the engine's "local" space)
    float3 normal    : NORMAL;      // the surface's own up (radial), before waves
#endif
};
