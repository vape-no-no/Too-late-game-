cbuffer Globals : register(b1)
{
    float2 Globals_1_Texture0TexelSize : packoffset(c0);
    float2 Globals_1_TapOffsetsWeights[4] : packoffset(c1);
    float2 Globals_1_Direction : packoffset(c5);
    float3 Globals_1_ColorAberrationCoefficients : packoffset(c6);
    float3 Globals_1_AnamorphicOffsetsWeight[1] : packoffset(c7);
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
    float2 _436 = Globals_1_Direction * Globals_1_Texture0TexelSize;
    float2 _448 = Globals_1_AnamorphicOffsetsWeight[0].xy * Globals_1_Texture0TexelSize;
    float2 _463 = (in_PS_TexCoord + (_436 * Globals_1_TapOffsetsWeights[0].x.xx)) + _448;
    float2 _427 = _463;
    float3 _428 = Texturing_Texture0.Sample(Texturing_LinearSampler, _463).xyz;
    if ((((_427.x < 0.0f) || (_427.x > 1.0f)) || (_427.y < 0.0f)) || (_427.y > 1.0f))
    {
        _428 = 0.0f.xxx;
    }
    if (true)
    {
        _428.x *= Globals_1_ColorAberrationCoefficients.x;
    }
    else
    {
        if (false)
        {
            _428.y *= Globals_1_ColorAberrationCoefficients.y;
        }
        else
        {
            if (false)
            {
                _428.z *= Globals_1_ColorAberrationCoefficients.z;
            }
        }
    }
    float3 _520 = _428;
    float3 _522 = _520 * Globals_1_AnamorphicOffsetsWeight[0].z.xxx;
    _428 = _522;
    float2 _595 = (in_PS_TexCoord + (_436 * Globals_1_TapOffsetsWeights[1].x.xx)) + _448;
    _427 = _595;
    _428 = Texturing_Texture0.Sample(Texturing_LinearSampler, _595).xyz;
    if ((((_427.x < 0.0f) || (_427.x > 1.0f)) || (_427.y < 0.0f)) || (_427.y > 1.0f))
    {
        _428 = 0.0f.xxx;
    }
    if (false)
    {
        _428.x *= Globals_1_ColorAberrationCoefficients.x;
    }
    else
    {
        if (true)
        {
            _428.y *= Globals_1_ColorAberrationCoefficients.y;
        }
        else
        {
            if (false)
            {
                _428.z *= Globals_1_ColorAberrationCoefficients.z;
            }
        }
    }
    float3 _647 = _428;
    float3 _649 = _647 * Globals_1_AnamorphicOffsetsWeight[0].z.xxx;
    _428 = _649;
    float2 _667 = (in_PS_TexCoord + (_436 * Globals_1_TapOffsetsWeights[2].x.xx)) + _448;
    _427 = _667;
    _428 = Texturing_Texture0.Sample(Texturing_LinearSampler, _667).xyz;
    if ((((_427.x < 0.0f) || (_427.x > 1.0f)) || (_427.y < 0.0f)) || (_427.y > 1.0f))
    {
        _428 = 0.0f.xxx;
    }
    if (false)
    {
        _428.x *= Globals_1_ColorAberrationCoefficients.x;
    }
    else
    {
        if (false)
        {
            _428.y *= Globals_1_ColorAberrationCoefficients.y;
        }
        else
        {
            if (true)
            {
                _428.z *= Globals_1_ColorAberrationCoefficients.z;
            }
        }
    }
    float3 _719 = _428;
    float3 _721 = _719 * Globals_1_AnamorphicOffsetsWeight[0].z.xxx;
    _428 = _721;
    float2 _739 = (in_PS_TexCoord + (_436 * Globals_1_TapOffsetsWeights[3].x.xx)) + _448;
    _427 = _739;
    _428 = Texturing_Texture0.Sample(Texturing_LinearSampler, _739).xyz;
    if ((((_427.x < 0.0f) || (_427.x > 1.0f)) || (_427.y < 0.0f)) || (_427.y > 1.0f))
    {
        _428 = 0.0f.xxx;
    }
    if (false)
    {
        _428.x *= Globals_1_ColorAberrationCoefficients.x;
    }
    else
    {
        if (false)
        {
            _428.y *= Globals_1_ColorAberrationCoefficients.y;
        }
        else
        {
            if (false)
            {
                _428.z *= Globals_1_ColorAberrationCoefficients.z;
            }
        }
    }
    float3 _791 = _428;
    float3 _793 = _791 * Globals_1_AnamorphicOffsetsWeight[0].z.xxx;
    _428 = _793;
    out_PS_ColorTarget = float4((((_522 * Globals_1_TapOffsetsWeights[0].y.xxx) + (_649 * Globals_1_TapOffsetsWeights[1].y.xxx)) + (_721 * Globals_1_TapOffsetsWeights[2].y.xxx)) + (_793 * Globals_1_TapOffsetsWeights[3].y.xxx), 1.0f);
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
