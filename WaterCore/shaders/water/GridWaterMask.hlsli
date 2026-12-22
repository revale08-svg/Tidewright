// Camera-relative water and particle exclusion by grid-local cell.
StructuredBuffer<float4> HW_DryGrids : register(t56);

float3 HW_DryGridAxes(int header, float3 v)
{
    return float3(dot(v, HW_DryGrids[header + 1].xyz),
                  dot(v, HW_DryGrids[header + 2].xyz),
                  dot(v, HW_DryGrids[header + 3].xyz));
}

float3 HW_DryGridPoint(int header, float3 p)
{
    float4 root = HW_DryGrids[header];
    return HW_DryGridAxes(header, p - root.xyz) * root.w + 0.5;
}

bool HW_DryHasCell(int header, int3 cell)
{
    if (any(cell < (int3)HW_DryGrids[header + 4].xyz) ||
        any(cell > (int3)HW_DryGrids[header + 5].xyz)) return false;
    uint2 span = (uint2)HW_DryGrids[header + 6].xy;
    uint lo = span.x, hi = span.x + span.y;
    [loop] while (lo < hi)
    {
        uint mid = lo + ((hi - lo) >> 1);
        int3 probe = (int3)HW_DryGrids[mid].xyz;
        if (all(probe == cell)) return true;
        bool before = probe.x < cell.x || (probe.x == cell.x &&
                      (probe.y < cell.y || (probe.y == cell.y && probe.z < cell.z)));
        if (before) lo = mid + 1;
        else hi = mid;
    }
    return false;
}

bool HW_DrySurface(float3 p)
{
    int count = (int)HW_DryGrids[0].x; // D3D11 reads zero from an unbound buffer.
    [loop] for (int i = 0; i < min(count, 16); i++)
    {
        int header = 1 + i * 7;
        if (HW_DryHasCell(header, (int3)floor(HW_DryGridPoint(header, p)))) return true;
    }
    return false;
}

// Walk the contiguous dry cells along the ray, stopping at the first outside cell.
// Stepping every tied axis avoids picking a fictitious face at the exact corner.
float HW_ExactRoomExit(float3 ray)
{
    float2 state = HW_DryGrids[0].xy;
    int grid = (int)state.y;
    if (grid < 0 || grid > (int)state.x || grid > 16) return -1;
    int header = 1 + grid * 7;
    float3 from = HW_DryGridPoint(header, 0);
    int3 cell = (int3)floor(from);
    if (!HW_DryHasCell(header, cell)) return -1;
    float3 dir = HW_DryGridAxes(header, ray) * HW_DryGrids[header].w;
    int3 stride = int3(dir.x < 0 ? -1 : 1, dir.y < 0 ? -1 : 1, dir.z < 0 ? -1 : 1);
    float3 interval = 1 / max(abs(dir), 1e-7);
    float3 face = (float3)(cell + max(stride, 0));
    float3 next = abs(face - from) * interval;
    next = lerp(next, float3(1e7, 1e7, 1e7), 1 - step(1e-7, abs(dir)));
    [loop] for (int i = 0; i < 192; i++)
    {
        float at = min(next.x, min(next.y, next.z));
        float3 crossing = float3(next.x <= at + 1e-5 ? 1 : 0, next.y <= at + 1e-5 ? 1 : 0, next.z <= at + 1e-5 ? 1 : 0);
        cell += stride * (int3)crossing;
        if (!HW_DryHasCell(header, cell))
        {
            // Armor or a pane can sit just beyond its air cell.
            float normalSpeed = max(abs(dir.x) * crossing.x, max(abs(dir.y) * crossing.y, abs(dir.z) * crossing.z));
            return at + min(0.65, 0.18 * HW_DryGrids[header].w / max(normalSpeed, 1e-5));
        }
        next += crossing * interval;
    }
    return -1; // Unusually long rooms still have the old box as a fallback.
}
