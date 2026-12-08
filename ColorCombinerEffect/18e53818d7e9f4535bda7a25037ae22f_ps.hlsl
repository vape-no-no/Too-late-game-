cbuffer Globals : register(b1)
{
    float Globals_1_Factors[10] : packoffset(c0);
    float3 Globals_1_ModulateRGB[10] : packoffset(c10);
};

Texture2D<float4> Texturing_Texture0 : register(t0);
Texture2D<float4> Texturing_Texture1 : register(t1);
Texture2D<float4> Texturing_Texture2 : register(t2);
Texture2D<float4> Texturing_Texture3 : register(t3);
Texture2D<float4> Texturing_Texture4 : register(t4);
Texture2D<float4> Texturing_Texture5 : register(t5);
Texture2D<float4> Texturing_Texture6 : register(t6);
Texture2D<float4> Texturing_Texture7 : register(t7);
Texture2D<float4> Texturing_Texture8 : register(t8);
Texture2D<float4> Texturing_Texture9 : register(t9);
SamplerState Texturing_Sampler : register(s0);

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
    out_PS_ColorTarget = float4((Texturing_Texture0.Sample(Texturing_Sampler, in_PS_TexCoord).xyz * Globals_1_Factors[0].xxx) * Globals_1_ModulateRGB[0], 1.0f);
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
