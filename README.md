# VesselPainter

A Kerbal Space Program mod for painting vessel parts in the VAB and SPH.

Paint is drawn as a transparent overlay on a copy of each part's mesh, so the original part and its materials are never modified. Paint is stored per vertex of that copy: four weights (R, G, B, A), each blending one flat colour over the part's existing texture. Painting works in world space, so strokes do not depend on the part's UV layout.

## Layout

- `src/` – C# plugin (`VesselPainter.csproj`)
- `GameData/VesselPainter/` – shipped mod files
- `Shaders/` – shader source for the overlay (built into an AssetBundle in Unity)

## Controls (editor)

- `P` toggles paint mode
- `1` to `4` select the layer (R, G, B, A)
- `C` opens the colour window for the selected layer
- `[` and `]` make the brush smaller or larger
- Left mouse paints while paint mode is on, except over the colour window and the layer bar

The paint position comes from the part's visible mesh, not from its collider, because KSP colliders are separate simplified objects. This needs the mesh to be readable on the CPU. The log says so when a mesh is not. Painting also needs the shader bundle rebuilt from the current `Shaders/PaintOverlay.shader`, since the shader now reads vertex colours.

The colour window is in `src/UI/ColorPickerWindow.cs`. It follows the layout of the colour picker in Kerbal Konstructs, but it is its own code, so VesselPainter does not need Kerbal Konstructs.

Part selection is still active, so clicks can also select parts while painting. Input locking comes later.

## Shader bundle

`Shaders/PaintOverlay.shader` has to be built into `GameData/VesselPainter/Shaders/vesselpainter.bundle` in the Unity editor, using the same Unity version as KSP (2019.4 for KSP 1.12).

1. Copy `Shaders/PaintOverlay.shader` and `Unity/Editor/VesselPainterBundleBuilder.cs` into the Assets folder of a Unity 2019.4 project.
2. Select the shader in the Project window.
3. Choose `Assets > VesselPainter > Build Shader Bundle`. The first time, pick the KSP folder.

The bundle must contain the shader `Hidden/VesselPainter/PaintOverlay`, which the code loads.

## Building

Requires Visual Studio (or Build Tools) with .NET desktop build tools, and a KSP install with `KSP_x64_Data\Managed`.

    ./build.sh               # Release build, then copy into KSP
    ./build.sh -c Debug      # Debug build

KSP location: `--ksp-root`, else the `KSPRoot` environment variable, else `C:\Git\Kerbal Space Program`.
