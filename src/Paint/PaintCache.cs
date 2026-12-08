using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace VesselPainter.Paint
{
    // Paint is kept outside the craft file, in GameData/VesselPainter/PluginData/Cache/<craft persistentId>/.
    // Each mask is a PNG named <part persistentId>_<renderer path>.png. The four layer colours are kept in palette.txt.
    // At most VesselPainterSettings.MaxCachedCrafts craft folders are kept; the least recently used ones are removed first.
    public static class PaintCache
    {
        private const string RelativeFolder = "GameData/VesselPainter/PluginData/Cache";
        private const string PaletteFile = "palette.txt";

        public static string Folder
        {
            get { return Path.Combine(KSPUtil.ApplicationRootPath, RelativeFolder); }
        }

        public static string CraftFolder(uint craftId)
        {
            return Path.Combine(Folder, craftId.ToString(CultureInfo.InvariantCulture));
        }

        public static string MaskPath(uint craftId, uint partId, string rendererPath)
        {
            return Path.Combine(CraftFolder(craftId), partId + "_" + Sanitize(rendererPath) + ".png");
        }

        public static bool HasMask(uint craftId, uint partId, string rendererPath)
        {
            return File.Exists(MaskPath(craftId, partId, rendererPath));
        }

        public static void SaveMask(PaintOverlay overlay)
        {
            string folder = CraftFolder(overlay.CraftId);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(MaskPath(overlay.CraftId, overlay.PartId, overlay.RendererPath), overlay.EncodeMask());
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
        }

        public static bool TryLoadMask(PaintOverlay overlay)
        {
            string path = MaskPath(overlay.CraftId, overlay.PartId, overlay.RendererPath);
            if (!File.Exists(path))
            {
                return false;
            }

            overlay.LoadMask(File.ReadAllBytes(path));
            return true;
        }

        // Marks a craft as used now, so it is the last to be removed.
        public static void Touch(uint craftId)
        {
            string folder = CraftFolder(craftId);
            if (Directory.Exists(folder))
            {
                Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
            }
        }

        // persistentIds of the parts of one craft that have a cached mask.
        public static HashSet<uint> CachedPartIds(uint craftId)
        {
            var ids = new HashSet<uint>();
            string folder = CraftFolder(craftId);
            if (!Directory.Exists(folder))
            {
                return ids;
            }

            foreach (string file in Directory.GetFiles(folder, "*.png"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                int underscore = name.IndexOf('_');
                uint id;
                if (underscore > 0 && uint.TryParse(name.Substring(0, underscore), out id))
                {
                    ids.Add(id);
                }
            }
            return ids;
        }

        // Removes the least recently used craft folders until no more than maxCrafts remain. The current craft is kept.
        public static void Trim(uint keepCraftId, int maxCrafts)
        {
            if (!Directory.Exists(Folder) || maxCrafts < 1)
            {
                return;
            }

            var crafts = new List<DirectoryInfo>();
            foreach (string dir in Directory.GetDirectories(Folder))
            {
                crafts.Add(new DirectoryInfo(dir));
            }

            int excess = crafts.Count - maxCrafts;
            if (excess <= 0)
            {
                return;
            }

            string keep = keepCraftId.ToString(CultureInfo.InvariantCulture);
            crafts.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
            foreach (DirectoryInfo dir in crafts)
            {
                if (excess <= 0)
                {
                    break;
                }
                if (dir.Name == keep)
                {
                    continue;
                }

                try
                {
                    dir.Delete(true);
                    excess--;
                }
                catch (IOException e)
                {
                    Log.UserWarning("could not remove cached paint " + dir.FullName + ": " + e.Message);
                }
            }
        }

        public static void SavePalette(Color[] palette)
        {
            Directory.CreateDirectory(Folder);
            var lines = new string[palette.Length];
            for (int i = 0; i < palette.Length; i++)
            {
                Color c = palette[i];
                lines[i] = c.r.ToString("R", CultureInfo.InvariantCulture) + " "
                    + c.g.ToString("R", CultureInfo.InvariantCulture) + " "
                    + c.b.ToString("R", CultureInfo.InvariantCulture) + " "
                    + c.a.ToString("R", CultureInfo.InvariantCulture);
            }
            File.WriteAllLines(Path.Combine(Folder, PaletteFile), lines);
        }

        // Fills palette only when the file holds a full, readable palette.
        public static bool TryLoadPalette(Color[] palette)
        {
            string path = Path.Combine(Folder, PaletteFile);
            if (!File.Exists(path))
            {
                return false;
            }

            string[] lines = File.ReadAllLines(path);
            if (lines.Length < palette.Length)
            {
                return false;
            }

            var loaded = new Color[palette.Length];
            for (int i = 0; i < palette.Length; i++)
            {
                string[] parts = lines[i].Split(' ');
                float r, g, b, a;
                if (parts.Length != 4
                    || !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out r)
                    || !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out g)
                    || !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out b)
                    || !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out a))
                {
                    return false;
                }
                loaded[i] = new Color(r, g, b, a);
            }

            Array.Copy(loaded, palette, palette.Length);
            return true;
        }

        private static string Sanitize(string rendererPath)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            string safe = rendererPath.Replace('/', '.');
            foreach (char c in invalid)
            {
                safe = safe.Replace(c, '_');
            }
            return safe;
        }
    }
}
