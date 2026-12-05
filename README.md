# Tryanks.Fuju.Web

A third-party implementation of Fuju's browser platform that draws with the DOM; it is not the official `Fuju.Web` package, which draws with WebGPU or WebGL. It presents windows with DOM elements, CSS, SVG and 2D `<canvas>` bitmaps through `IPaintSink`, and hosts text inputs as real `<input>` and `<textarea>` elements through `IPlatformNativeTextFields`.

## Usage in an application

Because `<RuntimeIdentifier>browser-wasm</RuntimeIdentifier>` selects the WebAssembly SDK during MSBuild evaluation, import `Fuju.Sdk` explicitly around it and select `Tryanks.Fuju.Web` with `FujuPlatformPackage`:

```xml
<Project>
  <PropertyGroup>
    <RuntimeIdentifier Condition="'$(RuntimeIdentifier)' == ''">browser-wasm</RuntimeIdentifier>
  </PropertyGroup>

  <Import Project="Sdk.props" Sdk="Fuju.Sdk" />

  <PropertyGroup>
    <FujuPlatformPackage>Tryanks.Fuju.Web</FujuPlatformPackage>
    <FujuPlatformPackageVersion>1.0.0</FujuPlatformPackageVersion>
  </PropertyGroup>

  <Import Project="Sdk.targets" Sdk="Fuju.Sdk" />
</Project>
```

Keep `[Main]` on your `App` subclass as usual; `Fuju.Sdk` reads `PlatformEntryAttribute` from the referenced platform package and generates the async browser entry point automatically.

## Building

> **Note on the Fuju dependency:** the Fuju version pinned in `global.json` must carry the `PlatformEntry`, `IPaintSink`, and `IPlatformNativeTextFields` seams.

Once published Fuju packages containing those seams are available, update this single line in `global.json`:

```json
  "msbuild-sdks": {
    "Fuju.Sdk": "<published-fuju-version>",
    "MSTest.Sdk": "4.5.3"
  }
```

Then restore, build, test, and publish `Showcase`:

```sh
dotnet build Tryanks.Fuju.Web.slnx
dotnet test --project tests/Tryanks.Fuju.Web.Tests/Tryanks.Fuju.Web.Tests.csproj
dotnet publish tests/Tryanks.Fuju.Web.Tests/Tryanks.Fuju.Web.Tests.csproj -c Release -r linux-x64
dotnet publish samples/Showcase/Showcase.csproj -c Release -p:FujuPackage=true
```

To run the headless Chromium verification suite against the published `Showcase` output:

```sh
uv run --with playwright python3 tools/verify/verify_all.py artifacts/publish/Showcase/release/wwwroot
```

## Differences from `Fuju.Web`

- **Rendering path:** Implements `IPaintSink` (`DomPaintSink`) and sets `FujuSceneRendering=false`, sending compact node-retained binary frames once per frame to JS instead of WebGPU/WGSL/WebGL `Scene` primitives. Trimming removes GPU/tessellation scene types (`GlyphAtlas`, `ImageAtlas`, `ColorGlyphAtlas`, `AtlasAllocator`, `DamageTracker`, `TrackingRenderer`, `PathTriangulator`, `PathStroker`, `BoundsTree`) from published `Fuju.dll`.
- **Real DOM text & vector graphics:** Shaped glyph runs are emitted as positioned `<span>` text elements with registered `FontFace` data and cached baseline metrics (falling back to 2D canvas only for textless canvas glyph calls); vector icons and paths render as inline `<svg>` elements; raster images and mutable bitmaps use 2D `<canvas>`.
- **Native text input:** Implements `IPlatformNativeTextFields` so `TextField`, `PasswordBox`, and `TextArea` use browser `<input>` / `<textarea>` elements for native IME, selection, clipboard, password reveal (`type="password"` / `type="text"`), and accessibility exposure without duplicate ARIA mirror inputs.
- **Unchanged host conventions:** Keeps Fuju's `LayoutPass` as the single layout engine, Fuju pointer/wheel input dispatch, hidden ARIA mirror for non-native controls, and `#fuju`, `data-fuju-window-id`, `data-fuju-popup-id`, `fuju:first-frame`, and `fuju:error` DOM conventions expected by `Fuju.WebView` and host templates.

## Known limitations

- **Custom shaders:** `IPaintSink.SupportsEffect` returns `false`; custom shader effects use core fallback rendering. Opacity, rounded clips, CSS `filter: blur(...)`, and `backdrop-filter: blur(...)` are supported directly.
- **Pixel differences:** Browser text rasterization, antialiasing, and SVG strokes differ slightly from GPU renderers. Per-run positioning and automatic span splitting when advance gaps diverge keep text within tolerance without cumulative drift.
- **Scope exclusions:** No CSS layout takeover, native scroll containers, or browser-side paragraph measurement; layout and scroll offsets stay owned by Fuju.
- **Test coverage:** Automated browser verification covers headless Chromium on Linux x64; Safari, Firefox, desktop Windows/macOS builds, and mobile virtual keyboards are not covered in this suite.

## License

Apache License 2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE), and [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES).
