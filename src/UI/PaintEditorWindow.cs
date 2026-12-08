using UnityEngine;
using VesselPainter.Paint;

namespace VesselPainter.UI
{
    // The paint editor window (IMGUI, same style as the colour window). It is open while paint mode is on; the spray
    // can button in the toolbar and the window's close button turn both on and off.
    //
    //   Tool         brush, line, eraser, clear part; area selection and area fill are placeholders for later
    //   Mirror       placeholder for later
    //   Layers       the four paint layers: select one, change its colour
    //   Brush        size and strength
    //   Undo         the last strokes, lines and clears (also Ctrl+Z)
    //   Craft        clear the paint of the whole craft (asks for a second click)
    public class PaintEditorWindow
    {
        private const int WindowId = 0x5651;
        private const float Width = 270f;
        private const float ConfirmSeconds = 3f;

        private static readonly string[] LayerNames = { "Layer 1", "Layer 2", "Layer 3", "Layer 4" };

        private readonly PaintTool tool;
        private Rect windowRect = new Rect(Screen.width - Width - 60f, 120f, Width, 10f);
        private float clearCraftArmedUntil = -1f;

        public PaintEditorWindow(PaintTool tool)
        {
            this.tool = tool;
        }

        // GUI coordinates (origin top-left). Clicks on the window do not paint.
        public bool Contains(Vector2 guiPoint)
        {
            return windowRect.Contains(guiPoint);
        }

        public void OnGUI()
        {
            windowRect = GUILayout.Window(WindowId, windowRect, DrawWindow, "Vessel Painter", GUILayout.Width(Width));
        }

        private void DrawWindow(int id)
        {
            if (GUI.Button(new Rect(windowRect.width - 22f, 2f, 18f, 16f), "x"))
            {
                tool.SetPaintMode(false);
                return;
            }

            DrawTools();
            GUILayout.Space(6f);
            DrawLayers();
            GUILayout.Space(6f);
            DrawBrush();
            GUILayout.Space(6f);
            DrawActions();
            GUILayout.Space(4f);
            GUILayout.Label(Hint(), GUI.skin.box, GUILayout.ExpandWidth(true));

            GUI.DragWindow(new Rect(0f, 0f, windowRect.width - 26f, 20f));
        }

        private void DrawTools()
        {
            GUILayout.Label("Tool");
            GUILayout.BeginHorizontal();
            ToolButton(PaintTool.Tool.Brush, "Brush");
            ToolButton(PaintTool.Tool.Line, "Line");
            ToolButton(PaintTool.Tool.Eraser, "Eraser");
            ToolButton(PaintTool.Tool.ClearPart, "Clear part");
            GUILayout.EndHorizontal();

            // Not working yet: shown so the layout is complete, disabled until the functions exist.
            bool enabled = GUI.enabled;
            GUI.enabled = false;
            GUILayout.BeginHorizontal();
            GUILayout.Toggle(false, new GUIContent("Select area", "Coming later"), GUI.skin.button);
            GUILayout.Toggle(false, new GUIContent("Area fill", "Coming later"), GUI.skin.button);
            GUILayout.EndHorizontal();
            GUILayout.Toggle(false, new GUIContent(" Mirror mode", "Coming later"));
            GUI.enabled = enabled;
        }

        private void ToolButton(PaintTool.Tool which, string label)
        {
            bool selected = tool.CurrentTool == which;
            if (GUILayout.Toggle(selected, label, GUI.skin.button) && !selected)
            {
                tool.CurrentTool = which;
            }
        }

        private void DrawLayers()
        {
            GUILayout.Label("Layers (1 to 4)");
            for (int i = 0; i < LayerNames.Length; i++)
            {
                GUILayout.BeginHorizontal();
                bool selected = tool.Layer == i && tool.CurrentTool != PaintTool.Tool.Eraser;
                if (GUILayout.Toggle(selected, "", GUILayout.Width(18f)) && !selected)
                {
                    tool.Layer = i;
                    if (tool.CurrentTool == PaintTool.Tool.Eraser || tool.CurrentTool == PaintTool.Tool.ClearPart)
                    {
                        tool.CurrentTool = PaintTool.Tool.Brush;
                    }
                }

                Rect swatch = GUILayoutUtility.GetRect(36f, 18f, GUILayout.Width(36f));
                DrawSwatch(swatch, tool.LayerColor(i));
                GUILayout.Label(LayerNames[i]);
                if (GUILayout.Button("Colour", GUILayout.Width(64f)))
                {
                    tool.Layer = i;
                    tool.EditLayerColor(i);
                }
                GUILayout.EndHorizontal();
            }
        }

        private void DrawBrush()
        {
            GUILayout.Label("Brush");

            // Size on a logarithmic slider, so small brushes get as much of the slider as large ones.
            GUILayout.BeginHorizontal();
            GUILayout.Label("Size", GUILayout.Width(60f));
            float logMin = Mathf.Log10(PaintTool.MinRadius);
            float logMax = Mathf.Log10(PaintTool.MaxRadius);
            float logSize = GUILayout.HorizontalSlider(Mathf.Log10(tool.Radius), logMin, logMax);
            tool.Radius = Mathf.Pow(10f, logSize);
            GUILayout.Label(FormatSize(tool.Radius * 2f), GUILayout.Width(52f));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("Strength", GUILayout.Width(60f));
            tool.Strength = GUILayout.HorizontalSlider(tool.Strength, PaintTool.MinStrength, 1f);
            GUILayout.Label(Mathf.RoundToInt(tool.Strength * 100f) + " %", GUILayout.Width(52f));
            GUILayout.EndHorizontal();
        }

        private void DrawActions()
        {
            bool enabled = GUI.enabled;

            GUILayout.BeginHorizontal();
            GUI.enabled = enabled && tool.UndoCount > 0;
            if (GUILayout.Button("Undo (" + tool.UndoCount + ")"))
            {
                tool.Undo();
            }

            GUI.enabled = enabled;
            bool armed = Time.realtimeSinceStartup < clearCraftArmedUntil;
            if (GUILayout.Button(armed ? "Click to confirm" : "Clear craft"))
            {
                if (armed)
                {
                    clearCraftArmedUntil = -1f;
                    tool.ClearCraft();
                }
                else
                {
                    clearCraftArmedUntil = Time.realtimeSinceStartup + ConfirmSeconds;
                }
            }
            GUILayout.EndHorizontal();
            GUI.enabled = enabled;
        }

        private string Hint()
        {
            if (!string.IsNullOrEmpty(GUI.tooltip))
            {
                return GUI.tooltip;
            }

            switch (tool.CurrentTool)
            {
                case PaintTool.Tool.Line:
                    return "Click the start, then the end of the line. Escape cancels.";
                case PaintTool.Tool.Eraser:
                    return "Drag over the paint to remove it.";
                case PaintTool.Tool.ClearPart:
                    return "Click a part to remove all its paint.";
                default:
                    return "Drag to paint. Shift+click draws a line.";
            }
        }

        private static string FormatSize(float metres)
        {
            return metres < 1f ? Mathf.RoundToInt(metres * 100f) + " cm" : metres.ToString("0.00") + " m";
        }

        private static void DrawSwatch(Rect rect, Color color)
        {
            float max = Mathf.Max(1f, Mathf.Max(color.r, Mathf.Max(color.g, color.b)));
            Color previous = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = new Color(color.r / max, color.g / max, color.b / max, 1f);
            GUI.DrawTexture(new Rect(rect.x + 1f, rect.y + 1f, rect.width - 2f, rect.height - 2f), Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}
