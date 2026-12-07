using UnityEngine;

namespace VesselPainter.Paint
{
    // Loads the overlay shader from the AssetBundle shipped in GameData. The bundle is built in the Unity
    // editor by Unity/Editor/VesselPainterBundleBuilder.cs from Shaders/PaintOverlay.shader.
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

            // Assets are looked up by file name, not by the shader's name inside the file, so take the shader
            // from the bundle by type and check its name.
            Shader[] shaders = bundle.LoadAllAssets<Shader>();
            bundle.Unload(false);

            foreach (Shader shader in shaders)
            {
                if (shader.name == ShaderName)
                {
                    cached = shader;
                    break;
                }
            }

            if (cached == null)
            {
                failed = true;
                Log.UserWarning("shader " + ShaderName + " is not in the bundle (found " + shaders.Length + " shader(s))");
            }
            return cached;
        }
    }
}
