// HOPELESS WATER -- the moving surface. One wave function, used by the vertex stage (a gentle swell
// that moves the mesh) and the pixel stage (every wave, as the surface normal), so the light and the
// shape always agree. The plugin evaluates the same function on the CPU for anything that has to know
// where the surface is (WaveModel.cs) -- the constants below are mirrored there and a check holds the
// two copies together.
//
// The per-lake numbers arrive in the transparent-material constants, which the plugin rewrites on the
// render thread right before each of the lake's tiles is drawn (ShaderBridge.RecordPrefix), with that
// draw's own camera:
//   ShadowMultiplier.xyz  lake origin minus camera (m)        .w  amplitude scale
//   LightMultiplier.xyz   lake up (unit)                      .w  gravity (m/s2)
//   ColorAdd.xyz          lake east axis E1 (unit)            .w  scene bound (see Pixel.hlsl)
//   SoftParticleDistanceScale  wind direction (rad, in the E1/E2 plane) -- fixed per lake
// Everything is measured from the LAKE's origin, so a wave stays where it is on the planet while the
// camera moves, and nothing large ever reaches a float: the CPU forms (origin - camera) in doubles.

#include <Geometry/Materials/TransparentConstants.hlsli>

#define HW_WAVES 8
#define HW_SWELL 3   // the first three also move the mesh

// wavelength (m), steepness (k*A), direction offset from the wind (rad), phase (rad)
static const float4 HW_WAVE[HW_WAVES] =
{
    float4(23.0, 0.050,  0.00, 0.0),
    float4(14.7, 0.045,  0.55, 1.7),
    float4( 9.3, 0.040, -0.48, 4.1),
    float4( 5.9, 0.035,  1.05, 2.6),
    float4( 3.8, 0.030, -1.10, 0.9),
    float4( 2.4, 0.028,  0.30, 5.3),
    float4( 1.55, 0.024, -0.70, 3.3),
    float4( 0.98, 0.020,  1.40, 1.2),
};

struct HwFrame
{
    float3 up, e1, e2;
    float3 offset;     // lake origin - camera
    float amp, g, wind;
};

HwFrame hw_frame()
{
    HwFrame f;
    f.offset = TransparentConstants.ShadowMultiplier.xyz;
    f.amp    = TransparentConstants.ShadowMultiplier.w;
    f.up     = normalize(TransparentConstants.LightMultiplier.xyz);
    f.g      = max(TransparentConstants.LightMultiplier.w, 0.1);
    f.e1     = normalize(TransparentConstants.ColorAdd.xyz);
    f.e2     = cross(f.up, f.e1);
    f.wind   = TransparentConstants.SoftParticleDistanceScale;
    return f;
}

// Lake-plane coordinates (metres east, metres north) of a camera-relative position.
float2 hw_plane(HwFrame f, float3 positionCamRel)
{
    float3 q = positionCamRel - f.offset;
    return float2(dot(q, f.e1), dot(q, f.e2));
}

// Height above the still level, and its gradient in the lake plane. 'first'..'last' select the waves;
// 'fadeDist' > 0 fades out waves too short to be resolved at that distance (no shimmer far away).
void hw_waves(HwFrame f, float2 p, float t, int first, int last, float fadeDist, out float h, out float2 grad)
{
    h = 0; grad = 0;
    [unroll] for (int i = 0; i < HW_WAVES; i++)
    {
        if (i < first || i > last) continue;
        float4 w = HW_WAVE[i];
        float k = 6.28318530718 / w.x;
        float omega = sqrt(f.g * k);                      // deep-water dispersion
        float a = f.amp * w.y / k;                        // amplitude from steepness
        float fade = fadeDist > 0 ? saturate(1.5 - fadeDist / (w.x * 60.0)) : 1.0;
        float ang = f.wind + w.z;
        float2 d = float2(cos(ang), sin(ang));
        float ph = k * dot(d, p) - omega * t + w.w;
        float s, c; sincos(ph, s, c);
        h += a * s * fade;
        grad += a * k * c * d * fade;
    }
}
