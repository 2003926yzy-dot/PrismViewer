#ifndef PRISM_SOFT_OVERLAY_KERNEL
#define PRISM_SOFT_OVERLAY_KERNEL

// D3D11 reconstruction of the game's SoftOverlay (PathID 55). All texture
// reads are from distinct sources; this does not define their color encoding.
float4 PrismSoftOverlayFourTaps(Texture2D<float4> tex, SamplerState samplerState,
                               float2 uv, float2 delta, float mipBias)
{
    float4 p0 = tex.SampleBias(samplerState, uv + delta * float2(-1, -1), mipBias);
    float4 p1 = tex.SampleBias(samplerState, uv + delta * float2( 1, -1), mipBias);
    float4 p2 = tex.SampleBias(samplerState, uv + delta * float2(-1,  1), mipBias);
    float4 p3 = tex.SampleBias(samplerState, uv + delta * float2( 1,  1), mipBias);
    return (p0 + p1 + p2 + p3) * 0.25;
}

float4 PrismSoftOverlayUpsample(Texture2D<float4> low, SamplerState lowSampler,
                               Texture2D<float4> high, SamplerState highSampler,
                               float2 uv, float2 lowTexelSize, float mipBias,
                               float sampleScale, float scalingWeight)
{
    float4 blurred = PrismSoftOverlayFourTaps(low, lowSampler, uv, lowTexelSize * (sampleScale * 0.5), mipBias);
    float4 level = high.SampleBias(highSampler, uv, mipBias);
    return lerp(level, blurred, scalingWeight);
}

// UberPost blends only RGB and does this before grading. The caller must
// supply camera RGB in the same domain in which the pyramid was built.
float4 PrismSoftOverlayComposite(Texture2D<float4> blur, SamplerState blurSampler,
                                float4 camera, float2 uv, float2 blurTexelSize,
                                float mipBias, float sampleScale, float weight)
{
    float3 soft = PrismSoftOverlayFourTaps(blur, blurSampler, uv, blurTexelSize * (sampleScale * 0.5), mipBias).rgb;
    return float4(lerp(camera.rgb, soft, weight), camera.a);
}

#endif
