# Verification scripts

Playwright checks run against a published Showcase `wwwroot` (`dotnet publish samples/Showcase/Showcase.csproj -c Release`
writes `artifacts/publish/Showcase/release/wwwroot`). Each takes `--browser chromium|firefox|webkit` (or the
`FUJU_BROWSER` environment variable; Chromium by default) and exits non-zero on the first failed check:

```sh
uv run --with playwright python3 -m playwright install chromium firefox webkit
uv run --with playwright python3 tools/verify/verify_all.py artifacts/publish/Showcase/release/wwwroot --browser firefox
```

- `verify_all.py <wwwroot> [--screenshots-dir <dir>]`: every Showcase tab: start-up without presentation canvases,
  DOM text width and baseline, hover changing elements in place, buttons and toggles, native text fields, the
  virtualized list under the wheel, menus, tooltips, dialogs, a secondary window, vector and bitmap graphics, and the
  switch to the dark theme.
- `verify_text.py <wwwroot>`: each DOM text span's width against the advance HarfRust gave it and its baseline against
  the one Fuju laid it out on, and, for spans in a bundled font without synthetic bold, the width the browser gave the
  span before the page corrected it, listing every span. A span with no advance, baseline or uncorrected width fails,
  as does letter-spacing on a span with ligatures or joined Arabic letters, or a tab in a span.
- `verify_textfields.py <wwwroot>`: the native text fields: editing, programmatic text without echo, Tab between fields
  and from the last field to a button without the window losing focus, password reveal, multiline input and its own
  scrolling under the wheel, one named accessible text box per field, and the focus staying in the window when a
  focused field goes away.

The accessibility counts use Chromium's own tree through the DevTools Protocol; in Firefox and WebKit they use
Playwright's role computation, which the scripts print.

`check_frame_reader.mjs` needs no browser: it loads `fuju_domweb.lib.js` into a minimal DOM in Node and applies the
frames the unit test `FramesForThePageReaderAreWrittenOut` writes to `artifacts/frame-fixtures`, so a change to the
frame format on one side only fails it; it also checks that a frame cut short is refused and logged once, and that the
page refuses every frame after it until one that starts with a reset. Run it after the unit tests:

```sh
dotnet test --project tests/Tryanks.Fuju.Web.Tests
node tools/verify/check_frame_reader.mjs
```

`check_package.py` consumes the package as an application does: it packs it into a feed in a temporary directory,
publishes an application there that selects it with `FujuPlatformPackage`, and fails on a warning, on a site without
its page or assemblies, on any of Fuju's scene rendering types left in the trimmed `Fuju` assembly, or on WebGPU code
or WGSL anywhere in the site. `--browser` also opens the site and waits for its text; `--source` adds a feed for the
Fuju packages:

```sh
uv run --with playwright python3 tools/verify/check_package.py --browser chromium
```
