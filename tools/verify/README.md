# Verification scripts

Playwright checks run against a published Showcase `wwwroot` (`dotnet publish samples/Showcase/Showcase.csproj -c Release`
writes `artifacts/publish/Showcase/release/wwwroot`). Each takes `--browser chromium|firefox|webkit` (or the
`FUJU_BROWSER` environment variable; Chromium by default) and exits non-zero on the first failed check:

```sh
uv run --with playwright python3 -m playwright install chromium firefox webkit
uv run --with playwright python3 tools/verify/verify_all.py artifacts/publish/Showcase/release/wwwroot --browser firefox
```

- `verify_all.py <wwwroot> [--screenshots-dir <dir>] [--content-hint verify]`: every Showcase tab: start-up without
  presentation canvases, DOM text width and baseline, hover changing elements in place, buttons and toggles, native
  text fields, the virtualized list under the wheel, menus, tooltips, dialogs, a secondary window, vector and bitmap
  graphics, and the switch to the dark theme. With `--content-hint verify` the sinks also encode the content of every
  node they keep and log (as a console error, which fails the check) any that differs from what they sent before.
- `verify_text.py <wwwroot>`: each DOM text span's width against the advance HarfRust gave it and its baseline against
  the one Fuju laid it out on, and, for every span but synthetic bold, the width the browser gave the span before the
  page corrected it, listing every span. A span with no advance, baseline or uncorrected width fails, as does a tab in
  a span. Synthetic-bold ligatures must be spans of their own, neither letter-spaced nor scaled (no synthetic-bold span
  without joined letters is scaled); each word of the synthetic-bold Arabic sample must be one span in the bundled
  Noto Sans Arabic, not letter-spaced, as wide before correction as the joined word and not as its isolated letters.
- `verify_textfields.py <wwwroot>`: the native text fields: editing, programmatic text without echo, Tab between fields
  and from the last field to a button without the window losing focus, password reveal, multiline input and its own
  scrolling under the wheel, one named accessible text box per field, and the focus staying in the window when a
  focused field goes away. Then compositions: in Chromium the browser's IME path through the DevTools Protocol
  (`Input.imeSetComposition`, `Input.insertText`), elsewhere the composition events dispatched by the page. Composed
  text stays out of the bound value until committed, each commit is one edit (and, in Chromium, one undo step),
  Escape and Tab act as usual after one, a composition ended by the loss of focus leaves the field and the value
  agreeing, text the application sets during one ends it without the end being reported, and a field disabled during
  one agrees with its value. Also: an email and a number field (their purpose set through the page's debug hook)
  report a keyboard selection to Fuju; a focused field that is disabled gives up the focus without the window losing
  it; the page's loss of focus reaches Fuju before the field's; the keys that move the caret in a text area inside a
  scrolled view reach the text area and leave the view where it is; and a setting is stored under the application's
  id and read back after a reload.
- `verify_frames.py <wwwroot>`: while the Graphics tab's busy ring turns (a change of paint only), with the sinks using
  the core's hint of what changed, verifying it, and ignoring it: no element outside the ring changes, frames keep
  nodes and are smaller with the hint than without, and bitmap pixels updated with no node painting them again reach
  the page. It prints each mode's median frame (bytes of operations, characters of strings, drawing operations, nodes
  begun, kept and retained), and the same for the frames of a scroll of the List tab.

The accessibility counts use Chromium's own tree through the DevTools Protocol; in Firefox and WebKit they use
Playwright's role computation, which the scripts print. The scripts set the page's `FujuDomWebDebug` before the
application starts when they need it: `contentHint` (`verify` or `ignore`), `frameLog` (each frame's numbers) and
`exposeApi` (the page's library as `FujuDomWebDebug.api`).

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
