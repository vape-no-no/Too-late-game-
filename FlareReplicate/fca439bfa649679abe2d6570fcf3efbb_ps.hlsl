cbuffer Globals : register(b1)
{
    float Globals_1_Amount : packoffset(c0);
    float Globals_1_HaloFactor : packoffset(c0.y);
};

Texture2D<float4> Texturing_Texture0 : register(t0);
Texture2D<float4> Texturing_Texture1 : register(t1);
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
    float2 _619 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(in_PS_TexCoord - 0.5f.xx)) * 5.5555553436279296875f.xx);
    float4 _646 = Texturing_Texture0.Sample(Texturing_LinearSampler, in_PS_TexCoord);
    float3 _894;
    if ((((in_PS_TexCoord.x < 0.0f) || (in_PS_TexCoord.x > 1.0f)) || (in_PS_TexCoord.y < 0.0f)) || (in_PS_TexCoord.y > 1.0f))
    {
        _894 = 0.0f.xxx;
    }
    else
    {
        _894 = _646.xyz * clamp(_619.x * _619.y, 0.0f, 1.0f).xxx;
    }
    float2 _514 = (in_PS_TexCoord - 0.5f.xx) * 2.5f.xx;
    float2 _516 = _514 + 0.5f.xx;
    float2 _495 = _516;
    float2 _671 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_514)) * 5.5555553436279296875f.xx);
    float4 _698 = Texturing_Texture0.Sample(Texturing_LinearSampler, _516);
    float3 _896;
    if ((((_495.x < 0.0f) || (_495.x > 1.0f)) || (_495.y < 0.0f)) || (_495.y > 1.0f))
    {
        _896 = 0.0f.xxx;
    }
    else
    {
        _896 = _698.xyz * clamp(_671.x * _671.y, 0.0f, 1.0f).xxx;
    }
    float2 _525 = (in_PS_TexCoord - 0.5f.xx) * 4.0f.xx;
    float2 _527 = _525 + 0.5f.xx;
    float2 _496 = _527;
    float2 _723 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_525)) * 5.5555553436279296875f.xx);
    float4 _750 = Texturing_Texture0.Sample(Texturing_LinearSampler, _527);
    float3 _898;
    if ((((_496.x < 0.0f) || (_496.x > 1.0f)) || (_496.y < 0.0f)) || (_496.y > 1.0f))
    {
        _898 = 0.0f.xxx;
    }
    else
    {
        _898 = _750.xyz * clamp(_723.x * _723.y, 0.0f, 1.0f).xxx;
    }
    float2 _536 = (in_PS_TexCoord - 0.5f.xx) * (-4.5f).xx;
    float2 _538 = _536 + 0.5f.xx;
    float2 _497 = _538;
    float2 _775 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_536)) * 5.5555553436279296875f.xx);
    float4 _802 = Texturing_Texture0.Sample(Texturing_LinearSampler, _538);
    float3 _900;
    if ((((_497.x < 0.0f) || (_497.x > 1.0f)) || (_497.y < 0.0f)) || (_497.y > 1.0f))
    {
        _900 = 0.0f.xxx;
    }
    else
    {
        _900 = _802.xyz * clamp(_775.x * _775.y, 0.0f, 1.0f).xxx;
    }
    float2 _547 = (in_PS_TexCoord - 0.5f.xx) * (-8.0f).xx;
    float2 _549 = _547 + 0.5f.xx;
    float2 _498 = _549;
    float2 _827 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_547)) * 5.5555553436279296875f.xx);
    float4 _854 = Texturing_Texture0.Sample(Texturing_LinearSampler, _549);
    float3 _902;
    if ((((_498.x < 0.0f) || (_498.x > 1.0f)) || (_498.y < 0.0f)) || (_498.y > 1.0f))
    {
        _902 = 0.0f.xxx;
    }
    else
    {
        _902 = _854.xyz * clamp(_827.x * _827.y, 0.0f, 1.0f).xxx;
    }
    out_PS_ColorTarget = float4(((((((_894 + _896) + _898) + _900) + _902) + (Texturing_Texture1.Sample(Texturing_LinearSampler, ((in_PS_TexCoord - 0.5f.xx) * (-1.0f).xx) + 0.5f.xx).xyz * Globals_1_HaloFactor.xxx)) + (Texturing_Texture1.Sample(Texturing_LinearSampler, ((in_PS_TexCoord - 0.5f.xx) * (-0.0500000007450580596923828125f).xx) + 0.5f.xx).xyz * Globals_1_Amount.xxx)) + ((Texturing_Texture1.Sample(Texturing_LinearSampler, ((in_PS_TexCoord - 0.5f.xx) * 0.100000001490116119384765625f.xx) + 0.5f.xx).xyz * Globals_1_HaloFactor.xxx) * 0.5f.xxx), 1.0f);
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
