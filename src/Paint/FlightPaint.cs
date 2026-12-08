using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VesselPainter.Paint
{
    // Paint on vessels in flight.
    // At launch, the craft's paint is copied into Cache/Flight/<part persistentId>/, keyed by each part's id in the flight.
    // The flight save keeps those ids, so later loads of the vessel, including from a saved game, find the same folders.
    [KSPAddon(KSPAddon.Startup.EveryScene, false)]
    public class FlightPaint : MonoBehaviour
    {
        // The craft in the editor, as of its last change: each part keyed by the Part object, and the craft's id.
        // A launch uses the same Part objects, so the key does not depend on the order of the vessel's parts.
        // GameEvents.OnVesselRollout is not fired in KSP 1.12, so the editor's ship-modified event is used instead.
        private static readonly Dictionary<Part, string> rolloutKeys = new Dictionary<Part, string>();
        private static uint rolloutCraftId;

        private readonly Dictionary<MeshRenderer, PaintOverlay> overlays = new Dictionary<MeshRenderer, PaintOverlay>();
        private readonly HashSet<Vessel> handledVessels = new HashSet<Vessel>();
        private readonly Color[] palette =
        {
            new Color(0.85f, 0.15f, 0.15f),
            new Color(0.15f, 0.65f, 0.25f),
            new Color(0.15f, 0.35f, 0.85f),
            new Color(0.95f, 0.85f, 0.15f)
        };

        private void Start()
        {
            PaintCache.TryLoadPalette(palette);
            GameEvents.onEditorShipModified.Add(OnEditorShipModified);
        }

        private void OnDestroy()
        {
            GameEvents.onEditorShipModified.Remove(OnEditorShipModified);
        }

        // Not static: GameEvents.Add needs an instance method, a static one throws a NullReferenceException.
        private void OnEditorShipModified(ShipConstruct ship)
        {
            if (!HighLogic.LoadedSceneIsEditor || ship == null)
            {
                return;
            }

            rolloutKeys.Clear();
            rolloutCraftId = ship.persistentId;
            List<Part> parts = ship.Parts;
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i] != null)
                {
                    rolloutKeys[parts[i]] = PaintTool.PartKey(i, parts[i]);
                }
            }
        }

        // Vessels are found by checking the flight each frame, not by the vessel-loaded event: this instance can start
        // after the launching vessel has already loaded, and the event would be missed.
        private void Update()
        {
            if (!HighLogic.LoadedSceneIsFlight || FlightGlobals.Vessels == null)
            {
                return;
            }

            foreach (Vessel vessel in FlightGlobals.Vessels)
            {
                if (vessel == null || vessel.parts == null || vessel.parts.Count == 0 || handledVessels.Contains(vessel))
                {
                    continue;
                }

                handledVessels.Add(vessel);
                Log.UserInfo("flight: vessel " + vessel.vesselName + " " + vessel.persistentId + " loaded");
                CopyLaunchPaint(vessel);
                RestoreVessel(vessel);
            }
        }

        // Copies the paint of the rolled-out craft into the flight folders, if this vessel is that craft's launch.
        private static void CopyLaunchPaint(Vessel vessel)
        {
            bool launch = false;
            foreach (Part part in vessel.parts)
            {
                if (part != null && rolloutKeys.ContainsKey(part))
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
                if (part == null || !rolloutKeys.TryGetValue(part, out key))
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
                    string source = PaintCache.MaskPath(rolloutCraftId, key, rendererPath);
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

            rolloutKeys.Clear();
            Log.UserInfo("flight: copied " + copied + " paint masks for a launch of craft " + vessel.persistentId);
        }

        // Puts the flight paint back on every renderer of the vessel that has a flight mask.
        private void RestoreVessel(Vessel vessel)
        {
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

                    PaintOverlay overlay = GetOrCreateOverlay(renderer);
                    if (overlay != null)
                    {
                        overlay.LoadMask(File.ReadAllBytes(file));
                        restored++;
                    }
                }
            }

            if (restored > 0)
            {
                Log.UserInfo("flight: restored paint on " + restored + " renderers of " + vessel.vesselName);
            }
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
    }
}
