# SVG Multilayer (Laser Cut)

This workspace includes:

- `SvgLayering.Core`: reusable SVG layering engine
- `SvgLayering.Cli`: command-line tool for batch generation
- `SvgLayering.App`: Avalonia desktop app with preview, mm grid, zoom/pan, fit/recenter, and export
- `InkscapeExtension`: optional extension files for Inkscape integration

## Standalone App

Run from the workspace root:

```powershell
dotnet run --project SvgLayering.App
```

In the app:

1. Load an SVG file
2. Set `Extra Layers` and `Offset Per Layer (mm)`
3. Tune `Merge Threshold`, `Inner Paths`, and optional `Auto-safe keep holes` + `Safe cap`
4. Choose direction (`Outward` or `Inward`)
5. Optional display controls: `Per-layer colors`, `Filled`, `Reverse layer order`
6. Click `Generate`
7. Use mouse wheel to zoom, drag to pan, and buttons for `Zoom To Fit` and `Recenter`
8. Export layered SVG

## CLI

```powershell
dotnet run --project SvgLayering.Cli -- input.svg output.svg --extra 5 --offset 0.6 --direction outward
```

Optional near-merge threshold:

```powershell
dotnet run --project SvgLayering.Cli -- input.svg output.svg --extra 5 --offset 0.6 --direction outward --merge-threshold-mult 1.5
```

Optional inner-path handling:

```powershell
dotnet run --project SvgLayering.Cli -- input.svg output.svg --extra 5 --offset 0.6 --direction outward --inner-paths remove
```

Optional auto-safe behavior when keeping holes:

```powershell
dotnet run --project SvgLayering.Cli -- input.svg output.svg --extra 5 --offset 0.6 --direction outward --inner-paths keep --auto-safe-keep-holes true --safe-keep-holes-cap 0.5
```

Direct executable run:

```powershell
SvgLayering.Cli\bin\Debug\net10.0\SvgLayering.Cli.exe input.svg output.svg --extra 5 --offset 0.6 --direction outward
```

If you run the `.exe` without arguments, it now opens an interactive prompt.

## macOS

Install the .NET SDK (the project targets `net10.0`) and run the same `dotnet` commands as above (use `/` path separators):

```bash
brew install dotnet
dotnet build SvgMultilayer.slnx
dotnet run --project SvgLayering.App
dotnet run --project SvgLayering.Cli -- input.svg output.svg --extra 5 --offset 0.6 --direction outward
```

Self-contained macOS build (Apple Silicon; use `osx-x64` for Intel):

```bash
dotnet publish SvgLayering.Cli/SvgLayering.Cli.csproj -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true
```

The Inkscape extension folder on macOS is `~/Library/Application Support/org.inkscape.Inkscape/config/inkscape/extensions/`.

Self-contained Windows build (no .NET runtime required on target machine):

```powershell
dotnet publish SvgLayering.Cli\SvgLayering.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

## Inkscape Extension (Optional)

Copy `InkscapeExtension/svg_multilayer.inx` and `InkscapeExtension/svg_multilayer.py` to your Inkscape user extensions folder, then restart Inkscape.

The extension dialog now exposes the same advanced knobs (`Merge Threshold`, `Inner Paths`, `Auto-safe keep holes`, `Safe cap`) for workflow consistency, but its generation path is still transform-based and is **not fully parity-tested** against the CLI/App geometric engine.

## Notes

Current layer generation uses true geometric contour offsets (flattened path contours + Clipper inflate/union) per element, which is much better at avoiding self-crossing artifacts than transform scaling.

Closed-shape overlap policy is enabled by default per generated layer: all closed offsets in that layer are unioned globally so neighboring part offsets do not intersect each other.

Merge threshold behavior: before union, closed contours are expanded by `offset * merge-threshold-mult`, unioned, then shrunk back by the same amount. This allows near-touching paths to merge cleanly.

Inner-path behavior: `--inner-paths keep` preserves holes/cutouts in merged closed shapes (default). `--inner-paths remove` drops inner contours so only outer shells are kept.

Auto-safe keep-holes behavior: when `--inner-paths keep` and auto-safe is enabled (default), effective merge threshold is clamped to `--safe-keep-holes-cap` (default `0.5`) to reduce accidental hole loss from aggressive near-merge settings.

Current limitation: elements that rely heavily on complex transform stacks are offset in their local geometry space, then keep presentation attributes. Most laser-cut SVGs without nested transform complexity are handled well.

Current overlap caveat: when closed offsets are globally merged, merged paths use the presentation style copied from the first closed path in that layer.

Created by Codex.