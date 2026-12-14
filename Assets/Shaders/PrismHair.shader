Shader "Prism/Hair"
{
    Properties
    {
        [MainTexture] _MainTex("Main Tex", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1,1,1,1)
        _AlphaCutoff("Alpha Cutoff", Range(0,1)) = 0.01
        _UseAlphaClip("Use Alpha Clip", Float) = 0
        _Cull("Cull", Float) = 0
        _ZWrite("ZWrite", Float) = 1
        _ZTest("ZTest", Float) = 4
        _BlendSrcFactor("Blend Src", Float) = 1
        _BlendDstFactor("Blend Dst", Float) = 0

        _MaskTex("Mask Tex", 2D) = "white" {}
        _BumpScale("Bump Scale", Float) = 1.0

        _ShadeTex("Shade Ramp", 2D) = "white" {}
        _ShadowColor("Shadow Color", Color) = (0.65,0.7,0.85,1)
        _DarkColor("Dark Color (Diffuse)", Color) = (0.5,0.5,0.5,1)
        _BrightColor("Bright Color (Diffuse)", Color) = (0.5,0.5,0.5,1)
        _AmbientColor("Ambient Color", Color) = (0.82,0.86,1,1)
        _PersonalLight("Personal Light", Color) = (0.5,0.5,0.5,0.5)
        _LightInfluence("Light Influence", Range(0,1)) = 1
        _NprStrength("NPR Strength", Range(0,1)) = 1
        _AmbientFloor("Ambient Floor", Range(0,1)) = 0.16
        _ShadowStrength("Shadow Strength", Range(0,1)) = 0.82
        _ShadowThreshold("Shadow Threshold", Range(-1,1)) = 0.0
        _ShadowSmooth("Shadow Smooth", Range(0,0.5)) = 0.01
        _ShadeOn("Shade On", Float) = 1
        _ShadeEffect("Shade Effect", Float) = 0.45

        _EmissionMap("Emission Map", 2D) = "black" {}
        [HDR] _EmissionColor("Emission Color", Color) = (0,0,0,1)

        _SpecularMap("Specular Map", 2D) = "white" {}
        _RoughnessMap("Roughness Map", 2D) = "white" {}
        _MetallicMap("Metallic Map", 2D) = "white" {}
        _SpecularColor("Specular Color", Color) = (1,1,1,1)
        _Roughness("Roughness", Range(0,1)) = 1
        _Metallic("Metallic", Range(0,1)) = 0
        _SpecularPower("Specular Power", Range(1,256)) = 64
        _SpecularIntensity("Specular Intensity", Range(0,2)) = 1.0

        _RimTex("Rim Color Tex", 2D) = "white" {}
        _RimEffectTex("Rim Effect Mask", 2D) = "white" {}
        _RimColor("Rim Color", Color) = (0.9,0.9,1,1)
        _RimPower("Rim Power", Range(0.1,8)) = 3.0
        _RimIntensity("Rim Intensity", Range(0,2)) = 0.6

        _AngelRingTex("Angel Ring Tex", CUBE) = "white" {}
        _AngelRingColor("Angel Ring Color", Color) = (1,1,1,1)
        _AngelRingPower("Angel Ring Power", Range(0.1,8)) = 2.0
        _AngelRingIntensity("Angel Ring Intensity", Range(0,2)) = 1.0
        _AngelRingNoiseScale("Angel Ring Noise Scale", Range(0,1)) = 0.2
        _AngelRingNoiseOffset("Angel Ring Noise Offset", Range(0,1)) = 0.9

        _NoiseTex("Noise Tex", 2D) = "white" {}
        _NoiseScale("Noise Scale", Float) = 1.0

        _OutlineTex("Outline Tex", 2D) = "white" {}
        _OutlineColor("Outline Color", Color) = (0.2,0.1,0.15,1)
        _OutlineWidth("Outline Width", Range(0,0.05)) = 0.002
    }
    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry"
        }
        LOD 100

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Blend [_BlendSrcFactor] [_BlendDstFactor]
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _SHADOWS_SOFT
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "PrismCharSelfShadow.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                float3 tangentWS : TEXCOORD3;
                float3 bitangentWS : TEXCOORD4;
                float4 color : COLOR;
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_MaskTex);
            SAMPLER(sampler_MaskTex);
            TEXTURE2D(_ShadeTex);
            SAMPLER(sampler_ShadeTex);
            TEXTURE2D(_EmissionMap);
            SAMPLER(sampler_EmissionMap);
            TEXTURE2D(_SpecularMap);
            SAMPLER(sampler_SpecularMap);
            TEXTURE2D(_RimTex);
            SAMPLER(sampler_RimTex);
            TEXTURE2D(_RimEffectTex);
            SAMPLER(sampler_RimEffectTex);
            TEXTURECUBE(_AngelRingTex);
            SAMPLER(sampler_AngelRingTex);
            TEXTURE2D(_NoiseTex);
            SAMPLER(sampler_NoiseTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _BaseColor;
                float _AlphaCutoff;
                float _UseAlphaClip;
                float _BumpScale;
                float4 _ShadowColor;
                float4 _DarkColor;
                float4 _BrightColor;
                float4 _AmbientColor;
                float4 _PersonalLight;
                float _LightInfluence;
                float _NprStrength;
                float _AmbientFloor;
                float _ShadowStrength;
                float _ShadowThreshold;
                float _ShadowSmooth;
                float _ShadeOn;
                float _ShadeEffect;
                float4 _EmissionColor;
                float4 _SpecularColor;
                float _Roughness;
                float _Metallic;
                float _SpecularPower;
                float _SpecularIntensity;
                float4 _RimColor;
                float _RimPower;
                float _RimIntensity;
                float4 _AngelRingColor;
                float _AngelRingPower;
                float _AngelRingIntensity;
                float _AngelRingNoiseScale;
                float _AngelRingNoiseOffset;
                float _NoiseScale;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS, input.tangentOS);
                output.positionCS = posInputs.positionCS;
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.positionWS = posInputs.positionWS;
                output.normalWS = normalInputs.normalWS;
                output.tangentWS = normalInputs.tangentWS;
                output.bitangentWS = normalInputs.bitangentWS;
                output.color = input.color;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float3 normalWS = normalize(input.normalWS);
                float3 tangentWS = normalize(input.tangentWS);
                float3 bitangentWS = normalize(input.bitangentWS);

                half4 baseColor = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _BaseColor * input.color;
                if (_UseAlphaClip > 0.5)
                    clip(baseColor.a - _AlphaCutoff);
                half mask = SAMPLE_TEXTURE2D(_MaskTex, sampler_MaskTex, input.uv).r;

                // endCamera force-draw: URP main light often empty — keep fixed key light.
                Light mainLight = GetMainLight();
                float3 lightDirWS = normalize(mainLight.direction);
                half3 lightColor = mainLight.color;
                if (max(lightColor.r, max(lightColor.g, lightColor.b)) < 0.05)
                {
                    lightDirWS = normalize(float3(0.28, 0.82, 0.38));
                    lightColor = half3(1.0, 1.0, 1.0);
                }
                float NdotL = dot(normalWS, lightDirWS);
                float shadowAtten = mainLight.shadowAttenuation;
                if (shadowAtten < 0.05)
                    shadowAtten = 1.0;
                float charSelfShadow = PrismSampleCharSelfShadow(input.positionWS, normalWS);
                shadowAtten *= charSelfShadow;

                float lighting = NdotL * shadowAtten;
                float rampUV = saturate(lighting * 0.5 + 0.5);
                half3 shadeColor = SAMPLE_TEXTURE2D(_ShadeTex, sampler_ShadeTex, float2(rampUV, 0.5)).rgb;
                float softToon = smoothstep(_ShadowThreshold - _ShadowSmooth, _ShadowThreshold + _ShadowSmooth, lighting);
                float hardToon = lighting >= _ShadowThreshold ? 1.0 : 0.0;
                float toon = lerp(softToon, hardToon, saturate(_NprStrength));
                half3 darkColor = lerp(_ShadowColor.rgb, _DarkColor.rgb, saturate(_ShadeEffect));
                half3 brightColor = lerp(1.0, _BrightColor.rgb * 2.0, saturate(_ShadeEffect));
                half3 shadowedBase = baseColor.rgb * lerp(1.0, darkColor, _ShadowStrength * saturate(_ShadeOn));

                half3 litColor = lerp(shadowedBase, baseColor.rgb * brightColor, toon);
                litColor = lerp(litColor, litColor * shadeColor, 0.35 * saturate(_ShadeOn));
                half3 ambient = lerp(_AmbientColor.rgb, _PersonalLight.rgb * 2.0, _PersonalLight.a);
                litColor = lerp(baseColor.rgb, litColor * lightColor, saturate(_LightInfluence));
                litColor = max(litColor, baseColor.rgb * ambient * _AmbientFloor);

                float3 viewDirWS = normalize(GetWorldSpaceNormalizeViewDir(input.positionWS));
                float3 halfDir = normalize(lightDirWS + viewDirWS);
                float specAngle = max(dot(normalWS, halfDir), 0.0);
                float specPower = lerp(192.0, 16.0, saturate(_Roughness));
                float specular = pow(specAngle, max(1.0, specPower));
                half specMask = SAMPLE_TEXTURE2D(_SpecularMap, sampler_SpecularMap, input.uv).r;
                litColor += _SpecularColor.rgb * (specular * specMask * _SpecularIntensity * lerp(1.0, 1.5, saturate(_Metallic)));

                float rim = 1.0 - saturate(dot(viewDirWS, normalWS));
                half rimMask = SAMPLE_TEXTURE2D(_RimEffectTex, sampler_RimEffectTex, input.uv).r;
                half3 rimCol = SAMPLE_TEXTURE2D(_RimTex, sampler_RimTex, float2(rim, 0.5)).rgb;
                rimCol = max(rimCol, _RimColor.rgb * 0.35);
                rim = pow(rim, _RimPower) * _RimIntensity * max(rimMask, 0.15);
                litColor += rimCol * rim;

                float3 reflectDir = reflect(-viewDirWS, normalWS);
                half3 angelRing = SAMPLE_TEXTURECUBE(_AngelRingTex, sampler_AngelRingTex, reflectDir).rgb;

                half noise = SAMPLE_TEXTURE2D(_NoiseTex, sampler_NoiseTex, input.uv * _NoiseScale).r;
                float angelNoise = saturate(noise * _AngelRingNoiseScale + _AngelRingNoiseOffset);
                litColor += angelRing * _AngelRingIntensity * _AngelRingColor.rgb * mask * angelNoise;
                litColor = lerp(litColor, litColor * noise, 0.1);

                half3 emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, input.uv).rgb * _EmissionColor.rgb;
                litColor += emission;

                baseColor.rgb = litColor;
                return baseColor;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Front
            ZWrite On
            ZTest LEqual
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            TEXTURE2D(_OutlineTex);
            SAMPLER(sampler_OutlineTex);

            float _OutlineWidth;
            float4 _OutlineColor;

            Varyings vert(Attributes input)
            {
                Varyings output;
                float3 pos = input.positionOS.xyz + input.normalOS * _OutlineWidth;
                output.positionCS = TransformObjectToHClip(pos);
                output.uv = input.uv;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half3 outlineCol = SAMPLE_TEXTURE2D(_OutlineTex, sampler_OutlineTex, input.uv).rgb;
                return half4(outlineCol * _OutlineColor.rgb, 1.0);
            }
            ENDHLSL
        }
    }
    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
