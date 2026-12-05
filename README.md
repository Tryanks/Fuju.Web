# Tryanks.Fuju.NativeWeb

Browser platform implementation for [Fuju](https://github.com/eimsound/Fuju) rendering through browser DOM, CSS, and SVG elements with native `<input>` / `<textarea>` text field hosting.

## Building

This repository is currently pinned in `global.json` (`msbuild-sdks: Fuju.Sdk`) to a local preview package version (`0.1.0-nativeweb.1`) produced from a local branch of Fuju that is not published on nuget.org. To build against published packages once available, replace `"Fuju.Sdk"` in `global.json` with the published version and run:

```sh
dotnet build Tryanks.Fuju.NativeWeb.slnx
```
