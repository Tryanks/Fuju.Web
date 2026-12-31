# Tryanks.Fuju.Web

A third-party implementation of Fuju's browser platform that draws with the DOM; it is not the official `Fuju.Web`
package. It presents windows with DOM elements, CSS, SVG and 2D `<canvas>` bitmaps through `IPaintSink` and hosts plain
text fields as native `<input>` and `<textarea>` elements through `IPlatformNativeTextFields`. Fuju draws fields that
edit an `InlineDocument`. The browser supplies keyboard and input method events through a hidden input. The clipboard
and accessibility mirror use each token's alternative text.

## Usage

Import `Fuju.Sdk` around `<RuntimeIdentifier>browser-wasm</RuntimeIdentifier>` and select this package with
`FujuPlatformPackage` for the browser only:

```xml
<Project>
  <PropertyGroup>
    <RuntimeIdentifier Condition="'$(RuntimeIdentifier)' == ''">browser-wasm</RuntimeIdentifier>
  </PropertyGroup>

  <Import Project="Sdk.props" Sdk="Fuju.Sdk" />

  <PropertyGroup Condition="'$(RuntimeIdentifier)' == 'browser-wasm'">
    <FujuPlatformPackage>Tryanks.Fuju.Web</FujuPlatformPackage>
    <FujuPlatformPackageVersion>0.1.0-preview.40</FujuPlatformPackageVersion>
  </PropertyGroup>

  <Import Project="Sdk.targets" Sdk="Fuju.Sdk" />
</Project>
```

## What it does

- Reads the browser's language preferences, formatting region and hour cycle. Changing the language updates the
  current page. Each served page has its own settings, independent of the desktop and other browser connections.

- Sets `FujuSceneRendering=false` for browser builds (`buildTransitive/Tryanks.Fuju.Web.props`), so a Release publish
  trims Fuju's GPU scene rendering away and carries no WebGPU code or WGSL.
- Keeps Fuju's `LayoutPass` as the only layout; DOM, CSS and SVG elements and the native text fields are placed at the
  end of each frame.
- `IPaintSink.SupportsEffect` returns `false`: custom shader effects use the core's fallback; layer opacity, rounded
  and path clips, content blur and backdrop blur are drawn directly. A path clip is an SVG `<clipPath>` the clipped
  element refers to with `clip-path`; a backdrop blur inside one blurs only what is inside it.
- `Fuju.Web`'s registry of external images (`globalThis.__fujuExternalImages`) is not supported.
