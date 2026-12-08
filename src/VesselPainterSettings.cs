using UnityEngine;

namespace VesselPainter
{
    // The VesselPainter page in the KSP game settings menu (Difficulty/Settings, section "VesselPainter").
    public class VesselPainterSettings : GameParameters.CustomParameterNode
    {
        public const int DefaultMaxCachedCrafts = 100;

        public override string Title { get { return "Paint Settings"; } }
        public override string DisplaySection { get { return "VesselPainter"; } }
        public override string Section { get { return "VesselPainter"; } }
        public override int SectionOrder { get { return 0; } }
        public override GameParameters.GameMode GameMode { get { return GameParameters.GameMode.ANY; } }
        public override bool HasPresets { get { return false; } }

        [GameParameters.CustomIntParameterUI("Max cached crafts",
            toolTip = "How many crafts keep their paint. The least recently used craft is removed first.",
            minValue = 10, maxValue = 500, stepSize = 10, displayFormat = "N0")]
        public int maxCachedCrafts = DefaultMaxCachedCrafts;

        // Value from the current game's settings, or the default when no game is loaded.
        public static int MaxCachedCrafts
        {
            get
            {
                if (HighLogic.CurrentGame == null)
                {
                    return DefaultMaxCachedCrafts;
                }

                VesselPainterSettings settings = HighLogic.CurrentGame.Parameters.CustomParams<VesselPainterSettings>();
                return settings != null ? Mathf.Max(1, settings.maxCachedCrafts) : DefaultMaxCachedCrafts;
            }
        }
    }
}
