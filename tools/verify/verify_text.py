import sys
import os

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from harness import open_app


def main():
    site_dir = sys.argv[1]
    with open_app(site_dir) as (page, console_logs, console_errors, page_errors, failed_requests):
        page.locator('[data-fuju-testid="typo-cjk"]').wait_for(state="attached", timeout=15000)

        results = page.evaluate("""() => {
            const surf = document.querySelector('.fuju-surface');
            const spans = Array.from(surf.querySelectorAll('span.fuju-text'));
            const canvas = document.createElement('canvas');
            const ctx = canvas.getContext('2d');
            const surfRect = surf.getBoundingClientRect();

            const widthFailures = [];
            const baselineFailures = [];
            const items = [];

            for (const s of spans) {
                const text = s.textContent || '';
                const adv = s.__fujuAdvance;
                const expBaseline = s.__fujuBaselineY;
                const rect = s.getBoundingClientRect();
                const nodeEl = s.closest('.fuju-node');
                const nodeRect = nodeEl ? nodeEl.getBoundingClientRect() : surfRect;
                const fontSize = parseFloat(s.style.fontSize) || 14;

                const range = document.createRange();
                range.selectNodeContents(s);
                const tRect = range.getBoundingClientRect();

                ctx.font = (s.style.fontStyle === 'italic' ? 'italic ' : '') + s.style.fontWeight + ' ' + s.style.fontSize + ' ' + s.style.fontFamily;
                const m = ctx.measureText('Hg');
                const ascent = Number.isFinite(m.fontBoundingBoxAscent) ? m.fontBoundingBoxAscent : fontSize * 0.8;
                const actualBaseline = (tRect.top - nodeRect.top) + ascent;
                const baselineErr = Number.isFinite(expBaseline) && tRect.height > 0 ? Math.abs(actualBaseline - expBaseline) : 0;

                const widthTol = Math.max(0.5, (adv || 0) * 0.01);
                const widthErr = Number.isFinite(adv) && adv > 0 ? Math.abs(rect.width - adv) : 0;

                const info = {
                    text,
                    fontSize,
                    weight: s.style.fontWeight,
                    family: s.style.fontFamily,
                    adv,
                    rectW: rect.width,
                    widthErr,
                    widthTol,
                    expBaseline,
                    actualBaseline,
                    baselineErr,
                };
                items.push(info);
                if (Number.isFinite(adv) && adv > 0 && widthErr > widthTol) {
                    widthFailures.push(info);
                }
                if (baselineErr > 0.5) {
                    baselineFailures.push(info);
                }
            }

            return {
                canvasCount: surf.querySelectorAll('canvas:not(.fuju-image):not(.fuju-glyph-canvas)').length,
                spanCount: spans.length,
                texts: spans.map(s => s.textContent),
                widthFailures,
                baselineFailures,
                items,
            };
        }""")

        print(f"TEXT_SPANS: {results['spanCount']} canvasCount={results['canvasCount']}")
        for it in results["items"]:
            print(f"  span={it['text']!r} fam={it['family']} w={it['weight']} adv={it['adv']:.2f} rectW={it['rectW']:.2f} wErr={it['widthErr']:.2f} bErr={it['baselineErr']:.2f}")

        assert results["canvasCount"] == 0, f"Unexpected canvas in the text check: {results['canvasCount']}"
        assert results["spanCount"] >= 8, f"Expected >= 8 text spans, got {results['spanCount']}"
        assert any("Ellipsis" in t for t in results["texts"]) and any("…" in t for t in results["texts"]), f"Missing ellipsis span: {results['texts']}"
        assert any("你好" in t for t in results["texts"]), f"Missing CJK span: {results['texts']}"
        assert not results["widthFailures"], f"Text width check failed: {results['widthFailures']}"
        assert not results["baselineFailures"], f"Text baseline check failed: {results['baselineFailures']}"
        assert not failed_requests, f"Failed requests: {failed_requests}"
        assert not page_errors, f"Page errors: {page_errors}"
        assert not console_errors, f"Console errors: {console_errors}"
        print(f"TEXT_METRICS_PASS spans={results['spanCount']}")


if __name__ == "__main__":
    main()
