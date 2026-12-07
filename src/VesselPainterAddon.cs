using UnityEngine;

namespace VesselPainter
{
    // Loads in the VAB and SPH. Painting code will hang off this later.
    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class VesselPainterAddon : MonoBehaviour
    {
        private void Start()
        {
            Log.UserInfo("editor addon started");
        }
    }
}
