# Contributing

The rules are Fuju's (its `AGENTS.md` and `docs/contributing.md`): English only; warnings are errors; no reflection,
and everything trim- and Native AOT-safe; no allocation in a steady frame; XML documentation on public API; one test
per mechanism, as a guard against its regression; documentation describes what the software does now; a commit
message is one imperative line.

Two GitHub Actions workflows build, verify and release the package; what runs there is what you run here.
`.github/workflows/build.yml` runs on every push to `main` and every pull request; `.github/workflows/release.yml` packs,
checks and publishes.

## What you need

- The .NET SDK `global.json` names, with the WebAssembly workload: `dotnet workload install wasm-tools`.
- For the Native AOT tests, the platform's Native AOT prerequisites (on Linux, `clang` and `zlib1g-dev`).
- Node.js, for the frame reader check.
- Python 3 with Playwright and its browsers, for the browser checks:
  `pip install playwright && python3 -m playwright install chromium firefox webkit` (or run the scripts with
  `uv run --with playwright python3 ...`).

`global.json` pins the Fuju version (`Fuju.Sdk`) the package is built against and depends on. The repository restores
from nuget.org only, so the pinned version must be one published there. The current pin, a Fuju build with the seams
this package needs, is not yet: until it is replaced by a published version, the build (here and in CI) restores only
with a feed that has it, given in a `nuget.config` outside the repository (`--configfile`; `check_package.py
--source`) and never committed.

## Building and testing

```sh
dotnet build Tryanks.Fuju.Web.slnx
dotnet test --project tests/Tryanks.Fuju.Web.Tests/Tryanks.Fuju.Web.Tests.csproj
node tools/verify/check_frame_reader.mjs
dotnet publish tests/Tryanks.Fuju.Web.Tests/Tryanks.Fuju.Web.Tests.csproj -c Release -r linux-x64
artifacts/publish/Tryanks.Fuju.Web.Tests/release_linux-x64/Tryanks.Fuju.Web.Tests
```

The second and last lines run the unit tests under the JIT and as a Native AOT executable (use your system's RID). The
frame reader check reads the frames the unit tests wrote with the page's own JavaScript, so it runs after them.

The unit tests shape and draw text with HarfRust through Fuju's native library, which on macOS (and Windows) Fuju
builds without HarfRust's drawing (`hr_draw_*`), so a test that paints text fails there to find it. Build the library
from the Fuju sources of the pinned version with it, and point the tests at it:

```sh
FEATURES=accesskit,resvg,harfrust-paint OUT=<dir>/aarch64-apple-darwin sh native/build.sh aarch64-apple-darwin
dotnet test --project tests/Tryanks.Fuju.Web.Tests/Tryanks.Fuju.Web.Tests.csproj -p:FujuNativeDir=<dir>/
dotnet publish tests/Tryanks.Fuju.Web.Tests/Tryanks.Fuju.Web.Tests.csproj -c Release -r osx-arm64 -p:FujuNativeDir=<dir>/
```

The tests run under the JIT with a shared library linked from that archive, and linked again only when the archive is
newer than the library: after a build with Fuju's own library (`dotnet build Tryanks.Fuju.Web.slnx`, for instance),
`touch <dir>/aarch64-apple-darwin/libfuju_native.a` before the tests.

## Browser checks

```sh
dotnet publish samples/Showcase/Showcase.csproj -c Release
python3 tools/verify/verify_all.py artifacts/publish/Showcase/release/wwwroot --browser chromium
python3 tools/verify/verify_text.py artifacts/publish/Showcase/release/wwwroot --browser firefox
python3 tools/verify/verify_textfields.py artifacts/publish/Showcase/release/wwwroot --browser webkit
python3 tools/verify/verify_frames.py artifacts/publish/Showcase/release/wwwroot --browser chromium
python3 tools/verify/verify_accessibility.py artifacts/publish/Showcase/release/wwwroot --browser chromium
python3 tools/verify/verify_all.py artifacts/publish/Showcase/release/wwwroot --browser chromium --content-hint verify
```

Each script runs in any of `chromium`, `firefox` and `webkit`; CI runs all three in each. `tools/verify/README.md`
describes what each one checks.

## The package as an application consumes it

```sh
python3 tools/verify/check_package.py --browser chromium
```

packs the package into a temporary feed and publishes an application outside the repository that selects it as the
README says, then checks that the site trims Fuju's scene rendering away, carries no WebGPU code, and starts. `--source`
adds a feed for the Fuju packages.

## Releasing

The version is `FujuVersionPrefix` in `src/Directory.Build.props` with a suffix: local packs are `-dev`
(`dotnet pack src/Tryanks.Fuju.Web -c Release` writes `artifacts/package/release/`), a preview is
`-p:VersionSuffix=preview.1`, a release `-p:FujuRelease=true`. A release depends on a stable Fuju: `global.json` must
pin one, or the pack stops (NU5104).

1. Make sure CI passed on the commit to release.
2. Actions > Release > Run workflow on that commit, with the suffix (`preview.1`) or `release` ticked and `publish` not
   ticked. The run packs the package and checks its version, commit, licence, notices and symbols, and consumes it as
   an application does; the package is kept as the run's `packages` artifact.
3. When that passes, run it again with `publish` ticked (or push the tag `v<version>`, such as `v0.1.0-preview.1`).
   Publishing uses nuget.org's trusted publishing; there is no API key. The nuget.org account is the `nuget-user` input
   or, without it, the repository variable `NUGET_USER`; its trusted publishing policy must name this repository and
   `release.yml`.
4. Raise `FujuVersionPrefix` after a release.
