Shader "Prism/ScreenOutline"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _OutlineColor ("Outline Color", Color) = (1, 0, 1, 1)
        _Thickness ("Thickness (px)", Float) = 2.5
        _Threshold ("Edge Threshold", Float) = 0.04
        _Strength ("Edge Strength", Float) = 10
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Overlay" }
        ZTest Always
        ZWrite Off
        Cull Off

        Pass
        {
            Name "ScreenOutline"
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            fixed4 _OutlineColor;
            float _Thickness;
            float _Threshold;
            float _Strength;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata_img v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            float Luma(fixed3 c)
            {
                return dot(c, fixed3(0.299, 0.587, 0.114));
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 t = _MainTex_TexelSize.xy * max(_Thickness, 0.5);
                fixed4 c = tex2D(_MainTex, i.uv);

                fixed3 cx1 = tex2D(_MainTex, i.uv + float2(t.x, 0)).rgb;
                fixed3 cx0 = tex2D(_MainTex, i.uv - float2(t.x, 0)).rgb;
                fixed3 cy1 = tex2D(_MainTex, i.uv + float2(0, t.y)).rgb;
                fixed3 cy0 = tex2D(_MainTex, i.uv - float2(0, t.y)).rgb;

                float edgeLum = abs(Luma(cx1) - Luma(cx0)) + abs(Luma(cy1) - Luma(cy0));
                float3 ddx = abs(cx1 - cx0);
                float3 ddy = abs(cy1 - cy0);
                float edgeCol = max(max(ddx.r, ddx.g), ddx.b) + max(max(ddy.r, ddy.g), ddy.b);
                float edge = max(edgeLum, edgeCol);

                float m = saturate((edge - _Threshold) * _Strength);
                // Magenta rim over original pixels (preview, not game FORWARD_OUTLINE).
                return lerp(c, _OutlineColor, m);
            }
            ENDCG
        }
    }
    FallBack Off
}