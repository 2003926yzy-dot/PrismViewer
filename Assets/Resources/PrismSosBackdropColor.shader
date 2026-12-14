Shader "Hidden/Prism/SosBackdropColor"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Cull Back
            // The original screen tests against the stage depth without writing it.
            ZTest LEqual
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"

            TEXTURE2D_X(_PrismSosBackdropSource);

            float4 Vert(float3 positionOS : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(positionOS);
            }

            float4 Frag(float4 positionCS : SV_POSITION) : SV_Target
            {
                float4 color = LOAD_TEXTURE2D_X(_PrismSosBackdropSource, uint2(positionCS.xy));
                return float4(SRGBToLinear(color.rgb), color.a);
            }
            ENDHLSL
        }
    }
}
