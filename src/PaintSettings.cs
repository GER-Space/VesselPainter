using System.Globalization;
using System.IO;

namespace VesselPainter
{
    // Settings for the mod, read from GameData/VesselPainter/settings.cfg. Lines look like "MaxCachedCrafts = 100".
    // Missing or invalid values keep their defaults. The settings menu can bind to these fields later.
    public static class PaintSettings
    {
        private const string RelativePath = "GameData/VesselPainter/settings.cfg";
        public const int DefaultMaxCachedCrafts = 100;

        // How many crafts keep their paint in the cache. The least recently used craft is removed first.
        public static int MaxCachedCrafts = DefaultMaxCachedCrafts;

        public static void Load()
        {
            string path = Path.Combine(KSPUtil.ApplicationRootPath, RelativePath);
            if (!File.Exists(path))
            {
                return;
            }

            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                int equals = line.IndexOf('=');
                if (equals < 0)
                {
                    continue;
                }

                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                int number;
                if (key == "MaxCachedCrafts" && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) && number >= 1)
                {
                    MaxCachedCrafts = number;
                }
            }
        }
    }
}
