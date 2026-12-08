static float _892;

cbuffer Globals : register(b1)
{
    float Globals_1_KeyValue : packoffset(c0);
    float Globals_1_LuminanceLocalFactor : packoffset(c0.y);
    float Globals_1_LuminanceAverageGlobal : packoffset(c0.z);
    float Globals_1_Contrast : packoffset(c0.w);
    float Globals_1_Brightness : packoffset(c1);
    float Globals_1_Exposure : packoffset(c1.y);
    float Globals_1_WhitePoint : packoffset(c1.z);
};

Texture2D<float4> Texturing_Texture0 : register(t0);
SamplerState Texturing_Sampler : register(s0);
SamplerState Texturing_LinearSampler : register(s1);
Texture2D<float4> Transforms_0_ToneMapShader_true_true_false_LuminanceTexture : register(t1);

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
    float4 _697 = Texturing_Texture0.Sample(Texturing_Sampler, in_PS_TexCoord);
    float4 _681 = _697;
    float _714 = max(exp2(Globals_1_LuminanceAverageGlobal), 9.9999997473787516355514526367188e-05f);
    float _717 = exp2(Globals_1_LuminanceAverageGlobal);
    float _797 = 1.4249999523162841796875f * Globals_1_WhitePoint;
    float4 _819 = float4(max(lerp(_717.xxx, max(_697.xyz + (_717.xxx * Globals_1_Brightness.xxx), 9.9999997473787516355514526367188e-05f.xxx), (Globals_1_Contrast + 1.0f).xxx), 9.9999997473787516355514526367188e-05f.xxx) * max((1.0299999713897705078125f - (2.0f / (2.0f + (log2(_714 + 1.0f) * 0.3010300099849700927734375f)))) / _714, 9.9999997473787516355514526367188e-05f).xxx, _892);
    float4 _822 = 1.4249999523162841796875f.xxxx * _819;
    float3 _844 = ((((_819 * (_822 + 0.0500000007450580596923828125f.xxxx)) + 0.0040000001899898052215576171875f.xxxx) / ((_819 * (_822 + 0.60000002384185791015625f.xxxx)) + 0.0491000004112720489501953125f.xxxx)) - 0.082099996507167816162109375f.xxxx).xyz / ((((Globals_1_WhitePoint * (_797 + 0.0500000007450580596923828125f)) + 0.0040000001899898052215576171875f) / ((Globals_1_WhitePoint * (_797 + 0.60000002384185791015625f)) + 0.0491000004112720489501953125f)) - 0.082099996507167816162109375f).xxx;
    float _746 = _681.w;
    float4 _747 = float4(_844, _746);
    _681 = _747;
    float4 _849 = _747;
    _849.w = max(dot(_747.xyz, float3(0.2989999949932098388671875f, 0.58700001239776611328125f, 0.114000000059604644775390625f)), 9.9999997473787516355514526367188e-05f);
    out_PS_ColorTarget = _849;
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
