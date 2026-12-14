Shader "Hidden/Prism/SoftOverlayPreview"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"
        #include "../Shaders/PrismSoftOverlayKernel.hlsl"

        Texture2D<float4> _OverlaySource;
        Texture2D<float4> _OverlayLevel;
        float4 _OverlayParams; // Source texel size xy, sample scale, mix weight.

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        Varyings Vert(uint vertexID : SV_VertexID)
        {
            Varyings output;
            output.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
            output.uv = GetFullScreenTriangleTexCoord(vertexID);
            return output;
        }

        float4 Down(Varyings i) : SV_Target
        {
            return PrismSoftOverlayFourTaps(_OverlaySource, sampler_LinearClamp, i.uv, _OverlayParams.xy, 0.0);
        }

        float4 Up(Varyings i) : SV_Target
        {
            return PrismSoftOverlayUpsample(_OverlaySource, sampler_LinearClamp, _OverlayLevel,
                sampler_LinearClamp, i.uv, _OverlayParams.xy, 0.0, _OverlayParams.z, _OverlayParams.w);
        }

        float4 Composite(Varyings i) : SV_Target
        {
            float4 camera = _OverlayLevel.SampleLevel(sampler_LinearClamp, i.uv, 0.0);
            return PrismSoftOverlayComposite(_OverlaySource, sampler_LinearClamp, camera, i.uv,
                _OverlayParams.xy, 0.0, _OverlayParams.z, _OverlayParams.w);
        }
        ENDHLSL

        Pass
        {
            Name "Downsample"
            HLSLPROGRAM
            #pragma target 4.0
            #pragma vertex Vert
            #pragma fragment Down
            ENDHLSL
        }
        Pass
        {
            Name "Upsample"
            HLSLPROGRAM
            #pragma target 4.0
            #pragma vertex Vert
            #pragma fragment Up
            ENDHLSL
        }
        Pass
        {
            Name "Composite"
            HLSLPROGRAM
            #pragma target 4.0
            #pragma vertex Vert
            #pragma fragment Composite
            ENDHLSL
        }
    }
}
