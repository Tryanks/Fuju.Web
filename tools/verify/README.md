# Verification scripts for Tryanks.Fuju.NativeWeb

Run Playwright checks with `uv run --with playwright python3 ...` against a published `wwwroot` directory:

- `verify_all.py <wwwroot> [--screenshots-dir <dir>]`: full end-to-end verification across all Showcase tabs (boot, zero WebGL/WebGPU canvas, typography width/baseline metrics, Fluent controls & hover in-place mutation, native text fields + AXTree, virtualized `ListView` wheel scrolling, menus/tooltips/dialogs/secondary windows, vector/bitmap graphics & Light/Dark theme switch).
- `verify_text.py <wwwroot>`: focused DOM text width and baseline accuracy check.
- `verify_textfields.py <wwwroot>`: focused native text field editing, echo suppression, reveal password, multiline, and CDP accessibility check.
