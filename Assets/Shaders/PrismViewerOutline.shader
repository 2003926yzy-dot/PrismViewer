// Force-draw outline shell for endCamera overlay (Original path).
// Shell-then-body: expanded solid FIRST, then body covers interior → rim remains.
// Expand is primarily CPU radial (center); shader width is fallback for non-readable meshes.
// No stencil/depth required (CameraTarget often has neither usable).
Shader "Prism/ViewerOutline"
{
    Properties
    {
        _OutlineColor ("Outline Color", Color) = (1, 0, 1, 1)
        _Color ("Color", Color) = (1, 0, 1, 1)
        _OutlineWidth ("Outline Width", Float) = 0.02
        _OutlineTex ("Outline Tex", 2D) = "white" {}
    }
    SubShader
    {
        Tags
        {
            "RenderType"="Opaque"
            "Queue"="Geometry+50"
            "RenderPipeline"="UniversalPipeline"
            "IgnoreProjector"="True"
        }
        LOD 100

        Pass
        {
            Name "Outline"
            Tags { "LightMode"="SRPDefaultUnlit" }
            // Solid expanded silhouette; body after paints over interior.
            // Cull Off: shell fill must not depend on winding after bake.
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
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _OutlineColor;
                float4 _Color;
                float _OutlineWidth;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                // Fallback expand along normal when CPU radial shell not used (width > 0).
                float3 pos = input.positionOS.xyz;
                float w = _OutlineWidth;
                if (abs(w) > 1e-6)
                {
                    float3 n = input.normalOS;
                    float nLen = length(n);
                    n = nLen > 1e-5 ? n / nLen : float3(0, 0, 1);
                    pos += n * w;
                }
                output.positionCS = TransformObjectToHClip(pos);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half3 c = _OutlineColor.rgb;
                if (dot(c, c) < 1e-6)
                    c = _Color.rgb;
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
    FallBack Off
}