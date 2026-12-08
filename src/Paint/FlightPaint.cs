using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VesselPainter.Paint
{
    // Starts the flight handler. The addon instance is destroyed when the scene changes, so the handler is kept
    // in a plain object instead, which keeps its event subscriptions in every scene.
    [KSPAddon(KSPAddon.Startup.EveryScene, false)]
    public class FlightPaint : MonoBehaviour
    {
        private void Start()
        {
            FlightPaintHandler.Initialize();
        }
    }

    // Applies paint to vessels as they load in flight, and records the craft's part keys in the editor so a launch
    // can copy its paint.
    internal class FlightPaintHandler
    {
        private static FlightPaintHandler instance;

        // Set in the editor from the craft as it last changed: each part keyed by the Part object, and the craft's id.
        // A launch uses the same Part objects, so the key does not depend on the order of the vessel's parts.
        private readonly Dictionary<Part, string> editorKeys = new Dictionary<Part, string>();
        private uint editorCraftId;

        // Overlays created in flight, by renderer. Entries for renderers that no longer exist are removed.
        private readonly Dictionary<MeshRenderer, PaintOverlay> flightOverlays = new Dictionary<MeshRenderer, PaintOverlay>();

        private FlightPaintHandler()
        {
        }

        public static void Initialize()
        {
            if (instance != null)
            {
                return;
            }

            instance = new FlightPaintHandler();
            // A launch saves the craft first (Auto-Saved Ship.craft), so the save event also records the part keys.
            // A craft that is only loaded and launched does not fire the ship-modified event.
            GameEvents.onEditorShipModified.Add(instance.OnEditorShipModified);
            GameEvents.onAboutToSaveShip.Add(instance.OnEditorShipModified);
            // A launch creates its vessel without loading it (Vessel.Initialize), so both events are needed.
            GameEvents.onVesselCreate.Add(instance.OnVesselCreated);
            GameEvents.onVesselLoaded.Add(instance.OnVesselLoaded);
        }

        private void OnEditorShipModified(ShipConstruct ship)
        {
            if (!HighLogic.LoadedSceneIsEditor || ship == null)
            {
                return;
            }

            editorKeys.Clear();
            editorCraftId = ship.persistentId;
            List<Part> parts = ship.Parts;
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i] != null)
                {
                    editorKeys[parts[i]] = PaintTool.PartKey(i, parts[i]);
                }
            }
        }

        private void OnVesselCreated(Vessel vessel)
        {
            Handle(vessel, "created");
        }

        private void OnVesselLoaded(Vessel vessel)
        {
            Handle(vessel, "loaded");
        }

        private void Handle(Vessel vessel, string how)
        {
            if (vessel == null || !HighLogic.LoadedSceneIsFlight)
            {
                return;
            }

            Log.UserInfo("flight: vessel " + vessel.vesselName + " " + vessel.persistentId + " " + how + ", " + (vessel.parts == null ? 0 : vessel.parts.Count) + " parts");
            CopyLaunchPaint(vessel);
            RestoreVessel(vessel);
        }

        // Copies the paint of the craft in the editor into the flight folders, if this vessel is that craft's launch.
        private void CopyLaunchPaint(Vessel vessel)
        {
            bool launch = false;
            foreach (Part part in vessel.parts)
            {
                if (part != null && editorKeys.ContainsKey(part))
                {
                    launch = true;
                    break;
                }
            }
            if (!launch)
            {
                return;
            }

            int copied = 0;
            foreach (Part part in vessel.parts)
            {
                string key;
                if (part == null || !editorKeys.TryGetValue(part, out key))
                {
                    continue;
                }

                foreach (MeshRenderer renderer in part.GetComponentsInChildren<MeshRenderer>())
                {
                    if (renderer == null)
                    {
                        continue;
                    }

                    string rendererPath = PaintTool.RendererPath(renderer, part);
                    string source = PaintCache.MaskPath(editorCraftId, key, rendererPath);
                    if (!File.Exists(source))
                    {
                        continue;
                    }

                    string target = PaintCache.FlightMaskPath(part.persistentId, rendererPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(source, target, true);
                    copied++;
                }
            }

            editorKeys.Clear();
            Log.UserInfo("flight: copied " + copied + " paint masks for a launch of craft " + vessel.persistentId);
        }

        // Puts the flight paint back on every renderer of the vessel that has a flight mask.
        private void RestoreVessel(Vessel vessel)
        {
            PruneDestroyed();

            Color[] palette = { new Color(0.85f, 0.15f, 0.15f), new Color(0.15f, 0.65f, 0.25f), new Color(0.15f, 0.35f, 0.85f), new Color(0.95f, 0.85f, 0.15f) };
            PaintCache.TryLoadPalette(palette);

            int restored = 0;
            foreach (Part part in vessel.parts)
            {
                if (part == null)
                {
                    continue;
                }

                foreach (MeshRenderer renderer in part.GetComponentsInChildren<MeshRenderer>())
                {
                    if (renderer == null || renderer.gameObject.name == PaintOverlay.ObjectName || !MeshPicker.IsReadable(renderer))
                    {
                        continue;
                    }

                    string file = PaintCache.FlightMaskPath(part.persistentId, PaintTool.RendererPath(renderer, part));
                    if (!File.Exists(file))
                    {
                        continue;
                    }

                    PaintOverlay overlay;
                    if (!flightOverlays.TryGetValue(renderer, out overlay))
                    {
                        Shader shader = OverlayShader.Get();
                        if (shader == null)
                        {
                            continue;
                        }

                        overlay = new PaintOverlay(renderer, shader, palette);
                        flightOverlays[renderer] = overlay;
                    }

                    overlay.LoadMask(File.ReadAllBytes(file));
                    restored++;
                }
            }

            Log.UserInfo("flight: restored paint on " + restored + " renderers of " + vessel.vesselName);
        }

        private void PruneDestroyed()
        {
            var gone = new List<MeshRenderer>();
            foreach (MeshRenderer renderer in flightOverlays.Keys)
            {
                if (renderer == null)
                {
                    gone.Add(renderer);
                }
            }
            foreach (MeshRenderer renderer in gone)
            {
                flightOverlays.Remove(renderer);
            }
        }
    }
}
