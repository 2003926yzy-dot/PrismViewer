Shader "Hidden/PrismDepthProbe" {
Properties { _Color("Color", Color)=(1,1,1,1) }
SubShader { Pass { ZWrite On ZTest LEqual Cull Off
HLSLPROGRAM
#pragma vertex vert
#pragma fragment frag
#include "UnityCG.cginc"
float4 _Color;
float4 vert(float4 v:POSITION):SV_POSITION { return UnityObjectToClipPos(v); }
float4 frag():SV_Target { return _Color; }
ENDHLSL
} } }
