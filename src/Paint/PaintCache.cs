using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace VesselPainter.Paint
{
    // Paint is kept outside the craft file, in GameData/VesselPainter/PluginData/Cache. Each mask is a PNG named
    // <part persistentId>_<renderer path>.png, so it is found again when the same part is loaded in the editor.
    // The four layer colours are kept in palette.txt.
    public static class PaintCache
    {
        private const string RelativeFolder = "GameData/VesselPainter/PluginData/Cache";
        private const string PaletteFile = "palette.txt";

        public static string Folder
        {
            get { return Path.Combine(KSPUtil.ApplicationRootPath, RelativeFolder); }
        }

        public static string MaskPath(uint partId, string rendererPath)
        {
            return Path.Combine(Folder, partId + "_" + Sanitize(rendererPath) + ".png");
        }

        public static bool HasMask(uint partId, string rendererPath)
        {
            return File.Exists(MaskPath(partId, rendererPath));
        }

        public static void SaveMask(PaintOverlay overlay)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(MaskPath(overlay.PartId, overlay.RendererPath), overlay.EncodeMask());
        }

        public static bool TryLoadMask(PaintOverlay overlay)
        {
            string path = MaskPath(overlay.PartId, overlay.RendererPath);
            if (!File.Exists(path))
            {
                return false;
            }

            overlay.LoadMask(File.ReadAllBytes(path));
            return true;
        }

        // persistentIds of all parts that have a cached mask.
        public static HashSet<uint> CachedPartIds()
        {
            var ids = new HashSet<uint>();
            if (!Directory.Exists(Folder))
            {
                return ids;
            }

            foreach (string file in Directory.GetFiles(Folder, "*.png"))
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

            System.Array.Copy(loaded, palette, palette.Length);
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
