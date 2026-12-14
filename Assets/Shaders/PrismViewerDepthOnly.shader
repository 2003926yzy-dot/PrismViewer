// ColorMask 0 depth+stencil prepass for force-draw inverted-hull outline.
// Writes stencil Ref=1 so ViewerOutline (Comp NotEqual) only paints expanded exterior rim.
Shader "Prism/ViewerDepthOnly"
{
    Properties
    {
        _StencilRef("Stencil Ref", Float) = 1
        _MainTex("Mask Texture", 2D) = "white" {}
    }

    SubShader
    {
        Tags
        {
            "RenderType"="Opaque"
            "Queue"="Geometry-10"
            "RenderPipeline"="UniversalPipeline"
            "IgnoreProjector"="True"
        }
        LOD 100

        Pass
        {
            Name "DepthStencil"
            Tags { "LightMode"="SRPDefaultUnlit" }
            ColorMask 0
            ZWrite On
            ZTest Always
            Cull Off
            Stencil
            {
                Ref [_StencilRef]
                Comp Always
                Pass Replace
                Fail Keep
                ZFail Keep
            }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                return half4(0, 0, 0, 0);
            }
            ENDHLSL
        }

        // The game draws eye-hole geometry with stencil Ref 16, alpha cutoff
        // 0.1 and no color/depth writes before drawing the eyeballs.
        Pass
        {
            Name "EyeStencil"
            ColorMask 0
            ZWrite Off
            ZTest LEqual
            Cull Back
            Stencil { Ref 16 Comp Always Pass Replace }

            HLSLPROGRAM
            #pragma vertex vertMask
            #pragma fragment fragMask
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_ST;
            float _EyeMaskZBias, _CameraClipBias;
            struct MaskAttributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct MaskVaryings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            MaskVaryings vertMask(MaskAttributes input)
            {
                MaskVaryings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.positionCS.z -= _CameraClipBias * _EyeMaskZBias / o.positionCS.w;
                o.uv = input.uv * _MainTex_ST.xy + _MainTex_ST.zw;
                return o;
            }
            half4 fragMask(MaskVaryings input) : SV_Target
            {
                clip(SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a - 0.1h);
                return 0;
            }
            ENDHLSL
        }

        // The mouth hole is a control mesh, not a visible surface. Isolate
        // its bit from the eye mask and keep opaque face/hair depth testing.
        Pass
        {
            Name "MouthStencil"
            ColorMask 0
            ZWrite Off
            ZTest LEqual
            Cull Back
            Stencil { Ref 32 WriteMask 32 Comp Always Pass Replace }

            HLSLPROGRAM
            #pragma vertex vertMouthMask
            #pragma fragment fragMouthMask
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            float4 _MainTex_ST;
            float _MouthMaskZBias;
            float _CameraClipBias;
            struct MaskAttributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct MaskVaryings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };
            MaskVaryings vertMouthMask(MaskAttributes input)
            {
                MaskVaryings o;
                o.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                o.positionCS.z -= _CameraClipBias * _MouthMaskZBias / o.positionCS.w;
                o.uv = input.uv * _MainTex_ST.xy + _MainTex_ST.zw;
                return o;
            }
            half4 fragMouthMask(MaskVaryings input) : SV_Target
            {
                clip(SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a - 0.1h);
                return 0;
            }
            ENDHLSL
        }

    }
    FallBack Off
}
