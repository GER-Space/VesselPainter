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
    //   Shift+click  set the start of a line, then Shift+click again on the same part to paint the line
    //   Escape       cancel a pending line
    public class PaintTool : MonoBehaviour
    {
        // brush radius in metres on the part
        private const float MinRadius = 0.01f;
        private const float MaxRadius = 1f;
        private const float StrokeStrength = 0.35f;
        private const float LayerBarButtonSize = 40f;
        private const float LayerBarSpacing = 44f;
        private const float LayerBarTop = 170f;
        private const float LayerBarRightMargin = 20f;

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
        private bool warnedNotReadable;
        private bool warnedNoMesh;

        // Stroke in progress: the last point painted, so the next frame can fill the gap to the mouse.
        private bool strokeActive;
        private MeshRenderer strokeRenderer;
        private Vector3 strokeLast;
        private bool loggedStroke;

        // Line mode: start point of a line waiting for its end.
        private bool lineStartSet;
        private MeshRenderer lineRenderer;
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
            }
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

        // Drag painting: each frame paints from the last point to the current mouse position.
        private void PaintStroke()
        {
            MeshRenderer renderer;
            Vector3 point;
            if (!TryPickUnderMouse(out renderer, out point))
            {
                return;
            }

            PaintOverlay overlay = GetOrCreateOverlay(renderer);
            if (overlay == null)
            {
                return;
            }

            if (strokeActive && strokeRenderer == renderer)
            {
                overlay.PaintSegment(strokeLast, point, layer, radius, StrokeStrength);
            }
            else
            {
                overlay.PaintSegment(point, point, layer, radius, StrokeStrength);
            }

            if (!loggedStroke)
            {
                // Compare the mouse position with where the hit point projects on screen. They should match.
                loggedStroke = true;
                Vector3 projected = EditorCamera.Instance.cam.WorldToScreenPoint(point);
                Log.UserInfo("stroke: mouse " + Input.mousePosition + ", hit projects to " + projected + ", renderer " + renderer.name
                    + ", lossyScale " + renderer.transform.lossyScale + ", localScale " + renderer.transform.localScale
                    + ", mesh " + renderer.GetComponent<MeshFilter>().sharedMesh.name);
            }

            strokeActive = true;
            strokeRenderer = renderer;
            strokeLast = point;
        }

        private void EndStroke()
        {
            strokeActive = false;
            strokeRenderer = null;
            loggedStroke = false;
        }

        // Line mode: the first click sets the start, the second click on the same part paints the line.
        private void LineClick()
        {
            MeshRenderer renderer;
            Vector3 point;
            if (!TryPickUnderMouse(out renderer, out point))
            {
                return;
            }

            if (!lineStartSet)
            {
                lineStartSet = true;
                lineRenderer = renderer;
                lineStart = point;
                Log.UserInfo("line start set on " + renderer.name);
                return;
            }

            if (renderer != lineRenderer)
            {
                Log.UserWarning("line end must be on the same part as the start; Escape cancels the line");
                return;
            }

            PaintOverlay overlay = GetOrCreateOverlay(renderer);
            if (overlay != null)
            {
                overlay.PaintSegment(lineStart, point, layer, radius, StrokeStrength);
            }
            CancelLine();
        }

        private void CancelLine()
        {
            lineStartSet = false;
            lineRenderer = null;
        }

        // Finds the visible part mesh under the mouse and the world point where the ray hits it.
        private bool TryPickUnderMouse(out MeshRenderer bestRenderer, out Vector3 bestPoint)
        {
            bestRenderer = null;
            bestPoint = Vector3.zero;

            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return false;
            }

            Ray ray = EditorCamera.Instance.cam.ScreenPointToRay(Input.mousePosition);

            // The ray only finds the part. The paint point comes from the part's visible meshes (see MeshPicker).
            RaycastHit hit;
            if (!Physics.Raycast(ray, out hit, 1000f))
            {
                return false;
            }

            // Only vessel parts can be painted. The ray also hits the hangar, the floor and other scenery.
            Part part = FlightGlobals.GetPartUpwardsCached(hit.collider.gameObject);
            if (part == null)
            {
                return false;
            }

            float bestDistance = float.MaxValue;

            foreach (MeshRenderer candidate in part.FindModelMeshRenderersCached())
            {
                if (candidate == null || candidate.gameObject.name == PaintOverlay.ObjectName)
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
