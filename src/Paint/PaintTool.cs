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
    //   Left mouse   paint while paint mode is on, outside the colour window and the layer bar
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
        private bool loggedStroke;

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.P))
            {
                paintMode = !paintMode;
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

            if (!Input.GetMouseButton(0))
            {
                loggedStroke = false;
            }

            if (!paintMode || !Input.GetMouseButton(0) || IsOverUi())
            {
                return;
            }

            PaintUnderMouse();
        }

        private void OnGUI()
        {
            picker.OnGUI();

            if (paintMode)
            {
                DrawLayerBar();
            }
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

        private void PaintUnderMouse()
        {
            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return;
            }

            Ray ray = EditorCamera.Instance.cam.ScreenPointToRay(Input.mousePosition);

            // The ray only finds the part. The paint point comes from the part's visible meshes (see MeshPicker).
            RaycastHit hit;
            if (!Physics.Raycast(ray, out hit, 1000f))
            {
                return;
            }

            // Only vessel parts can be painted. The ray also hits the hangar, the floor and other scenery.
            Part part = FlightGlobals.GetPartUpwardsCached(hit.collider.gameObject);
            if (part == null)
            {
                return;
            }

            MeshRenderer bestRenderer = null;
            Vector3 bestPoint = Vector3.zero;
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
                return;
            }

            if (!loggedStroke)
            {
                // Compare the mouse position with where the hit point projects on screen. They should match.
                loggedStroke = true;
                Vector3 projected = EditorCamera.Instance.cam.WorldToScreenPoint(bestPoint);
                Log.UserInfo("stroke: mouse " + Input.mousePosition + ", hit projects to " + projected + ", renderer " + bestRenderer.name + " of part " + part.name
                    + ", lossyScale " + bestRenderer.transform.lossyScale + ", localScale " + bestRenderer.transform.localScale
                    + ", mesh " + bestRenderer.GetComponent<MeshFilter>().sharedMesh.name);
            }

            PaintOverlay overlay = GetOrCreateOverlay(bestRenderer);
            if (overlay == null)
            {
                return;
            }

            overlay.Paint(bestPoint, layer, radius, StrokeStrength);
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

        private void OnDestroy()
        {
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
