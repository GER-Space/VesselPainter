// Paint layer that reads its weights from a mask texture on the second UV set (UV1).
// The mask is RGBA: R, G, B and A are the weights of the four paint layers (0..1, sum at most 1).
// Colours come from _Color0.._Color3. Used with a copied mesh that has UV1 set up by the paint tool.
Shader "Hidden/VesselPainter/PaintMask"
{
    Properties
    {
        _MaskTex ("Paint mask (UV1)", 2D) = "black" {}
        _Color0 ("Layer 1 colour", Color) = (0.85, 0.15, 0.15, 1)
        _Color1 ("Layer 2 colour", Color) = (0.15, 0.65, 0.25, 1)
        _Color2 ("Layer 3 colour", Color) = (0.15, 0.35, 0.85, 1)
        _Color3 ("Layer 4 colour", Color) = (0.95, 0.85, 0.15, 1)
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Offset -1, -1

        CGPROGRAM
        #pragma surface surf Lambert alpha

        sampler2D _MaskTex;
        fixed4 _Color0;
        fixed4 _Color1;
        fixed4 _Color2;
        fixed4 _Color3;

        struct Input
        {
            // UV1 is named uv2_ in Unity surface shaders.
            float2 uv2_MaskTex;
        };

        void surf (Input IN, inout SurfaceOutput o)
        {
            fixed4 m = tex2D(_MaskTex, IN.uv2_MaskTex);
            float w = m.r + m.g + m.b + m.a;

            // Blend the four colours by their weights. With no paint (w = 0) the albedo is irrelevant, alpha is 0.
            float3 paint = (_Color0.rgb * m.r + _Color1.rgb * m.g + _Color2.rgb * m.b + _Color3.rgb * m.a) / max(w, 1e-5);

            o.Albedo = paint;
            o.Alpha = saturate(w);
        }
        ENDCG
    }
    FallBack Off
}
