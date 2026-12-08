// Paint layer that reads its weights from a mask texture on the second UV set (UV1).
// The mask is RGBA: R, G, B and A are the weights of the four paint layers (0..1, sum at most 1).
// Colours come from _Color0.._Color3; their alpha makes the paint see-through. Used with a copied mesh that has UV1
// set up by the paint tool.
//
// The surface detail comes from the part's own material, copied by the paint tool, on the part's UVs (UV0):
//   _BumpMap   normal map, so the paint follows the part's bumps and panel lines (DXT5nm with x in alpha, or plain
//              RGB with x in red, told apart by the alpha)
//   _GlossTex  gloss: its alpha (KSP's specular shaders keep it in the alpha of _MainTex), or its brightness when
//              _GlossFromRgb is 1 (the separate _SpecMap of KSP/Bumped Specular (Mapped))
//   _SpecColor, _Shininess  specular colour and size of the highlight
// A part without these gets a flat normal and no specular (black _SpecColor).
Shader "Hidden/VesselPainter/PaintMask"
{
    Properties
    {
        _MaskTex ("Paint mask (UV1)", 2D) = "black" {}
        _Color0 ("Layer 1 colour", Color) = (0.85, 0.15, 0.15, 1)
        _Color1 ("Layer 2 colour", Color) = (0.15, 0.65, 0.25, 1)
        _Color2 ("Layer 3 colour", Color) = (0.15, 0.35, 0.85, 1)
        _Color3 ("Layer 4 colour", Color) = (0.95, 0.85, 0.15, 1)
        _BumpMap ("Normal map (from the part)", 2D) = "bump" {}
        _GlossTex ("Gloss (from the part)", 2D) = "white" {}
        _GlossFromRgb ("Gloss from RGB brightness instead of alpha", Float) = 0
        _SpecColor ("Specular colour (from the part)", Color) = (0, 0, 0, 1)
        _Shininess ("Shininess (from the part)", Range(0.01, 1)) = 0.078125
    }

    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Offset -1, -1

        CGPROGRAM
        #pragma surface surf BlinnPhong alpha:blend
        #pragma target 3.0

        sampler2D _MaskTex;
        sampler2D _BumpMap;
        sampler2D _GlossTex;
        fixed4 _Color0;
        fixed4 _Color1;
        fixed4 _Color2;
        fixed4 _Color3;
        half _Shininess;
        half _GlossFromRgb;
        // _SpecColor is declared by Unity's lighting include for BlinnPhong.

        struct Input
        {
            // uv_ names use UV0 with the texture's tiling and offset; UV1 is named uv2_ in Unity surface shaders.
            float2 uv_BumpMap;
            float2 uv_GlossTex;
            float2 uv2_MaskTex;
        };

        void surf (Input IN, inout SurfaceOutput o)
        {
            fixed4 m = tex2D(_MaskTex, IN.uv2_MaskTex);
            float w = m.r + m.g + m.b + m.a;

            // Blend the four colours by their weights. With no paint (w = 0) the albedo is irrelevant, alpha is 0.
            float3 paint = (_Color0.rgb * m.r + _Color1.rgb * m.g + _Color2.rgb * m.b + _Color3.rgb * m.a) / max(w, 1e-5);

            o.Albedo = paint;
            // Parts come with two normal map layouts, and y is in green in both:
            //   DXT5nm (KSP's DDS normal maps, _NRM textures): x in alpha. Red is not 1, so Unity 2019's UnpackNormal
            //     (x = red times alpha) tilted the normals: a light and a dark half on mirrored UVs (BACC Thumper).
            //   Plain RGB (for example PNG normal maps without _NRM, such as the rocket nose cones): x in red, alpha 1.
            // In DXT5nm, alpha is x and is practically never 1 (that would be a surface facing fully sideways), so an
            // alpha of 1 means the plain layout.
            fixed4 packed = tex2D(_BumpMap, IN.uv_BumpMap);
            fixed3 normal;
            normal.x = (packed.a < 0.99 ? packed.a : packed.r) * 2 - 1;
            normal.y = packed.g * 2 - 1;
            normal.z = sqrt(1 - saturate(dot(normal.xy, normal.xy)));
            o.Normal = normal;
            fixed4 gloss = tex2D(_GlossTex, IN.uv_GlossTex);
            o.Gloss = lerp(gloss.a, dot(gloss.rgb, fixed3(0.299, 0.587, 0.114)), _GlossFromRgb);
            o.Specular = _Shininess;
            // Each layer's colour alpha scales its share of the opacity, so a colour with alpha below 1 gives see-through paint.
            o.Alpha = saturate(_Color0.a * m.r + _Color1.a * m.g + _Color2.a * m.b + _Color3.a * m.a);
        }
        ENDCG
    }
    FallBack Off
}
