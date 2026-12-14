#ifndef PRISM_CHARACTER_LIGHT_INCLUDED
#define PRISM_CHARACTER_LIGHT_INCLUDED

StructuredBuffer<float4> _PersonalLightBuffer;
float4 _SaturateLightColorAmbientSky;

float3 PrismCharacterLightColor(uint characterIndex)
{
    float3 personal = (_PersonalLightBuffer[characterIndex].rgb - 0.5) * 2.0;
    return max(0.0, _SaturateLightColorAmbientSky.rgb + personal);
}

#endif
