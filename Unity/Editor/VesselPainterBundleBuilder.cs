using System.IO;
using UnityEditor;
using UnityEngine;

// Builds the VesselPainter overlay shader into an AssetBundle and copies it into a KSP install.
//
// Setup: put Shaders/PaintOverlay.shader and this file into a Unity project's Assets folder, in the Unity
// version that KSP uses (KSP 1.12 is Unity 2019.4). Then select the shader in the Project window and choose
// Assets > VesselPainter > Build Shader Bundle. The first time it asks for the KSP folder.
//
// Output: <KSP>/GameData/VesselPainter/Shaders/vesselpainter.bundle (Windows 64-bit).
public static class VesselPainterBundleBuilder
{
    private const string BundleFileName = "vesselpainter.bundle";
    private const string KspRootPrefKey = "VesselPainter.KSPRoot";
    private const string RequiredUnityPrefix = "2019.4";

    [MenuItem("Assets/VesselPainter/Build Shader Bundle")]
    private static void BuildShaderBundle()
    {
        if (!Application.unityVersion.StartsWith(RequiredUnityPrefix))
        {
            bool go = EditorUtility.DisplayDialog("VesselPainter",
                "This project uses Unity " + Application.unityVersion + ". KSP 1.12 uses Unity " + RequiredUnityPrefix +
                ".x, and a bundle from another version will not load in KSP. Build anyway?", "Build anyway", "Cancel");
            if (!go)
            {
                return;
            }
        }

        string kspRoot = EditorPrefs.GetString(KspRootPrefKey, @"C:\Git\Kerbal Space Program");
        if (!File.Exists(Path.Combine(kspRoot, @"KSP_x64_Data\Managed\Assembly-CSharp.dll")))
        {
            kspRoot = EditorUtility.OpenFolderPanel("Select the Kerbal Space Program folder", kspRoot, "");
            if (string.IsNullOrEmpty(kspRoot))
            {
                return;
            }
            EditorPrefs.SetString(KspRootPrefKey, kspRoot);
        }

        string[] shaderPaths = GetSelectedShaderPaths();
        if (shaderPaths.Length == 0)
        {
            EditorUtility.DisplayDialog("VesselPainter", "Select PaintOverlay.shader (or its folder) in the Project window first.", "OK");
            return;
        }

        // build into a temporary folder: BuildAssetBundles also writes a manifest, which the mod does not need
        string tempDir = Path.Combine(Path.GetTempPath(), "VesselPainterBundle");
        Directory.CreateDirectory(tempDir);

        AssetBundleBuild build = new AssetBundleBuild
        {
            assetBundleName = BundleFileName,
            assetNames = shaderPaths
        };

        BuildPipeline.BuildAssetBundles(tempDir, new[] { build }, BuildAssetBundleOptions.None, BuildTarget.StandaloneWindows64);

        string builtBundle = Path.Combine(tempDir, BundleFileName);
        if (!File.Exists(builtBundle))
        {
            EditorUtility.DisplayDialog("VesselPainter", "The bundle was not created. See the Console for details.", "OK");
            return;
        }

        string targetDir = Path.Combine(kspRoot, @"GameData\VesselPainter\Shaders");
        Directory.CreateDirectory(targetDir);
        File.Copy(builtBundle, Path.Combine(targetDir, BundleFileName), true);

        Debug.Log("VesselPainter: wrote " + Path.Combine(targetDir, BundleFileName));
        EditorUtility.DisplayDialog("VesselPainter", "Shader bundle written to:\n" + Path.Combine(targetDir, BundleFileName), "OK");
    }

    // The selected shader files, or the shader files inside a selected folder.
    private static string[] GetSelectedShaderPaths()
    {
        var paths = new System.Collections.Generic.List<string>();
        foreach (Object selected in Selection.GetFiltered(typeof(Object), SelectionMode.Assets))
        {
            string path = AssetDatabase.GetAssetPath(selected);
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }

            if (AssetDatabase.IsValidFolder(path))
            {
                foreach (string file in Directory.GetFiles(path, "*.shader"))
                {
                    paths.Add(file.Replace('\\', '/'));
                }
            }
            else if (path.EndsWith(".shader"))
            {
                paths.Add(path);
            }
        }
        return paths.ToArray();
    }
}
