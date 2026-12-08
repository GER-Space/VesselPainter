using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace VesselPainter.Paint
{
    // Paint is kept outside the craft file, in GameData/VesselPainter/PluginData/Cache/<craft persistentId>/.
    // Each mask is a PNG named <part key>@<renderer path>.png. A part key is the part's craftID and its part name
    // (see PaintTool.PartKey), because part persistentIds change while the editor is open. The four layer colours of a craft are kept in its folder
    // as palette.txt. Older versions kept one palette.txt in the cache folder for all crafts; it is still read as a fallback.
    // At most VesselPainterSettings.MaxCachedCrafts craft folders are kept; the least recently used ones are removed first.
    public static class PaintCache
    {
        private const string RelativeFolder = "GameData/VesselPainter/PluginData/Cache";
        private const string PaletteFile = "palette.txt";
        // Name of the craft file the paint in a craft folder belongs to, used to tell a copy saved under a new name.
        private const string CraftNameFile = "craft.txt";

        public static string Folder
        {
            get { return Path.Combine(KSPUtil.ApplicationRootPath, RelativeFolder); }
        }

        public static string CraftFolder(uint craftId)
        {
            return Path.Combine(Folder, craftId.ToString(CultureInfo.InvariantCulture));
        }

        public static string MaskPath(uint craftId, string partKey, string rendererPath)
        {
            return Path.Combine(CraftFolder(craftId), Sanitize(partKey + "@" + rendererPath) + ".png");
        }

        // Paint of a vessel in flight: copied when the craft launches, kept by the flight part's persistentId,
        // so it is found again when a saved game is loaded. Lives in Cache/Flight/<part persistentId>/.
        public static string FlightPartFolder(uint partId)
        {
            return Path.Combine(Path.Combine(Folder, "Flight"), partId.ToString(CultureInfo.InvariantCulture));
        }

        public static string FlightMaskPath(uint partId, string rendererPath)
        {
            return Path.Combine(FlightPartFolder(partId), Sanitize(rendererPath) + ".png");
        }

        public static bool HasMask(uint craftId, string partKey, string rendererPath)
        {
            return File.Exists(MaskPath(craftId, partKey, rendererPath));
        }

        public static void SaveMask(PaintOverlay overlay)
        {
            string folder = CraftFolder(overlay.CraftId);
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(MaskPath(overlay.CraftId, overlay.PartKey, overlay.RendererPath), overlay.EncodeMask());
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
        }

        public static bool TryLoadMask(PaintOverlay overlay)
        {
            string path = MaskPath(overlay.CraftId, overlay.PartKey, overlay.RendererPath);
            if (!File.Exists(path))
            {
                return false;
            }

            overlay.LoadMask(File.ReadAllBytes(path));
            return true;
        }

        public static string ReadCraftName(uint craftId)
        {
            string path = Path.Combine(CraftFolder(craftId), CraftNameFile);
            return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
        }

        public static void WriteCraftName(uint craftId, string name)
        {
            string folder = CraftFolder(craftId);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, CraftNameFile), name);
        }

        // Copies a craft's masks and palette to another craft id, for a craft saved as a copy under a new name.
        public static int CopyCraft(uint fromCraftId, uint toCraftId)
        {
            string from = CraftFolder(fromCraftId);
            string to = CraftFolder(toCraftId);
            if (!Directory.Exists(from))
            {
                return 0;
            }

            Directory.CreateDirectory(to);
            int copied = 0;
            foreach (string file in Directory.GetFiles(from))
            {
                if (Path.GetFileName(file) == CraftNameFile)
                {
                    continue;
                }
                File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
                copied++;
            }
            return copied;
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

        // True when the craft has at least one cached mask.
        public static bool HasAnyMask(uint craftId)
        {
            string folder = CraftFolder(craftId);
            return Directory.Exists(folder) && Directory.GetFiles(folder, "*.png").Length > 0;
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
                uint numericName;
                if (uint.TryParse(Path.GetFileName(dir), NumberStyles.Integer, CultureInfo.InvariantCulture, out numericName))
                {
                    crafts.Add(new DirectoryInfo(dir));
                }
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

        // Path of the palette of a craft or flight part folder, or of the old shared palette when folder is Folder.
        public static string PalettePath(string folder)
        {
            return Path.Combine(folder, PaletteFile);
        }

        public static void SavePalette(string folder, Color[] palette)
        {
            Directory.CreateDirectory(folder);
            var lines = new string[palette.Length];
            for (int i = 0; i < palette.Length; i++)
            {
                Color c = palette[i];
                lines[i] = c.r.ToString("R", CultureInfo.InvariantCulture) + " "
                    + c.g.ToString("R", CultureInfo.InvariantCulture) + " "
                    + c.b.ToString("R", CultureInfo.InvariantCulture) + " "
                    + c.a.ToString("R", CultureInfo.InvariantCulture);
            }
            File.WriteAllLines(PalettePath(folder), lines);
        }

        // Fills palette from the palette in folder, or else from the old shared palette. Only a full, readable palette is used.
        public static bool TryLoadPalette(string folder, Color[] palette)
        {
            return TryLoadPaletteFile(PalettePath(folder), palette) || TryLoadPaletteFile(PalettePath(Folder), palette);
        }

        // The palette file to copy with a launch: the craft's own, or the old shared one, or null when there is none.
        public static string ExistingPalettePath(string folder)
        {
            if (File.Exists(PalettePath(folder)))
            {
                return PalettePath(folder);
            }
            return File.Exists(PalettePath(Folder)) ? PalettePath(Folder) : null;
        }

        private static bool TryLoadPaletteFile(string path, Color[] palette)
        {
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
