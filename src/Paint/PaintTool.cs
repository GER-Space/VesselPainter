using System.Collections;
using System.Collections.Generic;
using System.IO;
using KSP.UI.Screens;
using UnityEngine;
using UnityEngine.EventSystems;
using VesselPainter.UI;

namespace VesselPainter.Paint
{
    // Editor paint tool. Paint mode is on while the paint editor window is open (spray can button in the toolbar).
    // The window selects the tool, layer, colours, brush size and strength (see PaintEditorWindow). Shortcuts:
    //   1 2 3 4      select paint layer (R, G, B, A)
    //   Ctrl+Z       undo
    //   Left mouse   brush and eraser: drag over the vessel; line: click the start and the end; area fill and clear part:
    //                click a part; rectangle and lasso selection: drag around an area
    //   Escape       cancel a pending line or a selection being drawn
    //   Shift+click  with the brush or eraser: set the start of a line, then Shift+click again to paint the line
    public class PaintTool : MonoBehaviour
    {
        public enum Tool { Brush, Line, Eraser, ClearPart, AreaFill, SelectRect, SelectLasso }

        // Lasso points are taken this many pixels apart; the selection's outline is traced on the craft every
        // OutlineSpacing pixels along its edge.
        private const float LassoSpacing = 4f;
        private const float OutlineSpacing = 5f;
        private const int MaxOutlineSamples = 800;
        // Rectangles or lassos smaller than this (in square pixels) are taken as a click and ignored.
        private const float MinSelectionArea = 16f;

        // A symmetric copy of an area fill click counts when it lies this close to a mesh of the part, in metres.
        private const float FillCopyTolerance = 0.05f;

        // brush radius in metres on the part
        public const float MinRadius = 0.01f;
        public const float MaxRadius = 1f;
        public const float MinStrength = 0.02f;
        private const float DefaultStrength = 0.35f;
        private const float DefaultHardness = 0.8f;

        // Line mode samples the screen between the two clicks this many pixels apart.
        // Screen samples of strokes and lines are this many pixels apart; FillIn adds the points between them on the surface.
        private const float LineSampleSpacing = 4f;
        private const int MaxLineSamples = 3000;
        // Brush points along a line or stroke are filled in on each mesh so they are at most this part of the radius
        // apart: thin shapes (line, dots) need them closer to overlap. Gaps wider than LineMaxGap radii are not bridged.
        private const float ThinShapeStep = 0.1f;
        private const float ShapeStep = 0.25f;
        private const float LineMaxGap = 3f;
        // Spacing of the dots in the line preview, in pixels.
        private const float LinePreviewSpacing = 6f;

        // While paint mode is on, KSP's own part picking and gizmo tools are locked, so clicks on the vessel
        // paint or start a line instead of picking up the part.
        private const string PaintLockId = "VesselPainter.paintMode";
        // KSP's undo and redo (Ctrl+Z, Ctrl+Y) rebuild the craft and would remove the paint, so they are locked too.
        private const ControlTypes PaintLocks = ControlTypes.EDITOR_PAD_PICK_PLACE | ControlTypes.EDITOR_GIZMO_TOOLS | ControlTypes.EDITOR_UNDO_REDO;

        private readonly Color[] palette =
        {
            new Color(0.85f, 0.15f, 0.15f),
            new Color(0.15f, 0.65f, 0.25f),
            new Color(0.15f, 0.35f, 0.85f),
            new Color(0.95f, 0.85f, 0.15f)
        };

        private readonly Dictionary<MeshRenderer, PaintOverlay> overlays = new Dictionary<MeshRenderer, PaintOverlay>();
        private readonly ColorPickerWindow picker = new ColorPickerWindow();
        private PaintEditorWindow window;

        // Spray can button in KSP's toolbar (the application launcher), shown in the VAB and SPH.
        private const string ToolbarIcon = "VesselPainter/Icons/spraycan";
        private ApplicationLauncherButton toolbarButton;

        private bool paintMode;
        private int layer;
        private float radius = 0.05f;
        // The brush and line share one strength; the eraser has its own, at full strength by default.
        private float brushStrength = DefaultStrength;
        private float eraserStrength = 1f;
        private float fillStrength = 1f;
        private float hardness = DefaultHardness;
        private Tool tool = Tool.Brush;

        public Tool CurrentTool
        {
            get { return tool; }
            set
            {
                if (tool != value)
                {
                    CancelLine();
                    EndStroke();
                    selecting = false;
                    tool = value;
                }
            }
        }

        // The painting area. Brush, line, eraser and area fill paint only inside it; it stays until cleared.
        private PaintSelection selection;
        // A rectangle or lasso being drawn: where it started, and the lasso's points, in screen pixels.
        private bool selecting;
        private Vector2 selectStart;
        private readonly List<Vector2> lassoPoints = new List<Vector2>();

        public bool HasSelection
        {
            get { return selection != null; }
        }

        public void ClearSelection()
        {
            selection = null;
            selecting = false;
        }

        public int Layer
        {
            get { return layer; }
            set { layer = Mathf.Clamp(value, 0, palette.Length - 1); }
        }

        public float Radius
        {
            get { return radius; }
            set { radius = Mathf.Clamp(value, MinRadius, MaxRadius); }
        }

        // Strength of the current tool per application, 0..1: the eraser and area fill have their own (100 % by default),
        // the other tools share the brush's. Drag strokes apply it every frame; a line or a fill applies it once.
        public float Strength
        {
            get { return tool == Tool.Eraser ? eraserStrength : tool == Tool.AreaFill ? fillStrength : brushStrength; }
            set
            {
                float clamped = Mathf.Clamp(value, MinStrength, 1f);
                if (tool == Tool.Eraser)
                {
                    eraserStrength = clamped;
                }
                else if (tool == Tool.AreaFill)
                {
                    fillStrength = clamped;
                }
                else
                {
                    brushStrength = clamped;
                }
            }
        }

        // Mirror mode: everything painted, erased or cleared on a part also happens on its symmetry counterparts.
        public bool MirrorMode { get; set; }

        // Brush shape and, for the shapes other than round, its angle on the screen in degrees. Shared by brush, line and
        // eraser.
        public PaintOverlay.BrushShape Shape { get; set; }

        private float angle;

        public float Angle
        {
            get { return angle; }
            set { angle = Mathf.Repeat(value, 180f); }
        }

        // The brush axes in world space: the camera's right and up, turned by Angle, and along a line by the line's
        // direction on the screen. Every brush point and every part uses the same axes (and the depth limit runs along
        // the view), so a stroke flows across part boundaries without gaps or edges. (A brush laid onto each surface was
        // tried: where parts meet at an angle, each side got its own frame and the joint showed.)
        private void ScreenFrame(out Vector3 right, out Vector3 up)
        {
            right = Vector3.zero;
            up = Vector3.zero;
            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return;
            }

            Transform view = EditorCamera.Instance.cam.transform;
            Quaternion turn = Quaternion.AngleAxis(lineAngle - angle, view.forward);
            right = turn * view.right;
            up = turn * view.up;
        }

        // While a line is painted or previewed: its direction on the screen, in degrees counter-clockwise from the right.
        private float lineAngle;

        private static float ScreenAngle(Vector2 from, Vector2 to)
        {
            Vector2 direction = to - from;
            return direction.sqrMagnitude > 1e-4f ? Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg : 0f;
        }

        // Surface projection (toggle in the window): the brush lies on the surface it is aimed at and is projected from the
        // camera onto everything else it reaches (see PaintOverlay.PaintPath). Off: the brush is aligned with the screen.
        public bool SurfaceProjection { get; set; }

        // The brush's frame on the surface at one point: two axes in the surface's plane. 'direction' (world space, may be
        // zero) is where the sideways axis should point, such as along a line; without it, the camera's right laid onto the
        // surface. Up is at right angles to it in the plane (the camera's up for an unturned brush on a surface facing
        // the camera). Angle turns both around the normal.
        private void SurfaceFrame(Vector3 normal, Vector3 direction, out Vector3 right, out Vector3 up)
        {
            right = Vector3.zero;
            up = Vector3.zero;
            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return;
            }

            Transform view = EditorCamera.Instance.cam.transform;
            if (normal.sqrMagnitude < 1e-8f)
            {
                normal = -view.forward;
            }
            normal.Normalize();

            Vector3 along = direction - normal * Vector3.Dot(direction, normal);
            if (along.sqrMagnitude < 1e-10f)
            {
                along = view.right - normal * Vector3.Dot(view.right, normal);
            }
            if (along.sqrMagnitude < 1e-10f)
            {
                along = view.up - normal * Vector3.Dot(view.up, normal);
            }

            right = along.normalized;
            up = Vector3.Cross(right, normal);
            Quaternion turn = Quaternion.AngleAxis(angle, normal);
            right = turn * right;
            up = turn * up;
        }

        // The brush axes of every point. Screen alignment: the same screen axes for all (see ScreenFrame), or null for the
        // round brush. Surface projection: each point's frame on its surface (see SurfaceFrame), following a line along the
        // surface (from its neighbours) when alongLine is set.
        private void Frames(Vector3[] points, Vector3[] normals, bool alongLine, out Vector3[] rights, out Vector3[] ups)
        {
            rights = null;
            ups = null;
            int count = points.Length;
            if (SurfaceProjection)
            {
                rights = new Vector3[count];
                ups = new Vector3[count];
                for (int i = 0; i < count; i++)
                {
                    Vector3 direction = alongLine && count > 1
                        ? points[Mathf.Min(i + 1, count - 1)] - points[Mathf.Max(i - 1, 0)]
                        : Vector3.zero;
                    SurfaceFrame(normals[i], direction, out rights[i], out ups[i]);
                }
                return;
            }

            if (Shape == PaintOverlay.BrushShape.Round)
            {
                return;
            }

            Vector3 right, up;
            ScreenFrame(out right, out up);
            rights = new Vector3[count];
            ups = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                rights[i] = right;
                ups[i] = up;
            }
        }

        // Surface normals averaged with their neighbours along a stroke, so the brush turns smoothly where the surface's
        // curvature or the part under it changes.
        // Surface projection: the average surface normal under the brush, so a stamp on a sharp edge lies between the two
        // faces instead of on one of them. Picks the centre and a ring of points at FootprintRing of the radius on the
        // screen; hits far from the centre (another part behind) are left out.
        private const int FootprintSamples = 8;
        private const float FootprintRing = 0.7f;

        private Vector3 FootprintNormal(Vector3 center, Vector3 centerNormal)
        {
            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return centerNormal;
            }

            Camera cam = EditorCamera.Instance.cam;
            Vector3 screenCenter = cam.WorldToScreenPoint(center);
            if (screenCenter.z <= 0f)
            {
                return centerNormal;
            }
            float pixels = Vector2.Distance(screenCenter, cam.WorldToScreenPoint(center + cam.transform.right * radius));
            if (pixels < 2f)
            {
                return centerNormal;
            }

            Vector3 sum = centerNormal;
            float limitSquared = 4f * radius * radius;
            for (int k = 0; k < FootprintSamples; k++)
            {
                float angle = k * 2f * Mathf.PI / FootprintSamples;
                Vector2 screenPoint = (Vector2)screenCenter + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (pixels * FootprintRing);
                MeshRenderer renderer;
                Vector3 point;
                Vector3 normal;
                if (TryPickAtScreen(screenPoint, out renderer, out point, out normal) && (point - center).sqrMagnitude <= limitSquared)
                {
                    sum += normal;
                }
            }
            return sum.sqrMagnitude > 1e-12f ? sum.normalized : centerNormal;
        }

        // FootprintNormal for the points of a stroke: worked out every half radius along it, and blended in between.
        private Vector3[] FootprintNormals(Vector3[] points, Vector3[] normals)
        {
            var result = (Vector3[])normals.Clone();
            if (points.Length == 0)
            {
                return result;
            }

            float spacingSquared = 0.25f * radius * radius;
            int previous = -1;
            for (int i = 0; i < points.Length; i++)
            {
                bool last = i == points.Length - 1;
                if (previous >= 0 && !last && (points[i] - points[previous]).sqrMagnitude < spacingSquared)
                {
                    continue;
                }

                result[i] = FootprintNormal(points[i], normals[i]);
                if (previous >= 0)
                {
                    for (int k = previous + 1; k < i; k++)
                    {
                        float t = (float)(k - previous) / (i - previous);
                        result[k] = Vector3.Slerp(result[previous], result[i], t).normalized;
                    }
                }
                previous = i;
            }
            return result;
        }

        private static Vector3[] SmoothNormals(Vector3[] normals)
        {
            const int Reach = 3;
            var smoothed = new Vector3[normals.Length];
            for (int i = 0; i < normals.Length; i++)
            {
                Vector3 sum = Vector3.zero;
                for (int k = Mathf.Max(0, i - Reach); k <= Mathf.Min(normals.Length - 1, i + Reach); k++)
                {
                    sum += normals[k];
                }
                smoothed[i] = sum.sqrMagnitude > 1e-12f ? sum.normalized : normals[i];
            }
            return smoothed;
        }

        // Where the brush outline is drawn: the point on the craft under the mouse, while a brush tool is active.
        private bool previewValid;
        private Vector3 previewCenter;
        private Vector3 previewNormal;

        // The part of the brush radius painted at full strength; the rest fades to the edge. Shared by brush and eraser.
        public float Hardness
        {
            get { return hardness; }
            set { hardness = Mathf.Clamp01(value); }
        }

        public int UndoCount
        {
            get { return undoSteps.Count; }
        }

        public Color LayerColor(int index)
        {
            return palette[index];
        }

        public void EditLayerColor(int index)
        {
            OpenPickerForLayer(index);
        }

        // The mask channel the current tool paints: the selected layer, or the eraser.
        private int PaintChannel
        {
            get { return tool == Tool.Eraser ? PaintOverlay.EraseChannel : layer; }
        }
        private bool warnedNotReadable;
        private bool warnedNoMesh;

        // Stroke in progress: the last point painted, so the next frame can fill the gap to the mouse.
        private bool strokeActive;
        private Vector2 strokeLastScreen;
        private readonly HashSet<PaintOverlay> strokeOverlays = new HashSet<PaintOverlay>();

        // Undo: the mask of each overlay as it was before the current stroke or line, and the steps before it.
        // Each snapshot is about 1 MB per renderer, so only the last MaxUndoSteps steps are kept.
        private const int MaxUndoSteps = 10;
        private readonly Dictionary<PaintOverlay, Color32[]> undoBefore = new Dictionary<PaintOverlay, Color32[]>();
        private readonly List<Dictionary<PaintOverlay, Color32[]>> undoSteps = new List<Dictionary<PaintOverlay, Color32[]>>();

        // Line mode: start point of a line waiting for its end.
        private bool lineStartSet;
        private Vector3 lineStart;

        private void Start()
        {
            window = new PaintEditorWindow(this);
            GameEvents.onEditorLoad.Add(OnEditorLoad);
            GameEvents.onEditorUndo.Add(OnEditorUndoRedo);
            GameEvents.onEditorRedo.Add(OnEditorUndoRedo);
            GameEvents.onEditorShipModified.Add(OnEditorShipModified);
            GameEvents.onEditorPartEvent.Add(OnEditorPartEvent);
            GameEvents.onEditorRestart.Add(OnEditorRestart);
            GameEvents.onAboutToSaveShip.Add(OnAboutToSaveShip);
            GameEvents.onEditorVariantApplied.Add(OnVariantApplied);
            GameEvents.onGUIApplicationLauncherReady.Add(AddToolbarButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(OnToolbarDestroyed);
            if (ApplicationLauncher.Ready)
            {
                AddToolbarButton();
            }
            RestoreFromCache();
        }

        private void AddToolbarButton()
        {
            if (toolbarButton != null || ApplicationLauncher.Instance == null)
            {
                return;
            }

            Texture2D icon = GameDatabase.Instance.GetTexture(ToolbarIcon, false);
            if (icon == null)
            {
                Log.UserWarning("toolbar icon " + ToolbarIcon + ".png not found");
                icon = Texture2D.whiteTexture;
            }

            Callback none = delegate { };
            toolbarButton = ApplicationLauncher.Instance.AddModApplication(
                delegate { SetPaintMode(true); },
                delegate { SetPaintMode(false); },
                none, none, none, none,
                ApplicationLauncher.AppScenes.VAB | ApplicationLauncher.AppScenes.SPH,
                icon);
            if (paintMode)
            {
                toolbarButton.SetTrue(false);
            }
        }

        // KSP destroys the toolbar when the scene changes; the button goes with it.
        private void OnToolbarDestroyed()
        {
            toolbarButton = null;
        }

        // Turns paint mode, and with it the editor window, on or off. The toolbar button follows, without calling back.
        public void SetPaintMode(bool on)
        {
            if (paintMode == on)
            {
                return;
            }

            paintMode = on;
            CancelLine();
            EndStroke();
            SetPaintLock(on);
            if (!on)
            {
                picker.Close();
            }
            if (toolbarButton != null)
            {
                if (on)
                {
                    toolbarButton.SetTrue(false);
                }
                else
                {
                    toolbarButton.SetFalse(false);
                }
            }
        }

        // persistentId of the craft in the editor. It is kept in the craft file, so it is the same every time it loads.
        private static bool TryCurrentCraft(out uint craftId)
        {
            craftId = 0;
            if (EditorLogic.fetch == null || EditorLogic.fetch.ship == null)
            {
                return false;
            }

            craftId = EditorLogic.fetch.ship.persistentId;
            return craftId != 0;
        }

        private void OnEditorLoad(ShipConstruct ship, CraftBrowserDialog.LoadType type)
        {
            ClearSelection();
            splitFromId = 0;
            undoSteps.Clear();
            undoBefore.Clear();
            RestoreFromCache();
        }

        // KSP's undo and redo (outside paint mode) rebuild the craft from a saved copy, with new parts. The parts keep
        // their craftID, so their paint is found again in the cache. Our own undo steps refer to the old parts.
        private void OnEditorUndoRedo(ShipConstruct ship)
        {
            // KSP's undo may bring back the craft id from before the craft was saved as a copy; keep the copy's id.
            if (splitFromId != 0 && ship != null && ship.persistentId == splitFromId)
            {
                ship.persistentId = splitToId;
            }
            undoSteps.Clear();
            undoBefore.Clear();
            RestoreFromCache();
        }

        // Set when the craft was saved as a copy under a new name: its old craft id and the new one it got.
        private uint splitFromId;
        private uint splitToId;

        // KSP has no "Save As": a craft saved under a new name keeps its craft id, so both files would share one paint
        // folder. This runs before KSP writes the craft id into the craft data. When the name differs from the one the
        // paint belongs to and that craft file still exists, the craft is a copy: it gets a new craft id and a copy of
        // the paint. When the old file is gone, it was a rename and only the recorded name changes.
        // KSP also builds the craft data after every change (with the name field's text), so a renamed craft can split
        // before it is saved; its paint is copied either way.
        private void OnAboutToSaveShip(ShipConstruct ship)
        {
            if (!HighLogic.LoadedSceneIsEditor || EditorLogic.fetch == null || ship == null || ship != EditorLogic.fetch.ship || ship.persistentId == 0)
            {
                return;
            }

            uint oldId = ship.persistentId;
            if (!Directory.Exists(PaintCache.CraftFolder(oldId)))
            {
                return;
            }

            string name = KSPUtil.SanitizeString(ship.shipName, '_', false);
            if (string.IsNullOrEmpty(name))
            {
                return;
            }

            string recorded = PaintCache.ReadCraftName(oldId);
            if (recorded == name)
            {
                return;
            }
            if (recorded == null || !File.Exists(ShipConstruction.GetSavePath(recorded)))
            {
                PaintCache.WriteCraftName(oldId, name);
                return;
            }

            SaveDirty();
            uint newId = FlightGlobals.GetUniquepersistentId();
            ship.persistentId = newId;
            int copied = PaintCache.CopyCraft(oldId, newId);
            PaintCache.WriteCraftName(newId, name);
            foreach (PaintOverlay overlay in overlays.Values)
            {
                if (overlay != null && overlay.CraftId == oldId)
                {
                    overlay.CraftId = newId;
                }
            }
            splitFromId = oldId;
            splitToId = newId;
            Log.UserInfo("craft " + recorded + " saved as " + name + ": new craft id " + newId + ", " + copied + " paint files copied");
        }

        // A part variant can change the part's materials; the overlays take the new normal map and specular.
        private void OnVariantApplied(Part part, PartVariant variant)
        {
            foreach (KeyValuePair<MeshRenderer, PaintOverlay> pair in overlays)
            {
                if (pair.Key != null && pair.Value != null && FlightGlobals.GetPartUpwardsCached(pair.Key.gameObject) == part)
                {
                    pair.Value.RefreshSurface();
                }
            }
        }

        private void OnEditorShipModified(ShipConstruct ship)
        {
            if (EditorLogic.RootPart != null)
            {
                AdoptCopiedOverlays(EditorLogic.RootPart);
            }
        }

        // A new craft: the old parts are destroyed at the end of this frame, so their overlays are removed after it.
        private void OnEditorRestart()
        {
            ClearSelection();
            splitFromId = 0;
            undoSteps.Clear();
            undoBefore.Clear();
            StartCoroutine(PruneAfterFrame());
        }

        private void OnEditorPartEvent(ConstructionEventType type, Part part)
        {
            if (type == ConstructionEventType.PartDeleted || type == ConstructionEventType.PartSymmetryDeleted)
            {
                StartCoroutine(PruneAfterFrame());
                return;
            }

            if (part == null)
            {
                return;
            }

            if (type == ConstructionEventType.PartCopied || type == ConstructionEventType.PartCreated
                || type == ConstructionEventType.PartAttached || type == ConstructionEventType.PartDropped)
            {
                AdoptCopiedOverlays(part);
                foreach (Part counterpart in part.symmetryCounterparts)
                {
                    if (counterpart != null)
                    {
                        AdoptCopiedOverlays(counterpart);
                    }
                }
            }
        }

        // KSP copies parts (Alt-click, symmetry) with Instantiate, which also copies our overlay objects. Such a copy is
        // not tracked and still draws the original's mask, so painting one part would change both. Each copy is
        // replaced by a tracked overlay of its own that starts with the original's paint.
        private void AdoptCopiedOverlays(Part part)
        {
            int adopted = 0;
            foreach (MeshRenderer renderer in part.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (renderer == null || renderer.gameObject.name != PaintOverlay.ObjectName)
                {
                    continue;
                }

                Transform parent = renderer.transform.parent;
                MeshRenderer source = parent != null ? parent.GetComponent<MeshRenderer>() : null;
                PaintOverlay tracked;
                if (source != null && overlays.TryGetValue(source, out tracked) && tracked != null && tracked.OverlayObject == renderer.gameObject)
                {
                    continue;
                }

                PaintOverlay original = FindOverlayByMaterial(renderer.sharedMaterial);
                renderer.gameObject.name = PaintOverlay.ObjectName + "Removed";
                Destroy(renderer.gameObject);
                if (source == null || original == null)
                {
                    continue;
                }

                PaintOverlay copy = GetOrCreateOverlay(source);
                if (copy != null && copy != original)
                {
                    copy.CopyTexelsFrom(original);
                    adopted++;
                }
            }

            if (adopted > 0)
            {
                SaveDirty();
            }
        }

        private PaintOverlay FindOverlayByMaterial(Material material)
        {
            if (material == null)
            {
                return null;
            }

            foreach (PaintOverlay overlay in overlays.Values)
            {
                if (overlay != null && overlay.Material == material)
                {
                    return overlay;
                }
            }
            return null;
        }

        // True while the player types in a text field: KSP's own fields (craft name, search) or the colour window.
        // The paint shortcuts must not react to those keys.
        private bool IsTyping()
        {
            if (picker.IsOpen && GUIUtility.keyboardControl != 0)
            {
                return true;
            }

            EventSystem events = EventSystem.current;
            GameObject selected = events != null ? events.currentSelectedGameObject : null;
            return selected != null && (selected.GetComponent("TMP_InputField") != null || selected.GetComponent("InputField") != null);
        }

        private void Update()
        {
            if (IsTyping())
            {
                EndStroke();
                return;
            }

            if (paintMode)
            {
                for (int i = 0; i < palette.Length; i++)
                {
                    if (Input.GetKeyDown(KeyCode.Alpha1 + i))
                    {
                        Layer = i;
                        if (tool == Tool.Eraser || tool == Tool.ClearPart)
                        {
                            CurrentTool = Tool.Brush;
                        }
                    }
                }
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                CancelLine();
                selecting = false;
            }

            if (paintMode && Input.GetKeyDown(KeyCode.Z) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
            {
                Undo();
            }

            // A rectangle or lasso keeps going when the mouse passes over a window.
            if (paintMode && selecting)
            {
                UpdateSelecting();
                return;
            }

            if (!paintMode || IsOverUi())
            {
                EndStroke();
                return;
            }

            if (tool == Tool.SelectRect || tool == Tool.SelectLasso)
            {
                EndStroke();
                if (Input.GetMouseButtonDown(0))
                {
                    selecting = true;
                    selectStart = Input.mousePosition;
                    lassoPoints.Clear();
                    lassoPoints.Add(selectStart);
                }
                return;
            }

            if (tool == Tool.ClearPart || tool == Tool.AreaFill)
            {
                EndStroke();
                if (Input.GetMouseButtonDown(0))
                {
                    if (tool == Tool.ClearPart)
                    {
                        ClearPartAtMouse();
                    }
                    else
                    {
                        FillAtMouse();
                    }
                }
                return;
            }

            if (tool == Tool.Line || IsShiftHeld())
            {
                // Line: one click per end point, no dragging.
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

        private void LateUpdate()
        {
            // The brush outline follows the surface under the mouse while a brush tool (brush, line, eraser) is active.
            previewValid = false;
            if (!paintMode || selecting || IsOverUi()
                || (tool != Tool.Brush && tool != Tool.Line && tool != Tool.Eraser))
            {
                return;
            }

            MeshRenderer renderer;
            previewValid = TryPickAtScreen(Input.mousePosition, out renderer, out previewCenter, out previewNormal);
            if (previewValid && SurfaceProjection)
            {
                previewNormal = FootprintNormal(previewCenter, previewNormal);
            }
        }

        // A rectangle around (centre, 0) with half sizes in units of the brush radius.
        private static List<Vector2> Box(float centre, float halfLength, float halfHeight)
        {
            return new List<Vector2>
            {
                new Vector2(centre - halfLength, -halfHeight),
                new Vector2(centre + halfLength, -halfHeight),
                new Vector2(centre + halfLength, halfHeight),
                new Vector2(centre - halfLength, halfHeight)
            };
        }

        // The same outline turned upright (x and y swapped), for the line and dots shapes.
        private static List<Vector2> Upright(List<Vector2> points)
        {
            var turned = new List<Vector2>(points.Count);
            foreach (Vector2 p in points)
            {
                turned.Add(new Vector2(p.y, p.x));
            }
            return turned;
        }

        // The brush's outline on the craft at the mouse, at its true size, in the colour of the selected layer.
        private void DrawBrushOutline()
        {
            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return;
            }

            Camera cam = EditorCamera.Instance.cam;
            Vector3 right, up;
            // With a line pending, the outline shows the brush turned along the line to the mouse. With surface projection
            // it lies on the surface under the mouse.
            if (SurfaceProjection)
            {
                SurfaceFrame(previewNormal, lineStartSet ? previewCenter - lineStart : Vector3.zero, out right, out up);
            }
            else
            {
                lineAngle = lineStartSet ? ScreenAngle(cam.WorldToScreenPoint(lineStart), Input.mousePosition) : 0f;
                ScreenFrame(out right, out up);
                lineAngle = 0f;
            }
            if (right == Vector3.zero)
            {
                right = cam.transform.right;
                up = cam.transform.up;
            }

            // The shape's outline as one or more closed polygons, in units of the brush radius.
            var outlines = new List<List<Vector2>>();
            var outline = new List<Vector2>();
            outlines.Add(outline);
            switch (Shape)
            {
                case PaintOverlay.BrushShape.Square:
                    outline.AddRange(Box(0f, 1f, 1f));
                    break;
                case PaintOverlay.BrushShape.Diamond:
                    outline.Add(new Vector2(1f, 0f));
                    outline.Add(new Vector2(0f, 1f));
                    outline.Add(new Vector2(-1f, 0f));
                    outline.Add(new Vector2(0f, -1f));
                    break;
                case PaintOverlay.BrushShape.Star:
                    for (int i = 0; i < 10; i++)
                    {
                        float a = (90f + i * 36f) * Mathf.Deg2Rad;
                        float r = i % 2 == 0 ? 1f : PaintOverlay.StarInnerRadius;
                        outline.Add(new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r));
                    }
                    break;
                case PaintOverlay.BrushShape.Line:
                    outline.AddRange(Upright(Box(0f, 1f, PaintOverlay.BarHalfThickness)));
                    break;
                case PaintOverlay.BrushShape.Dots:
                    outlines.Clear();
                    foreach (float centre in PaintOverlay.DotCentres)
                    {
                        outlines.Add(Upright(Box(centre, PaintOverlay.BarHalfThickness, PaintOverlay.BarHalfThickness)));
                    }
                    break;
                default:
                    for (int i = 0; i < 32; i++)
                    {
                        float a = i * Mathf.PI * 2f / 32f;
                        outline.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)));
                    }
                    break;
            }

            Color colour = tool == Tool.Eraser ? Color.white : palette[layer];
            Color previous = GUI.color;
            foreach (List<Vector2> shape in outlines)
            {
                for (int i = 0; i < shape.Count; i++)
                {
                    Vector2 a = shape[i];
                    Vector2 b = shape[(i + 1) % shape.Count];
                    int steps = Mathf.Max(2, Mathf.CeilToInt(Vector2.Distance(a, b) * 8f));
                    for (int k = 0; k < steps; k++)
                    {
                        Vector2 p = Vector2.Lerp(a, b, (float)k / steps);
                        Vector3 screen = cam.WorldToScreenPoint(previewCenter + (right * p.x + up * p.y) * radius);
                        if (screen.z < 0f)
                        {
                            continue;
                        }

                        float y = Screen.height - screen.y;
                        GUI.color = Color.black;
                        GUI.DrawTexture(new Rect(screen.x - 2f, y - 2f, 4f, 4f), Texture2D.whiteTexture);
                        GUI.color = new Color(colour.r, colour.g, colour.b, 1f);
                        GUI.DrawTexture(new Rect(screen.x - 1f, y - 1f, 2f, 2f), Texture2D.whiteTexture);
                    }
                }
            }
            GUI.color = previous;
        }

        private void OnGUI()
        {
            // KSP's own IMGUI skin (dark panels, stock buttons, toggles and sliders), so the windows look like the game.
            GUISkin previousSkin = GUI.skin;
            if (HighLogic.Skin != null)
            {
                GUI.skin = HighLogic.Skin;
            }

            picker.OnGUI();

            if (paintMode)
            {
                if (selection != null)
                {
                    DrawSelectionOutline();
                }
                if (selecting)
                {
                    DrawSelectingShape();
                }
                if (previewValid)
                {
                    DrawBrushOutline();
                }

                window.OnGUI();

                if (lineStartSet)
                {
                    DrawLinePreview();
                }
            }

            GUI.skin = previousSkin;
        }

        // While the mouse is held: follow it with the rectangle, or add lasso points. On release the selection is made.
        private void UpdateSelecting()
        {
            Vector2 mouse = Input.mousePosition;
            if (tool == Tool.SelectLasso && (mouse - lassoPoints[lassoPoints.Count - 1]).magnitude >= LassoSpacing)
            {
                lassoPoints.Add(mouse);
            }

            if (!Input.GetMouseButton(0))
            {
                selecting = false;
                FinishSelection(mouse);
            }
        }

        private List<Vector2> SelectingPolygon(Vector2 mouse)
        {
            if (tool == Tool.SelectLasso)
            {
                return new List<Vector2>(lassoPoints);
            }

            return new List<Vector2>
            {
                selectStart,
                new Vector2(mouse.x, selectStart.y),
                mouse,
                new Vector2(selectStart.x, mouse.y)
            };
        }

        // Makes the selection from the finished shape, replacing the old one, and traces its outline on the craft.
        private void FinishSelection(Vector2 mouse)
        {
            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return;
            }

            List<Vector2> polygon = SelectingPolygon(mouse);
            if (polygon.Count < 3 || Mathf.Abs(PolygonArea(polygon)) < MinSelectionArea)
            {
                return;
            }

            var made = new PaintSelection(EditorCamera.Instance.cam, polygon);
            if (made.IsEmpty)
            {
                return;
            }

            float perimeter = 0f;
            for (int i = 0; i < polygon.Count; i++)
            {
                perimeter += Vector2.Distance(polygon[i], polygon[(i + 1) % polygon.Count]);
            }
            float spacing = Mathf.Max(OutlineSpacing, perimeter / MaxOutlineSamples);
            for (int i = 0; i < polygon.Count; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % polygon.Count];
                int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / spacing));
                for (int k = 0; k < steps; k++)
                {
                    MeshRenderer renderer;
                    Vector3 point;
                    if (TryPickAtScreen(Vector2.Lerp(a, b, (float)k / steps), out renderer, out point))
                    {
                        made.Outline.Add(point);
                    }
                }
            }

            selection = made;
        }

        private static float PolygonArea(List<Vector2> polygon)
        {
            float area = 0f;
            for (int i = 0; i < polygon.Count; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % polygon.Count];
                area += a.x * b.y - b.x * a.y;
            }
            return area * 0.5f;
        }

        // The selection's edge on the craft, as dots seen from the current camera.
        private void DrawSelectionOutline()
        {
            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return;
            }

            Camera cam = EditorCamera.Instance.cam;
            Color previous = GUI.color;
            foreach (Vector3 point in selection.Outline)
            {
                Vector3 screen = cam.WorldToScreenPoint(point);
                if (screen.z < 0f)
                {
                    continue;
                }

                float x = screen.x;
                float y = Screen.height - screen.y;
                GUI.color = Color.black;
                GUI.DrawTexture(new Rect(x - 2.5f, y - 2.5f, 5f, 5f), Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(x - 1.5f, y - 1.5f, 3f, 3f), Texture2D.whiteTexture);
            }
            GUI.color = previous;
        }

        // The rectangle or lasso being drawn, as a dotted line on the screen.
        private void DrawSelectingShape()
        {
            List<Vector2> polygon = SelectingPolygon(Input.mousePosition);
            Color previous = GUI.color;
            for (int i = 0; i < polygon.Count; i++)
            {
                Vector2 a = polygon[i];
                Vector2 b = polygon[(i + 1) % polygon.Count];
                int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(a, b) / LinePreviewSpacing));
                for (int k = 0; k < steps; k++)
                {
                    Vector2 p = Vector2.Lerp(a, b, (float)k / steps);
                    float y = Screen.height - p.y;
                    GUI.color = Color.black;
                    GUI.DrawTexture(new Rect(p.x - 2f, y - 2f, 4f, 4f), Texture2D.whiteTexture);
                    GUI.color = Color.white;
                    GUI.DrawTexture(new Rect(p.x - 1f, y - 1f, 2f, 2f), Texture2D.whiteTexture);
                }
            }
            GUI.color = previous;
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
            Color colour = tool == Tool.Eraser ? Color.white : palette[layer];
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
                uint craftId;
                if (TryCurrentCraft(out craftId))
                {
                    PaintCache.SavePalette(PaintCache.CraftFolder(craftId), palette);
                }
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

        // True when the mouse is over the colour window or the editor window, so clicks there do not paint.
        private bool IsOverUi()
        {
            Vector2 mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            return picker.Contains(mouse) || (window != null && window.Contains(mouse));
        }

        // Clear part tool: removes all paint of the part under the mouse, as one undo step.
        private void ClearPartAtMouse()
        {
            MeshRenderer renderer;
            Vector3 point;
            if (!TryPickAtScreen(Input.mousePosition, out renderer, out point))
            {
                return;
            }

            Part part = FlightGlobals.GetPartUpwardsCached(renderer.gameObject);
            if (part == null)
            {
                return;
            }

            var parts = new HashSet<Part> { part };
            if (MirrorMode && part.symmetryCounterparts != null)
            {
                foreach (Part counterpart in part.symmetryCounterparts)
                {
                    if (counterpart != null)
                    {
                        parts.Add(counterpart);
                    }
                }
            }

            foreach (KeyValuePair<MeshRenderer, PaintOverlay> pair in overlays)
            {
                // Child parts hang below their parent in the editor, so check that the renderer belongs to the part.
                if (pair.Key == null || pair.Value == null || !parts.Contains(FlightGlobals.GetPartUpwardsCached(pair.Key.gameObject)))
                {
                    continue;
                }

                RememberBeforePaint(pair.Value);
                pair.Value.Clear();
            }
            SaveDirty();
            CommitUndoStep();
        }

        // Area fill tool: fills the connected surface under the mouse with the selected layer, as one undo step. With mirror
        // mode on, the same surface of each symmetry counterpart is filled too, or for a part without counterparts, the
        // surfaces at the symmetric copies of the click (see SymmetricMaps).
        private void FillAtMouse()
        {
            MeshRenderer renderer;
            Vector3 point;
            if (!TryPickAtScreen(Input.mousePosition, out renderer, out point))
            {
                return;
            }

            var filled = new Dictionary<PaintOverlay, HashSet<int>>();
            FillOn(renderer, point, filled, Matrix4x4.identity);

            Part part = FlightGlobals.GetPartUpwardsCached(renderer.gameObject);
            if (MirrorMode && part != null)
            {
                if (part.symmetryCounterparts != null && part.symmetryCounterparts.Count > 0)
                {
                    string path = RendererPath(renderer, part);
                    foreach (Part counterpart in part.symmetryCounterparts)
                    {
                        MeshRenderer match = counterpart != null ? RendererAt(counterpart, path) : null;
                        if (match != null)
                        {
                            Matrix4x4 map = CounterpartMap(part, counterpart);
                            FillOn(match, map.MultiplyPoint3x4(point), filled, map.inverse);
                        }
                    }
                }
                else
                {
                    foreach (Matrix4x4 map in SymmetricMaps(part))
                    {
                        Vector3 copy = map.MultiplyPoint3x4(point);
                        MeshRenderer nearest = NearestRendererOf(part, copy);
                        if (nearest != null)
                        {
                            FillOn(nearest, copy, filled, map.inverse);
                        }
                    }
                }
            }

            SaveDirty();
            CommitUndoStep();
        }

        private void FillOn(MeshRenderer renderer, Vector3 point, Dictionary<PaintOverlay, HashSet<int>> filled, Matrix4x4 back)
        {
            PaintOverlay overlay = GetOrCreateOverlay(renderer);
            if (overlay == null)
            {
                return;
            }

            HashSet<int> done;
            if (!filled.TryGetValue(overlay, out done))
            {
                done = new HashSet<int>();
                filled[overlay] = done;
            }

            Color32[] before = overlay.SnapshotTexels();
            if (overlay.FillRegion(point, PaintChannel, Strength, done, selection, back) && !undoBefore.ContainsKey(overlay))
            {
                undoBefore[overlay] = before;
            }
        }

        // The mesh of a part closest to a world point, if it lies within FillCopyTolerance of its surface.
        private static MeshRenderer NearestRendererOf(Part part, Vector3 point)
        {
            MeshRenderer best = null;
            float bestDistance = FillCopyTolerance;
            foreach (MeshRenderer candidate in part.GetComponentsInChildren<MeshRenderer>())
            {
                if (candidate == null || !candidate.enabled || !candidate.gameObject.activeInHierarchy
                    || candidate.gameObject.name == PaintOverlay.ObjectName || !MeshPicker.IsReadable(candidate)
                    || FlightGlobals.GetPartUpwardsCached(candidate.gameObject) != part)
                {
                    continue;
                }

                Bounds reach = candidate.bounds;
                reach.Expand(FillCopyTolerance * 2f);
                if (!reach.Contains(point))
                {
                    continue;
                }

                float distance = PaintOverlay.DistanceToMesh(candidate, point);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }
            return best;
        }

        // Removes all paint of the craft in the editor, as one undo step.
        public void ClearCraft()
        {
            uint craftId;
            if (!TryCurrentCraft(out craftId))
            {
                return;
            }

            CancelLine();
            EndStroke();
            foreach (PaintOverlay overlay in overlays.Values)
            {
                if (overlay != null && overlay.Source != null && overlay.CraftId == craftId)
                {
                    RememberBeforePaint(overlay);
                    overlay.Clear();
                }
            }
            SaveDirty();
            CommitUndoStep();
        }

        // Drag painting: each frame paints along the screen from the last mouse position to the current one.
        // The line is sampled on the surfaces, so a fast movement fills the gap over curved parts too.
        private void PaintStroke()
        {
            Vector2 mouse = Input.mousePosition;

            if (strokeActive)
            {
                PaintScreenLine(strokeLastScreen, mouse, Strength, true);
            }
            else
            {
                MeshRenderer renderer;
                Vector3 point;
                Vector3 normal;
                if (!TryPickAtScreen(mouse, out renderer, out point, out normal))
                {
                    return;
                }

                PaintSamples(new List<Vector3> { point }, new List<Vector3> { normal },
                    new List<Part> { FlightGlobals.GetPartUpwardsCached(renderer.gameObject) }, Strength, true);
            }

            strokeActive = true;
            strokeLastScreen = mouse;
        }

        private void EndStroke()
        {
            if (strokeActive)
            {
                SaveDirty();
                CommitUndoStep();
            }
            strokeActive = false;
            foreach (PaintOverlay overlay in strokeOverlays)
            {
                if (overlay != null)
                {
                    overlay.ClearStrokeCover();
                }
            }
            strokeOverlays.Clear();
        }

        // Keeps the mask of an overlay from before the current stroke or line, the first time it is painted in it.
        private void RememberBeforePaint(PaintOverlay overlay)
        {
            if (!undoBefore.ContainsKey(overlay))
            {
                undoBefore[overlay] = overlay.SnapshotTexels();
            }
        }

        // Moves the pending snapshots of a finished stroke or line into the undo steps.
        private void CommitUndoStep()
        {
            if (undoBefore.Count == 0)
            {
                return;
            }

            undoSteps.Add(new Dictionary<PaintOverlay, Color32[]>(undoBefore));
            undoBefore.Clear();
            if (undoSteps.Count > MaxUndoSteps)
            {
                undoSteps.RemoveAt(0);
            }
        }

        public void Undo()
        {
            if (undoSteps.Count == 0)
            {
                return;
            }

            Dictionary<PaintOverlay, Color32[]> step = undoSteps[undoSteps.Count - 1];
            undoSteps.RemoveAt(undoSteps.Count - 1);
            foreach (KeyValuePair<PaintOverlay, Color32[]> pair in step)
            {
                if (pair.Key != null)
                {
                    pair.Key.RestoreTexels(pair.Value);
                }
            }
            SaveDirty();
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
                return;
            }

            PaintScreenLine(EditorCamera.Instance.cam.WorldToScreenPoint(lineStart), Input.mousePosition, Strength, false);
            SaveDirty();
            CommitUndoStep();
            CancelLine();
        }

        // Paints along the screen between two points, so the line follows the surfaces it passes over, across parts.
        // A line (stroke false) turns the brush to follow its direction on the screen; a drag stroke keeps the brush as set.
        private void PaintScreenLine(Vector2 from, Vector2 to, float strength, bool stroke)
        {
            lineAngle = stroke ? 0f : ScreenAngle(from, to);
            try
            {
                PaintScreenLineSamples(from, to, strength, stroke);
            }
            finally
            {
                lineAngle = 0f;
            }
        }

        private void PaintScreenLineSamples(Vector2 from, Vector2 to, float strength, bool stroke)
        {
            float length = Vector2.Distance(from, to);
            int steps = Mathf.Clamp(Mathf.CeilToInt(length / LineSampleSpacing), 1, MaxLineSamples);
            // The samples are LineSampleSpacing pixels apart; FillIn closes the gaps between them on the surface. It may
            // bridge at least the surface distance of a few samples, also when the brush is tiny on the screen.
            float sampleGap = SampleGapOnSurface(from);

            Part fallback = null;
            if (EditorCamera.Instance != null && EditorCamera.Instance.cam != null)
            {
                fallback = PartAtRay(EditorCamera.Instance.cam.ScreenPointToRay(from));
                if (fallback == null)
                {
                    fallback = PartAtRay(EditorCamera.Instance.cam.ScreenPointToRay(to));
                }
            }

            // The samples in stroke order, with their surface normals and the parts they were picked on.
            var points = new List<Vector3>();
            var normals = new List<Vector3>();
            var parts = new List<Part>();
            for (int i = 0; i <= steps; i++)
            {
                MeshRenderer renderer;
                Vector3 point;
                Vector3 normal;
                if (!TryPickAtScreen(Vector2.Lerp(from, to, (float)i / steps), out renderer, out point, out normal, fallback))
                {
                    continue;
                }

                points.Add(point);
                normals.Add(normal);
                parts.Add(FlightGlobals.GetPartUpwardsCached(renderer.gameObject));
            }

            FillIn(points, normals, parts, sampleGap);
            PaintSamples(points, normals, parts, strength, stroke);
        }

        // The step between brush points as a part of the radius, for the current shape.
        private float StepFraction
        {
            get
            {
                return Shape == PaintOverlay.BrushShape.Line || Shape == PaintOverlay.BrushShape.Dots ? ThinShapeStep : ShapeStep;
            }
        }

        // How far apart neighbouring screen samples can lie on the surface: a few sample spacings at the depth of the craft
        // under the screen point (from the camera's distance, so no extra pick is needed).
        private float SampleGapOnSurface(Vector2 screenPoint)
        {
            if (EditorCamera.Instance == null || EditorCamera.Instance.cam == null)
            {
                return 0f;
            }

            Camera cam = EditorCamera.Instance.cam;
            float depth = previewValid ? Vector3.Dot(previewCenter - cam.transform.position, cam.transform.forward) : 10f;
            depth = Mathf.Max(depth, cam.nearClipPlane);
            float pixelSize = 2f * depth * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1f, cam.pixelHeight);
            return pixelSize * LineSampleSpacing * LineMaxGap;
        }

        // Adds points between neighbouring brush points that are more than one step apart, so the stamps overlap, with
        // blended normals; an added point belongs to the part of the point before it. Points further apart than LineMaxGap
        // radii (and sampleGap; the stroke left the craft in between) are not joined.
        private void FillIn(List<Vector3> points, List<Vector3> normals, List<Part> parts, float sampleGap)
        {
            float step = Mathf.Max(radius * StepFraction, 1e-4f);
            float maxGap = Mathf.Max(radius * LineMaxGap, sampleGap);
            var filled = new List<Vector3>(points.Count);
            var filledNormals = new List<Vector3>(points.Count);
            var filledParts = new List<Part>(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                if (i > 0)
                {
                    float gap = Vector3.Distance(points[i - 1], points[i]);
                    if (gap > step && gap <= maxGap)
                    {
                        int extra = Mathf.Min(Mathf.CeilToInt(gap / step) - 1, MaxLineSamples);
                        for (int k = 1; k <= extra; k++)
                        {
                            float t = (float)k / (extra + 1);
                            filled.Add(Vector3.Lerp(points[i - 1], points[i], t));
                            filledNormals.Add(Vector3.Slerp(normals[i - 1], normals[i], t));
                            filledParts.Add(parts[i - 1]);
                        }
                    }
                }
                filled.Add(points[i]);
                filledNormals.Add(normals[i]);
                filledParts.Add(parts[i]);
            }

            points.Clear();
            points.AddRange(filled);
            normals.Clear();
            normals.AddRange(filledNormals);
            parts.Clear();
            parts.AddRange(filledParts);
        }

        // One brush pass: the points in stroke order, their surface normals and the parts they were picked on. A stamp
        // paints every mesh it reaches, on the parts it was picked on and on the parts attached to them, so strokes along
        // or across a joint cover both sides. The brush frames are worked out once, on the side the stroke was made on,
        // and carried over to mirror copies with the same maps as the points, so mirrored copies get mirrored shapes.
        private void PaintSamples(List<Vector3> pointList, List<Vector3> normalList, List<Part> partList, float paintStrength, bool stroke)
        {
            if (pointList.Count == 0)
            {
                return;
            }

            Vector3[] points = pointList.ToArray();
            Vector3[] normals = SurfaceProjection ? SmoothNormals(FootprintNormals(points, normalList.ToArray())) : normalList.ToArray();
            Vector3[] rights;
            Vector3[] ups;
            Frames(points, normals, !stroke, out rights, out ups);

            var touched = new List<Part>();
            foreach (Part part in partList)
            {
                if (part != null && !touched.Contains(part))
                {
                    touched.Add(part);
                }
            }
            PaintNear(points, rights, ups, normals, Neighbourhood(touched), paintStrength, stroke, Matrix4x4.identity);

            if (!MirrorMode)
            {
                return;
            }

            // Mirror copies, part by part: each part's points go to its counterparts, or onto itself by the editor's
            // symmetry setting when it has none.
            foreach (Part part in touched)
            {
                var own = new List<int>();
                for (int i = 0; i < partList.Count; i++)
                {
                    if (partList[i] == part)
                    {
                        own.Add(i);
                    }
                }
                Vector3[] ownPoints = Pick(points, own);
                Vector3[] ownRights = Pick(rights, own);
                Vector3[] ownUps = Pick(ups, own);
                Vector3[] ownNormals = Pick(normals, own);

                if (part.symmetryCounterparts != null && part.symmetryCounterparts.Count > 0)
                {
                    foreach (Part counterpart in part.symmetryCounterparts)
                    {
                        if (counterpart == null)
                        {
                            continue;
                        }

                        Matrix4x4 map = CounterpartMap(part, counterpart);
                        PaintNear(Apply(map, ownPoints), ApplyVectors(map, ownRights), ApplyVectors(map, ownUps), ApplyVectors(map, ownNormals),
                            Neighbourhood(new List<Part> { counterpart }), paintStrength, stroke, map.inverse);
                    }
                }
                else
                {
                    foreach (Matrix4x4 map in SymmetricMaps(part))
                    {
                        PaintNear(Apply(map, ownPoints), ApplyVectors(map, ownRights), ApplyVectors(map, ownUps), ApplyVectors(map, ownNormals),
                            new List<Part> { part }, paintStrength, stroke, map.inverse);
                    }
                }
            }
        }

        // The parts, then every other part of the craft. PaintNear keeps only the meshes the brush reaches (by their bounds),
        // so a stamp at a joint paints whatever part lies there, attached to the picked part or not (a wing on the next
        // fuselage section, a part attached to the part below). Only parent and children missed those.
        private static List<Part> Neighbourhood(List<Part> parts)
        {
            var all = new List<Part>();
            foreach (Part part in parts)
            {
                if (part != null && !all.Contains(part))
                {
                    all.Add(part);
                }
            }
            EditorLogic editor = EditorLogic.fetch;
            if (editor != null && editor.ship != null && editor.ship.parts != null)
            {
                var seen = new HashSet<Part>(all);
                foreach (Part part in editor.ship.parts)
                {
                    if (part != null && seen.Add(part))
                    {
                        all.Add(part);
                    }
                }
            }
            return all;
        }

        // Each part's own meshes, found once per frame (PaintNear runs for every stroke step and mirror copy).
        private readonly Dictionary<Part, List<MeshRenderer>> partRenderers = new Dictionary<Part, List<MeshRenderer>>();
        private int partRenderersFrame = -1;

        private List<MeshRenderer> OwnRenderers(Part part)
        {
            if (partRenderersFrame != Time.frameCount)
            {
                partRenderers.Clear();
                partRenderersFrame = Time.frameCount;
            }
            List<MeshRenderer> list;
            if (partRenderers.TryGetValue(part, out list))
            {
                return list;
            }
            list = new List<MeshRenderer>();
            foreach (MeshRenderer candidate in part.GetComponentsInChildren<MeshRenderer>())
            {
                if (candidate == null || !candidate.enabled || !candidate.gameObject.activeInHierarchy
                    || candidate.gameObject.name == PaintOverlay.ObjectName || !MeshPicker.IsReadable(candidate)
                    || FlightGlobals.GetPartUpwardsCached(candidate.gameObject) != part)
                {
                    continue;
                }
                list.Add(candidate);
            }
            partRenderers[part] = list;
            return list;
        }

        // Paints the points on every mesh of the given parts that they reach (the mesh's bounds, widened by the brush).
        // back: from these points to the side the stroke was made on, where the selection is tested.
        private void PaintNear(Vector3[] points, Vector3[] rights, Vector3[] ups, Vector3[] normals, List<Part> parts,
            float paintStrength, bool stroke, Matrix4x4 back)
        {
            if (points.Length == 0)
            {
                return;
            }

            var pointBounds = new Bounds(points[0], Vector3.zero);
            foreach (Vector3 point in points)
            {
                pointBounds.Encapsulate(point);
            }
            // The projection can stretch the footprint on surfaces at an angle (see PaintOverlay.PaintPath).
            float reach = radius * (SurfaceProjection ? 4f : 1.5f);

            foreach (Part part in parts)
            {
                foreach (MeshRenderer candidate in OwnRenderers(part))
                {
                    if (candidate == null)
                    {
                        continue;
                    }

                    Bounds meshReach = candidate.bounds;
                    meshReach.Expand(reach * 2f);
                    if (!meshReach.Intersects(pointBounds))
                    {
                        continue;
                    }

                    var near = new List<int>();
                    for (int i = 0; i < points.Length; i++)
                    {
                        if (meshReach.Contains(points[i]))
                        {
                            near.Add(i);
                        }
                    }
                    if (near.Count > 0)
                    {
                        PaintOne(candidate, Pick(points, near), Pick(rights, near), Pick(ups, near), Pick(normals, near),
                            paintStrength, stroke, back);
                    }
                }
            }
        }

        // The editor's symmetry setting as world-space maps of a part onto itself, without the identity:
        //   Radial, n copies (1, 2, 3, 4, 6 or 8): turns by 360/n degrees around the part's own axis, through its centre.
        //   Mirror: a reflection across a plane through the part's centre, left-right in the SPH and front-back in the VAB,
        //           taken from the root part's axes.
        private static List<Matrix4x4> SymmetricMaps(Part part)
        {
            var maps = new List<Matrix4x4>();
            EditorLogic editor = EditorLogic.fetch;
            Part root = EditorLogic.RootPart;
            if (editor == null || root == null)
            {
                return maps;
            }

            Vector3 center = part.transform.position;
            if (editor.symmetryMethod == SymmetryMethod.Mirror)
            {
                if (editor.symmetryMode >= 1) // mirror symmetry is on
                {
                    Vector3 normal = EditorDriver.editorFacility == EditorFacility.SPH ? root.transform.right : root.transform.forward;
                    maps.Add(Reflection(center, normal));
                }
                return maps;
            }

            // Radial: symmetryMode is the number of copies minus one.
            int count = editor.symmetryMode + 1;
            Vector3 axis = part.transform.up;
            for (int k = 1; k < count; k++)
            {
                maps.Add(Matrix4x4.Translate(center) * Matrix4x4.Rotate(Quaternion.AngleAxis(360f * k / count, axis)) * Matrix4x4.Translate(-center));
            }
            return maps;
        }

        // How a point on a part maps to the same point on one of its symmetry counterparts, in world space.
        //   Mirror symmetry (one counterpart): the two parts are reflections of each other across the plane halfway
        //   between them, so the point is reflected across that plane, and paint on the outer side stays outside.
        //   Radial symmetry: the counterparts are rotated copies, so the point keeps its place in the part's own space.
        private static Matrix4x4 CounterpartMap(Part from, Part to)
        {
            if (from.symMethod == SymmetryMethod.Mirror && from.symmetryCounterparts.Count == 1)
            {
                Vector3 a = from.transform.position;
                Vector3 b = to.transform.position;
                if ((b - a).sqrMagnitude > 1e-8f)
                {
                    return Reflection((a + b) * 0.5f, (b - a).normalized);
                }
            }
            return to.transform.localToWorldMatrix * from.transform.worldToLocalMatrix;
        }

        // Reflection across the plane through a point with a unit normal.
        private static Matrix4x4 Reflection(Vector3 point, Vector3 normal)
        {
            Matrix4x4 m = Matrix4x4.identity;
            m.m00 = 1f - 2f * normal.x * normal.x;
            m.m01 = -2f * normal.x * normal.y;
            m.m02 = -2f * normal.x * normal.z;
            m.m10 = -2f * normal.y * normal.x;
            m.m11 = 1f - 2f * normal.y * normal.y;
            m.m12 = -2f * normal.y * normal.z;
            m.m20 = -2f * normal.z * normal.x;
            m.m21 = -2f * normal.z * normal.y;
            m.m22 = 1f - 2f * normal.z * normal.z;
            return Matrix4x4.Translate(point) * m * Matrix4x4.Translate(-point);
        }

        // Directions (brush axes) carried over by a map; null stays null.
        private static Vector3[] ApplyVectors(Matrix4x4 map, Vector3[] vectors)
        {
            if (vectors == null)
            {
                return null;
            }

            var mapped = new Vector3[vectors.Length];
            for (int i = 0; i < vectors.Length; i++)
            {
                mapped[i] = map.MultiplyVector(vectors[i]);
            }
            return mapped;
        }

        // The entries at the given indices; null stays null.
        private static Vector3[] Pick(Vector3[] values, List<int> indices)
        {
            if (values == null)
            {
                return null;
            }

            var picked = new Vector3[indices.Count];
            for (int i = 0; i < indices.Count; i++)
            {
                picked[i] = values[indices[i]];
            }
            return picked;
        }

        private static Vector3[] Apply(Matrix4x4 map, Vector3[] points)
        {
            var mapped = new Vector3[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                mapped[i] = map.MultiplyPoint3x4(points[i]);
            }
            return mapped;
        }

        // rights, ups: the brush axes of each point on this side (null for the round brush when aligned with the screen);
        // normals: the surface normals, used with surface projection. back: from this renderer's points to the side the
        // stroke was made on, where the selection is tested.
        private void PaintOne(MeshRenderer renderer, Vector3[] worldPoints, Vector3[] rights, Vector3[] ups, Vector3[] normals,
            float paintStrength, bool stroke, Matrix4x4 back)
        {
            PaintOverlay overlay = GetOrCreateOverlay(renderer);
            if (overlay == null)
            {
                return;
            }

            Vector3 view = Vector3.zero;
            Vector3? eye = null;
            if (EditorCamera.Instance != null && EditorCamera.Instance.cam != null)
            {
                // The camera on this side: mirror copies see the craft through the mirrored camera.
                Transform camera = EditorCamera.Instance.cam.transform;
                view = back.inverse.MultiplyVector(camera.forward);
                eye = back.inverse.MultiplyPoint3x4(camera.position);
            }

            RememberBeforePaint(overlay);
            overlay.PaintPath(worldPoints, PaintChannel, radius, paintStrength, stroke, hardness, selection, back, Shape, rights, ups,
                normals, view, SurfaceProjection, eye);
            if (stroke)
            {
                strokeOverlays.Add(overlay);
            }
        }

        // The renderer of a part at a renderer path (see RendererPath), or null.
        private static MeshRenderer RendererAt(Part part, string path)
        {
            foreach (MeshRenderer candidate in part.GetComponentsInChildren<MeshRenderer>())
            {
                if (candidate != null && candidate.gameObject.name != PaintOverlay.ObjectName
                    && FlightGlobals.GetPartUpwardsCached(candidate.gameObject) == part && RendererPath(candidate, part) == path)
                {
                    return candidate;
                }
            }
            return null;
        }

        private void CancelLine()
        {
            lineStartSet = false;
        }

        // Finds the visible part mesh under a screen point and the world point where the ray hits it.
        private bool TryPickAtScreen(Vector2 screenPoint, out MeshRenderer bestRenderer, out Vector3 bestPoint, Part fallbackPart = null)
        {
            Vector3 normal;
            return TryPickAtScreen(screenPoint, out bestRenderer, out bestPoint, out normal, fallbackPart);
        }

        // Also gives the surface normal at the point, in world space, facing the camera.
        private bool TryPickAtScreen(Vector2 screenPoint, out MeshRenderer bestRenderer, out Vector3 bestPoint, out Vector3 bestNormal,
            Part fallbackPart = null)
        {
            bestRenderer = null;
            bestPoint = Vector3.zero;
            bestNormal = Vector3.zero;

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
                Vector3 normal;
                if (MeshPicker.TryPick(ray, candidate, out point, out distance, out normal) && distance < bestDistance)
                {
                    bestDistance = distance;
                    bestPoint = point;
                    bestNormal = normal;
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
            Part part = FlightGlobals.GetPartUpwardsCached(target.gameObject);
            uint craftId;
            if (part != null && TryCurrentCraft(out craftId))
            {
                overlay.CraftId = craftId;
                overlay.PartKey = PartKey(part);
                overlay.RendererPath = RendererPath(target, part);
                PaintCache.TryLoadMask(overlay);
            }
            overlays[target] = overlay;
            return overlay;
        }

        // A part's key in the paint cache: its craftID (the number after the part name in the craft file) and its part
        // name. KSP reads the craftID from the craft file on every load, keeps it when other parts are added or removed,
        // and gives copied and new parts a new one. A launched vessel is built from the same craft data, so its parts have
        // the same craftIDs. The persistentId is not used, because KSP changes it while the editor is open.
        internal static string PartKey(Part part)
        {
            return part.craftID + "@" + part.partName;
        }

        // The path of a renderer inside its part, used as its key in the paint cache. A name that several siblings share
        // gets "#n", its place among those siblings, so each of them has its own mask. The model is built from the part's
        // prefab, so the order is the same in the editor and in flight. Unique names stay as they are.
        internal static string RendererPath(MeshRenderer renderer, Part part)
        {
            var names = new List<string>();
            Transform t = renderer.transform;
            while (t != null && t != part.transform)
            {
                names.Add(t.name + SiblingSuffix(t));
                t = t.parent;
            }
            names.Reverse();
            return string.Join("/", names.ToArray());
        }

        private static string SiblingSuffix(Transform t)
        {
            Transform parent = t.parent;
            if (parent == null)
            {
                return "";
            }

            int sameName = 0;
            int place = 0;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform sibling = parent.GetChild(i);
                if (sibling.name != t.name)
                {
                    continue;
                }
                if (sibling == t)
                {
                    place = sameName;
                }
                sameName++;
            }
            return sameName > 1 ? "#" + place : "";
        }

        // Writes the masks that changed since they were last saved, and the palette.
        private void SaveDirty()
        {
            bool any = false;
            foreach (PaintOverlay overlay in overlays.Values)
            {
                if (overlay != null && overlay.Dirty && overlay.RendererPath != null)
                {
                    PaintCache.SaveMask(overlay);
                    overlay.ClearDirty();
                    any = true;
                }
            }
            uint craftId;
            if (any && TryCurrentCraft(out craftId))
            {
                PaintCache.SavePalette(PaintCache.CraftFolder(craftId), palette);
                PaintCache.Trim(craftId, VesselPainterSettings.MaxCachedCrafts);
            }
        }

        // Loads the palette and the paint of every cached part that is in the ship.
        private void RestoreFromCache()
        {
            uint craftId;
            if (!TryCurrentCraft(out craftId))
            {
                return;
            }

            // The craft's own colours, or the old shared palette. A craft with neither keeps the current colours.
            if (PaintCache.TryLoadPalette(PaintCache.CraftFolder(craftId), palette))
            {
                ApplyPalette();
            }

            PaintCache.Touch(craftId);
            if (!PaintCache.HasAnyMask(craftId))
            {
                return;
            }

            var restored = new List<PaintOverlay>();
            foreach (Part part in EditorLogic.fetch.ship.Parts)
            {
                if (part == null)
                {
                    continue;
                }

                string key = PartKey(part);
                foreach (MeshRenderer renderer in part.GetComponentsInChildren<MeshRenderer>())
                {
                    if (renderer == null || renderer.gameObject.name == PaintOverlay.ObjectName || !MeshPicker.IsReadable(renderer))
                    {
                        continue;
                    }

                    bool cached = PaintCache.HasMask(craftId, key, RendererPath(renderer, part));
                    if (cached)
                    {
                        PaintOverlay restoredOverlay = GetOrCreateOverlay(renderer);
                        if (restoredOverlay != null)
                        {
                            restored.Add(restoredOverlay);
                        }
                    }
                }
            }

            StartCoroutine(RefreshRestored(restored));
        }

        // Re-sends the restored masks at the end of the frame, after the parts are set up. By then the parts of the
        // previous craft are destroyed, so their overlays are removed too.
        private IEnumerator RefreshRestored(List<PaintOverlay> restored)
        {
            yield return new WaitForEndOfFrame();
            PruneDestroyed();
            foreach (PaintOverlay overlay in restored)
            {
                if (overlay != null)
                {
                    overlay.Refresh(palette);
                }
            }
        }

        private IEnumerator PruneAfterFrame()
        {
            yield return new WaitForEndOfFrame();
            PruneDestroyed();
        }

        // Frees the mesh copy, material and mask of overlays whose part is gone (deleted, or replaced by a load, a new
        // craft or KSP's undo). Unsaved paint is written first. Undo steps that refer to them are dropped.
        private void PruneDestroyed()
        {
            var gone = new List<KeyValuePair<MeshRenderer, PaintOverlay>>();
            foreach (KeyValuePair<MeshRenderer, PaintOverlay> pair in overlays)
            {
                if (pair.Key == null || pair.Value == null || pair.Value.Source == null)
                {
                    gone.Add(pair);
                }
            }
            if (gone.Count == 0)
            {
                return;
            }

            SaveDirty();
            foreach (KeyValuePair<MeshRenderer, PaintOverlay> pair in gone)
            {
                overlays.Remove(pair.Key);
                if (pair.Value == null)
                {
                    continue;
                }

                undoBefore.Remove(pair.Value);
                strokeOverlays.Remove(pair.Value);
                foreach (Dictionary<PaintOverlay, Color32[]> step in undoSteps)
                {
                    step.Remove(pair.Value);
                }
                pair.Value.Destroy();
            }
            undoSteps.RemoveAll(step => step.Count == 0);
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
            GameEvents.onEditorLoad.Remove(OnEditorLoad);
            GameEvents.onEditorUndo.Remove(OnEditorUndoRedo);
            GameEvents.onEditorRedo.Remove(OnEditorUndoRedo);
            GameEvents.onEditorShipModified.Remove(OnEditorShipModified);
            GameEvents.onEditorPartEvent.Remove(OnEditorPartEvent);
            GameEvents.onEditorRestart.Remove(OnEditorRestart);
            GameEvents.onAboutToSaveShip.Remove(OnAboutToSaveShip);
            GameEvents.onEditorVariantApplied.Remove(OnVariantApplied);
            GameEvents.onGUIApplicationLauncherReady.Remove(AddToolbarButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(OnToolbarDestroyed);
            if (toolbarButton != null && ApplicationLauncher.Instance != null)
            {
                ApplicationLauncher.Instance.RemoveModApplication(toolbarButton);
            }
            toolbarButton = null;
            SaveDirty();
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
