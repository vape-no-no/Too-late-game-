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
    float3 _365 = Texturing_Texture0.Sample(Texturing_PointSampler, in_PS_TexCoord).xyz;
    bool3 _399 = bool3(_365.x > 0.0f.xxx.x, _365.y > 0.0f.xxx.y, _365.z > 0.0f.xxx.z);
    float3 _402 = min(_365, 32000.0f.xxx);
    float3 _404 = float3(_399.x ? _402.x : 0.0f.xxx.x, _399.y ? _402.y : 0.0f.xxx.y, _399.z ? _402.z : 0.0f.xxx.z);
    float3 _348 = _404;
    out_PS_ColorTarget = float4(_404 / (1.0f + max(max(_348.x, _348.y), _348.z)).xxx, sqrt(dot(float3(0.2125999927520751953125f, 0.715200006961822509765625f, 0.072200000286102294921875f), _404)));
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_PS_TexCoord = stage_input.in_PS_TexCoord;
    frag_main();
    SPIRV_Cross_Output stage_output;
    stage_output.out_PS_ColorTarget = out_PS_ColorTarget;
    return stage_output;
}
