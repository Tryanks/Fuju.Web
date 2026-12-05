"""The Typography tab's DOM text against HarfRust's layout: each span's width and baseline (see README.md)."""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from checks import check_text_spans
from harness import argument_parser, open_app


def main():
    args = argument_parser().parse_args()
    with open_app(args.site_dir, args.browser) as app:
        page = app.page
        page.locator('[data-fuju-testid="typo-cjk"]').wait_for(state="attached", timeout=15000)
        res = check_text_spans(page, minimum=8, verbose=True)
        texts = [it["text"] for it in res["items"]]
        canvases = page.evaluate("() => document.querySelectorAll('.fuju-surface canvas:not(.fuju-image):not(.fuju-glyph-canvas)').length")
        assert canvases == 0, f"Unexpected presentation canvases: {canvases}"
        assert any("…" in t for t in texts), f"Missing ellipsis span: {texts}"
        assert any("你好" in t for t in texts), f"Missing CJK span: {texts}"
        app.assert_clean()
        print(f"TEXT_METRICS_PASS browser={args.browser} spans={res['count']}")


if __name__ == "__main__":
    main()
