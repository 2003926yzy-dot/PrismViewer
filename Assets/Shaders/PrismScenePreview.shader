Shader "Prism/ScenePreview"
{
    Properties
    {
        [MainTexture] _MainTex("Texture", 2D) = "white" {}
        [MainColor] _BaseColor("Color", Color) = (0.78,0.78,0.78,1)
        [HideInInspector] _Color("Authored legacy tint", Color) = (1,1,1,1)
        [HideInInspector] _Surface("Authored surface", Float) = 0
        [HideInInspector] _Mode("Authored mode", Float) = 0
        [HideInInspector] _AlphaClip("Authored cutout", Float) = 0
        [HideInInspector] _UseAlphaClip("Authored cutout", Float) = 0
        [HideInInspector] _Cutoff("Authored cutoff", Float) = 0.5
        [HideInInspector] _SrcBlend("Authored source blend", Float) = 1
        [HideInInspector] _DstBlend("Authored destination blend", Float) = 0
        [HideInInspector] _ZWrite("Authored depth write", Float) = 1
        [HideInInspector] _Cull("Authored cull", Float) = 2
        [HideInInspector] _SceneSrcBlend("Preview source blend", Float) = 1
        [HideInInspector] _SceneDstBlend("Preview destination blend", Float) = 0
        [HideInInspector] _SceneZWrite("Preview depth write", Float) = 1
        [HideInInspector] _SceneCull("Preview cull", Float) = 2
        [HideInInspector] _SceneCutout("Preview cutout", Float) = 0
        [HideInInspector] _SceneAlphaTransform("Preview source alpha", Float) = 0
        [HideInInspector] _SceneCutoff("Preview cutoff", Float) = 0.5
        [HideInInspector] _ReflectionColor("Authored reflection tint and opacity", Color) = (1,1,1,0)
        [HideInInspector] _PrismFloorReflection("Floor reflection", 2D) = "black" {}
        [HideInInspector] _PrismFloorReflectionWeight("Floor reflection weight", Float) = 0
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
            Name "ScenePreview"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_SceneSrcBlend] [_SceneDstBlend]
            ZWrite [_SceneZWrite]
            Cull [_SceneCull]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            TEXTURE2D(_PrismFloorReflection);
            SAMPLER(sampler_PrismFloorReflection);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                float4 _BaseColor;
                float4 _ReflectionColor;
                float _PrismFloorReflectionWeight;
                float _SceneCutout, _SceneCutoff, _SceneAlphaTransform;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 tex = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
                half4 col = tex * _BaseColor;
                if (_SceneCutout > 0.5) clip(col.a - _SceneCutoff);
                if (_PrismFloorReflectionWeight > 0)
                {
                    float2 screenUV = input.positionCS.xy / GetScaledScreenParams().xy;
                    half3 reflected = SAMPLE_TEXTURE2D(_PrismFloorReflection, sampler_PrismFloorReflection, screenUV).rgb;
                    col.rgb = lerp(col.rgb, reflected * _ReflectionColor.rgb, _PrismFloorReflectionWeight);
                }
                if (_SceneAlphaTransform > 0.5) col.rgb *= col.a;
                return col;
            }
            ENDHLSL
        }
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }
        LOD 100

        Pass
        {
            Name "ScenePreviewBuiltin"
            Tags { "LightMode" = "ForwardBase" }
            Blend [_SceneSrcBlend] [_SceneDstBlend]
            Cull [_SceneCull]
            ZWrite [_SceneZWrite]
            ZTest LEqual

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            fixed4 _BaseColor;
            float _SceneCutout, _SceneCutoff, _SceneAlphaTransform;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 col = tex2D(_MainTex, i.uv) * _BaseColor;
                if (_SceneCutout > 0.5) clip(col.a - _SceneCutoff);
                if (_SceneAlphaTransform > 0.5) col.rgb *= col.a;
                return col;
            }
            ENDCG
        }
    }
    FallBack Off
}
