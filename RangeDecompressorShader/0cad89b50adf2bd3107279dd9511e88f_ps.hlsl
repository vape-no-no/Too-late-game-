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
    float4 _330 = Texturing_Texture0.Sample(Texturing_PointSampler, in_PS_TexCoord);
    float3 _331 = _330.xyz;
    float3 _316 = _331;
    float _343 = 1.0f - max(max(_316.x, _316.y), _316.z);
    float3 _377;
    if (_343 > 0.0f)
    {
        _377 = _331 / _343.xxx;
    }
    else
    {
        _377 = _331;
    }
    out_PS_ColorTarget = float4(_377, 1.0f);
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
