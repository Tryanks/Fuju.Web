# Verification scripts

Playwright checks run against a published Showcase `wwwroot` (`dotnet publish samples/Showcase/Showcase.csproj -c Release`
writes `artifacts/publish/Showcase/release/wwwroot`). Each takes `--browser chromium|firefox|webkit` (or the
`FUJU_BROWSER` environment variable; Chromium by default) and exits non-zero on the first failed check:

```sh
uv run --with playwright python3 -m playwright install chromium firefox webkit
uv run --with playwright python3 tools/verify/verify_all.py artifacts/publish/Showcase/release/wwwroot --browser firefox
```

A page a desktop application serves (`samples/ShowcaseDesktop`, see the README) is checked by passing its address,
token included, instead of a `wwwroot`; start the application afresh for each script, as they expect its first state:

```sh
dotnet run --project samples/ShowcaseDesktop        # prints SHOWCASE_URL http://127.0.0.1:<port>/?t=<token>
uv run --with playwright python3 tools/verify/verify_all.py 'http://127.0.0.1:<port>/?t=<token>'
```

`verify_all.py`, `verify_text.py` and `verify_frames.py` apply. `verify_served.py <executable>` starts the desktop
Showcase itself (`dotnet build samples/ShowcaseDesktop` writes `artifacts/bin/ShowcaseDesktop/debug/ShowcaseDesktop`)
and checks what the page asks of its browser and the application's lifetime: a copy and a paste in two drawn fields
through the browser's clipboard (inserted once), a file picked in the browser and read by the application, a file the
application saves offered as the browser's download and read back, a link opened in a new tab without an opener and one
the popup blocker refuses reported refused, a note saved from the page read back by the application after it starts
again, quitting with two pages open (both say the application ended, the process exits with 0), and a page whose
application was killed trying the address until the application runs again. It uses the `<input>` and download in
every browser (`FujuDomWebDebug.filePickers = 'input'`): a test cannot answer Chromium's File System Access pickers. On such a page `verify_all.py` skips the native text
fields, the menu and the tooltip (the page has neither yet), clicks the link and the TabView's tab where their
text is drawn (it has no accessibility mirror), and `check_text_spans` reports instead of failing a span in the
browser's fonts whose natural width differs by up to 15% from the desktop text system's (the span is drawn at the
latter). `verify_textfields.py` and `verify_accessibility.py` check what such a page does not have.

- `verify_all.py <wwwroot> [--screenshots-dir <dir>] [--content-hint verify]`: every Showcase tab: start-up without
  presentation canvases, DOM text width and baseline, hover changing elements in place, buttons and toggles, native
  text fields, the virtualized list under the wheel, menus, tooltips, dialogs, a secondary window, vector and bitmap
  graphics, path clips (an even-odd ring, placed and scaled, its corners cut by a rounded clip inside it: the fill
  shows on the ring only; a triangle mirrored in right-to-left layout; read from a screenshot), and the switch to the
  dark theme. With `--content-hint verify` the sinks also encode the content of every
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
  it, and so does one the page focuses after Fuju disabled it but before the frame that disables its element (the
  page's frames held in between); the page's loss of focus reaches Fuju before the field's, which Fuju does not take
  for the user's, and when the page has the focus back Fuju focuses the field again and it takes keys; the keys that move the caret in a text area inside a
  scrolled view reach the text area and leave the view where it is; and a setting is stored under the application's
  id and read back after a reload.
- `verify_accessibility.py <wwwroot> [--keep-going]`: the Accessibility tab read back from the browser's accessibility
  tree (Chromium's through the DevTools Protocol `Accessibility.getFullAXTree`) and from the mirror's DOM (in every
  browser): a toggle button is pressed, a check box checked, a selectable list a list box of options with one
  selected and a multiple-selection one `aria-multiselectable`; an announcement reaches a live region; a menu's
  headers name its groups, with nothing but generic elements between; a calendar is a grid with row and column indexes
  and its days as column headers; an open date picker names its popup with `aria-controls`, which resolves in the
  mirror and goes when it closes; no node is exposed twice (no painted element outside `aria-hidden`, no mirror element
  repeating a native field, each field owned by its place) and no text field is unlabelled; a named number box's field
  is a spin button with the number box's name, focused or not; on every Tab the page's
  focus is on Fuju's focused element (a mirror element or the native field), never inside `aria-hidden`, and in
  Chromium it is the accessibility tree's focused node; typing and an IME composition keep the field focused and every
  mirror element in place, and the composition commits. `--keep-going` runs every check and lists each failure.
- `verify_frames.py <wwwroot>`: while the Graphics tab's busy ring turns (a change of paint only), with the sinks using
  the core's hint of what changed, verifying it, and ignoring it: no element outside the ring changes, frames keep
  nodes and are smaller with the hint than without, and bitmap pixels updated with no node painting them again reach
  the page. It prints each mode's median frame (bytes of operations, characters of strings, drawing operations, nodes
  begun, kept and retained), and the same for the frames of a scroll of the List tab.

The accessibility counts of `verify_textfields.py` use Chromium's own tree through the DevTools Protocol; in Firefox and WebKit they use
Playwright's role computation, which the scripts print. The scripts set the page's `FujuDomWebDebug` before the
application starts when they need it: `contentHint` (`verify` or `ignore`), `frameLog` (each frame's numbers) and
`exposeApi` (the page's library as `FujuDomWebDebug.api`).

`check_frame_reader.mjs` needs no browser: it loads the page's core, `fuju_domweb.core.js`, into a minimal DOM in Node and applies the
frames the unit test `FramesForThePageReaderAreWrittenOut` writes to `artifacts/frame-fixtures`, so a change to the
frame format on one side only fails it; it also checks that a frame cut short is refused and logged once, and that the
page refuses every frame after it until one that starts with a reset, and that each path clip (one by the even-odd
rule among them) clips by an SVG `<clipPath>` of its own. Run it after the unit tests:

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
