# Tryanks.Fuju.NativeWeb

Browser platform package for Fuju that renders through browser DOM, CSS, SVG, and 2D `<canvas>` bitmaps via `IPaintSink` and hosts text controls as native `<input>` and `<textarea>` elements via `IPlatformNativeTextFields`.

## Usage

Import `Fuju.Sdk` around `<RuntimeIdentifier>browser-wasm</RuntimeIdentifier>` and select this package via `FujuPlatformPackage`:

```xml
<Project>
  <PropertyGroup>
    <RuntimeIdentifier Condition="'$(RuntimeIdentifier)' == ''">browser-wasm</RuntimeIdentifier>
  </PropertyGroup>

  <Import Project="Sdk.props" Sdk="Fuju.Sdk" />

  <PropertyGroup>
    <FujuPlatformPackage>Tryanks.Fuju.NativeWeb</FujuPlatformPackage>
    <FujuPlatformPackageVersion>1.0.0</FujuPlatformPackageVersion>
  </PropertyGroup>

  <Import Project="Sdk.targets" Sdk="Fuju.Sdk" />
</Project>
```

## Highlights and limitations

- Sets `FujuSceneRendering=false` automatically via `buildTransitive/Tryanks.Fuju.NativeWeb.props` so unused scene/atlas/path-tessellation types are trimmed on Release WASM publishes without bundling WebGPU or WebGL shaders.
- Keeps Fuju `LayoutPass` as the single layout source of truth; DOM/CSS/SVG elements and native text fields are positioned synchronously at frame end.
- `IPaintSink.SupportsEffect` returns `false` (custom shader passes fall back to core behavior; layer opacity, rounded clipping, content blur, and backdrop blur are supported).
