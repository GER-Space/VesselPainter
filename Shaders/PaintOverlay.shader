// Source for the paint overlay shader. Build it into an AssetBundle in the Unity editor
// (same Unity version as KSP) and ship the bundle in GameData; it is not compiled by the C# build.
// The paint weights come from the vertex colours of the overlay mesh: R, G, B, A are the weights of the four layers.
Shader "Hidden/VesselPainter/PaintOverlay" {
    Properties {
        _Color0 ("Layer R", Color) = (1,0,0,1)
        _Color1 ("Layer G", Color) = (0,1,0,1)
        _Color2 ("Layer B", Color) = (0,0,1,1)
        _Color3 ("Layer A", Color) = (1,1,0,1)
    }
    SubShader {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Offset -1, -1

        CGPROGRAM
        #pragma surface surf Lambert alpha

        fixed4 _Color0, _Color1, _Color2, _Color3;

        struct Input {
            float4 color : COLOR;
        };

        void surf (Input IN, inout SurfaceOutput o) {
            fixed4 m = IN.color;
            float w = m.r + m.g + m.b + m.a;
            float3 paint = (_Color0.rgb * m.r + _Color1.rgb * m.g
                          + _Color2.rgb * m.b + _Color3.rgb * m.a) / max(w, 1e-5);
            o.Albedo = paint;
            o.Alpha = saturate(w);
        }
        ENDCG
    }
}
