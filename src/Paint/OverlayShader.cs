using UnityEngine;

namespace VesselPainter.Paint
{
    // Loads the overlay shader from the AssetBundle shipped in GameData. The bundle is built
    // in the Unity editor from Shaders/PaintOverlay.shader with the same Unity version as KSP.
    public static class OverlayShader
    {
        public const string ShaderName = "Hidden/VesselPainter/PaintOverlay";
        public const string BundleRelativePath = "GameData/VesselPainter/Shaders/vesselpainter.bundle";

        private static Shader cached;
        private static bool failed;

        public static Shader Get()
        {
            if (cached != null || failed)
            {
                return cached;
            }

            string path = KSPUtil.ApplicationRootPath + BundleRelativePath;
            AssetBundle bundle = AssetBundle.LoadFromFile(path);
            if (bundle == null)
            {
                failed = true;
                Log.UserWarning("shader bundle not found: " + path);
                return null;
            }

            cached = bundle.LoadAsset<Shader>(ShaderName);
            bundle.Unload(false);
            if (cached == null)
            {
                failed = true;
                Log.UserWarning("shader " + ShaderName + " is not in the bundle");
            }
            return cached;
        }
    }
}
