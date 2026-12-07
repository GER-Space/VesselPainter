using UnityEngine;
using VesselPainter.Paint;

namespace VesselPainter
{
    // Loads in the VAB and SPH and attaches the paint tool.
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class VesselPainterAddon : MonoBehaviour
    {
        private void Start()
        {
            gameObject.AddComponent<PaintTool>();
            Log.UserInfo("editor addon started");
        }
    }
}
