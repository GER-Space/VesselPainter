using UnityEngine;

namespace VesselPainter.Paint
{
    // Loads the paint shader from the AssetBundle shipped in GameData for the platform KSP runs on. The bundles are built
    // in the Unity editor by Unity/Editor/VesselPainterBundleBuilder.cs from the Shaders folder, one per platform.
    public static class OverlayShader
    {
        public const string ShaderName = "Hidden/VesselPainter/PaintMask";
        public const string BundleFolder = "GameData/VesselPainter/Shaders/";
        // Bundle from versions before the per-platform bundles (Windows only), used when the platform's bundle is missing.
        public const string OldBundleName = "vesselpainter.bundle";

        private static string PlatformBundleName
        {
            get
            {
                switch (Application.platform)
                {
                    case RuntimePlatform.OSXPlayer:
                        return "vesselpainter-macos.bundle";
                    case RuntimePlatform.LinuxPlayer:
                        return "vesselpainter-linux.bundle";
                    default:
                        return "vesselpainter-windows.bundle";
                }
            }
        }

        private static Shader cached;
        private static bool failed;

        public static Shader Get()
        {
            if (cached != null || failed)
            {
                return cached;
            }

            string path = KSPUtil.ApplicationRootPath + BundleFolder + PlatformBundleName;
            if (!System.IO.File.Exists(path) && System.IO.File.Exists(KSPUtil.ApplicationRootPath + BundleFolder + OldBundleName))
            {
                path = KSPUtil.ApplicationRootPath + BundleFolder + OldBundleName;
            }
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
