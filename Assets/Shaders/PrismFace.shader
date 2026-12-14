Shader "Prism/Face"
{
    Properties
    {
        [MainTexture] _MainTex("Main Tex", 2D) = "white" {}
        [MainColor] _BaseColor("Base Color", Color) = (1,1,1,1)
        _Cutoff("Alpha Cutoff", Range(0,1)) = 0.05
        _UseAlphaClip("Use Alpha Clip", Float) = 0
        _Cull("Cull", Float) = 0
        _ZWrite("ZWrite", Float) = 1
        _ZTest("ZTest", Float) = 4
        _BlendSrcFactor("Blend Src", Float) = 1
        _BlendDstFactor("Blend Dst", Float) = 0
        _ShadeTex("Game Shade Tex", 2D) = "white" {}
        _RimEffectTex("Game Rim Mask", 2D) = "white" {}
        _ShadTex("Face Shaded Diffuse (_shad_c)", 2D) = "white" {}
        _BaseTex("Face Base Mask (_base)", 2D) = "white" {}
        _CtrlTex("Face Control Mask (_ctrl)", 2D) = "black" {}
        [HideInInspector] _UseUmaFaceMaps("Use Uma Face Maps", Float) = 0
        [HideInInspector] _CharacterIndex("Character Index", Float) = 0
        _UmaFaceRimStrength("Uma Face Rim Strength", Range(0,1)) = 0.03
        _ShadeOn("Shade On", Float) = 0
        _ShadeEffect("Shade Effect", Range(0,1)) = 0.25
        _DarkColor("Dark Color", Color) = (0.5,0.5,0.5,1)
        _BrightColor("Bright Color", Color) = (0.5,0.5,0.5,1)
        _AmbientColor("Ambient Color", Color) = (1,0.96,0.92,1)
        _LightInfluence("Light Influence", Range(0,1)) = 0.24
        _OutlineTex("Outline Texture", 2D) = "white" {}
        _OutlineColor("Outline Color", Color) = (0.565,0.459,0.431,1)
        _OutlineWidth("Outline Width", Float) = 0
        [HideInInspector] _PrismLipLine("Lip UV Span", Vector) = (0,0,0,0)
        [HideInInspector] _PrismLipColor("Lip Line Color", Color) = (0.32,0.19,0.18,1)
        [HideInInspector] _PrismBrowDepthBias("Brow Depth Bias", Float) = 0
        [HideInInspector] _PrismNoseLineStrength("Nose Line Strength", Range(0,1)) = 0
    }
    SubShader
    {
        Tags
        {
            "RenderType" = "TransparentCutout"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "AlphaTest"
        }
        LOD 100

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            ZTest [_ZTest]
            Blend [_BlendSrcFactor] [_BlendDstFactor]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "PrismCharacterLight.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float2 noseLine : TEXCOORD5;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 positionWS : TEXCOORD2;
                float noseLine : TEXCOORD3;
                float4 color : COLOR;
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_ShadeTex);
            SAMPLER(sampler_ShadeTex);
            TEXTURE2D(_RimEffectTex);
            SAMPLER(sampler_RimEffectTex);
            TEXTURE2D(_ShadTex);
            SAMPLER(sampler_ShadTex);
            TEXTURE2D(_BaseTex);
            SAMPLER(sampler_BaseTex);
            TEXTURE2D(_CtrlTex);
            SAMPLER(sampler_CtrlTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _ShadTex_ST;
                float4 _BaseTex_ST;
                float4 _CtrlTex_ST;
                float4 _BaseColor;
                float _Cutoff;
                float _UseAlphaClip;
                float _UseUmaFaceMaps;
                float _CharacterIndex;
                float _UmaFaceRimStrength;
                float _ShadeOn;
                float _ShadeEffect;
                float4 _DarkColor;
                float4 _BrightColor;
                float4 _AmbientColor;
                float _LightInfluence;
                float4 _PrismLipLine;
                float4 _PrismLipColor;
                float _PrismBrowDepthBias;
                float _PrismNoseLineStrength;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS);
                output.positionCS = posInputs.positionCS;
                if (_PrismBrowDepthBias > 0.0)
                {
                    // Move only the depth test toward the camera. Keep the
                    // card's silhouette, UV derivatives and lighting in place.
                    float3 biasedVS = posInputs.positionVS + float3(0, 0, _PrismBrowDepthBias);
                    if (biasedVS.z < -_ProjectionParams.y)
                    {
                        float4 biasedCS = mul(GetViewToHClipMatrix(), float4(biasedVS, 1));
                        output.positionCS.z = biasedCS.z * (output.positionCS.w / biasedCS.w);
                    }
                }
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.normalWS = normalInputs.normalWS;
                output.positionWS = posInputs.positionWS;
                output.color = input.color;
                output.noseLine = input.noseLine.x;
                return output;
            }

            half4 frag(Varyings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
            {
                half4 color = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _BaseColor * input.color;
                if (_UseAlphaClip > 0.5)
                    clip(color.a - _Cutoff);
                float3 normalWS = SafeNormalize(input.normalWS);
                Light mainLight = GetMainLight();
                float3 lightDirWS = SafeNormalize(mainLight.direction);
                half3 lightColor = mainLight.color;
                if (_UseUmaFaceMaps > 0.5)
                {
                    float2 shadUv = TRANSFORM_TEX(input.uv, _ShadTex);
                    float2 baseUv = TRANSFORM_TEX(input.uv, _BaseTex);
                    float2 ctrlUv = TRANSFORM_TEX(input.uv, _CtrlTex);
                    half3 shadedDiffuse = SAMPLE_TEXTURE2D(_ShadTex, sampler_ShadTex, shadUv).rgb *
                        _BaseColor.rgb * input.color.rgb;
                    half baseMask = SAMPLE_TEXTURE2D(_BaseTex, sampler_BaseTex, baseUv).r;
                    half ctrlMask = SAMPLE_TEXTURE2D(_CtrlTex, sampler_CtrlTex, ctrlUv).b;
                    // Evaluate the face shadow mask against the actual URP key
                    // direction so the painted face shadow turns with the scene light.
                    half halfLambert = dot(normalWS, lightDirWS) * 0.5h + 0.5h;
                    half shadeTransition = smoothstep(0.14h, 0.44h, baseMask * 2.0h * halfLambert);
                    // Like the native face, keep mesh-to-face projection in the stencil-gated fringe pass.
                    half3 faceColor = lerp(shadedDiffuse, color.rgb, shadeTransition);
                    if (_PrismLipLine.w > 0.0)
                    {
                        float2 seam = float2(clamp(input.uv.x, _PrismLipLine.x, _PrismLipLine.y), _PrismLipLine.z);
                        float distanceToSeam = length(input.uv - seam);
                        float pixel = max(fwidth(input.uv.y), 0.00001);
                        float distanceInPixels = 0.5 - distanceToSeam / pixel;
                        float halfWidthInPixels = clamp(pixel * 0.75, _PrismLipLine.w, 0.0025) / pixel;
                        half coverage = saturate(distanceInPixels + halfWidthInPixels) -
                                        saturate(distanceInPixels - halfWidthInPixels);
                        faceColor = lerp(faceColor, _PrismLipColor.rgb, coverage);
                    }

                    // Use the same camera light and performer slot as the native face.
                    half3 characterLight = PrismCharacterLightColor((uint)_CharacterIndex);
                    faceColor *= lerp(1.0h, characterLight, saturate(_LightInfluence));

                    float3 viewDirWS = normalize(_WorldSpaceCameraPos - input.positionWS);
                    half rimFacing = dot(normalWS, viewDirWS);
                    half rim = (1.0h - saturate(rimFacing * 8.0h)) * ctrlMask;
                    half rimAmount = saturate(rim * _UmaFaceRimStrength);
                    faceColor *= lerp(half3(1, 1, 1), color.rgb * 10.0h, rimAmount);
                    half noseLine = IS_FRONT_VFACE(facing, 0.0h, 1.0h) * input.noseLine;
                    color.rgb = faceColor * (1.0h - noseLine * _PrismNoseLineStrength);
                    color.a = 1.0h;
                    return color;
                }
                float faceLight = saturate(dot(normalWS, lightDirWS) * 0.5 + 0.5);
                half3 faceLightColor = lerp(_AmbientColor.rgb, lightColor, faceLight);
                color.rgb *= lerp(1.0, faceLightColor, _LightInfluence);
                half3 shade = SAMPLE_TEXTURE2D(_ShadeTex, sampler_ShadeTex, input.uv).rgb;
                half rimMask = SAMPLE_TEXTURE2D(_RimEffectTex, sampler_RimEffectTex, input.uv).r;
                half3 gameShade = lerp(_DarkColor.rgb, _BrightColor.rgb * 1.25, faceLight);
                color.rgb = lerp(color.rgb, color.rgb * gameShade * shade, saturate(_ShadeOn) * saturate(_ShadeEffect) * 0.45);
                color.rgb += rimMask * 0.015;
                color.a = 1.0;
                return color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "PrismFaceOutline" }
            Cull Front
            ZWrite Off
            ZTest LEqual
            ColorMask RGB

            HLSLPROGRAM
            #pragma vertex OutlineVertex
            #pragma fragment OutlineFragment
            #include "PrismMeshOutline.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "FringeMask"
            Tags { "LightMode" = "PrismFaceFringeMask" }
            Cull [_Cull]
            ZWrite Off
            ZTest Equal
            ColorMask 0
            Stencil
            {
                Ref 1
                WriteMask 1
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma vertex MaskVertex
            #pragma fragment MaskFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4 MaskVertex(float3 positionOS : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(positionOS);
            }

            half4 MaskFragment() : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }
}
