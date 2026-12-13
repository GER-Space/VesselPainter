using System.Collections.Generic;
using UnityEngine;
using VesselPainter.Paint;

namespace VesselPainter.UI
{
    // The paint editor window (IMGUI, same style as the colour window). It is open while paint mode is on; the spray
    // can button in the toolbar and the window's close button turn both on and off.
    //
    //   Tool         brush, line, eraser, area fill, clear part, rectangle and lasso selection (with Clear selection)
    //   Mirror mode  everything also happens on the part's symmetry counterparts
    //   Projection   screen (brush aligned with the screen) or surface (brush on the surface, projected from the camera)
    //   Layers       the four paint layers: select one, click its colour to change it (hidden for the eraser)
    //   Brush        shape (round, square, diamond, star, line, three dots) and angle, size, hardness, and the strength of the current tool (the
    //                eraser has its own)
    //   Undo         the last strokes, lines and clears (also Ctrl+Z)
    //   Clear craft  removes the paint of the whole craft (asks for a second click)
    // The button icons are 32x32 PNGs in GameData/VesselPainter/Icons.
    public class PaintEditorWindow
    {
        private const int WindowId = 0x5651;
        private const float Width = 300f;
        private const float ToolButtonSize = 38f;
        private const float ActionButtonHeight = 30f;
        private const float LayerRowHeight = 24f;
        private const float SliderRowHeight = 22f;
        private const float ShapeButtonSize = 28f;
        // Room for three lines of hint text, so the window keeps its size when the text changes.
        private const float HintHeight = 52f;
        private const float ConfirmSeconds = 3f;
        private const string IconFolder = "VesselPainter/Icons/";

        private static readonly string[] LayerNames = { "Layer 1", "Layer 2", "Layer 3", "Layer 4" };

        private readonly PaintTool tool;
        private readonly Dictionary<string, Texture2D> icons = new Dictionary<string, Texture2D>();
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
            if (GUI.Button(new Rect(windowRect.width - 26f, 4f, 20f, 18f), "x"))
            {
                tool.SetPaintMode(false);
                return;
            }

            DrawTools();
            if (tool.CurrentTool != PaintTool.Tool.Eraser)
            {
                GUILayout.Space(6f);
                DrawLayers();
            }
            GUILayout.Space(6f);
            DrawBrush();
            GUILayout.Space(6f);
            DrawActions();
            GUILayout.Space(4f);
            GUILayout.Label(Hint(), HintStyle(), GUILayout.ExpandWidth(true), GUILayout.Height(HintHeight));

            GUI.DragWindow(new Rect(0f, 0f, windowRect.width - 30f, 22f));
        }

        private void DrawTools()
        {
            GUILayout.Label("Tool: " + ToolName(tool.CurrentTool));
            GUILayout.BeginHorizontal();
            ToolButton(PaintTool.Tool.Brush, "brush", "Brush: drag to paint, Shift+click for a line");
            ToolButton(PaintTool.Tool.Line, "line", "Line: click the start, then the end");
            ToolButton(PaintTool.Tool.Eraser, "eraser", "Eraser: drag to remove paint");
            ToolButton(PaintTool.Tool.AreaFill, "areafill", "Area fill: click a surface to fill it with the selected layer");
            ToolButton(PaintTool.Tool.ClearPart, "clearpart", "Clear part: click a part to remove all its paint");
            ToolButton(PaintTool.Tool.SelectRect, "selectarea", "Rectangle selection: drag a rectangle; painting then stays inside it");
            ToolButton(PaintTool.Tool.SelectLasso, "lasso", "Lasso selection: hold the mouse and draw around an area; painting then stays inside it");
            GUILayout.EndHorizontal();

            if (tool.HasSelection)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Painting stays inside the selection.");
                if (GUILayout.Button(new GUIContent("Clear selection", "Remove the selection, so the whole craft can be painted again"),
                    GUILayout.Width(110f)))
                {
                    tool.ClearSelection();
                }
                GUILayout.EndHorizontal();
            }

            tool.MirrorMode = GUILayout.Toggle(tool.MirrorMode,
                ContentWithText("mirror", tool.MirrorMode ? " Mirror mode: on" : " Mirror mode: off",
                    "Mirror mode: symmetry counterparts get the same paint; a part without counterparts is painted symmetrically onto itself, by the editor's symmetry setting"),
                GUI.skin.button, GUILayout.Height(ActionButtonHeight));

            tool.SurfaceProjection = GUILayout.Toggle(tool.SurfaceProjection,
                new GUIContent(tool.SurfaceProjection ? "Projection: surface" : "Projection: screen",
                    tool.SurfaceProjection
                        ? "Surface: the brush lies on the surface you aim at and is projected from the camera onto neighbouring parts"
                        : "Screen: the brush is aligned with the screen; click for surface projection"),
                GUI.skin.button, GUILayout.Height(ActionButtonHeight));
        }

        private void ToolButton(PaintTool.Tool which, string icon, string tooltip)
        {
            bool selected = tool.CurrentTool == which;
            if (GUILayout.Toggle(selected, Content(icon, ToolName(which), tooltip), GUI.skin.button, ToolSize()) && !selected)
            {
                tool.CurrentTool = which;
            }
        }

        // The tool buttons share the width of the window evenly.
        private static GUILayoutOption[] ToolSize()
        {
            return new[] { GUILayout.MinWidth(ToolButtonSize - 6f), GUILayout.ExpandWidth(true), GUILayout.Height(ToolButtonSize) };
        }

        private void DrawLayers()
        {
            GUILayout.Label("Layers (1 to 4)");
            for (int i = 0; i < LayerNames.Length; i++)
            {
                GUILayout.BeginHorizontal(GUILayout.Height(LayerRowHeight));
                bool selected = tool.Layer == i;
                // KSP's toggle graphic is wider than its box, so it gets its own column and space before the colour field.
                if (GUILayout.Toggle(selected, "", GUILayout.Width(26f), GUILayout.Height(LayerRowHeight)) && !selected)
                {
                    SelectLayer(i);
                }
                GUILayout.Space(6f);

                // The colour field: a click selects the layer and opens the colour window for it.
                Rect field = GUILayoutUtility.GetRect(64f, LayerRowHeight, GUILayout.Width(64f), GUILayout.Height(LayerRowHeight));
                if (GUI.Button(field, new GUIContent("", "Click to change the colour of " + LayerNames[i])))
                {
                    SelectLayer(i);
                    tool.EditLayerColor(i);
                }
                DrawSwatch(field, tool.LayerColor(i));

                GUILayout.Space(6f);
                if (GUILayout.Button(LayerNames[i], GUI.skin.label, GUILayout.Height(LayerRowHeight)))
                {
                    SelectLayer(i);
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
        }

        private void SelectLayer(int index)
        {
            tool.Layer = index;
            if (tool.CurrentTool == PaintTool.Tool.ClearPart)
            {
                tool.CurrentTool = PaintTool.Tool.Brush;
            }
        }

        private void DrawBrush()
        {
            if (tool.CurrentTool == PaintTool.Tool.AreaFill)
            {
                // A fill has no brush; only its strength matters.
                GUILayout.Label("Fill");
                tool.Strength = SliderRow("Strength", tool.Strength, PaintTool.MinStrength, 1f, Mathf.RoundToInt(tool.Strength * 100f) + " %");
                return;
            }

            GUILayout.Label(tool.CurrentTool == PaintTool.Tool.Eraser ? "Eraser" : "Brush");

            // Shape: round, square or diamond; square and diamond can be turned.
            GUILayout.BeginHorizontal();
            GUILayout.Label("Shape", GUILayout.Width(64f), GUILayout.Height(ShapeButtonSize));
            ShapeButton(PaintOverlay.BrushShape.Round, "shape_round", "Round brush");
            ShapeButton(PaintOverlay.BrushShape.Square, "shape_square", "Square brush, square on the screen; turn it with Angle");
            ShapeButton(PaintOverlay.BrushShape.Diamond, "shape_diamond", "Diamond brush; turn it with Angle");
            ShapeButton(PaintOverlay.BrushShape.Star, "shape_star", "Five-pointed star, one point up; turn it with Angle");
            ShapeButton(PaintOverlay.BrushShape.Line, "shape_line", "Line: an upright bar, one fifth as thick as long; on a line it paints a wide stripe");
            ShapeButton(PaintOverlay.BrushShape.Dots, "shape_dots", "Three dots: the upright bar cut in five, second and fourth piece left out; on a line, three parallel stripes");
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (tool.Shape != PaintOverlay.BrushShape.Round)
            {
                // A star repeats every 72 degrees, the other shapes every 90; the slider covers half a turn for all.
                // For a line, the brush follows the line's direction and this angle is added on top.
                tool.Angle = SliderRow("Angle", tool.Angle, 0f, 179f, Mathf.RoundToInt(tool.Angle) + " °");
            }

            // Size on a logarithmic slider, so small brushes get as much of the slider as large ones.
            float logMin = Mathf.Log10(PaintTool.MinRadius);
            float logMax = Mathf.Log10(PaintTool.MaxRadius);
            float logSize = SliderRow("Size", Mathf.Log10(tool.Radius), logMin, logMax, FormatSize(tool.Radius * 2f));
            tool.Radius = Mathf.Pow(10f, logSize);

            tool.Strength = SliderRow("Strength", tool.Strength, PaintTool.MinStrength, 1f, Mathf.RoundToInt(tool.Strength * 100f) + " %");
            tool.Hardness = SliderRow("Hardness", tool.Hardness, 0f, 1f, Mathf.RoundToInt(tool.Hardness * 100f) + " %");
        }

        private void ShapeButton(PaintOverlay.BrushShape shape, string icon, string tooltip)
        {
            bool selected = tool.Shape == shape;
            if (GUILayout.Toggle(selected, Content(icon, shape.ToString(), tooltip), GUI.skin.button,
                GUILayout.Width(ShapeButtonSize), GUILayout.Height(ShapeButtonSize)) && !selected)
            {
                tool.Shape = shape;
            }
        }

        // A label, a slider centred on the label's line, and the value.
        private static float SliderRow(string label, float value, float min, float max, string valueText)
        {
            GUILayout.BeginHorizontal(GUILayout.Height(SliderRowHeight));
            GUILayout.Label(label, GUILayout.Width(64f), GUILayout.Height(SliderRowHeight));
            GUILayout.BeginVertical();
            GUILayout.Space(SliderRowHeight * 0.5f - 3f);
            value = GUILayout.HorizontalSlider(value, min, max);
            GUILayout.EndVertical();
            GUILayout.Space(6f);
            GUILayout.Label(valueText, GUILayout.Width(52f), GUILayout.Height(SliderRowHeight));
            GUILayout.EndHorizontal();
            return value;
        }

        private void DrawActions()
        {
            bool enabled = GUI.enabled;

            GUILayout.BeginHorizontal();
            GUI.enabled = enabled && tool.UndoCount > 0;
            if (GUILayout.Button(ContentWithText("undo", " Undo (" + tool.UndoCount + ")", "Undo the last step (Ctrl+Z)"),
                GUILayout.Height(ActionButtonHeight)))
            {
                tool.Undo();
            }

            GUI.enabled = enabled;
            bool armed = Time.realtimeSinceStartup < clearCraftArmedUntil;
            string label = armed ? " Confirm" : " Clear craft";
            if (GUILayout.Button(ContentWithText("clearcraft", label, "Remove all paint of the craft (click twice)"),
                GUILayout.Height(ActionButtonHeight)))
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

        // The skin's box, with word wrap, text at the top left.
        private GUIStyle hintStyle;
        private GUISkin hintSkin;

        private GUIStyle HintStyle()
        {
            if (hintStyle == null || hintSkin != GUI.skin)
            {
                hintSkin = GUI.skin;
                hintStyle = new GUIStyle(GUI.skin.box)
                {
                    wordWrap = true,
                    alignment = TextAnchor.UpperLeft
                };
            }
            return hintStyle;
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
                    return "Drag over the paint to remove it. Shift+click erases a line.";
                case PaintTool.Tool.ClearPart:
                    return "Click a part to remove all its paint.";
                case PaintTool.Tool.AreaFill:
                    return "Click a surface to fill it with the selected layer. The fill covers the connected surface of that mesh.";
                case PaintTool.Tool.SelectRect:
                    return "Drag a rectangle over the craft. Brush, line, eraser and fill then paint only inside it, from any view, until you clear it.";
                case PaintTool.Tool.SelectLasso:
                    return "Hold the mouse and draw around an area. Brush, line, eraser and fill then paint only inside it, until you clear it.";
                default:
                    return "Drag to paint. Shift+click draws a line.";
            }
        }

        private static string ToolName(PaintTool.Tool which)
        {
            switch (which)
            {
                case PaintTool.Tool.Line: return "Line";
                case PaintTool.Tool.Eraser: return "Eraser";
                case PaintTool.Tool.ClearPart: return "Clear part";
                case PaintTool.Tool.AreaFill: return "Area fill";
                case PaintTool.Tool.SelectRect: return "Rectangle selection";
                case PaintTool.Tool.SelectLasso: return "Lasso selection";
                default: return "Brush";
            }
        }

        // An icon button, or its text when the icon is missing.
        private GUIContent Content(string icon, string fallbackText, string tooltip)
        {
            Texture2D texture = Icon(icon);
            return texture != null ? new GUIContent(texture, tooltip) : new GUIContent(fallbackText, tooltip);
        }

        private GUIContent ContentWithText(string icon, string text, string tooltip)
        {
            Texture2D texture = Icon(icon);
            return texture != null ? new GUIContent(text, texture, tooltip) : new GUIContent(text.Trim(), tooltip);
        }

        private Texture2D Icon(string name)
        {
            Texture2D texture;
            if (!icons.TryGetValue(name, out texture))
            {
                texture = GameDatabase.Instance != null ? GameDatabase.Instance.GetTexture(IconFolder + name, false) : null;
                if (texture == null)
                {
                    Log.UserWarning("icon " + IconFolder + name + ".png not found");
                }
                icons[name] = texture;
            }
            return texture;
        }

        private static string FormatSize(float metres)
        {
            return metres < 1f ? Mathf.RoundToInt(metres * 100f) + " cm" : metres.ToString("0.00") + " m";
        }

        // The colour over a checkerboard, so its alpha (how see-through the paint is) shows.
        private static void DrawSwatch(Rect rect, Color color)
        {
            float max = Mathf.Max(1f, Mathf.Max(color.r, Mathf.Max(color.g, color.b)));
            Rect inner = new Rect(rect.x + 3f, rect.y + 3f, rect.width - 6f, rect.height - 6f);
            Color previous = GUI.color;
            GUI.color = Color.black;
            GUI.DrawTexture(new Rect(rect.x + 2f, rect.y + 2f, rect.width - 4f, rect.height - 4f), Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.DrawTextureWithTexCoords(inner, Checker(), new Rect(0f, 0f, inner.width / CheckerCell, inner.height / CheckerCell));
            GUI.color = new Color(color.r / max, color.g / max, color.b / max, Mathf.Clamp01(color.a));
            GUI.DrawTexture(inner, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        // Two by two grey checker cells, tiled every CheckerCell pixels.
        private const float CheckerCell = 12f;
        private static Texture2D checker;

        private static Texture2D Checker()
        {
            if (checker == null)
            {
                checker = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                {
                    name = "VesselPainterChecker",
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Repeat
                };
                Color light = new Color(0.8f, 0.8f, 0.8f, 1f);
                Color dark = new Color(0.45f, 0.45f, 0.45f, 1f);
                checker.SetPixels(new[] { light, dark, dark, light });
                checker.Apply(false);
            }
            return checker;
        }
    }
}
