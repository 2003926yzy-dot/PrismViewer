Shader "Prism/Toon"
{
    Properties
    {
        [MainTexture] _MainTex("Main Tex", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1,1,1,1)
        _AlphaCutoff("Alpha Cutoff", Range(0,1)) = 0.01
        _UseAlphaClip("Use Alpha Clip", Float) = 0
        _Cull("Cull", Float) = 2
        _ZWrite("ZWrite", Float) = 1
        _ZTest("ZTest", Float) = 4
        _BlendSrcFactor("Blend Src", Float) = 1
        _BlendDstFactor("Blend Dst", Float) = 0

        _BumpMap("Normal Map", 2D) = "bump" {}
        _NormalTex("Game Normal Tex", 2D) = "bump" {}
        _BumpScale("Normal Scale", Float) = 1.0

        _MaskTex("Game Mask Tex", 2D) = "white" {}
        _BlendTex("Game Blend Tex", 2D) = "white" {}
        _MaskBlend("Mask Blend", Range(0,1)) = 1
        _ShadeTex("Shade Ramp", 2D) = "white" {}
        _ShadowColor("Shadow Color", Color) = (0.6,0.65,0.85,1)
        _DarkColor("Dark Color (Diffuse)", Color) = (0.5,0.5,0.5,1)
        _BrightColor("Bright Color (Diffuse)", Color) = (0.5,0.5,0.5,1)
        _AmbientColor("Ambient Color", Color) = (0.82,0.86,1,1)
        _PersonalLight("Personal Light", Color) = (0.5,0.5,0.5,0.5)
        [HideInInspector] _CharacterIndex("Character Index", Float) = 0
        _LightInfluence("Light Influence", Range(0,1)) = 1
        _NprStrength("NPR Strength", Range(0,1)) = 1
        _AmbientFloor("Ambient Floor", Range(0,1)) = 0.12
        _ShadowStrength("Shadow Strength", Range(0,1)) = 0.8
        _ShadowThreshold("Shadow Threshold", Range(-1,1)) = 0.0
        _ShadowSmooth("Shadow Smooth", Range(0,0.5)) = 0.01
        _ShadeOn("Shade On", Float) = 1
        _ShadeEffect("Shade Effect", Float) = 0.45
        _GameColorStrength("Game Color Strength", Range(0,1)) = 0.82
        _GameShadowLift("Game Shadow Lift", Range(0,1)) = 0.22
        _GameSaturation("Game Saturation", Range(0,2)) = 1.08
        _GameUseMaterialColorBase("Game Use Material Color Base", Range(0,1)) = 0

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

        _OutlineTex("Outline Tex", 2D) = "white" {}
        _OutlineColor("Outline Color", Color) = (0.2,0.1,0.15,1)
        _OutlineWidth("Outline Width", Range(0,0.05)) = 0.002
        [HideInInspector] _OutlineZWrite("Outline ZWrite", Float) = 1
        [HideInInspector] _PrismSplitIrisAtlas("Split Iris Atlas", Float) = 0
        [HideInInspector] _PrismIrisMoveLeft("Left Iris Movement", Vector) = (0,0,0,0)
        [HideInInspector] _PrismIrisMoveRight("Right Iris Movement", Vector) = (0,0,0,0)
        [NoScaleOffset] _High0Tex("Iris Highlight 0 (UV1)", 2D) = "black" {}
        [NoScaleOffset] _High1Tex("Iris Highlight 1 (UV1)", 2D) = "black" {}
        [NoScaleOffset] _High2Tex("Iris Highlight 2 (UV2)", 2D) = "black" {}
        _PrismIrisHighStrength("Iris Highlight Strength (0/1/2)", Vector) = (1,1,0,0)
        _PrismIrisHighLimit("Iris Highlight Threshold", Range(0,1)) = 0.5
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
            #pragma shader_feature_local_fragment _ _PRISM_IMPORTED_LIGHTING
            #pragma shader_feature_local _ _PRISM_IRIS_HIGHLIGHTS
            #pragma target 4.5 _PRISM_IMPORTED_LIGHTING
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
                #if defined(_PRISM_IRIS_HIGHLIGHTS)
                    float2 irisHighlightUV : TEXCOORD1;
                    float2 irisEffectUV : TEXCOORD2;
                #endif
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
                #if defined(_PRISM_IRIS_HIGHLIGHTS)
                    float4 irisHighlightUVs : TEXCOORD5;
                #endif
                float4 color : COLOR;
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_BumpMap);
            SAMPLER(sampler_BumpMap);
            TEXTURE2D(_NormalTex);
            SAMPLER(sampler_NormalTex);
            TEXTURE2D(_MaskTex);
            SAMPLER(sampler_MaskTex);
            TEXTURE2D(_BlendTex);
            SAMPLER(sampler_BlendTex);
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
            #if defined(_PRISM_IRIS_HIGHLIGHTS)
                TEXTURE2D(_High0Tex);
                SAMPLER(sampler_High0Tex);
                TEXTURE2D(_High1Tex);
                SAMPLER(sampler_High1Tex);
                TEXTURE2D(_High2Tex);
                SAMPLER(sampler_High2Tex);
            #endif

            #if defined(_PRISM_IMPORTED_LIGHTING)
                #include "PrismCharacterLight.hlsl"
                float _GlobalMonochrome;
            #endif

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _BaseColor;
                float _AlphaCutoff;
                float _UseAlphaClip;
                float _PrismSplitIrisAtlas;
                float4 _PrismIrisMoveLeft;
                float4 _PrismIrisMoveRight;
                float4 _PrismIrisHighStrength;
                float _PrismIrisHighLimit;
                float _BumpScale;
                float _MaskBlend;
                float4 _ShadowColor;
                float4 _DarkColor;
                float4 _BrightColor;
                float4 _AmbientColor;
                float4 _PersonalLight;
                float _CharacterIndex;
                float _LightInfluence;
                float _NprStrength;
                float _AmbientFloor;
                float _ShadowStrength;
                float _ShadowThreshold;
                float _ShadowSmooth;
                float _ShadeOn;
                float _ShadeEffect;
                float _GameColorStrength;
                float _GameShadowLift;
                float _GameSaturation;
                float _GameUseMaterialColorBase;
                float4 _EmissionColor;
                float4 _SpecularColor;
                float _Roughness;
                float _Metallic;
                float _SpecularPower;
                float _SpecularIntensity;
                float4 _RimColor;
                float _RimPower;
                float _RimIntensity;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                float3 positionOS = input.positionOS.xyz;
                if (_PrismSplitIrisAtlas > 0.5)
                    positionOS += input.uv.y >= 0.5 ? _PrismIrisMoveLeft.xyz : _PrismIrisMoveRight.xyz;
                VertexPositionInputs posInputs = GetVertexPositionInputs(positionOS);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS, input.tangentOS);
                output.positionCS = posInputs.positionCS;
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.positionWS = posInputs.positionWS;
                output.normalWS = normalInputs.normalWS;
                output.tangentWS = normalInputs.tangentWS;
                output.bitangentWS = normalInputs.bitangentWS;
                output.color = input.color;
                #if defined(_PRISM_IRIS_HIGHLIGHTS)
                    output.irisHighlightUVs = float4(input.irisHighlightUV, input.irisEffectUV);
                #endif
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 normalSample = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv);
                half4 gameNormalSample = SAMPLE_TEXTURE2D(_NormalTex, sampler_NormalTex, input.uv);
                normalSample = lerp(normalSample, gameNormalSample, saturate(_MaskBlend));
                float3 normalTS = UnpackNormal(normalSample);
                normalTS.xy *= _BumpScale;
                float3x3 tbn = float3x3(normalize(input.tangentWS), normalize(input.bitangentWS), normalize(input.normalWS));
                float3 normalWS = normalize(mul(normalTS, tbn));

                half4 texColor = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
                #if defined(_PRISM_IRIS_HIGHLIGHTS)
                    // UmaViewer's ToonEye composite at the authored, neutral UV offsets.
                    // Use R as the mask and keep the iris cutout from the diffuse alpha.
                    float3 maskSamples = float3(
                        SAMPLE_TEXTURE2D(_High0Tex, sampler_High0Tex, input.irisHighlightUVs.xy).r,
                        SAMPLE_TEXTURE2D(_High1Tex, sampler_High1Tex, input.irisHighlightUVs.xy).r,
                        SAMPLE_TEXTURE2D(_High2Tex, sampler_High2Tex, input.irisHighlightUVs.zw).r);
                    float3 strength = maskSamples * _PrismIrisHighStrength.xyz;
                    float3 highlights = max(0.0, sign(strength - _PrismIrisHighLimit));
                    texColor.rgb = saturate(texColor.rgb + dot(highlights, 1.0.xxx));
                #endif
                half3 materialBase = lerp(_DarkColor.rgb, max(_DarkColor.rgb, _BrightColor.rgb), 0.25);
                half4 baseColor = half4(lerp(texColor.rgb, materialBase, saturate(_GameUseMaterialColorBase)), texColor.a) * _BaseColor * input.color;
                if (_UseAlphaClip > 0.5)
                    clip(baseColor.a - _AlphaCutoff);
                half mask = SAMPLE_TEXTURE2D(_MaskTex, sampler_MaskTex, input.uv).r;
                half3 blendTex = SAMPLE_TEXTURE2D(_BlendTex, sampler_BlendTex, input.uv).rgb;

                Light mainLight = GetMainLight();
                float3 lightDirWS = SafeNormalize(mainLight.direction);
                half3 lightColor = mainLight.color;
                #if defined(_PRISM_IMPORTED_LIGHTING)
                    // Use the same character slot and camera light as the native eyes.
                    lightColor = PrismCharacterLightColor((uint)_CharacterIndex);
                #else
                    // The generic toon preview also runs without a bound Prism camera.
                    if (max(lightColor.r, max(lightColor.g, lightColor.b)) < 0.05)
                    {
                        lightDirWS = normalize(float3(0.28, 0.82, 0.38));
                        lightColor = half3(1.0, 1.0, 1.0);
                    }
                #endif
                float NdotL = dot(normalWS, lightDirWS);
                // URP main shadow often dead in endCamera overlay; char self-shadow is PATH3 map.
                float shadowAtten = mainLight.shadowAttenuation;
                if (shadowAtten < 0.05)
                    shadowAtten = 1.0;
                float charSelfShadow = PrismSampleCharSelfShadow(input.positionWS, normalWS);
                shadowAtten *= charSelfShadow;

                float lighting = NdotL * shadowAtten;
                float rampUV = saturate(lighting * 0.5 + 0.5);
                // The game's character materials use texture-space shade/blend maps
                // (for example *_bs_b), not a simple horizontal toon ramp. Sampling
                // this by rampUV makes costume detail drift and gives a preview-like
                // material. Use the mesh UV so migrated game shade textures line up
                // with the original assets.
                half3 shadeColor = SAMPLE_TEXTURE2D(_ShadeTex, sampler_ShadeTex, input.uv).rgb;
                float softToon = smoothstep(_ShadowThreshold - _ShadowSmooth, _ShadowThreshold + _ShadowSmooth, lighting);
                float hardToon = lighting >= _ShadowThreshold ? 1.0 : 0.0;
                float toon = lerp(softToon, hardToon, saturate(_NprStrength));
                half3 darkColor = lerp(_ShadowColor.rgb, _DarkColor.rgb, saturate(_ShadeEffect));
                half3 brightColor = lerp(1.0, _BrightColor.rgb * 1.35, saturate(_ShadeEffect));
                darkColor = lerp(darkColor, darkColor * blendTex, saturate(_MaskBlend) * (1.0 - mask) * 0.45);
                half3 shadowedBase = baseColor.rgb * lerp(1.0, darkColor, _ShadowStrength * saturate(_ShadeOn));

                half3 litColor = lerp(shadowedBase, baseColor.rgb * brightColor, toon);
                litColor = lerp(litColor, litColor * shadeColor, 0.55 * saturate(_ShadeOn));
                half3 ambient = lerp(_AmbientColor.rgb, _PersonalLight.rgb * 2.0, _PersonalLight.a);
                litColor = lerp(baseColor.rgb, litColor * lightColor, saturate(_LightInfluence));
                litColor = max(litColor, baseColor.rgb * ambient * _AmbientFloor * _GameShadowLift);

                half luma = dot(litColor, half3(0.299, 0.587, 0.114));
                litColor = lerp(luma.xxx, litColor, _GameSaturation);
                litColor = lerp(baseColor.rgb, litColor, _GameColorStrength);

                float3 viewDirWS = normalize(GetWorldSpaceNormalizeViewDir(input.positionWS));
                float3 halfDir = normalize(lightDirWS + viewDirWS);
                float specAngle = max(dot(normalWS, halfDir), 0.0);
                float specPower = lerp(192.0, 16.0, saturate(_Roughness));
                float specular = pow(specAngle, max(1.0, specPower));
                half3 specTexColor = SAMPLE_TEXTURE2D(_SpecularMap, sampler_SpecularMap, input.uv).rgb;
                half specMask = max(specTexColor.r, max(specTexColor.g, specTexColor.b));
                litColor += _SpecularColor.rgb * (specular * specMask * _SpecularIntensity * lerp(1.0, 1.5, saturate(_Metallic)) * lerp(0.65, 1.25, mask));

                float rim = 1.0 - saturate(dot(viewDirWS, normalWS));
                half rimMask = SAMPLE_TEXTURE2D(_RimEffectTex, sampler_RimEffectTex, input.uv).r;
                half3 rimCol = SAMPLE_TEXTURE2D(_RimTex, sampler_RimTex, float2(rim, 0.5)).rgb;
                rimCol = max(rimCol, _RimColor.rgb * 0.35);
                rim = pow(rim, _RimPower) * _RimIntensity * max(rimMask, 0.15);
                litColor += rimCol * rim;

                // CharacterOutline costumes such as 2220/18ANIM intentionally have
                // no diffuse _MainTex. In the game these are not rendered as a flat
                // preview color: RMask/SPMap/rim carry most of the visible material
                // response. Give that path its own stronger bridge so it reads as
                // the original shader instead of a plain teal lambert material.
                if (_GameUseMaterialColorBase > 0.5)
                {
                    // No-main CharacterOutline materials (2220/18ANIM coat etc.)
                    // are authored around material colors plus RMask/SPMap. The
                    // previous bridge still let the generic preview lighting dominate,
                    // which made these costumes look like flat viewer materials. Here
                    // the game material color is the base and the masks drive the
                    // visible high/low tone separation.
                    half maskDetail = saturate(max(rimMask, specMask));
                    half3 baseDark = saturate(_DarkColor.rgb * 0.72);
                    half3 baseMid = saturate(_DarkColor.rgb * 1.10 + 0.018);
                    half3 baseHigh = saturate(max(_BrightColor.rgb * 0.70, _DarkColor.rgb * 1.95));
                    half toonHard = lighting >= (_ShadowThreshold - 0.04) ? 1.0 : 0.0;
                    half3 gameToon = lerp(baseDark, baseMid, toonHard);
                    gameToon = lerp(gameToon, baseHigh, saturate(maskDetail * 0.72));

                    half edgeRim = pow(saturate(1.0 - dot(viewDirWS, normalWS)), max(1.2, _RimPower * 0.75));
                    half3 maskedRim = rimCol * rimMask * edgeRim * (_RimIntensity * 0.75);
                    half3 maskedSpec = specTexColor * _SpecularColor.rgb * saturate(specMask * (0.32 + specular * 1.45)) * _SpecularIntensity;
                    litColor = saturate(gameToon + maskedRim + maskedSpec);
                }

                half3 emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, input.uv).rgb * _EmissionColor.rgb;
                litColor += emission;

                #if defined(_PRISM_IMPORTED_LIGHTING)
                    litColor = lerp(litColor, dot(litColor, half3(0.299, 0.587, 0.114)), _GlobalMonochrome);
                #endif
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
            ZWrite [_OutlineZWrite]
            ZTest LEqual
            ColorMask RGB
            HLSLPROGRAM
            #pragma vertex OutlineVertex
            #pragma fragment OutlineFragment
            #include "PrismMeshOutline.hlsl"
            ENDHLSL
        }
    }
    FallBack "Hidden/Universal Render Pipeline/FallbackError"
}
