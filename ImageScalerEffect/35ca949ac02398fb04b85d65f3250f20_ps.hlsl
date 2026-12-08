cbuffer Globals : register(b1)
{
    float4 Globals_1_Color : packoffset(c0);
    float Globals_1_IsOnlyChannelRed : packoffset(c1);
};

Texture2D<float4> Texturing_Texture0 : register(t0);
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
    float4 _302 = Texturing_Texture0.Sample(Texturing_Sampler, in_PS_TexCoord);
    float4 _320;
    if (Globals_1_IsOnlyChannelRed != 0.0f)
    {
        _320 = float4(_302.xxx, 1.0f);
    }
    else
    {
        _320 = _302;
    }
    out_PS_ColorTarget = _320 * Globals_1_Color;
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
