// Ordinary-water bed path: SOFT_PARTICLE already has the view-ray length, so it is not divided by nv again.
static const float3 HW_SIG_COAST = float3(0.45, 0.12, 0.08);
static const float3 HW_SIG_DEEP = float3(0.40, 0.06, 0.02);
RWBuffer<float4> Out : register(u0);
[numthreads(1, 1, 1)]
void main(uint3 id : SV_DispatchThreadID)
{
    float zM = id.x == 0 ? 0.5 : id.x == 1 ? 15.0 : 25.0;
    float thickM = zM;
    float viewPath = thickM;
    float deepW = smoothstep(12.0, 60.0, zM);
    float3 sigma = lerp(HW_SIG_COAST, HW_SIG_DEEP, deepW);
    float3 Tbed = exp(-sigma * viewPath);
    float copySkip = zM >= 24.0 ? 1.0 : 0.0;
    float sunUp = id.x == 3 ? -0.4 : 0.5;
    float footprint = 0.2;
    float sss = (sunUp > 0.02 && footprint <= 0.24) ? 1.0 : 0.0;
    float rough = saturate(sqrt(0.04) / 0.20);
    float F = lerp(0.55, 0.02, rough);
    Out[id.x] = float4(Tbed, id.x == 3 ? sss : copySkip + F * 0.0);
}
