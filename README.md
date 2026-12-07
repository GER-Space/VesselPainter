# VesselPainter

A Kerbal Space Program mod for painting vessel parts in the VAB and SPH.

Paint is drawn as a transparent overlay on a copy of each part's mesh, so the original part and its materials are never modified. Each painted part has a four-channel blend mask (R, G, B, A); each channel blends one flat colour over the part's existing texture.

## Layout

- `src/` – C# plugin (`VesselPainter.csproj`)
- `GameData/VesselPainter/` – shipped mod files
- `Shaders/` – shader source for the overlay (built into an AssetBundle in Unity)

## Building

Requires Visual Studio (or Build Tools) with .NET desktop build tools, and a KSP install with `KSP_x64_Data\Managed`.

    ./build.sh               # Release build, then copy into KSP
    ./build.sh -c Debug      # Debug build

KSP location: `--ksp-root`, else the `KSPRoot` environment variable, else `C:\Git\Kerbal Space Program`.
