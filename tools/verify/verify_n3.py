import sys
import os

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from harness import open_app


def main():
    site_dir = sys.argv[1]
    with open_app(site_dir) as (page, console_logs, console_errors, page_errors, failed_requests):
        page.locator('[data-fuju-testid="increment"]').wait_for(state="attached", timeout=15000)

        dom = page.evaluate("""() => {
            const surf = document.querySelector('.fuju-surface');
            const card = document.querySelector('[data-fuju-testid="card"]');
            const clip = document.querySelector('[data-fuju-testid="clip-box"]');
            const opacityBox = document.querySelector('[data-fuju-testid="opacity-box"]');
            const scaleBox = document.querySelector('[data-fuju-testid="scale-box"]');
            const inc = document.querySelector('[data-fuju-testid="increment"]');
            const incQuad = inc?.querySelector('.fuju-quad');
            window.__incQuad = incQuad;
            return {
                canvasCount: surf.querySelectorAll('canvas:not(.fuju-image):not(.fuju-glyph-canvas)').length,
                quadCount: surf.querySelectorAll('.fuju-quad').length,
                shadow: card?.querySelector('.fuju-shadow')?.style.boxShadow || '',
                cardRadius: card?.querySelector('.fuju-quad')?.style.borderRadius || '',
                cardBorder: card?.querySelector('.fuju-quad')?.style.borderWidth || '',
                clipOverflow: clip?.querySelector('.fuju-clip')?.style.overflow || '',
                opacityVal: opacityBox?.closest ? opacityBox.querySelector('.fuju-layer')?.style.opacity || getComputedStyle(opacityBox).opacity : '',
                hasLayerAncestorOrSelf: Boolean(opacityBox?.querySelector('.fuju-layer') || opacityBox?.closest('.fuju-layer')),
                hasTransformAncestorOrSelf: Boolean(scaleBox?.querySelector('.fuju-transform') || scaleBox?.closest('.fuju-transform')),
                incInitialBg: incQuad ? incQuad.style.backgroundColor : '',
                incRect: inc.getBoundingClientRect().toJSON(),
            };
        }""")
        print("N3_DOM:", dom)
        assert dom["canvasCount"] == 0, f"Unexpected canvas in N3: {dom}"
        assert dom["quadCount"] >= 4, f"Too few quads: {dom}"
        assert dom["shadow"], f"Missing box-shadow on elevated card: {dom}"
        assert dom["cardRadius"] and dom["cardRadius"] != "0px", f"Missing card border-radius: {dom}"
        assert dom["clipOverflow"] == "hidden", f"Missing clip overflow hidden: {dom}"
        assert dom["hasLayerAncestorOrSelf"], f"Missing fuju-layer for opacity: {dom}"
        assert dom["hasTransformAncestorOrSelf"], f"Missing fuju-transform for scale: {dom}"

        # Hover the increment button and verify in-place mutation of the exact same DOM quad element
        r = dom["incRect"]
        cx, cy = r["x"] + r["width"] / 2, r["y"] + r["height"] / 2
        page.mouse.move(cx, cy)
        page.wait_for_function(
            f"() => document.querySelector('[data-fuju-testid=\"increment\"] .fuju-quad')?.style.backgroundColor !== {dom['incInitialBg']!r}",
            timeout=5000,
        )
        same_ref = page.evaluate("""() => {
            const cur = document.querySelector('[data-fuju-testid="increment"] .fuju-quad');
            return { same: cur === window.__incQuad, bg: cur?.style.backgroundColor };
        }""")
        assert same_ref["same"], f"Quad element was replaced instead of mutated in place! {same_ref}"

        page.mouse.click(cx, cy)
        page.wait_for_function(
            """() => {
                const c = document.querySelector('[data-testid="count"]');
                return c && (c.textContent || '').includes('1');
            }""",
            timeout=5000,
        )
        assert any("N2_CLICKED count=1" in line for line in console_logs), f"Click log missing: {console_logs}"
        assert not failed_requests, f"Failed requests: {failed_requests}"
        assert not page_errors, f"Page errors: {page_errors}"
        assert not console_errors, f"Console errors: {console_errors}"
        print(f"N3_PASS quads={dom['quadCount']} hoverBg={same_ref['bg']} inPlace={same_ref['same']}")


if __name__ == "__main__":
    main()
