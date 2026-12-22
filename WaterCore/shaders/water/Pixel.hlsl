// HOPELESS WATER -- surface pixel stage.
//
// What a water surface is, per pixel:
//   * its normal comes from every wave (Waves.hlsli), faded with distance so far water does not shimmer;
//   * light from below the surface is the scene behind it, dimmed by the water it crossed
//     (Beer-Lambert per colour channel: T = exp(-sigma * path)), plus light the water itself scatters
//     back (the body colour), weighted by what was absorbed (1 - T) -- so the shore is clear and deep
//     water takes the water's colour, with no hand-drawn edge;
//   * light from above is the sky's reflection (the engine's own image-based lighting) and the sun's
//     highlight, both by Fresnel, both faded out over the last few centimetres of depth at the shore;
//   * seen from below, the sky shows through the surface only inside the critical angle
//     (n = 1.333: 48.6 degrees from straight up); outside it the surface mirrors the water.
//
// The path length through the water needs the scene's depth behind the surface. The transparent pass
// does not bind it for this pipeline, so the plugin binds the depth buffer and the lit scene for these
// draws only (ShaderBridge). It says so in a material constant (1 = bound); if it is 0 the
// surface falls back to a plain transparent look rather than reading whatever is in those slots.
// (The flag is ColorAdd.w: SoftParticleDistanceScale is fixed when the material is made and carries the wind.)
//
// Material constants used here (beyond Waves.hlsli):
//   Color.rgb        extinction per metre, per channel        Color.a  body (in-scatter) strength
//   Reflectivity     sky reflection strength                  Gloss    smoothness (0..1)
//   GlossTextureAdd  refraction distortion strength           SpecularColorFactor  sun highlight strength
//   ReflectionShadow shore fade depth (m)                     ColorAdd.w  scene bound (0/1)
#define CUSTOM_DEPTH

#include "Declarations.hlsli"
#include <Geometry/PixelTemplateBase.hlsli>
#include <Geometry/Materials/PixelUtilsMaterials.hlsli>
#include <Lighting/EnvAmbient.hlsli>
#include <Shadows/Csm.hlsli>
#include "Waves.hlsli"

float hw_fresnel(float nv)
{
    // Schlick, water to air: F0 = ((1.333 - 1) / (1.333 + 1))^2 = 0.0204
    float m = 1.0 - nv;
    float m2 = m * m;
    return 0.0204 + 0.9796 * m2 * m2 * m;
}

void pixel_program(PixelInterface pixel, inout MaterialOutputInterface output)
{
#ifndef DEPTH_ONLY
    HwFrame f = hw_frame();
    float3 P = pixel.custom.positionw;
    float dist = max(length(P), 1e-3);
    float3 V = -P / dist;                                   // towards the camera (the camera is at 0)
    output.depth = linearize_depth(pixel.screen_position.z, frame_.Environment.projection_matrix);
    float farFactor = GetAmbientFarFactor(-output.depth);

    // Surface normal from the waves.
    float h; float2 grad;
    hw_waves(f, hw_plane(f, P), frame_.frameTime, 0, HW_WAVES - 1, dist, h, grad);
    float3 N = normalize(f.up - grad.x * f.e1 - grad.y * f.e2);
    bool below = dot(V, f.up) < 0;
    if (below) N = -N;
    float nv = saturate(dot(N, V));

    // The water's own numbers.
    float3 sigma = max(TransparentConstants.Color.rgb, 1e-4);
    // Color.a carries the body strength and, in its tens, a diagnostic view (ShaderBridge / SelfTest):
    //   1 solid magenta   2 water thickness   3 the scene copy   4 depths   5 normals
    int debugView = (int)floor(TransparentConstants.Color.a / 10.0 + 0.001);
    float bodyStrength = TransparentConstants.Color.a - debugView * 10.0;
    if (debugView == 1)
    {
        output.base_color = float3(1, 0, 1);
        output.transparency = 1.0;
        return;
    }
    float reflectStrength = TransparentConstants.Reflectivity;
    float gloss = saturate(TransparentConstants.Gloss);
    float refractStrength = TransparentConstants.GlossTextureAdd;
    float sunStrength = TransparentConstants.SpecularColorFactor;
    float shoreFade = max(TransparentConstants.ReflectionShadow, 0.01);
    bool scene = TransparentConstants.ColorAdd.w > 0.5;

    // Body colour: daylight (the sky's diffuse light from above) carried by the colour the water lets
    // through best. Never black: sigma's smallest channel always survives.
    float3 sky = AmbientDiffuse(f.up, farFactor) * frame_.Light.ambientDiffuseFactor;
    float3 tint = exp(-sigma * (2.0 / max(min(sigma.r, min(sigma.g, sigma.b)), 1e-3)));
    float3 body = sky * tint * bodyStrength;

    // Path length through the water, and what is behind it.
    float thickness = below ? dist : 50.0;
    float3 behind = body;
    float3 dbgScene = float3(1, 0, 0);
    float2 dbgDepth = float2(0, 0);
    if (scene)
    {
        float2 size;
        TextureRefraction.GetDimensions(size.x, size.y);
        float2 uv0 = pixel.screen_position.xy / size;
        float waterZ = output.depth;                        // negative (right-handed view space)
        float sceneZ = linearize_depth(TextureDepth[pixel.screen_position.xy].r, frame_.Environment.projection_matrix);
        float toRay = dist / max(-waterZ, 1e-3);            // view-depth difference -> distance along the ray
        float thick0 = max(waterZ - sceneZ, 0) * toRay;

        // Bend the view by the waves, more where there is more water to bend through.
        float3 nView = world_to_view(N - f.up * dot(N, f.up));
        float2 uvR = uv0 + nView.xy * float2(1, -1) * refractStrength * saturate(thick0 / 2.0);
        float sceneZR = linearize_depth(TextureDepth.SampleLevel(PointSampler, uvR, 0).r, frame_.Environment.projection_matrix);
        if (sceneZR > waterZ) { uvR = uv0; sceneZR = sceneZ; }   // that sample is in front of the water
        float thickR = max(waterZ - sceneZR, 0) * toRay;
        float3 sceneColor = TextureRefraction.SampleLevel(LinearSampler, uvR, 0).rgb;
        dbgScene = sceneColor;
        dbgDepth = float2(frac(-sceneZ / 100.0), frac(-waterZ / 100.0));

        if (!below)
        {
            thickness = thickR;
            float3 T = exp(-sigma * thickness);
            behind = sceneColor * T + body * (1.0 - T);
        }
        else
        {
            // From below: the camera is in the water, so the path is camera -> surface. Inside the
            // critical angle the world above shows through; outside it the surface mirrors the water.
            float3 T = exp(-sigma * dist);
            float window = smoothstep(0.62, 0.70, nv);
            float3 through = lerp(body, sceneColor * (1.0 - hw_fresnel(nv)), window);
            behind = through * T + body * (1.0 - T);
        }
    }

    // Light from above: sky reflection and sun, by Fresnel, faded out at the shore.
    float shore = below ? 1.0 : saturate(thickness / shoreFade);
    float fres = hw_fresnel(nv);
    float3 reflection = below ? 0 : AmbientSpecular(0.0204, gloss, N, V, farFactor) * reflectStrength;
    float3 L = -frame_.Light.directionalLightVec;
    float3 Hn = normalize(V + L);
    float shadow = CalculateShadow(P, 1);
    float specPower = exp2(4.0 + 9.0 * gloss);              // 16 .. 8192
    float3 sun = below ? 0 : frame_.Light.directionalLightColor * pow(saturate(dot(N, Hn)), specPower)
                             * (specPower + 8.0) / 25.13 * fres * sunStrength * shadow * saturate(dot(f.up, L) * 4.0);

    float3 color = behind * (1.0 - fres * shore) + (reflection + sun) * shore;

    if (debugView >= 2)
    {
        float3 v = debugView == 2 ? (scene ? saturate(thickness / 20.0).xxx : float3(1, 0, 0))
                 : debugView == 3 ? dbgScene
                 : debugView == 4 ? float3(dbgDepth, 0)
                 : N * 0.5 + 0.5;
        output.base_color = v;
        output.transparency = 1.0;
        return;
    }

    if (scene)
    {
        output.base_color = color;
        output.transparency = 1.0;                          // the scene behind is already in 'color'
    }
    else
    {
        output.base_color = body + (reflection + sun) * shore;
        output.transparency = saturate(0.55 + 0.4 * fres);
    }
#endif
}

#include <Geometry/Passes/PixelStage.hlsli>
