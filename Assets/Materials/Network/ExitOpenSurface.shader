// [11-29 V93] The open exit's gap surface (ExitShutter): a flat surface colour that shows without any light — 연출 2.x
// "출구 문짝이 약한 초록 자체 발광 — 주변을 비추는 광원이 아니라 문짝 표면 색" (기획서 16.2 출구 오브젝트 #40A669, set on the
// material). Unlike Marco/Network/Placeholder it is not multiplied by the microphone light. SRPDefaultUnlit, so the 2D and the
// 3D renderer both draw it.
Shader "Marco/Network/ExitOpenSurface"
{
    Properties { [MainColor] _BaseColor("Color", Color) = (0.25, 0.65, 0.41, 1) }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 _BaseColor;
            float4 vert(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex); }
            fixed4 frag() : SV_Target { return float4(_BaseColor.rgb, 1); }
            ENDCG
        }
    }
}
