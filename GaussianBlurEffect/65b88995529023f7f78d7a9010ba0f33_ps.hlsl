cbuffer Globals : register(b1)
{
    float2 Globals_1_Texture0TexelSize : packoffset(c0);
    float2 Globals_1_OffsetsWeights[5] : packoffset(c1);
};

Texture2D<float4> Texturing_Texture0 : register(t0);
SamplerState Texturing_LinearSampler : register(s0);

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
    float2 _395 = float2(1.0f, 0.0f) * Globals_1_Texture0TexelSize;
    float3 _555 = ((((((Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord).xyz * Globals_1_OffsetsWeights[0].y.xxx) + (Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord - (_395 * Globals_1_OffsetsWeights[1].x.xx)).xyz * Globals_1_OffsetsWeights[1].y.xxx)) + (Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord + (_395 * Globals_1_OffsetsWeights[1].x.xx)).xyz * Globals_1_OffsetsWeights[1].y.xxx)) + (Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord - (_395 * Globals_1_OffsetsWeights[2].x.xx)).xyz * Globals_1_OffsetsWeights[2].y.xxx)) + (Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord + (_395 * Globals_1_OffsetsWeights[2].x.xx)).xyz * Globals_1_OffsetsWeights[2].y.xxx)) + (Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord - (_395 * Globals_1_OffsetsWeights[3].x.xx)).xyz * Globals_1_OffsetsWeights[3].y.xxx)) + (Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord + (_395 * Globals_1_OffsetsWeights[3].x.xx)).xyz * Globals_1_OffsetsWeights[3].y.xxx);
    out_PS_ColorTarget = float4((_555 + (Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord - (_395 * Globals_1_OffsetsWeights[4].x.xx)).xyz * Globals_1_OffsetsWeights[4].y.xxx)) + (Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord + (_395 * Globals_1_OffsetsWeights[4].x.xx)).xyz * Globals_1_OffsetsWeights[4].y.xxx), 1.0f);
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
