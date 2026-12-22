// HOPELESS WATER -- surface vertex stage. Moves each vertex along the lake's up by the long waves and
// re-projects it. In the depth-only pass the material constants are not bound, so nothing moves there
// (the swell is centimetres; the depth copy of a lake is used for distant effects only).
#include "Declarations.hlsli"
#include <Geometry/VertexTemplateBase.hlsli>
#include "Waves.hlsli"

void vertex_program(inout VertexShaderInterface vertex, out MaterialVertexPayload custom_output)
{
#ifndef DEPTH_ONLY
    HwFrame f = hw_frame();
    float3 p = vertex.position_local.xyz;
    float h; float2 grad;
    hw_waves(f, hw_plane(f, p), frame_.frameTime, 0, HW_SWELL - 1, length(p), h, grad);
    p += f.up * h;
    vertex.position_local.xyz = p;
    vertex.position_clip = mul(vertex.position_local, vertex._view_proj_matrix);

    custom_output.positionw = p;
    custom_output.normal = vertex.normal_world;
#endif
}

#include <Geometry/Passes/VertexStage.hlsli>
