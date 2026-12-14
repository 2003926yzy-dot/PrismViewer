Shader "Prism/FullscreenTint"
{
    Properties
    {
        _Color ("Color", Color) = (1, 0, 1, 0.45)
        _MainTex ("Composite Texture", 2D) = "black" {}
        _UseMainTex ("Use Composite Texture", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Overlay" }
        ZTest Always
        ZWrite Off
        Cull Off
        // The character RT is premultiplied as its transparent materials draw
        // onto a clear target. Constant tint is premultiplied in frag below.
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _Color;
            float _UseMainTex;
            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };
            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
            };
            // Clip-space passthrough: mesh verts in NDC xy.
            v2f vert(appdata input)
            {
                v2f output;
                // CommandBuffer.Blit supplies a 0..1 quad, while the diagnostic
                // tint path supplies an already-NDC -1..1 mesh.
                float2 clipXY = _UseMainTex > 0.5
                    ? input.vertex.xy * 2.0 - 1.0
                    : input.vertex.xy;
                output.vertex = float4(clipXY, 0, 1);
                output.uv = input.uv * _MainTex_ST.xy + _MainTex_ST.zw;
                return output;
            }
            float4 frag(v2f input) : SV_Target
            {
                if (_UseMainTex > 0.5)
                {
                    float4 color = tex2D(_MainTex, input.uv);
                    color.a = saturate(color.a);
                    return color;
                }
                return float4(_Color.rgb * _Color.a, _Color.a);
            }
            ENDCG
        }

        // Both private character color and the URP intermediate are textures
        // of identical size. Use physical pixel coordinates: the stock URP
        // final blit owns the orientation change to a window backbuffer.
        Pass
        {
            Name "COMPOSITE_INTERMEDIATE"
            HLSLPROGRAM
            #pragma target 4.0
            #pragma vertex FullscreenVertex
            #pragma fragment CompositeIntermediate
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            Texture2D<float4> _PrismCharacterCompositeRT;

            float4 FullscreenVertex(uint vertexID : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(vertexID);
            }

            float4 CompositeIntermediate(float4 position : SV_POSITION) : SV_Target
            {
                float4 color = _PrismCharacterCompositeRT.Load(int3(int2(position.xy), 0));
                // Native passes can accumulate alpha > 1 in the HDR character
                // layer. Coverage must still be in [0,1]: otherwise this
                // pass's OneMinusSrcAlpha subtracts the scene behind clothing.
                // Leave premultiplied RGB (including highlights > 1) intact.
                color.a = saturate(color.a);
                return color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "COMPOSITE_INTERMEDIATE_WITH_DEPTH"
            ZTest LEqual
            ZWrite On
            HLSLPROGRAM
            #pragma target 4.0
            #pragma vertex FullscreenVertex
            #pragma fragment CompositeDepth
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
            Texture2D<float4> _PrismCharacterCompositeRT;
            Texture2D<float> _PrismCharacterCompositeDepth;

            float4 FullscreenVertex(uint vertexID : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(vertexID);
            }

            void CompositeDepth(float4 position : SV_POSITION, out float4 color : SV_Target, out float depth : SV_Depth)
            {
                int3 pixel = int3(int2(position.xy), 0);
                color = _PrismCharacterCompositeRT.Load(pixel);
                if (!any(color != 0.0)) discard;
                color.a = saturate(color.a);
                // Same GPU projection and dimensions for both targets. Keep
                // device depth (including reversed Z) so the opaque scene and
                // the following transparent effects share one depth test.
                depth = _PrismCharacterCompositeDepth.Load(pixel);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
