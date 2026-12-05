# Tryanks.Fuju.Web

A third-party implementation of Fuju's browser platform that draws with the DOM; it is not the official `Fuju.Web`
package, which draws with WebGPU or WebGL. It presents windows with DOM elements, CSS, SVG and 2D `<canvas>` bitmaps
through `IPaintSink`, and hosts text inputs as real `<input>` and `<textarea>` elements through
`IPlatformNativeTextFields`.

## Usage in an application

Because `<RuntimeIdentifier>browser-wasm</RuntimeIdentifier>` selects the WebAssembly SDK during MSBuild evaluation,
import `Fuju.Sdk` explicitly around it, and select `Tryanks.Fuju.Web` with `FujuPlatformPackage`, confined to the
browser by `FujuPlatformPackagePlatform`, so that the application's other targets keep Fuju's own platforms:

```xml
<Project>
  <PropertyGroup>
    <RuntimeIdentifier Condition="'$(RuntimeIdentifier)' == ''">browser-wasm</RuntimeIdentifier>
  </PropertyGroup>

  <Import Project="Sdk.props" Sdk="Fuju.Sdk" />

  <PropertyGroup>
    <FujuPlatformPackage>Tryanks.Fuju.Web</FujuPlatformPackage>
    <FujuPlatformPackageVersion>0.1.0-preview.1</FujuPlatformPackageVersion>
    <FujuPlatformPackagePlatform>browser</FujuPlatformPackagePlatform>
  </PropertyGroup>

  <Import Project="Sdk.targets" Sdk="Fuju.Sdk" />
</Project>
```

Keep `[Main]` on your `App` subclass as usual; `Fuju.Sdk` reads `PlatformEntryAttribute` from the platform package and
generates the browser entry point. `dotnet publish -c Release` writes the site to `bin/Release/net11.0/publish/wwwroot`
(`artifacts/publish/<project>/release/wwwroot` with `UseArtifactsOutput`).

The application's settings are stored in the page's `localStorage` under its id: `FujuApplicationId`, else
`FujuBundleIdentifier`, else the assembly name.

## How it draws

- **Frames.** `DomPaintSink` writes each frame as one binary buffer of operations, and `js/fuju_domweb.lib.js` applies
  it to the page. Nodes Fuju retains from the previous frame are kept as they are; a node Fuju paints only because
  something inside it changed (`IPaintSink.BeginNode`'s `contentChanged` is false) keeps its own elements, and only
  the nodes inside it that changed are sent; content whose resources did not change (paths, images, rasterized glyph
  runs) is not sent again. While the Showcase's busy ring turns, a frame is 211 bytes of operations instead of 625
  (one drawing operation instead of three, ten nodes kept); a scroll lays out the nodes from the list up to the root
  again, so its frames are the same either way. When the page cannot apply a frame, it logs the error once, refuses
  further frames, and the window repaints everything in the next frame.
- **Scene rendering is trimmed.** For a browser build the package sets `FujuSceneRendering=false`, so a Release publish
  carries none of Fuju's GPU scene types (`GlyphAtlas`, `ImageAtlas`, `ColorGlyphAtlas`, `AtlasAllocator`,
  `DamageTracker`, `TrackingRenderer`, `PathTriangulator`, `PathStroker`, `BoundsTree`) and no WebGPU code or WGSL.
- **Text.** Fuju shapes and lays text out with HarfRust; each shaped run becomes positioned `<span>` elements in the
  same font, registered with the page as a `FontFace`, at the baseline HarfRust gave it. The browser shapes the span's
  text itself, so its glyphs and the gaps between them are the browser's; a span is split where HarfRust's positions
  diverge (a tab, a change of font or baseline, though never between letters that join), and its width is corrected
  to HarfRust's advance with letter-spacing. Synthetic bold where letter-spacing would break a ligature apart is drawn
  a cluster per span at HarfRust's positions, each widened by padding after its glyphs; letters that join stay in one
  span, scaled horizontally (between 0.5 and 2) to HarfRust's width. Text in the browser's own fonts is measured by the
  browser with the kerning its spans are drawn with. Runs drawn without text (glyph runs from a canvas) are rasterized
  once into a 2D `<canvas>`.
- **Vector graphics and images.** Paths and icons are inline `<svg>` elements; raster images and mutable bitmaps are 2D
  `<canvas>` elements. A bitmap's pixels are uploaded again at the end of a frame in which its version changed, even
  when no node painted it again (`Bitmap.Update` alone).
- **Native text input.** `TextField`, `PasswordBox` and `TextArea` are browser `<input>` and `<textarea>` elements,
  with the browser's IME, selection, clipboard, password reveal and accessibility; a multiline field
  scrolls itself. Focus moves between them and the window's hidden input without the window losing it, and the
  page's loss of focus reaches Fuju before the field's. A composition is reported to Fuju as it starts and ends, so
  composed text reaches the bound value as one edit and one undo step when it is committed; a composition Fuju ends
  (by setting the text or taking the focus) is ended in the browser without being reported back.
- **Host conventions.** Fuju's `LayoutPass` stays the only layout; pointer and wheel input go through Fuju's dispatch;
  controls that are not native fields are exposed through a hidden accessibility mirror; `#fuju`,
  `data-fuju-window-id`, `data-fuju-popup-id`, `fuju:first-frame` and `fuju:error` are the DOM conventions
  `Fuju.WebView` and host templates expect.

## Measured text fidelity

`tools/verify/verify_text.py` compares every span of the Showcase's typography page (88 spans, 38 of them in the
bundled font without synthetic bold) with HarfRust's layout. For those 38, the width each browser gives a span before
correction differs from HarfRust's advance by at most 0.02 px in Chromium, 0.29 px in WebKit and 0.11 px in Firefox;
text in the browser's own fonts (CJK, emoji) by at most 0.02 px; after correction every span is within 0.11 px, and
every baseline within 0.01 px. Synthetic bold (a weight the font does not have) is drawn narrower by the browsers than
by HarfRust, which widens each glyph: such a span is letter-spaced to HarfRust's width; a ligature (the Showcase's
`ffi`) is a span of its own, padded after its glyphs (0.6 px in Chromium), not scaled. Synthetic-bold Arabic (the Showcase's
sample, in Noto Sans Arabic) stays one span per word with its letters joined, scaled to HarfRust's width: by 7.6% to
11.9% in Chromium and WebKit and by -1.2% to 2.5% in Firefox, which emboldens with wider advances itself.

## Known limitations

- **Custom shaders.** `IPaintSink.SupportsEffect` returns `false`; custom shader effects use the core's fallback.
  Opacity, rounded clips, `filter: blur(...)` and `backdrop-filter: blur(...)` are drawn directly.
- **Text in the browser's own fonts.** Characters the bundled fonts lack (CJK, for instance) are drawn in the browser's
  fallback fonts, which HarfRust cannot read; their width comes from the browser's own measurement, so their glyphs
  are where the browser puts them, not where HarfRust would.
- **Synthetic bold over joined letters** (Arabic in a font without a bold) is scaled horizontally to HarfRust's width:
  letter-spacing, padding or a span per cluster would break the letters apart, so its glyphs are up to 12% wider than
  HarfRust's emboldened ones in Chromium and WebKit.
- **Rendering differences.** The browser rasterizes and antialiases text, SVG strokes and shadows itself, so pixels
  differ slightly from Fuju's GPU renderers.
- **External images.** `Fuju.Web`'s registry of external images (`globalThis.__fujuExternalImages`) is not supported.
- **Email and number fields** are `<input type="text">` with `inputmode="email"` or `inputmode="decimal"`, since
  browsers give `type="email"` and `type="number"` no selection API. Fuju's text controls do not ask for these
  purposes yet; the page supports them (the browser checks set them through the page's debug hook).
- **Publishing through a symbolic link.** The .NET 11.0.100 WebAssembly SDK fails to publish a project reached through
  a symbolic link (on macOS, `/tmp` is one) outside the artifacts layout, with or without Fuju: `Source file
  '<project>/obj/Release/net11.0/_framework/<app>.<hash>.pdb' does not exist for framework asset materialization`.
  Publish from the real path (`cd -P`), with `UseArtifactsOutput`, or with `-p:DebugType=none`.
- **Scope.** No CSS layout, native scroll containers or browser-side paragraph measurement: layout and scroll offsets
  are Fuju's. Mobile virtual keyboards are not covered by the automated checks.

## Building and testing

[CONTRIBUTING.md](CONTRIBUTING.md) gives the steps: building, the unit tests under the JIT and as a Native AOT
executable, the browser checks in Chromium, Firefox and WebKit (`tools/verify`), the check that consumes the package
from a feed as an application does, and releasing.

## License

Apache License 2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE) and [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES).
