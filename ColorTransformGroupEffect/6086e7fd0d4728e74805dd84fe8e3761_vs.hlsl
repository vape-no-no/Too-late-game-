static float _892;

cbuffer PerDraw : register(b0)
{
    column_major float4x4 PerDraw_1_MatrixTransform : packoffset(c0);
};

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


static float4 gl_Position;
static float2 in_VS_TexCoord;
static float2 out_VS_TexCoord;
static float4 in_VS_Position;

struct SPIRV_Cross_Input
{
    float2 in_VS_TexCoord : TEXCOORD0;
    float4 in_VS_Position : POSITION;
};

struct SPIRV_Cross_Output
{
    float2 out_VS_TexCoord : TEXCOORD0;
    float4 gl_Position : SV_Position;
};

void vert_main()
{
    gl_Position = mul(in_VS_Position, PerDraw_1_MatrixTransform);
    out_VS_TexCoord = in_VS_TexCoord;
}

SPIRV_Cross_Output main(SPIRV_Cross_Input stage_input)
{
    in_VS_TexCoord = stage_input.in_VS_TexCoord;
    in_VS_Position = stage_input.in_VS_Position;
    vert_main();
    SPIRV_Cross_Output stage_output;
    stage_output.gl_Position = gl_Position;
    stage_output.out_VS_TexCoord = out_VS_TexCoord;
    return stage_output;
}
