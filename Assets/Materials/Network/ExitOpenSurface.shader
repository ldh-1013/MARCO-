// [11-29 V93 · V97] The open exit glow (ExitShutter): a flat surface colour that shows without any light — #E8E8E8 since V97
// (기획서 16.2 환경 파문 색, set on the material; V93 · V94 had the exit green #40A669 on a single quad). The open exit's outside
// (전실) wears it on every surface — "주변을 비추는 광원이 아니라 표면 색". Unlike Marco/Network/Placeholder it is not multiplied by
// the microphone light. SRPDefaultUnlit, so the 2D and the 3D renderer both draw it.
Shader "Marco/Network/ExitOpenSurface"
{
    Properties { [MainColor] _BaseColor("Color", Color) = (0.91, 0.91, 0.91, 1) }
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
