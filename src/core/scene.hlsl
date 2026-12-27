// Compiled at build time and embedded, so nothing is compiled while you browse.
cbuffer Scene : register(b0)
{
    float4 clipX, clipY, clipZ, clipW;
    float4 right, up, back;
    float4 color, skyTop, skyBottom;
    float4 lighting; // key strength, ambient strength, horizontal direction, reserved
};

struct ModelIn  { float3 p : POSITION; float4 n : NORMAL; };
struct ModelOut { float4 pos : SV_Position; nointerpolation float3 n : NORMAL; float3 view : TEXCOORD0; };

ModelOut ModelVS(ModelIn i)
{
    ModelOut o;
    float4 p = float4(i.p, 1);
    float3 n = i.n.xyz * 2 - 1;
    o.pos = float4(dot(clipX, p), dot(clipY, p), dot(clipZ, p), dot(clipW, p));
    o.n = float3(dot(n, right.xyz), dot(n, up.xyz), dot(n, back.xyz));
    o.view = float3(dot(right, p), dot(up, p), dot(back, p));
    return o;
}

// Lights are fixed to the camera, so whatever faces you is always lit.
float4 ModelPS(ModelOut i) : SV_Target
{
    float3 v = normalize(-i.view);
    float3 n = normalize(i.n);
    if (dot(n, v) < 0) n = -n;

    // Seen from below, the light moves below too: coloured parts are often printed face down.
    float above = clamp(1 + 4 * back.z, -1, 1); // 1 whenever the camera is level or higher
    float3 key  = normalize(float3(lighting.z, 0.75 * above, 0.60));
    float3 fill = normalize(float3(0.85, 0.10, 0.45));

    float  light = lighting.x * 0.78 * saturate(dot(n, key)) + 0.09 * saturate(dot(n, fill));
    float  ambient = lighting.y * lerp(0.07, 0.22, n.y * above * 0.5 + 0.5);
    float  spec = pow(saturate(dot(n, normalize(key + v))), 40) * 0.10;
    float  rim = pow(1 - saturate(dot(n, v)), 4) * 0.10;

    float3 c = color.rgb * (light + ambient) + lighting.x * spec + rim;
    return float4(pow(saturate(c), 1 / 2.2), 1);
}

struct BackOut { float4 pos : SV_Position; float t : TEXCOORD0; };

BackOut BackVS(uint id : SV_VertexID)
{
    BackOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    o.t = uv.y;
    return o;
}

float4 BackPS(BackOut i) : SV_Target
{
    // Half a level of noise hides banding in the gradient.
    float noise = frac(sin(dot(i.pos.xy, float2(12.9898, 78.233))) * 43758.5453) - 0.5;
    return float4(lerp(skyTop.rgb, skyBottom.rgb, i.t) + noise / 255, 1);
}
