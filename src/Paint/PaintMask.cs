using UnityEngine;

namespace VesselPainter.Paint
{
    // CPU-side RGBA blend mask for one mesh. Each channel is the weight of one paint colour.
    // Painting lerps the pixel towards that channel's unit vector, so the four weights always
    // sum to at most 1 and the unpainted part shows through in the remainder.
    public class PaintMask
    {
        public const int Size = 512;

        public readonly Texture2D Texture;

        public PaintMask()
        {
            Texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true)
            {
                name = "VesselPainterMask",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            Texture.SetPixels(new Color[Size * Size]);
            Texture.Apply(false);
        }

        // uv: texture coordinate of the hit (0..1). channel: 0..3 (R, G, B, A).
        // radius: brush radius in UV units. strength: 0..1 applied at the brush centre.
        // Call Commit() after painting to upload the change.
        public void Paint(Vector2 uv, int channel, float radius, float strength)
        {
            if (channel < 0 || channel > 3 || strength <= 0f || radius <= 0f)
            {
                return;
            }

            int centreX = Mathf.Clamp(Mathf.RoundToInt(uv.x * Size), 0, Size - 1);
            int centreY = Mathf.Clamp(Mathf.RoundToInt(uv.y * Size), 0, Size - 1);
            int r = Mathf.Max(1, Mathf.CeilToInt(radius * Size));

            int x0 = Mathf.Max(0, centreX - r);
            int y0 = Mathf.Max(0, centreY - r);
            int x1 = Mathf.Min(Size - 1, centreX + r);
            int y1 = Mathf.Min(Size - 1, centreY + r);
            int w = x1 - x0 + 1;
            int h = y1 - y0 + 1;

            Color[] pixels = Texture.GetPixels(x0, y0, w, h);
            Color target = UnitColour(channel);

            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float dx = (x0 + x) - centreX;
                    float dy = (y0 + y) - centreY;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy) / r;
                    if (distance >= 1f)
                    {
                        continue;
                    }

                    // soft edge: full strength in the centre, fading to zero at the rim
                    float falloff = 1f - distance * distance;
                    float weight = strength * falloff;
                    int i = y * w + x;
                    pixels[i] = Color.Lerp(pixels[i], target, weight);
                }
            }

            Texture.SetPixels(x0, y0, w, h, pixels);
        }

        public void Commit()
        {
            Texture.Apply(false);
        }

        private static Color UnitColour(int channel)
        {
            switch (channel)
            {
                case 0: return new Color(1f, 0f, 0f, 0f);
                case 1: return new Color(0f, 1f, 0f, 0f);
                case 2: return new Color(0f, 0f, 1f, 0f);
                default: return new Color(0f, 0f, 0f, 1f);
            }
        }
    }
}
