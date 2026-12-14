// Minimal depth-only caster for Prism char self-shadow (PATH3 gap fill).
// MVP comes from CommandBuffer.SetViewProjectionMatrices (light ortho).
Shader "Hidden/Prism/SelfShadowCaster"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            Name "PRISMSELFSHADOWCASTER"
            ZWrite On
            ZTest LEqual
            Cull Off
            ColorMask 0

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
            };

            float4 vert(appdata v) : SV_POSITION
            {
                return UnityObjectToClipPos(v.vertex);
            }

            fixed4 frag() : SV_Target
            {
                return 0;
            }
            ENDCG
        }
    }
    Fallback Off
}