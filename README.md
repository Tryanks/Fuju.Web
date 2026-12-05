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
  it to the page. Nodes Fuju retains from the previous frame are kept as they are; content whose resources did not
  change (paths, images, rasterized glyph runs) is not sent again. When the page cannot apply a frame, it logs the
  error once, refuses further frames, and the window repaints everything in the next frame.
- **Scene rendering is trimmed.** For a browser build the package sets `FujuSceneRendering=false`, so a Release publish
  carries none of Fuju's GPU scene types (`GlyphAtlas`, `ImageAtlas`, `ColorGlyphAtlas`, `AtlasAllocator`,
  `DamageTracker`, `TrackingRenderer`, `PathTriangulator`, `PathStroker`, `BoundsTree`) and no WebGPU code or WGSL.
- **Text.** Fuju shapes and lays text out with HarfRust; each shaped run becomes positioned `<span>` elements in the
  same font, registered with the page as a `FontFace`, at the baseline HarfRust gave it. The browser shapes the span's
  text itself, so its glyphs and the gaps between them are the browser's; a span is split where HarfRust's positions
  diverge (a tab, a change of font or baseline), and its width is corrected to HarfRust's advance with letter-spacing,
  or with a horizontal scale (between 0.5 and 2) where letter-spacing would break ligatures or joined letters apart.
  Runs drawn without text (glyph runs from a canvas) are rasterized once into a 2D `<canvas>`.
- **Vector graphics and images.** Paths and icons are inline `<svg>` elements; raster images and mutable bitmaps are 2D
  `<canvas>` elements, uploaded again only when the bitmap changes.
- **Native text input.** `TextField`, `PasswordBox` and `TextArea` are browser `<input>` and `<textarea>` elements,
  with the browser's IME, selection, clipboard, password reveal and accessibility; a multiline field
  scrolls itself. Focus moves between them and the window's hidden input without the window losing it.
- **Host conventions.** Fuju's `LayoutPass` stays the only layout; pointer and wheel input go through Fuju's dispatch;
  controls that are not native fields are exposed through a hidden accessibility mirror; `#fuju`,
  `data-fuju-window-id`, `data-fuju-popup-id`, `fuju:first-frame` and `fuju:error` are the DOM conventions
  `Fuju.WebView` and host templates expect.

## Measured text fidelity

`tools/verify/verify_text.py` compares every span of the Showcase's typography page (60 spans, 38 of them in the
bundled font without synthetic bold) with HarfRust's layout. For those 38, the width each browser gives a span before
correction differs from HarfRust's advance by at most 0.02 px in Chromium, 0.29 px in WebKit and 0.11 px in Firefox;
after correction every span is within 0.11 px, and every baseline within 0.01 px. Synthetic bold (a weight the font
does not have) is drawn narrower by the browsers than by HarfRust, which widens each glyph: such a span is letter-spaced
to HarfRust's width, or, where it has ligatures, scaled (by 8.8% in Chromium and WebKit and 1.9% in Firefox for the
Showcase's ligated sample), so its glyphs are slightly wider than HarfRust's.

## Known limitations

- **Custom shaders.** `IPaintSink.SupportsEffect` returns `false`; custom shader effects use the core's fallback.
  Opacity, rounded clips, `filter: blur(...)` and `backdrop-filter: blur(...)` are drawn directly.
- **Text in the browser's own fonts.** Characters the bundled fonts lack (CJK, Arabic) are drawn in the browser's
  fallback fonts, which HarfRust cannot read; their width comes from the browser's own measurement. Firefox measures
  such text without its language, so its width can differ by several pixels from what the span draws (7.4 px on the
  Showcase's CJK sample).
- **Rendering differences.** The browser rasterizes and antialiases text, SVG strokes and shadows itself, so pixels
  differ slightly from Fuju's GPU renderers.
- **External images.** `Fuju.Web`'s registry of external images (`globalThis.__fujuExternalImages`) is not supported.
- **Email and number fields** are `<input type="text">` with `inputmode="email"` or `inputmode="decimal"`, since
  browsers give `type="email"` and `type="number"` no selection API.
- **Scope.** No CSS layout, native scroll containers or browser-side paragraph measurement: layout and scroll offsets
  are Fuju's. Mobile virtual keyboards are not covered by the automated checks.

## Building and testing

[CONTRIBUTING.md](CONTRIBUTING.md) gives the steps: building, the unit tests under the JIT and as a Native AOT
executable, the browser checks in Chromium, Firefox and WebKit (`tools/verify`), the check that consumes the package
from a feed as an application does, and releasing.

## License

Apache License 2.0. See [LICENSE](LICENSE), [NOTICE](NOTICE) and [THIRD-PARTY-NOTICES](THIRD-PARTY-NOTICES).
