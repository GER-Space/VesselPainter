using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VesselPainter.Paint
{
    // Loaded once per game session and kept across scene changes, so the handler's event subscriptions stay in place.
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class FlightPaint : MonoBehaviour
    {
        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            FlightPaintHandler.Initialize();
        }
    }

    // Applies paint to vessels in flight. A launch copies the craft's paint from the editor cache into flight folders kept
    // by part persistentId, which a saved game keeps, so the paint is found again when the game is loaded.
    internal class FlightPaintHandler
    {
        private static FlightPaintHandler instance;

        // Set when the editor switches to flight with a craft, which is a launch. The next vessel created in flight with
        // parts is that craft's vessel; its parts carry the craft's craftIDs, which give the paint keys in the cache.
        private bool launchPending;
        private uint launchCraftId;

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
            GameEvents.onGameSceneLoadRequested.Add(instance.OnSceneLoadRequested);
            // A launch creates its vessel without loading it (Vessel.Initialize), so both events are needed.
            GameEvents.onVesselCreate.Add(instance.OnVesselCreated);
            GameEvents.onVesselLoaded.Add(instance.OnVesselLoaded);
        }

        private void OnSceneLoadRequested(GameScenes scene)
        {
            if (HighLogic.LoadedSceneIsEditor && scene == GameScenes.FLIGHT && EditorLogic.fetch != null && EditorLogic.fetch.ship != null)
            {
                launchPending = true;
                launchCraftId = EditorLogic.fetch.ship.persistentId;
                Log.UserInfo("flight: launch of craft " + launchCraftId + " requested");
            }
            else
            {
                launchPending = false;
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
            // A vessel loaded from a saved game is created before its parts exist; its paint is applied when it loads.
            if (vessel == null || !HighLogic.LoadedSceneIsFlight || vessel.parts == null || vessel.parts.Count == 0)
            {
                return;
            }

            Log.UserInfo("flight: vessel " + vessel.vesselName + " " + vessel.persistentId + " " + how + ", " + vessel.parts.Count + " parts");
            if (launchPending && how == "created")
            {
                launchPending = false;
                CopyLaunchPaint(vessel, launchCraftId);
            }
            RestoreVessel(vessel);
        }

        // Copies the craft's paint from the editor cache into the flight folders of the launched vessel's parts.
        private void CopyLaunchPaint(Vessel vessel, uint craftId)
        {
            int copied = 0;
            int paintedParts = 0;
            foreach (Part part in vessel.parts)
            {
                if (part == null)
                {
                    continue;
                }

                // A folder left by an earlier vessel whose part had the same persistentId must not paint this part.
                string partFolder = PaintCache.FlightPartFolder(part.persistentId);
                if (Directory.Exists(partFolder))
                {
                    Directory.Delete(partFolder, true);
                }

                string key = PaintTool.PartKey(part);
                bool painted = false;
                foreach (MeshRenderer renderer in part.GetComponentsInChildren<MeshRenderer>())
                {
                    if (renderer == null || renderer.gameObject.name == PaintOverlay.ObjectName)
                    {
                        continue;
                    }

                    string rendererPath = PaintTool.RendererPath(renderer, part);
                    string source = PaintCache.MaskPath(craftId, key, rendererPath);
                    if (!File.Exists(source))
                    {
                        continue;
                    }

                    string target = PaintCache.FlightMaskPath(part.persistentId, rendererPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(source, target, true);
                    copied++;
                    painted = true;
                }
                if (painted)
                {
                    paintedParts++;
                }
            }

            Log.UserInfo("flight: launch of craft " + craftId + " as " + vessel.vesselName + ": copied " + copied + " paint masks on "
                + paintedParts + " parts (cache folder exists " + Directory.Exists(PaintCache.CraftFolder(craftId)) + ")");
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
