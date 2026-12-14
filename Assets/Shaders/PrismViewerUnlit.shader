// Force-draw body underlay (endCamera overlay).
// v63: trust chromatic MainTex; mild Color multiply; escape only mid-gray stage
// (not crush dark hair/shadow detail into warm floor).
Shader "Prism/ViewerUnlit"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Color ("Color", Color) = (1, 1, 1, 1)
        _PersonalLight ("Personal Light", Color) = (1, 1, 1, 1)
        _DarkColor ("Shade Color", Color) = (0.72, 0.7, 0.74, 1)
        _BrightColor ("Bright Color", Color) = (1.05, 1.05, 1.05, 1)
        _ShadeAmount ("Shade Amount", Range(0, 1)) = 0.22
        _LightDir ("Light Dir (world)", Vector) = (0.25, 0.85, 0.35, 0)
        _AlbedoLift ("Albedo Lift", Range(0.5, 4)) = 1.8
        _CombineMode ("Combine Mode", Float) = 0
        _ChromaBoost ("Chroma Boost", Range(0, 2)) = 1.25
    }
    SubShader
    {
        Tags
        {
            "RenderType"="Opaque"
            "Queue"="Geometry"
            "RenderPipeline"="UniversalPipeline"
            "IgnoreProjector"="True"
        }
        LOD 100

        Pass
        {
            Name "ForceBody"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Off
            ZWrite Off
            ZTest Always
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
                float3 normalWS : TEXCOORD1;
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half4 _Color;
                half4 _PersonalLight;
                half4 _DarkColor;
                half4 _BrightColor;
                float _ShadeAmount;
                float4 _LightDir;
                float _AlbedoLift;
                float _CombineMode;
                float _ChromaBoost;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                // Same path as Prism/ViewerOutline — respects CB SetViewProjectionMatrices.
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            float Luma(float3 c)
            {
                return dot(c, float3(0.299, 0.587, 0.114));
            }

            float Sat(float3 c)
            {
                float mx = max(c.r, max(c.g, c.b));
                float mn = min(c.r, min(c.g, c.b));
                return mx > 1e-4 ? (mx - mn) / mx : 0;
            }

            float3 BoostChroma(float3 c, float amount)
            {
                float l = Luma(c);
                return saturate(lerp(l.xxx, c, amount));
            }

            float3 EscapeViewerGrayBg(float3 albedo)
            {
                float l = Luma(albedo);
                float s = Sat(albedo);
                // Stage was mid-gray (0.44) then dark blue (0.12) — only lift dead mid-gray.
                if (s < 0.08 && l > 0.30 && l < 0.55)
                {
                    float3 warm = float3(0.86, 0.72, 0.66);
                    albedo = warm * saturate(l * 1.15 + 0.25);
                }
                float dl = abs(l - 0.44);
                if (s < 0.10 && dl < 0.06)
                    albedo = float3(0.9, 0.76, 0.7);
                // Soft floor — keep dark hair/shadow readable as dark, not shell-black
                albedo = max(albedo, float3(0.08, 0.07, 0.08));
                return saturate(albedo);
            }

            half4 frag(Varyings i) : SV_Target
            {
                float3 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv).rgb;
                float3 col = max(_Color.rgb, 0.001.xxx);
                float tL = Luma(tex);
                float tS = Sat(tex);
                float cS = Sat(col);
                float mode = _CombineMode;

                float3 albedo;
                if (mode > 2.5)
                    albedo = tex;
                else if (mode > 1.5)
                    albedo = col * saturate(tL * 1.55 + 0.14);
                else if (mode > 0.5)
                    albedo = tex * col;
                else if (cS > 0.16 && tS < 0.14)
                    albedo = col * saturate(tL * 1.55 + 0.12);
                else if (cS > 0.16)
                    albedo = tex * lerp(1.0.xxx, col, 0.22);
                else
                    albedo = tex * col;

                float lift = max(_AlbedoLift, 0.5);
                float target = 0.55;
                float cur = max(Luma(albedo), 1e-4);
                float expGain = saturate((target - cur) / target);
                albedo *= lerp(1.0, lift, expGain * 0.85);
                cur = max(Luma(albedo), 1e-4);
                // Soft lift only when near-black (missing CB), leave mid/dark costume alone
                if (cur < 0.12)
                    albedo *= (0.22 / cur);

                albedo = BoostChroma(albedo, lerp(1.0, max(_ChromaBoost, 1.0), saturate(1.15 - Sat(albedo) * 2.2)));
                albedo = EscapeViewerGrayBg(albedo);

                float l = Luma(albedo);
                albedo *= rcp(1.0 + max(0.0, l - 0.82) * 2.4);
                albedo = saturate(albedo);

                float3 pl = max(_PersonalLight.rgb, 0.85.xxx);
                float amount = saturate(_ShadeAmount);
                if (amount <= 0.001)
                    return half4(saturate(albedo * pl), 1);

                float3 N = normalize(i.normalWS);
                float3 Ldir = normalize(_LightDir.xyz);
                float nl = saturate(dot(N, Ldir) * 0.5 + 0.5);
                float shadeVal = lerp(0.82, 1.1, nl);
                shadeVal = lerp(1.0, shadeVal, amount);
                float3 lit = albedo * shadeVal * pl;
                lit = max(lit, albedo * 0.72);
                lit = EscapeViewerGrayBg(lit);
                return half4(saturate(lit), 1);
            }
            ENDHLSL
        }
    }
    FallBack Off
}