cbuffer Globals : register(b1)
{
    float3 Globals_1_ColorModulator : packoffset(c0);
    float Globals_1_BrightPassSteepness : packoffset(c0.w);
    float Globals_1_ThresholdOffset : packoffset(c1);
};

Texture2D<float4> Texturing_Texture0 : register(t0);
SamplerState Texturing_PointSampler : register(s0);

static float4 out_PS_ColorTarget;
static float2 in_PS_TexCoord;

struct SPIRV_Cross_Input
{
    float2 in_PS_TexCoord : TEXCOORD0;
};

struct SPIRV_Cross_Output
{
    float4 out_PS_ColorTarget : SV_Target0;
};

void frag_main()
{
    float3 _387 = Texturing_Texture0.Sample(Texturing_PointSampler, in_PS_TexCoord).xyz;
    bool3 _420 = bool3(_387.x > 0.0f.xxx.x, _387.y > 0.0f.xxx.y, _387.z > 0.0f.xxx.z);
    float3 _423 = min(_387, 32000.0f.xxx);
    float3 _425 = float3(_420.x ? _423.x : 0.0f.xxx.x, _420.y ? _423.y : 0.0f.xxx.y, _420.z ? _423.z : 0.0f.xxx.z);
    out_PS_ColorTarget = float4((_425 * smoothstep(0.0f, 1.0f, clamp((sqrt(max(dot(_425, float3(0.2989999949932098388671875f, 0.58700001239776611328125f, 0.114000000059604644775390625f)), 9.9999997473787516355514526367188e-05f)) / (Globals_1_BrightPassSteepness + 1.0f)) - Globals_1_ThresholdOffset, 0.0f, 1.0f)).xxx) * Globals_1_ColorModulator, 1.0f);
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
