# VesselPainter

A Kerbal Space Program mod for painting vessel parts in the VAB and SPH.

Paint is drawn as a transparent overlay on a copy of each part's mesh, so the original part and its materials are never modified. Each painted renderer has a 512 × 512 mask on a second UV set. The mask holds four weights (R, G, B, A), each blending one flat colour over the part's existing texture. Where UV islands overlap or fall outside the unit square, they are packed into it for the mask only.

## Layout

- `src/` – C# plugin (`VesselPainter.csproj`)
- `GameData/VesselPainter/` – shipped mod files
- `Shaders/` – shader source for the overlay (built into an AssetBundle in Unity)

## Controls (editor)

The spray can button in the toolbar opens the Vessel Painter window and turns paint mode on. KSP's pick and place, gizmo and undo tools are locked while it is on. Closing the window (or clicking the button again) turns paint mode off.

The window has:

- **Tool** (icon buttons): Brush (drag to paint), Line (click the start, then the end), Eraser (drag to remove paint), Clear part (click a part to remove all its paint) and Area fill (click a surface to fill the connected surface of that mesh with the selected layer; it crosses UV seams but stops where the mesh is split, and has its own strength, 100 % by default). Rectangle and Lasso selection mark a painting area: drag a rectangle, or hold the mouse and draw around an area. Brush, line, eraser and area fill then paint only inside it until you click Clear selection (loading another craft clears it too). The area is kept with the view it was drawn from, so it stays on the same surfaces when the camera moves; only surfaces that faced the camera are included, and its edge is shown as dots on the craft. Surfaces hidden behind other parts are not excluded. In mirror mode the copies use the mirrored area. The icons are in `GameData/VesselPainter/Icons`.
- **Mirror mode**: painting, erasing and clearing a part also does the same on its symmetry counterparts. Radial copies get the paint at the same place on the part; mirror (SPH) copies get it mirrored, so the outer side of one wing matches the outer side of the other. A part without symmetry counterparts is painted symmetrically onto itself, following the editor's symmetry setting: with radial symmetry (for example 4x) the stroke is repeated that many times around the part's own axis; with mirror symmetry it is mirrored across the part's centre, left-right in the SPH and front-back in the VAB.
- **Projection**: *screen* aligns the brush with the screen. *Surface* lays the brush onto the surface you aim at, so it keeps its true shape there (a square stays square on a surface seen at an angle), and projects it from the camera onto neighbouring parts, so strokes continue across joints. Along a line, the brush turns with the surface. Only surfaces facing the camera are painted.
- **Layers**: the four paint layers with their colours, drawn over a checkerboard so a colour's alpha (see-through paint) shows. Click a colour field to select the layer and change its colour in the colour window. Hidden while the eraser is selected.
- **Brush**: shape (round, square, diamond, a five-pointed star with one point up, a line (an upright bar one fifth as thick as long) or three dots (that bar cut in five pieces, with the second and fourth left out; on a line they give three parallel stripes); all but round line up with the screen and can be turned with Angle; on a line they turn to follow the line, with Angle added on top), size (1 cm to 2 m), strength and hardness. A dotted outline of the brush follows the mouse on the craft. A stamp paints every mesh it reaches, also on the parts attached to the one under the mouse, so strokes along a joint cover both sides. Hardness is the part of the brush painted at full strength (80 % by default); the rest fades out to the edge. The eraser has its own strength, 100 % by default. At 100 % strength one pass gives solid colour.
- **Undo** (the last 10 strokes, lines and clears) and **Clear craft** (click twice to confirm).

Shortcuts while paint mode is on:

- `1` to `4` select the layer.
- `Ctrl+Z` undoes the last step.
- Shift plus left click starts a line with the brush or eraser, and a second Shift plus left click ends it. A dotted preview follows the mouse while the line is pending. Lines work across parts.
- `Escape` cancels a pending line.

## Paint cache

Paint is not written into the craft file. Each craft's masks and its four layer colours (`palette.txt`) are kept in `GameData/VesselPainter/PluginData/Cache/<craft id>/`. Each part is matched by its craft ID (the number after the part name in the craft file) and its part name, so paint comes back when the craft is loaded again, including in the same editor session, and stays with the right part when other parts are added or removed. Parts copied with Alt-click or symmetry take the original's paint.

When a craft launches, from the editor or from the Space Center's launch pad or runway dialog, its paint and colours are copied to `Cache/Flight/<save game>/<part id>/` for each painted part. Saved games keep the part ids, so the paint comes back when a game is loaded. When a save game is loaded and the Space Center opens, the paint of parts that none of its save files (including quicksaves and backups) refers to is removed.

Paint made with versions before the craft ID keys has to be repainted.

The cache keeps at most 100 crafts. The least recently used craft is removed first. The limit is set in the KSP game settings under **VesselPainter > Paint Settings > Max cached crafts** (10 to 500).

Paint saved with an earlier version of the mod is not found and has to be painted again.

The paint position comes from the part's visible mesh, not from its collider, because KSP colliders are separate simplified objects. This needs the mesh to be readable on the CPU. The log says so when a mesh is not. Painting also needs the shader bundle rebuilt from the current `Shaders/PaintMask.shader`, which reads the paint mask from UV1.

The paint takes the surface detail of the part's own material: its normal map (`_BumpMap`) and, for KSP's specular shaders, its specular colour, shininess and gloss (the alpha of `_MainTex`, or the brightness of `_SpecMap` for `KSP/Bumped Specular (Mapped)`). When a part variant changes the part's materials, the paint takes the new ones. Paint therefore shows the part's panel lines and shine. Parts whose material has neither are shaded flat, without specular. Each submesh of a mesh gets its own overlay material, matching the part's material for it.

The colour window is in `src/UI/ColorPickerWindow.cs`. It follows the layout of the colour picker in Kerbal Konstructs, but it is its own code, so VesselPainter does not need Kerbal Konstructs.


## Shader bundle

`Shaders/PaintMask.shader` is built into one AssetBundle per platform KSP runs on, in the Unity editor, with the same Unity version as KSP (2019.4 for KSP 1.12):

1. Put `Unity/Editor/VesselPainterBundleBuilder.cs` into an `Editor` folder of a Unity 2019.4 project with Mac Build Support and Linux Build Support installed (Unity Hub, Installs, Add modules).
2. Choose `Assets > VesselPainter > Build Shader Bundles`. The first time, pick the VesselPainter Git folder (`Assets > VesselPainter > Choose Git Folder` changes it later).

The builder copies the shader from the Git folder into the project, then writes `vesselpainter-windows.bundle` (Direct3D 11, OpenGL Core), `vesselpainter-macos.bundle` (Metal, OpenGL Core) and `vesselpainter-linux.bundle` (OpenGL Core, Vulkan) to `GameData/VesselPainter/Shaders` in the Git folder. `build.sh` copies them into KSP with the rest of GameData, and the mod loads the one for its platform. A platform whose Build Support is not installed is skipped and named in the result.

The bundles must contain the shader `Hidden/VesselPainter/PaintMask`, which the code loads.

## Building

Requires Visual Studio (or Build Tools) with .NET desktop build tools, and a KSP install with `KSP_x64_Data\Managed`.

    ./build.sh               # Release build, then copy into KSP
    ./build.sh -c Debug      # Debug build

KSP location: `--ksp-root`, else the `KSPRoot` environment variable, else `C:\Git\Kerbal Space Program`.

## License

VesselPainter is released under the [MIT License](LICENSE). A copy is included in `GameData/VesselPainter/LICENSE.txt`, so it ships with the mod.
