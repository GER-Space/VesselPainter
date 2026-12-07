using System;
using System.Globalization;
using UnityEngine;

namespace VesselPainter.UI
{
    // Colour picker for VesselPainter, written from scratch (IMGUI, no other mod needed).
    // Follows the layout and behaviour of the picker in Kerbal Konstructs' editors: a hue/saturation wheel,
    // new and original colour swatches, RGB, HSV, alpha and intensity bars with editable values, hex entry,
    // and intensity above 1 for colours brighter than white.
    //
    // Usage: Open(startColor, callback). The callback gets every change; Cancel restores the start colour.
    public class ColorPickerWindow
    {
        private const int WindowId = 0x5650;
        private const float MaxIntensity = 8f;

        private const int WheelSize = 180;
        private const float WheelX = 10f;
        private const float WheelY = 26f;

        private const int BarTextureWidth = 256;
        private const float BarX = 34f;
        private const float BarWidth = 180f;
        private const float BarHeight = 16f;
        private const float FieldX = 222f;
        private const float FieldWidth = 60f;
        private const float FirstRowY = 200f;
        private const float RowHeight = 22f;

        private const float NewSwatchX = 200f;
        private const float NewSwatchY = 26f;
        private const float OriginalSwatchY = 72f;
        private const float SwatchWidth = 80f;
        private const float SwatchHeight = 40f;

        private enum Bar { R, G, B, H, S, V, A, I }
        private const int BarCount = 8;
        private static readonly string[] BarLabels = { "R", "G", "B", "H", "S", "V", "A", "I" };

        public bool IsOpen { get; private set; }

        private Rect windowRect = new Rect(80f, 80f, 300f, 460f);

        // HSV plus intensity and alpha. The colour is HSV -> RGB, times intensity.
        private float hue;
        private float saturation;
        private float value = 1f;
        private float alpha = 1f;
        private float intensity = 1f;

        private Color original = Color.white;
        private Action<Color> onChange;

        private Texture2D wheelTexture;
        private readonly Texture2D[] barTextures = new Texture2D[BarCount];
        private readonly string[] fieldText = new string[BarCount];
        private string hexText = "";

        // -1 nothing grabbed, 0 the wheel, 1 + bar index for a bar
        private int grab = -1;

        public Color Current
        {
            get
            {
                Color rgb = Rgb;
                return new Color(rgb.r * intensity, rgb.g * intensity, rgb.b * intensity, alpha);
            }
        }

        private Color Rgb => Color.HSVToRGB(hue, saturation, value);

        public void Open(Color start, Action<Color> changed)
        {
            original = start;
            onChange = changed;
            SetFromColor(start);
            EnsureTextures();
            Refresh(-1, true);
            IsOpen = true;
        }

        public void Close()
        {
            IsOpen = false;
            grab = -1;
        }

        // GUI coordinates (origin top-left). Used by the paint tool to ignore clicks on the window.
        public bool Contains(Vector2 guiPoint)
        {
            return IsOpen && windowRect.Contains(guiPoint);
        }

        public void OnGUI()
        {
            if (!IsOpen)
            {
                return;
            }

            windowRect = GUI.Window(WindowId, windowRect, DrawWindow, "Color");
        }

        private void DrawWindow(int id)
        {
            if (wheelTexture == null || barTextures[0] == null)
            {
                EnsureTextures();
                Refresh(-1, true);
            }

            Rect wheelRect = new Rect(WheelX, WheelY, WheelSize, WheelSize);
            Rect newRect = new Rect(NewSwatchX, NewSwatchY, SwatchWidth, SwatchHeight);
            Rect originalRect = new Rect(NewSwatchX, OriginalSwatchY, SwatchWidth, SwatchHeight);

            HandleInput(Event.current, wheelRect, originalRect);

            // wheel and marker
            GUI.DrawTexture(wheelRect, wheelTexture);
            Vector2 wheelMarker = WheelPoint(hue, saturation);
            DrawMarker(new Vector2(wheelRect.x + wheelMarker.x, wheelRect.y + wheelMarker.y));

            // swatches
            DrawSwatch(newRect, Current);
            DrawSwatch(originalRect, original);
            GUI.Label(new Rect(NewSwatchX, NewSwatchY + SwatchHeight + 2f, SwatchWidth, 18f), "New");
            GUI.Label(new Rect(NewSwatchX, OriginalSwatchY + SwatchHeight + 2f, SwatchWidth, 18f), "Original (click)");

            // bars
            for (int i = 0; i < BarCount; i++)
            {
                float y = FirstRowY + i * RowHeight;
                GUI.Label(new Rect(10f, y, 22f, 18f), BarLabels[i]);

                Rect bar = BarRect(i);
                GUI.DrawTexture(bar, barTextures[i]);
                DrawBarMarker(bar, BarPosition((Bar)i));

                string text = GUI.TextField(new Rect(FieldX, y, FieldWidth, 18f), fieldText[i]);
                if (text != fieldText[i])
                {
                    fieldText[i] = text;
                    float number;
                    if (float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                    {
                        SetBar((Bar)i, FieldToPosition((Bar)i, number), i);
                    }
                }
            }

            // hex
            float hexY = FirstRowY + BarCount * RowHeight + 6f;
            GUI.Label(new Rect(10f, hexY, 22f, 18f), "#");
            string hex = GUI.TextField(new Rect(BarX, hexY, 100f, 18f), hexText);
            if (hex != hexText)
            {
                hexText = hex;
                Color parsed;
                if (hex.Length == 6 && ColorUtility.TryParseHtmlString("#" + hex, out parsed))
                {
                    SetRgb(parsed);
                    Refresh(-1, false);
                    Notify();
                }
            }

            // buttons
            if (GUI.Button(new Rect(110f, 420f, 80f, 24f), "OK"))
            {
                Close();
            }
            if (GUI.Button(new Rect(200f, 420f, 80f, 24f), "Cancel"))
            {
                SetFromColor(original);
                Refresh(-1, true);
                Notify();
                Close();
            }

            GUI.DragWindow(new Rect(0f, 0f, 300f, 20f));
        }

        private void HandleInput(Event e, Rect wheelRect, Rect originalRect)
        {
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (wheelRect.Contains(e.mousePosition))
                {
                    grab = 0;
                }
                else if (originalRect.Contains(e.mousePosition))
                {
                    SetFromColor(original);
                    Refresh(-1, true);
                    Notify();
                    e.Use();
                    return;
                }
                else
                {
                    for (int i = 0; i < BarCount; i++)
                    {
                        if (BarRect(i).Contains(e.mousePosition))
                        {
                            grab = i + 1;
                            break;
                        }
                    }
                }
            }

            if ((e.type == EventType.MouseDown || e.type == EventType.MouseDrag) && grab >= 0)
            {
                if (grab == 0)
                {
                    ApplyWheel(e.mousePosition, wheelRect);
                }
                else
                {
                    Bar bar = (Bar)(grab - 1);
                    float position = Mathf.Clamp01((e.mousePosition.x - BarX) / BarWidth);
                    SetBar(bar, position, -1);
                }
                e.Use();
            }

            if (e.type == EventType.MouseUp)
            {
                grab = -1;
            }
        }

        private void ApplyWheel(Vector2 mouse, Rect wheelRect)
        {
            float radius = WheelSize * 0.5f;
            float dx = mouse.x - wheelRect.x - radius;
            float dy = radius - (mouse.y - wheelRect.y); // up is positive, like the texture
            hue = Mathf.Repeat(Mathf.Atan2(dy, dx) / (2f * Mathf.PI), 1f);
            saturation = Mathf.Clamp01(Mathf.Sqrt(dx * dx + dy * dy) / radius);
            Refresh(-1, false);
            Notify();
        }

        // Sets one bar to a position 0..1 and refreshes everything else. skipField keeps the text of the field being typed in.
        private void SetBar(Bar bar, float position, int skipField)
        {
            position = Mathf.Clamp01(position);
            switch (bar)
            {
                case Bar.R:
                case Bar.G:
                case Bar.B:
                {
                    Color rgb = Rgb;
                    if (bar == Bar.R) rgb.r = position;
                    else if (bar == Bar.G) rgb.g = position;
                    else rgb.b = position;
                    SetRgb(rgb);
                    break;
                }
                case Bar.H: hue = position; break;
                case Bar.S: saturation = position; break;
                case Bar.V: value = position; break;
                case Bar.A: alpha = position; break;
                case Bar.I: intensity = Mathf.Lerp(1f, MaxIntensity, position); break;
            }

            Refresh(skipField, false);
            Notify();
        }

        private void SetRgb(Color rgb)
        {
            float h, s, v;
            Color.RGBToHSV(new Color(Mathf.Clamp01(rgb.r), Mathf.Clamp01(rgb.g), Mathf.Clamp01(rgb.b)), out h, out s, out v);
            if (s > 0f)
            {
                hue = h; // keep the hue when the colour is grey, so the wheel does not jump
            }
            saturation = s;
            value = v;
        }

        // Takes a colour (possibly brighter than 1) and sets the controls to show it.
        private void SetFromColor(Color color)
        {
            intensity = Mathf.Clamp(Mathf.Max(1f, Mathf.Max(color.r, Mathf.Max(color.g, color.b))), 1f, MaxIntensity);
            SetRgb(new Color(color.r / intensity, color.g / intensity, color.b / intensity));
            alpha = Mathf.Clamp01(color.a);
        }

        private void Notify()
        {
            if (onChange != null)
            {
                onChange(Current);
            }
        }

        private float BarPosition(Bar bar)
        {
            Color rgb = Rgb;
            switch (bar)
            {
                case Bar.R: return rgb.r;
                case Bar.G: return rgb.g;
                case Bar.B: return rgb.b;
                case Bar.H: return hue;
                case Bar.S: return saturation;
                case Bar.V: return value;
                case Bar.A: return alpha;
                default: return (intensity - 1f) / (MaxIntensity - 1f);
            }
        }

        private static float FieldToPosition(Bar bar, float number)
        {
            switch (bar)
            {
                case Bar.H: return number / 360f;
                case Bar.S:
                case Bar.V: return number / 100f;
                case Bar.I: return (number - 1f) / (MaxIntensity - 1f);
                default: return number / 255f; // R, G, B, A
            }
        }

        private string FormatField(int index)
        {
            Bar bar = (Bar)index;
            Color rgb = Rgb;
            switch (bar)
            {
                case Bar.R: return Mathf.RoundToInt(rgb.r * 255f).ToString(CultureInfo.InvariantCulture);
                case Bar.G: return Mathf.RoundToInt(rgb.g * 255f).ToString(CultureInfo.InvariantCulture);
                case Bar.B: return Mathf.RoundToInt(rgb.b * 255f).ToString(CultureInfo.InvariantCulture);
                case Bar.H: return Mathf.RoundToInt(hue * 360f).ToString(CultureInfo.InvariantCulture);
                case Bar.S: return Mathf.RoundToInt(saturation * 100f).ToString(CultureInfo.InvariantCulture);
                case Bar.V: return Mathf.RoundToInt(value * 100f).ToString(CultureInfo.InvariantCulture);
                case Bar.A: return Mathf.RoundToInt(alpha * 255f).ToString(CultureInfo.InvariantCulture);
                default: return intensity.ToString("0.00", CultureInfo.InvariantCulture);
            }
        }

        private void Refresh(int skipField, bool updateHex)
        {
            UpdateWheelTexture();
            for (int i = 0; i < BarCount; i++)
            {
                UpdateBarTexture((Bar)i);
                if (i != skipField)
                {
                    fieldText[i] = FormatField(i);
                }
            }
            if (updateHex)
            {
                hexText = ColorUtility.ToHtmlStringRGB(Rgb);
            }
        }

        private void EnsureTextures()
        {
            if (wheelTexture == null)
            {
                wheelTexture = new Texture2D(WheelSize, WheelSize, TextureFormat.RGBA32, false, true)
                {
                    name = "VesselPainterColorWheel",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
            }
            for (int i = 0; i < BarCount; i++)
            {
                if (barTextures[i] == null)
                {
                    barTextures[i] = new Texture2D(BarTextureWidth, 1, TextureFormat.RGBA32, false, true)
                    {
                        name = "VesselPainterColorBar",
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear
                    };
                }
            }
        }

        private void UpdateWheelTexture()
        {
            float radius = WheelSize * 0.5f;
            Color[] pixels = new Color[WheelSize * WheelSize];
            for (int y = 0; y < WheelSize; y++)
            {
                for (int x = 0; x < WheelSize; x++)
                {
                    float dx = x + 0.5f - radius;
                    float dy = y + 0.5f - radius;
                    float distance = Mathf.Sqrt(dx * dx + dy * dy);
                    Color pixel = new Color(0f, 0f, 0f, 0f);
                    if (distance <= radius)
                    {
                        float h = Mathf.Repeat(Mathf.Atan2(dy, dx) / (2f * Mathf.PI), 1f);
                        float s = Mathf.Min(distance / radius, 1f);
                        pixel = Color.HSVToRGB(h, s, value);
                        pixel.a = 1f;
                    }
                    pixels[y * WheelSize + x] = pixel;
                }
            }
            wheelTexture.SetPixels(pixels);
            wheelTexture.Apply(false);
        }

        private void UpdateBarTexture(Bar bar)
        {
            Texture2D texture = barTextures[(int)bar];
            Color[] pixels = new Color[BarTextureWidth];
            for (int x = 0; x < BarTextureWidth; x++)
            {
                pixels[x] = BarColor(bar, x / (BarTextureWidth - 1f));
            }
            texture.SetPixels(pixels);
            texture.Apply(false);
        }

        private Color BarColor(Bar bar, float t)
        {
            Color rgb = Rgb;
            switch (bar)
            {
                case Bar.R: return new Color(t, rgb.g, rgb.b);
                case Bar.G: return new Color(rgb.r, t, rgb.b);
                case Bar.B: return new Color(rgb.r, rgb.g, t);
                case Bar.H: return Color.HSVToRGB(t, 1f, 1f);
                case Bar.S: return Color.HSVToRGB(hue, t, value);
                case Bar.V: return Color.HSVToRGB(hue, saturation, t);
                case Bar.A: return Color.Lerp(new Color(0.6f, 0.6f, 0.6f), rgb, t);
                default:
                {
                    float level = Mathf.Lerp(1f, MaxIntensity, t) / MaxIntensity;
                    return new Color(level, level, level);
                }
            }
        }

        private Vector2 WheelPoint(float h, float s)
        {
            float radius = WheelSize * 0.5f;
            float angle = h * 2f * Mathf.PI;
            float r = s * radius;
            return new Vector2(radius + Mathf.Cos(angle) * r, radius - Mathf.Sin(angle) * r);
        }

        private static Rect BarRect(int index)
        {
            return new Rect(BarX, FirstRowY + index * RowHeight + 2f, BarWidth, BarHeight);
        }

        private void DrawBarMarker(Rect bar, float position)
        {
            float x = bar.x + Mathf.Clamp01(position) * bar.width;
            GUI.DrawTexture(new Rect(x - 2f, bar.y - 2f, 4f, bar.height + 4f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(x - 1f, bar.y - 1f, 2f, bar.height + 2f), Texture2D.blackTexture);
        }

        private static void DrawMarker(Vector2 center)
        {
            GUI.DrawTexture(new Rect(center.x - 5f, center.y - 5f, 10f, 10f), Texture2D.blackTexture);
            GUI.DrawTexture(new Rect(center.x - 3f, center.y - 3f, 6f, 6f), Texture2D.whiteTexture);
        }

        private static void DrawSwatch(Rect rect, Color color)
        {
            float max = Mathf.Max(1f, Mathf.Max(color.r, Mathf.Max(color.g, color.b)));
            Color visible = new Color(color.r / max, color.g / max, color.b / max, color.a);
            Color previous = GUI.color;
            GUI.color = visible;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}
