#ifndef PRISM_MESH_OUTLINE_INCLUDED
#define PRISM_MESH_OUTLINE_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

TEXTURE2D(_OutlineTex);
SAMPLER(sampler_OutlineTex);

float _OutlineWidth;
float4 _OutlineColor;

struct OutlineAttributes
{
    float3 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float2 uv : TEXCOORD0;
};

struct OutlineVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv : TEXCOORD0;
};

OutlineVaryings OutlineVertex(OutlineAttributes input)
{
    OutlineVaryings output;
    output.positionCS = TransformObjectToHClip(input.positionOS + input.normalOS * _OutlineWidth);
    output.uv = input.uv;
    return output;
}

half4 OutlineFragment(OutlineVaryings input) : SV_Target
{
    half3 outline = SAMPLE_TEXTURE2D(_OutlineTex, sampler_OutlineTex, input.uv).rgb;
    return half4(outline * _OutlineColor.rgb, 1.0);
}

#endif
