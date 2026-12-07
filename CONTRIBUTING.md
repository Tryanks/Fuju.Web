# Contributing

The rules are Fuju's (its `AGENTS.md` and `docs/contributing.md`): English only; warnings are errors; no reflection,
and everything trim- and Native AOT-safe; no allocation in a steady frame; XML documentation on public API; one test
per mechanism, as a guard against its regression; documentation describes what the software does now; a commit
message is one imperative line.

Two GitHub Actions workflows build, verify and release the package; what runs there is what you run here.
`.github/workflows/build.yml` runs on every push to `main` and every pull request; `.github/workflows/release.yml` packs,
checks and publishes. CI runs in jobs: one publishes the Showcase and one builds `samples/ShowcaseServer`, each browser
runs the browser checks in a job of its own on the published Showcase and in another on a served page, and the build
with the unit tests, the served Showcase as a Native AOT linux-x64 server and the package's consumption by an
application run beside them.

## What you need

- The .NET SDK `global.json` names, with the WebAssembly workload: `dotnet workload install wasm-tools`.
- For the Native AOT tests, the platform's Native AOT prerequisites (on Linux, `clang` and `zlib1g-dev`).
- Node.js, for the frame reader check.
- Python 3 with Playwright and its browsers, for the browser checks:
  `pip install playwright && python3 -m playwright install chromium firefox webkit` (or run the scripts with
  `uv run --with playwright python3 ...`).

`global.json` pins the Fuju version (`Fuju.Sdk`) the package is built against and depends on. The repository restores
from nuget.org only, so the pinned version must be one published there.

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

The unit tests shape and draw text with HarfRust through Fuju's native library, which carries HarfRust on macOS,
Windows and Linux.

## Browser checks

```sh
dotnet publish samples/Showcase/Showcase.csproj -c Release -p:CompressionEnabled=false
python3 tools/verify/verify_all.py artifacts/publish/Showcase/release/wwwroot --browser chromium
python3 tools/verify/verify_text.py artifacts/publish/Showcase/release/wwwroot --browser firefox
python3 tools/verify/verify_textfields.py artifacts/publish/Showcase/release/wwwroot --browser webkit
python3 tools/verify/verify_frames.py artifacts/publish/Showcase/release/wwwroot --browser chromium
python3 tools/verify/verify_accessibility.py artifacts/publish/Showcase/release/wwwroot --browser chromium
python3 tools/verify/verify_all.py artifacts/publish/Showcase/release/wwwroot --browser chromium --content-hint verify
```

`CompressionEnabled=false` leaves out the Brotli and gzip copies of the site's files, which the scripts' server does
not serve; the files themselves are the same. Each script runs in any of `chromium`, `firefox` and `webkit`; CI runs
each in all three. `tools/verify/README.md` describes what each one checks.

The same scripts check the Showcase served by an application, each against an application started afresh by
`served.py`. CI serves it from `samples/ShowcaseServer`, the application served with no desktop
(`RemoteBrowserServer.Run`) that users copy: `--server` says the page's images are decoded by Fuju's own decoders, so
the BMP sample is not checked, and `--estimated-text` (on a machine without the fonts the text the page's fonts lack is
measured in) that its natural width is not compared. `samples/ShowcaseDesktop` is the same with a desktop window, whose
system's text system and decoder the checks then also cover (`tools/verify/README.md`):

```sh
dotnet build samples/ShowcaseServer
python3 tools/verify/served.py artifacts/bin/ShowcaseServer/debug/ShowcaseServer tools/verify/verify_all.py --browser chromium --server
python3 tools/verify/served.py artifacts/bin/ShowcaseServer/debug/ShowcaseServer tools/verify/verify_text.py --browser chromium
python3 tools/verify/served.py artifacts/bin/ShowcaseServer/debug/ShowcaseServer tools/verify/verify_two_pages.py --browser chromium
python3 tools/verify/verify_served.py artifacts/bin/ShowcaseServer/debug/ShowcaseServer --browser chromium
```

`verify_served.py` starts the application itself, quits it (SIGTERM; `--quit stdin` for `samples/ShowcaseDesktop`),
kills it and starts it again.

CI also publishes the served Showcase as a Native AOT linux-x64 executable on an x64 runner, refuses it if `ldd` lists a
library beyond the C library's, and serves the checks from it with no font directories:

```sh
dotnet publish samples/ShowcaseServer -c Release -r linux-x64
ldd artifacts/publish/ShowcaseServer/release_linux-x64/ShowcaseServer
SHOWCASE_FONT_DIRECTORIES= python3 tools/verify/served.py artifacts/publish/ShowcaseServer/release_linux-x64/ShowcaseServer tools/verify/verify_all.py --browser chromium --server --estimated-text
SHOWCASE_FONT_DIRECTORIES= python3 tools/verify/verify_served.py artifacts/publish/ShowcaseServer/release_linux-x64/ShowcaseServer --browser chromium
```

## The package as an application consumes it

```sh
python3 tools/verify/check_package.py --browser chromium --server
```

packs the package into a temporary feed and publishes an application outside the repository that selects it as the
README says, then checks that the site trims Fuju's scene rendering away, carries no WebGPU code, and starts. `--source`
adds a feed for the Fuju packages. `--desktop` also builds a desktop application that references the package plainly and serves its
interface to browsers, and opens its page (it shows a window while it runs). `--server` also builds an application
that serves browsers with no desktop as the README's project file has it, opens its page and ends it with SIGTERM.

## Releasing

The version is `FujuVersionPrefix` in `src/Directory.Build.props` with a suffix: local packs are `-dev`
(`dotnet pack src/Tryanks.Fuju.Web -c Release` writes `artifacts/package/release/`), a preview is
`-p:VersionSuffix=preview.1`, a release `-p:FujuRelease=true`. A release depends on a stable Fuju: `global.json` must
pin one, or the pack stops (NU5104).

1. Push the commit to `main` and wait for CI ("Build and test") to pass on it. Of the pushes to `main` made while a
   run is going, only the newest is run after it, so a commit superseded meanwhile has no run: release the one whose run
   passed.
2. Push the tag `v<version>`, such as `v0.1.0-preview.1`, on that commit. The run packs the package and checks its
   version, commit, licence, notices and symbols, and publishes it once its job `gate` has found the commit on `main`
   (or an ancestor of it) and a successful CI run of a push of that commit; a gate that fails before CI has passed is
   run again with Re-run failed jobs. The run does not consume the package as an application again: CI did that on the
   same commit, with a package that differs only by its version, which the run checks. Publishing uses nuget.org's
   trusted publishing; there is no API key. The nuget.org account is the repository variable `NUGET_USER`; its trusted
   publishing policy must name this repository and `release.yml`.
3. Raise `FujuVersionPrefix` after a release.

Actions > Release > Run workflow packs and checks the package of any commit, with the suffix (`preview.1`) or `release`
ticked, and keeps it as the run's `packages` artifact; with `publish` ticked it publishes as a tag does, through the
same gate, as the account given in `nuget-user` or `NUGET_USER`.
