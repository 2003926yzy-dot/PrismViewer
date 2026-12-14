Shader "Prism/SD/Character Unlit"
{
    Properties
    {
        [MainTexture] _MainTex("Diffuse", 2D) = "white" {}
        [MainColor] _Color("Main Color", Color) = (1,1,1,1)
        _ZBias("ZBias", Float) = 0.05
        _LightInfluence("LightInfluence", Range(0,1)) = 1
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Culling", Float) = 2
        [Toggle(_ALPHATEST_ON)] _UseAlphaClip("Use Alpha Clip", Float) = 0
        _BlendSrcFactor("Blend Src", Float) = 1
        _BlendDstFactor("Blend Dst", Float) = 0
        _BlendAlphaSrcFactor("Blend Alpha Src", Float) = 1
        _BlendAlphaDstFactor("Blend Alpha Dst", Float) = 1
        _ZWrite("ZWrite", Float) = 1
        [HideInInspector] _CharacterIndex("Character Index", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" "RenderType" = "Opaque" }
        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]
            ZTest LEqual
            ZWrite [_ZWrite]
            Blend [_BlendSrcFactor] [_BlendDstFactor], [_BlendAlphaSrcFactor] [_BlendAlphaDstFactor]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local_fragment _ _ALPHATEST_ON
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            StructuredBuffer<float4> _PersonalLightBuffer;
            StructuredBuffer<float> _DitherStrengthBuffer;
            float4 _SaturateLightColorAmbientSky;
            float _CameraClipBias, _GlobalMonochrome;
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST, _Color;
                float _LightInfluence, _ZBias, _CharacterIndex;
            CBUFFER_END

            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; };

            // Authored Character Unlit (PathID 1439615780213353382):
            // forward VS 6624c95c…, PS 72bb3862… / a6e436eb… (alpha clip).
            Varyings Vert(float3 positionOS : POSITION, float2 uv : TEXCOORD0)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(positionOS);
                o.positionCS.z -= (_CameraClipBias * _ZBias) / o.positionCS.w;
                o.uv = TRANSFORM_TEX(uv, _MainTex);
                return o;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                static const float dither[16] = {
                    1.0/17, 9.0/17, 3.0/17, 11.0/17, 13.0/17, 5.0/17, 15.0/17, 7.0/17,
                    4.0/17, 12.0/17, 2.0/17, 10.0/17, 16.0/17, 8.0/17, 14.0/17, 6.0/17
                };
                uint2 pixel = (uint2)i.positionCS.xy & 3;
                uint character = (uint)_CharacterIndex;
                clip(dither[pixel.x * 4 + pixel.y] - _DitherStrengthBuffer[character]);
                float4 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv) * _Color;
                #if defined(_ALPHATEST_ON)
                    clip(c.a - 0.5);
                #endif
                float3 light = (_PersonalLightBuffer[character].rgb - 0.5) * 2 + _SaturateLightColorAmbientSky.rgb;
                c.rgb = lerp(c.rgb, c.rgb * light, _LightInfluence);
                c.rgb = lerp(c.rgb, dot(c.rgb, float3(0.299, 0.587, 0.114)), _GlobalMonochrome);
                return c;
            }
            ENDHLSL
        }
    }
}
