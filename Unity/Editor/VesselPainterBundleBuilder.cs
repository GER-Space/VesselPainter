using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// Builds the VesselPainter overlay shader into one AssetBundle per platform KSP runs on (Windows, macOS, Linux) and
// writes them into the VesselPainter Git folder, where build.sh copies them into KSP with the rest of GameData.
//
// Setup: put this file into an Editor folder of a Unity project in the Unity version that KSP uses (KSP 1.12 is
// Unity 2019.4), with Mac Build Support and Linux Build Support installed (Unity Hub, Installs, Add modules).
// Then choose Assets > VesselPainter > Build Shader Bundles. The first time it asks for the VesselPainter Git folder.
//
// The shader source is taken from <Git folder>/Shaders/PaintMask.shader and copied into this project
// (Assets/VesselPainter/Shaders) before every build, so there is nothing to copy by hand.
//
// Output, in <Git folder>/GameData/VesselPainter/Shaders:
//   vesselpainter-windows.bundle   Direct3D 11 and OpenGL Core (KSP started with -force-glcore)
//   vesselpainter-macos.bundle     Metal and OpenGL Core
//   vesselpainter-linux.bundle     OpenGL Core and Vulkan
// The mod loads the one for the platform it runs on (see OverlayShader.cs).
public static class VesselPainterBundleBuilder
{
    private const string RepoRootPrefKey = "VesselPainter.RepoRoot";
    private const string DefaultRepoRoot = @"C:\Git\VesselPainter";
    private const string RequiredUnityPrefix = "2019.4";
    private const string ShaderSource = "Shaders/PaintMask.shader";
    private const string ProjectShaderFolder = "Assets/VesselPainter/Shaders";
    private const string OutputFolder = "GameData/VesselPainter/Shaders";

    private struct Platform
    {
        public string Name;
        public string BundleName;
        public BuildTarget Target;
        public GraphicsDeviceType[] GraphicsApis;
    }

    private static readonly Platform[] Platforms =
    {
        new Platform
        {
            Name = "Windows",
            BundleName = "vesselpainter-windows.bundle",
            Target = BuildTarget.StandaloneWindows64,
            GraphicsApis = new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.OpenGLCore }
        },
        new Platform
        {
            Name = "macOS",
            BundleName = "vesselpainter-macos.bundle",
            Target = BuildTarget.StandaloneOSX,
            GraphicsApis = new[] { GraphicsDeviceType.Metal, GraphicsDeviceType.OpenGLCore }
        },
        new Platform
        {
            Name = "Linux",
            BundleName = "vesselpainter-linux.bundle",
            Target = BuildTarget.StandaloneLinux64,
            GraphicsApis = new[] { GraphicsDeviceType.OpenGLCore, GraphicsDeviceType.Vulkan }
        }
    };

    [MenuItem("Assets/VesselPainter/Build Shader Bundles")]
    private static void BuildShaderBundles()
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

        string repoRoot = RepoRoot(false);
        if (repoRoot == null)
        {
            return;
        }

        string shaderPath = CopyShaderIntoProject(repoRoot);
        if (shaderPath == null)
        {
            return;
        }

        string outputDir = Path.Combine(repoRoot, OutputFolder);
        Directory.CreateDirectory(outputDir);

        var written = new List<string>();
        var skipped = new List<string>();
        foreach (Platform platform in Platforms)
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, platform.Target))
            {
                skipped.Add(platform.Name + " (install " + platform.Name + " Build Support in Unity Hub)");
                continue;
            }

            EditorUtility.DisplayProgressBar("VesselPainter", "Building the " + platform.Name + " shader bundle", 0.5f);
            try
            {
                if (BuildOne(platform, shaderPath, outputDir))
                {
                    written.Add(platform.BundleName);
                }
                else
                {
                    skipped.Add(platform.Name + " (build failed, see the Console)");
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        string message = "Written to " + outputDir + ":\n  " + (written.Count > 0 ? string.Join("\n  ", written.ToArray()) : "nothing");
        if (skipped.Count > 0)
        {
            message += "\n\nNot built:\n  " + string.Join("\n  ", skipped.ToArray());
        }
        Debug.Log("VesselPainter: " + message.Replace("\n", " "));
        EditorUtility.DisplayDialog("VesselPainter", message, "OK");
    }

    [MenuItem("Assets/VesselPainter/Choose Git Folder")]
    private static void ChooseRepoRoot()
    {
        RepoRoot(true);
    }

    // Builds the bundle for one platform with that platform's graphics APIs, then puts the project's settings back.
    private static bool BuildOne(Platform platform, string shaderPath, string outputDir)
    {
        bool autoApis = PlayerSettings.GetUseDefaultGraphicsAPIs(platform.Target);
        GraphicsDeviceType[] previousApis = PlayerSettings.GetGraphicsAPIs(platform.Target);

        // Build into a temporary folder: BuildAssetBundles also writes a manifest, which the mod does not need.
        string tempDir = Path.Combine(Path.GetTempPath(), "VesselPainterBundle-" + platform.Name);
        if (Directory.Exists(tempDir))
        {
            Directory.Delete(tempDir, true);
        }
        Directory.CreateDirectory(tempDir);

        try
        {
            PlayerSettings.SetUseDefaultGraphicsAPIs(platform.Target, false);
            PlayerSettings.SetGraphicsAPIs(platform.Target, platform.GraphicsApis);

            var build = new AssetBundleBuild
            {
                assetBundleName = platform.BundleName,
                assetNames = new[] { shaderPath }
            };
            BuildPipeline.BuildAssetBundles(tempDir, new[] { build }, BuildAssetBundleOptions.None, platform.Target);
        }
        finally
        {
            PlayerSettings.SetGraphicsAPIs(platform.Target, previousApis);
            PlayerSettings.SetUseDefaultGraphicsAPIs(platform.Target, autoApis);
        }

        string built = Path.Combine(tempDir, platform.BundleName);
        if (!File.Exists(built))
        {
            return false;
        }

        File.Copy(built, Path.Combine(outputDir, platform.BundleName), true);
        return true;
    }

    // Copies the shader from the Git folder into this project and imports it; returns its asset path, or null.
    private static string CopyShaderIntoProject(string repoRoot)
    {
        string source = Path.Combine(repoRoot, ShaderSource);
        if (!File.Exists(source))
        {
            EditorUtility.DisplayDialog("VesselPainter", "The shader was not found:\n" + source, "OK");
            return null;
        }

        string projectRoot = Path.GetDirectoryName(Application.dataPath);
        Directory.CreateDirectory(Path.Combine(projectRoot, ProjectShaderFolder));
        string assetPath = ProjectShaderFolder + "/" + Path.GetFileName(source);
        File.Copy(source, Path.Combine(projectRoot, assetPath), true);
        AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
        return assetPath;
    }

    // The VesselPainter Git folder, recognised by its shader source. Asks for it when it is not known yet or when asked.
    private static string RepoRoot(bool ask)
    {
        string repoRoot = EditorPrefs.GetString(RepoRootPrefKey, DefaultRepoRoot);
        if (!ask && File.Exists(Path.Combine(repoRoot, ShaderSource)))
        {
            return repoRoot;
        }

        repoRoot = EditorUtility.OpenFolderPanel("Select the VesselPainter Git folder", repoRoot, "");
        if (string.IsNullOrEmpty(repoRoot))
        {
            return null;
        }
        if (!File.Exists(Path.Combine(repoRoot, ShaderSource)))
        {
            EditorUtility.DisplayDialog("VesselPainter", "This is not the VesselPainter Git folder: " + ShaderSource + " is missing.", "OK");
            return null;
        }

        EditorPrefs.SetString(RepoRootPrefKey, repoRoot);
        return repoRoot;
    }
}
