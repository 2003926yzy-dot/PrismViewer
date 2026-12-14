// Char self-shadow receive (PATH3 / eid3347 sample_c layout, simplified for Prism bridge).
// Evidence: Desktop captures game_side/ps_disasm_eid3347.txt
//   - world bias: t=1.1-NdotL; pos += N*(t*nBias*2) + L*(t*dBias)
//   - clip = WorldToClip * pos; uv = ndc.xy*0.5+0.5; compare = ndc.z
//   - soft quality 1: 4-tap half-texel offsets; atten = saturate(avg * 1.375)
//   - UseNdotLFix: smoothstep(NdotL) scales atten (default OFF)
// Globals match PrismShadowMapPass / PrismCharSelfShadow.cs names.

#ifndef PRISM_CHAR_SELF_SHADOW_HLSL
#define PRISM_CHAR_SELF_SHADOW_HLSL

float4x4 _PrismSelfShadowWorldToClip;
float4 _PrismSelfShadowParam;
float _PrismGlobalSelfShadowCasterDepthBias;
float _PrismGlobalSelfShadowCasterNormalBias;
float _PrismGlobalSelfShadowReceiverDepthBias;
float _PrismGlobalSelfShadowReceiverNormalBias;
float4 _PrismSelfShadowLightDirection;
float _PrismSelfShadowUseNdotLFix;
float _PrismSelfShadowRange;
float4 _PrismSelfShadowSoftShadowParam;
// 1 when PrismCharSelfShadow cast this frame; 0 → unshadowed (skip sample on white fallback).
float _PrismSelfShadowReceiveOn;

TEXTURE2D_SHADOW(_PrismCharSelfShadowMapRT);
SAMPLER_CMP(sampler_PrismCharSelfShadowMapRT);

// Returns 1 = light visible, 0 = occluded. Native-facing attenuation is optional.
float PrismSampleCharSelfShadow(float3 positionWS, float3 normalWS, bool applyFacing = true)
{
    if (_PrismSelfShadowReceiveOn < 0.5)
        return 1.0;

    float3 L = _PrismSelfShadowLightDirection.xyz;
    float l2 = dot(L, L);
    if (l2 < 1e-8)
        return 1.0;
    L *= rsqrt(l2);

    float3 N = normalize(normalWS);
    float NdotL = dot(N, L);
    float t = 1.1 - NdotL;

    // Prefer receiver biases; if zero (volume default), use scaled caster bias so compare has slack.
    float nScale = _PrismGlobalSelfShadowReceiverNormalBias;
    if (abs(nScale) < 1e-6)
        nScale = _PrismGlobalSelfShadowCasterNormalBias * 0.002;
    float dScale = _PrismGlobalSelfShadowReceiverDepthBias;
    if (abs(dScale) < 1e-6)
        dScale = _PrismGlobalSelfShadowCasterDepthBias * 0.0005;

    float3 biasedPos = positionWS
        + N * (t * nScale * 2.0)
        + L * (t * dScale);

    float4 clipP = mul(_PrismSelfShadowWorldToClip, float4(biasedPos, 1.0));
    float invW = rcp(max(abs(clipP.w), 1e-6));
    float3 ndc = clipP.xyz * invW;

    // Ortho light map UV (GPU proj for RT already matches Unity shadow sampling space).
    float2 uv = ndc.xy * float2(0.5, 0.5) + float2(0.5, 0.5);
    float depth = ndc.z;

    // Outside light frustum → no self-shadow contribution.
    if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0 || depth < 0.0 || depth > 1.0)
        return 1.0;

    float2 texel = _PrismSelfShadowSoftShadowParam.x > 0.0 ? _PrismSelfShadowParam.xy : float2(0.0, 0.0);
    // Param.xy can also act as map scale (game binds 1,1) — only use as texel when small.
    if (texel.x > 0.05)
        texel = float2(0.0, 0.0);

    float shadow;
    if (texel.x > 1e-8)
    {
        // eid3347 soft quality == 1: four half-texel taps, equal weight.
        float2 o = texel * 0.5;
        float s0 = SAMPLE_TEXTURE2D_SHADOW(_PrismCharSelfShadowMapRT, sampler_PrismCharSelfShadowMapRT, float3(uv + float2(-o.x, -o.y), depth));
        float s1 = SAMPLE_TEXTURE2D_SHADOW(_PrismCharSelfShadowMapRT, sampler_PrismCharSelfShadowMapRT, float3(uv + float2(-o.x,  o.y), depth));
        float s2 = SAMPLE_TEXTURE2D_SHADOW(_PrismCharSelfShadowMapRT, sampler_PrismCharSelfShadowMapRT, float3(uv + float2( o.x,  o.y), depth));
        float s3 = SAMPLE_TEXTURE2D_SHADOW(_PrismCharSelfShadowMapRT, sampler_PrismCharSelfShadowMapRT, float3(uv + float2( o.x, -o.y), depth));
        shadow = (s0 + s1 + s2 + s3) * 0.25;
        shadow = saturate(shadow * 1.375);
    }
    else
    {
        shadow = SAMPLE_TEXTURE2D_SHADOW(_PrismCharSelfShadowMapRT, sampler_PrismCharSelfShadowMapRT, float3(uv, depth));
    }

    // eid3347: optional NdotL fix multiplies atten (default UseNdotLFix=false).
    if (applyFacing && _PrismSelfShadowUseNdotLFix > 0.5)
    {
        float f = saturate((saturate(NdotL) - 0.1) * 10.0);
        f = f * f * (3.0 - 2.0 * f);
        shadow *= f;
    }

    return shadow;
}

#endif
