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

        // The save game whose flight paint was last cleaned up in this session.
        private string cleanedSave;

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
            GameEvents.onLevelWasLoadedGUIReady.Add(instance.OnSceneLoaded);
            // A launch creates its vessel without loading it (Vessel.Initialize), so both events are needed.
            GameEvents.onVesselCreate.Add(instance.OnVesselCreated);
            GameEvents.onVesselLoaded.Add(instance.OnVesselLoaded);
            GameEvents.onVariantApplied.Add(instance.OnVariantApplied);
        }

        private void OnSceneLoadRequested(GameScenes scene)
        {
            if (HighLogic.LoadedSceneIsEditor && scene == GameScenes.FLIGHT && EditorLogic.fetch != null && EditorLogic.fetch.ship != null)
            {
                launchPending = true;
                launchCraftId = EditorLogic.fetch.ship.persistentId;
                Log.UserInfo("flight: launch of craft " + launchCraftId + " requested");
            }
            else if (HighLogic.LoadedScene == GameScenes.SPACECENTER && scene == GameScenes.FLIGHT && TryLaunchCraftFromFile(out launchCraftId))
            {
                // Launch from the launch pad or runway dialog: FlightDriver.StartWithNewLaunch has set the craft file
                // before it requested the scene, and the craft's id is in that file.
                launchPending = true;
                Log.UserInfo("flight: launch of craft " + launchCraftId + " from the Space Center requested");
            }
            else
            {
                launchPending = false;
            }

            // Leaving flight destroys the vessels; free the overlays' meshes, materials and masks with them.
            if (HighLogic.LoadedSceneIsFlight)
            {
                DestroyAll();
            }
        }

        // Cleans up the flight paint once per save game and session, when the Space Center first loads. Every vessel
        // alive at that point is in persistent.sfs, so no paint a save can still load is removed.
        private void OnSceneLoaded(GameScenes scene)
        {
            if (scene != GameScenes.SPACECENTER || string.IsNullOrEmpty(HighLogic.SaveFolder) || HighLogic.SaveFolder == cleanedSave)
            {
                return;
            }

            cleanedSave = HighLogic.SaveFolder;
            int removed = PaintCache.CleanFlight();
            if (removed > 0)
            {
                Log.UserInfo("flight: removed the paint of " + removed + " parts that no save file of " + cleanedSave + " uses");
            }
        }

        // The persistentId of the craft file a new launch loads, which is the name of its folder in the paint cache.
        private static bool TryLaunchCraftFromFile(out uint craftId)
        {
            craftId = 0;
            string path = FlightDriver.newShipToLoadPath;
            if (FlightDriver.StartupBehaviour != FlightDriver.StartupBehaviours.NEW_FROM_FILE || string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return false;
            }

            ConfigNode craft = ConfigNode.Load(path);
            string value = craft != null ? craft.GetValue("persistentId") : null;
            return value != null && uint.TryParse(value, out craftId) && craftId != 0;
        }

        // A part variant can change the part's materials; the overlays take the new normal map and specular.
        private void OnVariantApplied(Part part, PartVariant variant)
        {
            if (!HighLogic.LoadedSceneIsFlight || part == null)
            {
                return;
            }

            foreach (KeyValuePair<MeshRenderer, PaintOverlay> pair in flightOverlays)
            {
                if (pair.Key != null && pair.Value != null && FlightGlobals.GetPartUpwardsCached(pair.Key.gameObject) == part)
                {
                    pair.Value.RefreshSurface();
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
            // The craft's colours go with each painted part, so later colour changes in the editor do not change this vessel.
            string paletteSource = PaintCache.ExistingPalettePath(PaintCache.CraftFolder(craftId));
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
                    if (paletteSource != null)
                    {
                        File.Copy(paletteSource, PaintCache.PalettePath(partFolder), true);
                    }
                }
            }

            Log.UserInfo("flight: launch of craft " + craftId + " as " + vessel.vesselName + ": copied " + copied + " paint masks on "
                + paintedParts + " parts (cache folder exists " + Directory.Exists(PaintCache.CraftFolder(craftId)) + ")");
        }

        // Puts the flight paint back on every renderer of the vessel that has a flight mask.
        private void RestoreVessel(Vessel vessel)
        {
            PruneDestroyed();

            int restored = 0;
            foreach (Part part in vessel.parts)
            {
                if (part == null)
                {
                    continue;
                }

                PaintCache.MoveOldFlightFolder(part.persistentId);
                if (!Directory.Exists(PaintCache.FlightPartFolder(part.persistentId)))
                {
                    continue;
                }

                // Each part keeps the colours of the craft it was launched with; docked vessels can differ.
                Color[] palette = DefaultPalette();
                PaintCache.TryLoadPalette(PaintCache.FlightPartFolder(part.persistentId), palette);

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
                    else
                    {
                        overlay.SetPalette(palette);
                    }

                    overlay.LoadMask(File.ReadAllBytes(file));
                    restored++;
                }
            }

            Log.UserInfo("flight: restored paint on " + restored + " renderers of " + vessel.vesselName);
        }

        private static Color[] DefaultPalette()
        {
            return new[] { new Color(0.85f, 0.15f, 0.15f), new Color(0.15f, 0.65f, 0.25f), new Color(0.15f, 0.35f, 0.85f), new Color(0.95f, 0.85f, 0.15f) };
        }

        // Frees the overlays of renderers that no longer exist, such as parts of a vessel that unloaded or was destroyed.
        private void PruneDestroyed()
        {
            var gone = new List<KeyValuePair<MeshRenderer, PaintOverlay>>();
            foreach (KeyValuePair<MeshRenderer, PaintOverlay> pair in flightOverlays)
            {
                if (pair.Key == null)
                {
                    gone.Add(pair);
                }
            }
            foreach (KeyValuePair<MeshRenderer, PaintOverlay> pair in gone)
            {
                flightOverlays.Remove(pair.Key);
                if (pair.Value != null)
                {
                    pair.Value.Destroy();
                }
            }
        }

        private void DestroyAll()
        {
            foreach (PaintOverlay overlay in flightOverlays.Values)
            {
                if (overlay != null)
                {
                    overlay.Destroy();
                }
            }
            flightOverlays.Clear();
        }
    }
}
