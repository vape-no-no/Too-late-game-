cbuffer Globals : register(b1)
{
    float Globals_1_Amount : packoffset(c0);
    float2 Globals_1_ZoomOffsetsDistortions[8] : packoffset(c1);
    float3 Globals_1_ColorAberrations[8] : packoffset(c9);
    float Globals_1_AberrationStrength : packoffset(c17);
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
    float2 _448 = in_PS_TexCoord - 0.5f.xx;
    float _453 = sqrt(dot(_448, _448));
    float2 _434 = Globals_1_ZoomOffsetsDistortions[0];
    float2 _482 = sin(pow(_453, _434.y)).xx * ((in_PS_TexCoord - 0.5f.xx) * _434.x.xx);
    float2 _484 = _482 + 0.5f.xx;
    float2 _436 = _484;
    float4 _489 = Texturing_Texture0.Sample(Texturing_LinearSampler, _484);
    float2 _439 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_482)) * 10.0f.xx);
    float _508 = clamp(_439.x * _439.y, 0.0f, 1.0f);
    float3 _578;
    if ((((_436.x < 0.0f) || (_436.x > 1.0f)) || (_436.y < 0.0f)) || (_436.y > 1.0f))
    {
        _578 = 0.0f.xxx;
    }
    else
    {
        _578 = _489.xyz * (_508 * _508).xxx;
    }
    _434 = Globals_1_ZoomOffsetsDistortions[1];
    float2 _609 = sin(pow(_453, _434.y)).xx * ((in_PS_TexCoord - 0.5f.xx) * _434.x.xx);
    float2 _611 = _609 + 0.5f.xx;
    _436 = _611;
    float4 _615 = Texturing_Texture0.Sample(Texturing_LinearSampler, _611);
    _439 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_609)) * 10.0f.xx);
    float _632 = clamp(_439.x * _439.y, 0.0f, 1.0f);
    float3 _654;
    if ((((_436.x < 0.0f) || (_436.x > 1.0f)) || (_436.y < 0.0f)) || (_436.y > 1.0f))
    {
        _654 = 0.0f.xxx;
    }
    else
    {
        _654 = _615.xyz * (_632 * _632).xxx;
    }
    _434 = Globals_1_ZoomOffsetsDistortions[2];
    float2 _688 = sin(pow(_453, _434.y)).xx * ((in_PS_TexCoord - 0.5f.xx) * _434.x.xx);
    float2 _690 = _688 + 0.5f.xx;
    _436 = _690;
    float4 _694 = Texturing_Texture0.Sample(Texturing_LinearSampler, _690);
    _439 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_688)) * 10.0f.xx);
    float _711 = clamp(_439.x * _439.y, 0.0f, 1.0f);
    float3 _733;
    if ((((_436.x < 0.0f) || (_436.x > 1.0f)) || (_436.y < 0.0f)) || (_436.y > 1.0f))
    {
        _733 = 0.0f.xxx;
    }
    else
    {
        _733 = _694.xyz * (_711 * _711).xxx;
    }
    _434 = Globals_1_ZoomOffsetsDistortions[3];
    float2 _767 = sin(pow(_453, _434.y)).xx * ((in_PS_TexCoord - 0.5f.xx) * _434.x.xx);
    float2 _769 = _767 + 0.5f.xx;
    _436 = _769;
    float4 _773 = Texturing_Texture0.Sample(Texturing_LinearSampler, _769);
    _439 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_767)) * 10.0f.xx);
    float _790 = clamp(_439.x * _439.y, 0.0f, 1.0f);
    float3 _812;
    if ((((_436.x < 0.0f) || (_436.x > 1.0f)) || (_436.y < 0.0f)) || (_436.y > 1.0f))
    {
        _812 = 0.0f.xxx;
    }
    else
    {
        _812 = _773.xyz * (_790 * _790).xxx;
    }
    _434 = Globals_1_ZoomOffsetsDistortions[4];
    float2 _846 = sin(pow(_453, _434.y)).xx * ((in_PS_TexCoord - 0.5f.xx) * _434.x.xx);
    float2 _848 = _846 + 0.5f.xx;
    _436 = _848;
    float4 _852 = Texturing_Texture0.Sample(Texturing_LinearSampler, _848);
    _439 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_846)) * 10.0f.xx);
    float _869 = clamp(_439.x * _439.y, 0.0f, 1.0f);
    float3 _891;
    if ((((_436.x < 0.0f) || (_436.x > 1.0f)) || (_436.y < 0.0f)) || (_436.y > 1.0f))
    {
        _891 = 0.0f.xxx;
    }
    else
    {
        _891 = _852.xyz * (_869 * _869).xxx;
    }
    _434 = Globals_1_ZoomOffsetsDistortions[5];
    float2 _925 = sin(pow(_453, _434.y)).xx * ((in_PS_TexCoord - 0.5f.xx) * _434.x.xx);
    float2 _927 = _925 + 0.5f.xx;
    _436 = _927;
    float4 _931 = Texturing_Texture0.Sample(Texturing_LinearSampler, _927);
    _439 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_925)) * 10.0f.xx);
    float _948 = clamp(_439.x * _439.y, 0.0f, 1.0f);
    float3 _970;
    if ((((_436.x < 0.0f) || (_436.x > 1.0f)) || (_436.y < 0.0f)) || (_436.y > 1.0f))
    {
        _970 = 0.0f.xxx;
    }
    else
    {
        _970 = _931.xyz * (_948 * _948).xxx;
    }
    _434 = Globals_1_ZoomOffsetsDistortions[6];
    float2 _1004 = sin(pow(_453, _434.y)).xx * ((in_PS_TexCoord - 0.5f.xx) * _434.x.xx);
    float2 _1006 = _1004 + 0.5f.xx;
    _436 = _1006;
    float4 _1010 = Texturing_Texture0.Sample(Texturing_LinearSampler, _1006);
    _439 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_1004)) * 10.0f.xx);
    float _1027 = clamp(_439.x * _439.y, 0.0f, 1.0f);
    float3 _1049;
    if ((((_436.x < 0.0f) || (_436.x > 1.0f)) || (_436.y < 0.0f)) || (_436.y > 1.0f))
    {
        _1049 = 0.0f.xxx;
    }
    else
    {
        _1049 = _1010.xyz * (_1027 * _1027).xxx;
    }
    _434 = Globals_1_ZoomOffsetsDistortions[7];
    float2 _1083 = sin(pow(_453, _434.y)).xx * ((in_PS_TexCoord - 0.5f.xx) * _434.x.xx);
    float2 _1085 = _1083 + 0.5f.xx;
    _436 = _1085;
    float4 _1089 = Texturing_Texture0.Sample(Texturing_LinearSampler, _1085);
    _439 = lerp(0.0f.xx, 1.0f.xx, (0.5f.xx - abs(_1083)) * 10.0f.xx);
    float _1106 = clamp(_439.x * _439.y, 0.0f, 1.0f);
    float3 _1128;
    if ((((_436.x < 0.0f) || (_436.x > 1.0f)) || (_436.y < 0.0f)) || (_436.y > 1.0f))
    {
        _1128 = 0.0f.xxx;
    }
    else
    {
        _1128 = _1089.xyz * (_1106 * _1106).xxx;
    }
    float3 _554 = ((((((((_578 * lerp(1.0f.xxx, Globals_1_ColorAberrations[0], Globals_1_AberrationStrength.xxx)) + (_654 * lerp(1.0f.xxx, Globals_1_ColorAberrations[1], Globals_1_AberrationStrength.xxx))) + (_733 * lerp(1.0f.xxx, Globals_1_ColorAberrations[2], Globals_1_AberrationStrength.xxx))) + (_812 * lerp(1.0f.xxx, Globals_1_ColorAberrations[3], Globals_1_AberrationStrength.xxx))) + (_891 * lerp(1.0f.xxx, Globals_1_ColorAberrations[4], Globals_1_AberrationStrength.xxx))) + (_970 * lerp(1.0f.xxx, Globals_1_ColorAberrations[5], Globals_1_AberrationStrength.xxx))) + (_1049 * lerp(1.0f.xxx, Globals_1_ColorAberrations[6], Globals_1_AberrationStrength.xxx))) + (_1128 * lerp(1.0f.xxx, Globals_1_ColorAberrations[7], Globals_1_AberrationStrength.xxx))) * Globals_1_Amount.xxx;
    out_PS_ColorTarget = float4(_554, 1.0f);
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
