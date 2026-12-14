Shader "Prism/EyeBall"
{
    Properties
    {
        _HighLightTex("HighLight on Iris", 2D) = "black" {}
        _BaseTex("Base White Sclera", 2D) = "white" {}
        _IrisTex("Iris of Eye", 2D) = "clear" {}
        [MainColor] _Color("Color", Color) = (1,1,1,1)
        _ZBias("Z Bias", Float) = 0.05
        _RaiseBaseLightInfluence("Raise Base Light Influence", Range(0,1)) = 0.08
        _HighlightLightInfluence("Highlight Light Influence", Range(0,1)) = 0.4
        _UseSpriteAnimation("Use Sprite Animation", Float) = 0
        _Columns("Columns", Float) = 1
        _Rows("Rows", Float) = 1
        _Speed("Speed", Float) = 10
        _UseParallaxMap("Use Parallax Map", Float) = 0
        _ParallaxMap("ParallaxMap", 2D) = "gray" {}
        _ParallaxHeightScale("ParallaxScale", Range(0,1)) = 0.12
        _NumLayers("Number of Layers", Range(1,32)) = 8
        _ParallaxScaleLeft("Parallax Scale Left", Float) = 1
        _ParallaxScaleRight("Parallax Scale Right", Float) = 1
        _ParallaxScaleUp("Parallax Scale Up", Float) = -0.5
        _ParallaxScaleDown("Parallax Scale Down", Float) = 1
        _EmissionColor("Emission Color", Color) = (0,0,0,1)
        _EmissionMap("Emission Map", 2D) = "black" {}
        _GlowInDarkness("Glow In Darkness", Float) = 0
        _BlendSrcFactor("Blend Src", Float) = 5
        _BlendDstFactor("Blend Dst", Float) = 10
        _ZWrite("ZWrite", Float) = 1
        _ZTest("ZTest", Float) = 4
        _Cull("Cull", Float) = 2
        _StencilRef("Stencil Ref", Float) = 16
        [HideInInspector] _StencilComp("Stencil Compare", Float) = 8
        // Runtime Frida capture (imasscprism EyeController): always [x,0,x,0]
        // while tracking — y/w stay 0, x==z, |x|≈0.04..0.05 from paramX.
        // That is gaze offset packing, not (offset.xy, scale.zw).
        // Material default / viewer rest: (0,0,0,0). OutUvConst≈10 hides iris.
        [HideInInspector] _IrisUV("Iris UV", Vector) = (0,0,0,0)
        [HideInInspector] _Flip("Flip", Float) = 0
        [HideInInspector] _CharacterIndex("Character Index", Float) = 0
        [HideInInspector] _EyeDebugMode("Eye Debug Mode", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry+11"
        }
        LOD 100
        Cull [_Cull]
        ZWrite [_ZWrite]
        ZTest [_ZTest]

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_BaseTex);
        SAMPLER(sampler_BaseTex);
        TEXTURE2D(_IrisTex);
        SAMPLER(sampler_IrisTex);
        TEXTURE2D(_HighLightTex);
        SAMPLER(sampler_HighLightTex);
        TEXTURE2D(_ParallaxMap);
        SAMPLER(sampler_ParallaxMap);
        TEXTURE2D(_EmissionMap);
        SAMPLER(sampler_EmissionMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseTex_ST;
            float4 _IrisTex_ST;
            float4 _HighLightTex_ST;
            float4 _ParallaxMap_ST;
            float4 _EmissionMap_ST;
            float4 _Color;
            float4 _IrisUV;
            float _ZBias;
            float _RaiseBaseLightInfluence;
            float _HighlightLightInfluence;
            float _UseSpriteAnimation;
            float _Columns;
            float _Rows;
            float _Speed;
            float _UseParallaxMap;
            float _ParallaxHeightScale;
            float _NumLayers;
            float _ParallaxScaleLeft;
            float _ParallaxScaleRight;
            float _ParallaxScaleUp;
            float _ParallaxScaleDown;
            float4 _EmissionColor;
            float _GlowInDarkness;
            float _StencilRef;
            float _Flip;
            float _CharacterIndex;
            float _EyeDebugMode;
        CBUFFER_END

        float2 ApplyIrisUv(float2 uv)
        {
            // Original DXBC: add uv.xyxy, IrisUV; then mad xy, IrisTex_ST.
            // zw offsets the highlight independently; it is not a scale.
            return (uv + _IrisUV.xy) * _IrisTex_ST.xy + _IrisTex_ST.zw;
        }

        void EyeSurfaceUvs(float2 uv, out float2 baseUv, out float2 irisUv, out float2 highUv)
        {
            // Original VS flips the shared UV before any texture offsets.
            float2 eyeUv = uv;
            eyeUv.x = lerp(eyeUv.x, 1.0 - eyeUv.x, _Flip);
            baseUv = eyeUv;
            irisUv = ApplyIrisUv(eyeUv);
            highUv = eyeUv + _IrisUV.zw;

            // Original EyeBall sprite variant (DXBC 0ecf8b...): wrap the
            // iris UV inside one cell, then select frames left-to-right,
            // top-to-bottom using floor(_Time.y * _Speed).
            if (_UseSpriteAnimation > 0.5)
            {
                float columns = max(1.0, floor(_Columns));
                float rows = max(1.0, floor(_Rows));
                float frame = fmod(floor(_Time.y * _Speed), columns * rows);
                float2 cell = float2(fmod(frame, columns), rows - 1.0 - floor(frame / columns));
                irisUv = (frac(irisUv) + cell) / float2(columns, rows);
            }
        }
        ENDHLSL

        Pass
        {
            Name "ForwardUnlit"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_BlendSrcFactor] [_BlendDstFactor]
            Stencil { Ref [_StencilRef] Comp [_StencilComp] Pass Keep }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 color : COLOR;
            };

            // Game frame1158 eye draw EID3727: these are per-character inputs,
            // shared with the recovered native shader path, not a main-light N.L approximation.
            StructuredBuffer<float4> _PersonalLightBuffer;
            StructuredBuffer<float> _HighlightShakingBuffer;
            StructuredBuffer<float3> _EyeParameterBuffer;
            StructuredBuffer<float> _DitherStrengthBuffer;
            float4 _SaturateLightColorAmbientSky;
            float _CameraClipBias;
            float _GlobalMonochrome;

            // Frame 1158 EID3727 uses x-major order and clips before sampling.
            static const float EyeDitherThresholds[16] = {
                 1.0/17.0,  9.0/17.0,  3.0/17.0, 11.0/17.0,
                13.0/17.0,  5.0/17.0, 15.0/17.0,  7.0/17.0,
                 4.0/17.0, 12.0/17.0,  2.0/17.0, 10.0/17.0,
                16.0/17.0,  8.0/17.0, 14.0/17.0,  6.0/17.0
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normalInputs = GetVertexNormalInputs(input.normalOS);
                output.positionCS = posInputs.positionCS;
                // EID3727 VS ops 9–11; the per-camera global already includes the Z convention.
                output.positionCS.z -= _CameraClipBias * _ZBias / output.positionCS.w;
                output.uv = input.uv;
                output.normalWS = normalInputs.normalWS;
                output.color = input.color;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                uint characterIndex = min((uint)max(_CharacterIndex, 0.0), 27u);
                uint2 pixel = (uint2)input.positionCS.xy & 3u;
                clip(EyeDitherThresholds[pixel.x * 4u + pixel.y] - _DitherStrengthBuffer[characterIndex]);

                float2 baseUv, irisUv, highUv;
                EyeSurfaceUvs(input.uv, baseUv, irisUv, highUv);

                half4 baseCol = SAMPLE_TEXTURE2D(_BaseTex, sampler_BaseTex, baseUv);
                half4 irisCol = SAMPLE_TEXTURE2D(_IrisTex, sampler_IrisTex, irisUv);

                // Self-test-only probes. Runtime leaves _EyeDebugMode at zero.
                if (_EyeDebugMode > 2.5)
                    return half4(frac(irisUv), 0.0h, 1.0h);
                if (_EyeDebugMode > 1.5)
                    return half4(irisCol.aaa, 1.0h);
                if (_EyeDebugMode > 0.5)
                    return half4(irisCol.rgb, 1.0h);

                // Original EyeBall DXBC uses alpha compositing, not RGB-derived masks.
                // See ReverseEngineering/ShaderBytecode/Eyeball and Docs/ShaderRecovery20260914.md.
                float3 personalLight = (_PersonalLightBuffer[characterIndex].rgb - 0.5) * 2.0
                    + _SaturateLightColorAmbientSky.rgb;
                float3 eyeParams = _EyeParameterBuffer[characterIndex];
                float3 baseLight = lerp(personalLight, 1.0.xxx, eyeParams.x);
                float3 highlightLight = lerp(personalLight, eyeParams.z.xxx, eyeParams.y);

                // EID3727 applies the same scalar time-dependent offset to both
                // highlight UV components. A zero buffer value disables shaking.
                float shake = sin(frac(sin(_Time.w * (12.9898 + 78.233002)) * 43758.546875))
                    * _HighlightShakingBuffer[characterIndex];
                half4 highCol = SAMPLE_TEXTURE2D(_HighLightTex, sampler_HighLightTex, highUv + shake);
                float3 rgb = lerp(baseCol.rgb * _Color.rgb, irisCol.rgb, irisCol.a) * baseLight;
                rgb = lerp(rgb, highCol.rgb * highlightLight, highCol.a);

                half4 emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, irisUv);
                if (_GlowInDarkness != 0.0)
                {
                    float darkness = saturate(1.0 - dot(personalLight, float3(0.212673, 0.715152, 0.072175)));
                    darkness = darkness * darkness * (3.0 - 2.0 * darkness);
                    rgb = lerp(rgb, emission.rgb * _EmissionColor.rgb, emission.a * darkness);
                }
                else
                    rgb += emission.r * _EmissionColor.rgb;

                // Native monochrome is applied after both emission paths.
                float luma = dot(rgb, float3(0.299, 0.587, 0.114));
                return half4(lerp(rgb, luma.xxx, _GlobalMonochrome), 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ExportAlbedo"
            Tags { "LightMode" = "PrismExportAlbedo" }
            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma vertex bakeVert
            #pragma fragment bakeFrag

            struct BakeVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            BakeVaryings bakeVert(float4 positionOS : POSITION, float2 uv : TEXCOORD0)
            {
                BakeVaryings output;
                output.positionCS = TransformObjectToHClip(positionOS.xyz);
                output.uv = uv;
                return output;
            }

            half4 bakeFrag(BakeVaryings input) : SV_Target
            {
                float2 baseUv, irisUv, highUv;
                EyeSurfaceUvs(input.uv, baseUv, irisUv, highUv);
                half3 sclera = SAMPLE_TEXTURE2D(_BaseTex, sampler_BaseTex, baseUv).rgb * _Color.rgb;
                half4 iris = SAMPLE_TEXTURE2D(_IrisTex, sampler_IrisTex, irisUv);
                half4 highlight = SAMPLE_TEXTURE2D(_HighLightTex, sampler_HighLightTex, highUv);
                half3 rgb = lerp(lerp(sclera, iris.rgb, iris.a), highlight.rgb, highlight.a);
                if (_GlowInDarkness == 0.0)
                    rgb += SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, irisUv).r * _EmissionColor.rgb;
                return half4(rgb, 1.0h);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
