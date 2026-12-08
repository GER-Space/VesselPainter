using System.Collections.Generic;
using UnityEngine;
using VesselPainter.UI;

namespace VesselPainter.Paint
{
    // Editor paint tool:
    //   P            toggle paint mode
    //   1 2 3 4      select paint layer (R, G, B, A)
    //   C            change the colour of the selected layer
    //   [ and ]      smaller / larger brush
    //   Left mouse   paint while paint mode is on, outside the colour window and the layer bar; the stroke follows the mouse
    //   Shift+click  set the start of a line, then Shift+click again to paint the line across the parts it passes over
    //   Escape       cancel a pending line
    public class PaintTool : MonoBehaviour
    {
        // brush radius in metres on the part
        private const float MinRadius = 0.01f;
        private const float MaxRadius = 1f;
        private const float DefaultStrength = 0.35f;
        private const float LayerBarButtonSize = 40f;
        private const float LayerBarSpacing = 44f;
        private const float LayerBarTop = 170f;
        private const float LayerBarRightMargin = 20f;

        // Line mode samples the screen between the two clicks this many pixels apart.
        private const float LineSampleSpacing = 4f;
        private const int MaxLineSamples = 400;
        // Drag strokes paint a dab every DabSpacing x radius along the surface, whatever the frame rate.
        private const float DabSpacing = 0.25f;
        // Spacing of the dots in the line preview, in pixels.
        private const float LinePreviewSpacing = 6f;

        // While paint mode is on, KSP's own part picking and gizmo tools are locked, so clicks on the vessel
        // paint or start a line instead of picking up the part.
        private const string PaintLockId = "VesselPainter.paintMode";
        private const ControlTypes PaintLocks = ControlTypes.EDITOR_PAD_PICK_PLACE | ControlTypes.EDITOR_GIZMO_TOOLS;

        private readonly Color[] palette =
        {
            new Color(0.85f, 0.15f, 0.15f),
            new Color(0.15f, 0.65f, 0.25f),
            new Color(0.15f, 0.35f, 0.85f),
            new Color(0.95f, 0.85f, 0.15f)
        };

        private readonly Dictionary<MeshRenderer, PaintOverlay> overlays = new Dictionary<MeshRenderer, PaintOverlay>();
        private readonly ColorPickerWindow picker = new ColorPickerWindow();

        private bool paintMode;
        private int layer;
        private float radius = 0.05f;

        // Paint strength per application, 0..1. Drag strokes apply it every frame; a line applies it once.
        // Meant to be bound to the settings menu later.
        public float Strength { get; set; } = DefaultStrength;
        private bool warnedNotReadable;
        private bool warnedNoMesh;

        // Stroke in progress: the last point painted, so the next frame can fill the gap to the mouse.
        private bool strokeActive;
        private Vector2 strokeLastScreen;
        private bool loggedStroke;
        private int strokeSamples;
        private int strokeHits;
        private bool dabHasLast;
        private Vector3 dabLast;

        // Line mode: start point of a line waiting for its end.
        private bool lineStartSet;
        private Vector3 lineStart;

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.P))
            {
                paintMode = !paintMode;
                CancelLine();
                EndStroke();
                SetPaintLock(paintMode);
                Log.UserInfo("paint mode " + (paintMode ? "on" : "off"));
            }

            if (Input.GetKeyDown(KeyCode.Alpha1)) layer = 0;
            if (Input.GetKeyDown(KeyCode.Alpha2)) layer = 1;
            if (Input.GetKeyDown(KeyCode.Alpha3)) layer = 2;
            if (Input.GetKeyDown(KeyCode.Alpha4)) layer = 3;

            if (Input.GetKeyDown(KeyCode.C))
            {
                OpenPickerForLayer(layer);
            }

            if (Input.GetKeyDown(KeyCode.LeftBracket)) radius = Mathf.Max(MinRadius, radius * 0.8f);
            if (Input.GetKeyDown(KeyCode.RightBracket)) radius = Mathf.Min(MaxRadius, radius * 1.25f);

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                CancelLine();
            }

            if (!paintMode || IsOverUi())
            {
                EndStroke();
                return;
            }

            if (IsShiftHeld())
            {
                // Line mode: one click per end point, no dragging.
                EndStroke();
                if (Input.GetMouseButtonDown(0))
                {
                    LineClick();
                }
                return;
            }

            if (Input.GetMouseButton(0))
            {
                PaintStroke();
            }
            else
            {
                EndStroke();
            }
        }

        private void OnGUI()
        {
            picker.OnGUI();

            if (paintMode)
            {
                DrawLayerBar();

                if (lineStartSet)
                {
                    DrawLinePreview();
                }
            }
        }

        // Dots along the screen line from the start point to the mouse, in the colour of the selected layer.
        // The paint lands on the surfaces this line passes over.
        private void DrawLinePreview()
        {
            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return;
            }

            Vector3 startScreen = EditorCamera.Instance.cam.WorldToScreenPoint(lineStart);
            if (startScreen.z < 0f)
            {
                return; // the start point is behind the camera
            }

            Vector2 from = new Vector2(startScreen.x, Screen.height - startScreen.y);
            Vector2 to = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            float length = Vector2.Distance(from, to);
            int steps = Mathf.Clamp(Mathf.CeilToInt(length / LinePreviewSpacing), 1, MaxLineSamples);

            Color previous = GUI.color;
            Color colour = palette[layer];
            Texture2D white = Texture2D.whiteTexture;

            // Dark outline first, so the line stays visible on light and dark surfaces.
            GUI.color = Color.black;
            for (int i = 0; i <= steps; i++)
            {
                Vector2 p = Vector2.Lerp(from, to, (float)i / steps);
                GUI.DrawTexture(new Rect(p.x - 3f, p.y - 3f, 6f, 6f), white);
            }

            GUI.color = new Color(colour.r, colour.g, colour.b, 1f);
            for (int i = 0; i <= steps; i++)
            {
                Vector2 p = Vector2.Lerp(from, to, (float)i / steps);
                GUI.DrawTexture(new Rect(p.x - 2f, p.y - 2f, 4f, 4f), white);
            }

            // Start marker.
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(from.x - 6f, from.y - 6f, 12f, 12f), white);
            GUI.color = new Color(colour.r, colour.g, colour.b, 1f);
            GUI.DrawTexture(new Rect(from.x - 4f, from.y - 4f, 8f, 8f), white);

            GUI.color = previous;
        }

        private static bool IsShiftHeld()
        {
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        }

        private void OpenPickerForLayer(int index)
        {
            picker.Open(palette[index], delegate (Color color)
            {
                palette[index] = color;
                ApplyPalette();
            });
        }

        private void ApplyPalette()
        {
            foreach (PaintOverlay overlay in overlays.Values)
            {
                if (overlay != null)
                {
                    overlay.SetPalette(palette);
                }
            }
        }

        // Layer bar on the right, under the top toolbar, so it is clear of KSP's funds and stage panels.
        private void DrawLayerBar()
        {
            Rect frame = new Rect(LayerButtonRect(0).x - 8f, LayerBarTop - 34f, LayerBarButtonSize + 16f, LayerBarSpacing * palette.Length + 30f);
            GUI.Box(frame, "Paint (P)");

            for (int i = 0; i < palette.Length; i++)
            {
                Rect button = LayerButtonRect(i);
                Color previous = GUI.color;
                GUI.color = new Color(palette[i].r, palette[i].g, palette[i].b, 1f);
                string label = (i == layer ? "[" : "") + (i + 1) + (i == layer ? "]" : "");
                if (GUI.Button(button, label))
                {
                    layer = i;
                }
                GUI.color = previous;
            }
        }

        private static Rect LayerButtonRect(int index)
        {
            return new Rect(Screen.width - LayerBarButtonSize - LayerBarRightMargin, LayerBarTop + index * LayerBarSpacing, LayerBarButtonSize, LayerBarButtonSize);
        }

        // True when the mouse is over the colour window or the layer bar, so clicks there do not paint.
        private bool IsOverUi()
        {
            Vector2 mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            if (picker.Contains(mouse))
            {
                return true;
            }
            for (int i = 0; i < palette.Length; i++)
            {
                if (LayerButtonRect(i).Contains(mouse))
                {
                    return true;
                }
            }
            return false;
        }

        // Drag painting: each frame paints along the screen from the last mouse position to the current one.
        // The line is sampled on the surfaces, so a fast movement fills the gap over curved parts too.
        private void PaintStroke()
        {
            Vector2 mouse = Input.mousePosition;

            if (strokeActive)
            {
                PaintDrag(strokeLastScreen, mouse);
            }
            else
            {
                MeshRenderer renderer;
                Vector3 point;
                if (!TryPickAtScreen(mouse, out renderer, out point))
                {
                    return;
                }

                PaintOverlay overlay = GetOrCreateOverlay(renderer);
                if (overlay != null)
                {
                    overlay.PaintPath(new[] { point }, layer, radius, Strength * DabStrengthFactor, true);
                }
                dabHasLast = true;
                dabLast = point;

                if (!loggedStroke)
                {
                    // Compare the mouse position with where the hit point projects on screen. They should match.
                    loggedStroke = true;
                    Vector3 projected = EditorCamera.Instance.cam.WorldToScreenPoint(point);
                    Log.UserInfo("stroke: mouse " + mouse + ", hit projects to " + projected + ", renderer " + renderer.name
                        + ", lossyScale " + renderer.transform.lossyScale + ", localScale " + renderer.transform.localScale
                        + ", mesh " + renderer.GetComponent<MeshFilter>().sharedMesh.name);
                }
            }

            strokeActive = true;
            strokeLastScreen = mouse;
        }

        // Each dab applies Strength * DabStrengthFactor. Dabs are DabSpacing x radius apart, so a texel under the brush
        // gets about 2 / DabSpacing dabs, which adds up to the same colour as one full application.
        private const float DabStrengthFactor = DabSpacing / 2f;

        // Paints dabs along the surface between two screen points. Dabs are placed by distance on the part, not by
        // frame, so the stroke looks the same at any frame rate.
        private void PaintDrag(Vector2 from, Vector2 to)
        {
            float length = Vector2.Distance(from, to);
            int steps = Mathf.Clamp(Mathf.CeilToInt(length / LineSampleSpacing), 1, MaxLineSamples);
            float spacing = radius * DabSpacing;

            Part fallback = null;
            if (EditorCamera.Instance != null && EditorCamera.Instance.cam != null)
            {
                fallback = PartAtRay(EditorCamera.Instance.cam.ScreenPointToRay(from));
                if (fallback == null)
                {
                    fallback = PartAtRay(EditorCamera.Instance.cam.ScreenPointToRay(to));
                }
            }

            var dabsByRenderer = new Dictionary<MeshRenderer, List<Vector3>>();
            for (int i = 0; i <= steps; i++)
            {
                MeshRenderer renderer;
                Vector3 point;
                strokeSamples++;
                if (!TryPickAtScreen(Vector2.Lerp(from, to, (float)i / steps), out renderer, out point, fallback))
                {
                    continue;
                }
                strokeHits++;

                if (dabHasLast && Vector3.Distance(point, dabLast) < spacing)
                {
                    continue;
                }
                dabHasLast = true;
                dabLast = point;

                List<Vector3> dabs;
                if (!dabsByRenderer.TryGetValue(renderer, out dabs))
                {
                    dabs = new List<Vector3>();
                    dabsByRenderer[renderer] = dabs;
                }
                dabs.Add(point);
            }

            foreach (KeyValuePair<MeshRenderer, List<Vector3>> pair in dabsByRenderer)
            {
                PaintOverlay overlay = GetOrCreateOverlay(pair.Key);
                if (overlay != null)
                {
                    overlay.PaintPath(pair.Value.ToArray(), layer, radius, Strength * DabStrengthFactor, true);
                }
            }
        }

        private void EndStroke()
        {
            if (strokeActive && strokeSamples > 0)
            {
                Log.UserInfo("drag summary: " + strokeSamples + " samples, " + strokeHits + " hit the model");
            }
            strokeActive = false;
            loggedStroke = false;
            strokeSamples = 0;
            strokeHits = 0;
            dabHasLast = false;
        }

        // Line mode: the first click sets the start, the second click paints the line.
        private void LineClick()
        {
            MeshRenderer renderer;
            Vector3 point;
            if (!TryPickAtScreen(Input.mousePosition, out renderer, out point))
            {
                return;
            }

            if (!lineStartSet)
            {
                lineStartSet = true;
                lineStart = point;
                Log.UserInfo("line start set on " + renderer.name);
                return;
            }

            strokeSamples = 0;
            strokeHits = 0;
            PaintScreenLine(EditorCamera.Instance.cam.WorldToScreenPoint(lineStart), Input.mousePosition, Strength);
            Log.UserInfo("line summary: " + strokeSamples + " samples, " + strokeHits + " hit the model");
            strokeSamples = 0;
            strokeHits = 0;
            CancelLine();
        }

        // Paints along the screen between two points, so the line follows the surfaces it passes over, across parts.
        private void PaintScreenLine(Vector2 from, Vector2 to, float strength)
        {
            float length = Vector2.Distance(from, to);
            int steps = Mathf.Clamp(Mathf.CeilToInt(length / LineSampleSpacing), 1, MaxLineSamples);

            Part fallback = null;
            if (EditorCamera.Instance != null && EditorCamera.Instance.cam != null)
            {
                fallback = PartAtRay(EditorCamera.Instance.cam.ScreenPointToRay(from));
                if (fallback == null)
                {
                    fallback = PartAtRay(EditorCamera.Instance.cam.ScreenPointToRay(to));
                }
            }

            var hitsByRenderer = new Dictionary<MeshRenderer, List<Vector3>>();
            for (int i = 0; i <= steps; i++)
            {
                MeshRenderer renderer;
                Vector3 point;
                strokeSamples++;
                if (!TryPickAtScreen(Vector2.Lerp(from, to, (float)i / steps), out renderer, out point, fallback))
                {
                    continue;
                }
                strokeHits++;

                List<Vector3> points;
                if (!hitsByRenderer.TryGetValue(renderer, out points))
                {
                    points = new List<Vector3>();
                    hitsByRenderer[renderer] = points;
                }
                points.Add(point);
            }

            foreach (KeyValuePair<MeshRenderer, List<Vector3>> pair in hitsByRenderer)
            {
                PaintOverlay overlay = GetOrCreateOverlay(pair.Key);
                if (overlay != null)
                {
                    overlay.PaintPath(pair.Value.ToArray(), layer, radius, strength);
                }
            }
        }

        private void CancelLine()
        {
            lineStartSet = false;
        }

        // Finds the visible part mesh under a screen point and the world point where the ray hits it.
        private bool TryPickAtScreen(Vector2 screenPoint, out MeshRenderer bestRenderer, out Vector3 bestPoint, Part fallbackPart = null)
        {
            bestRenderer = null;
            bestPoint = Vector3.zero;

            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return false;
            }

            Ray ray = EditorCamera.Instance.cam.ScreenPointToRay(screenPoint);

            // The ray only finds the part. The paint point comes from the part's visible meshes (see MeshPicker).
            // The simplified colliders miss parts of the model, so a sample that hits no collider falls back to the
            // part found at the line's ends.
            Part part = PartAtRay(ray);
            if (part == null)
            {
                part = fallbackPart;
            }
            if (part == null)
            {
                return false;
            }

            float bestDistance = float.MaxValue;

            // Every active renderer under the part, not only the model list: some parts (such as the tail wedges) have
            // visible meshes outside it. The closest visible surface under the cursor wins.
            foreach (MeshRenderer candidate in part.GetComponentsInChildren<MeshRenderer>())
            {
                if (candidate == null || !candidate.enabled || !candidate.gameObject.activeInHierarchy
                    || candidate.gameObject.name == PaintOverlay.ObjectName)
                {
                    continue; // our own overlays must not take the paint
                }

                if (!MeshPicker.IsReadable(candidate))
                {
                    if (!warnedNotReadable)
                    {
                        warnedNotReadable = true;
                        Log.UserWarning("mesh " + candidate.name + " of part " + part.name + " is not readable; enable Read/Write to paint it");
                    }
                    continue;
                }

                Vector3 point;
                float distance;
                if (MeshPicker.TryPick(ray, candidate, out point, out distance) && distance < bestDistance)
                {
                    bestDistance = distance;
                    bestPoint = point;
                    bestRenderer = candidate;
                }
            }

            if (bestRenderer == null)
            {
                if (!warnedNoMesh)
                {
                    warnedNoMesh = true;
                    Log.UserWarning("no visible mesh under the cursor on part " + part.name);
                }
                return false;
            }

            return true;
        }

        // The vessel part under a screen point, or null for scenery and empty space.
        private static Part PartAtRay(Ray ray)
        {
            RaycastHit hit;
            if (!Physics.Raycast(ray, out hit, 1000f))
            {
                return null;
            }

            // Only vessel parts can be painted. The ray also hits the hangar, the floor and other scenery.
            return FlightGlobals.GetPartUpwardsCached(hit.collider.gameObject);
        }

        private PaintOverlay GetOrCreateOverlay(MeshRenderer target)
        {
            PaintOverlay overlay;
            if (overlays.TryGetValue(target, out overlay) && overlay != null)
            {
                return overlay;
            }

            Shader shader = OverlayShader.Get();
            if (shader == null)
            {
                return null;
            }

            overlay = new PaintOverlay(target, shader, palette);
            overlays[target] = overlay;
            return overlay;
        }

        private static void SetPaintLock(bool locked)
        {
            if (locked)
            {
                InputLockManager.SetControlLock(PaintLocks, PaintLockId);
            }
            else
            {
                InputLockManager.RemoveControlLock(PaintLockId);
            }
        }

        private void OnDestroy()
        {
            SetPaintLock(false);
            foreach (PaintOverlay overlay in overlays.Values)
            {
                if (overlay != null)
                {
                    overlay.Destroy();
                }
            }
            overlays.Clear();
        }
    }
}
