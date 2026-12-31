# Verification scripts

Playwright checks run against a published Showcase `wwwroot` (`dotnet publish samples/Showcase/Showcase.csproj -c Release`
writes `artifacts/publish/Showcase/release/wwwroot`). Each takes `--browser chromium|firefox|webkit` (or the
`FUJU_BROWSER` environment variable; Chromium by default) and exits non-zero on the first failed check:

```sh
uv run --with playwright python3 -m playwright install chromium firefox webkit
uv run --with playwright python3 tools/verify/verify_all.py artifacts/publish/Showcase/release/wwwroot --browser firefox
```

A page an application serves (see the README) is checked by passing its address, token included, instead of a
`wwwroot`; each script expects the application's first state, so `served.py` starts the application afresh for one
script, passes the address it prints (`SHOWCASE_URL <url>`) and stops it afterwards. Two applications serve the
Showcase: `samples/ShowcaseServer`, the application served with no desktop (`RemoteBrowserServer.Run`), which needs no
display (what CI runs, and what users copy), and `samples/ShowcaseDesktop`, a desktop application with its own window:

```sh
dotnet build samples/ShowcaseServer
uv run --with playwright python3 tools/verify/served.py artifacts/bin/ShowcaseServer/debug/ShowcaseServer \
    tools/verify/verify_all.py --browser firefox --server
dotnet build samples/ShowcaseDesktop
uv run --with playwright python3 tools/verify/served.py artifacts/bin/ShowcaseDesktop/debug/ShowcaseDesktop \
    tools/verify/verify_textfields.py --browser webkit
```

`verify_all.py`, `verify_text.py`, `verify_frames.py`, `verify_textfields.py` and `verify_accessibility.py` apply;
`verify_two_pages.py` and `verify_served.py` apply only there. `verify_served.py <executable>` starts the application
itself (`samples/ShowcaseServer`'s, as CI does, or `samples/ShowcaseDesktop`'s with `--quit stdin`) and checks what the page asks of its
browser and the application's lifetime: a copy and a cut in one native field and a paste in another through the
browser's clipboard (each inserted once), a file picked in the browser and read by the application, a file the
application saves offered as the browser's download and read back, a link opened in a new tab without an opener and
one the popup blocker refuses reported refused, the same picker, download and link from a menu's items, a note saved
from the page read back by the application after it starts again, quitting with two pages open (both say the
application ended, the process exits with 0; the server is quit with SIGTERM, the desktop sample with `quit` on its
standard input), and a page whose application was killed trying the address until the
application runs again. It uses the `<input>` and download in every browser (`FujuDomWebDebug.filePickers =
'input'`): a test cannot answer Chromium's File System Access pickers. On such a page `check_text_spans` reports
instead of failing a span in the browser's fonts whose natural width differs by up to 15% from the desktop text
system's (the span is drawn at the latter), and the text field checks find each field by its painted node's test id
and check that a saved setting is the application's (the page stores none, and the application reads it back after a
reload). The server measures the text the bundled fonts lack and decodes images with the application's platform's own
text system and decoder. Served by `samples/ShowcaseServer`, that is the package's server platform: HarfRust over the
system's font files, estimating by script what none covers, and Fuju's own decoders (PNG; JPEG, WebP and GIF on
Linux). `--server` says so: the Graphics tab's BMP image, which only a system decoder reads, is not checked.
`--estimated-text` says the server has no font files to measure with (a machine or container without the fonts for
Chinese, Japanese and Hebrew): a span's natural width is then not compared (the span is still drawn at the server's
width); estimates are within 15% of what Chromium and WebKit draw on macOS, but Hebrew is 20% wider than Firefox draws
it. Served by `samples/ShowcaseDesktop`, both are checked: the widths against the system's text system (Core Text on
macOS) and the BMP decoded by its decoder.

- `verify_all.py <wwwroot> [--screenshots-dir <dir>] [--content-hint verify]`: every Showcase tab: start-up without
  presentation canvases, DOM text width and baseline, a change of the browser's language reaching Fuju, hover
  changing elements in place, buttons, a file dropped and one pasted, a full-screen area in the browser's full screen and
  back (also left in the middle of the browser's entry), native text fields, the virtualized list under the wheel (the rows that leave
  are gone from the page), menus, tooltips, a native text field in a flyout (typed into, owned by its place in the
  mirror, and the focus back in the window when Escape closes it), a secondary window,
  vector and bitmap graphics, path clips (an even-odd ring, placed and scaled, its corners cut by a rounded clip inside it: the fill
  shows on the ring only; a triangle mirrored in right-to-left layout; read from a screenshot), the Graphics tab's
  brushes, strokes, blending and transforms (read from a screenshot and the elements' styles), and the switch to the
  dark theme. With `--content-hint verify` the sinks also encode the content of every
  node they keep and log (as a console error, which fails the check) any that differs from what they sent before.
- `verify_text.py <wwwroot>`: each DOM text span's width against the advance HarfRust gave it and its baseline against
  the one Fuju laid it out on, and, for every span but synthetic bold, the width the browser gave the span before the
  page corrected it, listing every span. A span with no advance, baseline or uncorrected width fails, as does a tab in
  a span. Synthetic-bold ligatures must be spans of their own, neither letter-spaced nor scaled (no synthetic-bold span
  without joined letters is scaled); each word of the synthetic-bold Arabic sample must be one span in the bundled
  Noto Sans Arabic, not letter-spaced, as wide before correction as the joined word and not as its isolated letters.
- `verify_textfields.py <wwwroot>` checks composition alongside an inline mention and removal through its accessible
  button. For native text fields it checks editing, programmatic text without echo, Tab between
  fields and from the last field to a button without the window losing focus, keys typed right after Tab reaching the
  next field (on a served page while the connection is slowed), password reveal, multiline input and its own scrolling
  under the wheel, one named accessible text box per field, and the focus staying in the window when a focused field
  goes away. Then compositions: in Chromium the browser's IME path through the DevTools Protocol
  (`Input.imeSetComposition`, `Input.insertText`), elsewhere the composition events dispatched by the page. Composed
  text stays out of the bound value until committed, each commit is one edit (and, in Chromium, one undo step), Escape
  and Tab act as usual after one, a composition ended by the loss of focus leaves the field and the value agreeing,
  text the application sets during one ends it without the end being reported, and a field disabled during one agrees
  with its value. Also: an email and a number field (the primary field, given each purpose by the Showcase's Purpose
  button) stay inputs of type text with their purpose's keyboard and report a keyboard selection to Fuju;
  typing fast into a field whose binding rewrites every edit (upper case) keeps every
  letter in its place and ends with the rewritten text, on a served page with what the application sends held back 250
  ms meanwhile, and there letters typed after a click that empties a field stay in it; two letters typed inside
  "hello" as the application replaces it with "Programmatic 42", before the new text reaches the field, stay together
  at the caret's offset, in order, and the field and the application agree; a focused field that is disabled gives up
  the focus without the window losing it, and so does one the page focuses after Fuju disabled it but before the frame
  that disables its element (the page's frames held in between); the page's loss of focus reaches Fuju before the
  field's, which Fuju does not take for the user's, and when the page has the focus back Fuju focuses the field again
  and it takes keys; the keys that move the caret in a text area inside a scrolled view reach the text area and leave
  the view where it is; and a setting is stored under the application's id and read back after a reload. A paste whose
  event comes with no key, as from the browser's own menu, gives text, a file or a picture to a field whose pastes the
  application takes, the browser's own to another, and the paste command to an editor Fuju draws; a picture the
  application copies is written as a PNG (the page's write is caught, so the computer's clipboard is left alone).
- `verify_accessibility.py <wwwroot> [--keep-going]`: the Accessibility tab read back from the browser's accessibility
  tree (Chromium's through the DevTools Protocol `Accessibility.getFullAXTree`) and from the mirror's DOM (in every
  browser): a toggle button is pressed, a check box checked, a selectable list a list box of options with one
  selected and a multiple-selection one `aria-multiselectable`; an announcement reaches a live region; a menu's
  headers name its groups, with nothing but generic elements between; a calendar is a grid whose rows and cells
  are numbered from one within its row and column counts, each cell in its row, with a named column header for each
  column; an open date picker names its popup with `aria-controls`, which resolves in the
  mirror and goes when it closes; no node is exposed twice (no painted element outside `aria-hidden`, no mirror element
  repeating a native field, each field owned by its place) and no text field is unlabelled; a named number box's field
  is a spin button with the number box's name, focused or not; on every Tab the page's
  focus is on Fuju's focused element (a mirror element or the native field), never inside `aria-hidden`, and in
  Chromium it is the accessibility tree's focused node; typing and an IME composition keep the field focused and every
  mirror element in place, and the composition commits. `--keep-going` runs every check and lists each failure.
- `verify_two_pages.py <address>`: two pages of one served application: a click in one changes what the application
  keeps outside its components (the Controls tab's count) in both, each window shows its own tab, and a page that leaves
  takes only its own window.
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
rule and one to the union of two layers among them) clips by an SVG `<clipPath>` of its own. Run it after the unit tests:

```sh
dotnet publish tests/Tryanks.Fuju.Web.Tests -c Release -r linux-x64
artifacts/publish/Tryanks.Fuju.Web.Tests/release_linux-x64/Tryanks.Fuju.Web.Tests
node tools/verify/check_frame_reader.mjs
```
