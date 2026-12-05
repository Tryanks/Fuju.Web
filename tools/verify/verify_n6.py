import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from harness import open_app


def click_center(page, selector):
    loc = page.locator(selector).first
    loc.wait_for(state="attached", timeout=10000)
    box = loc.bounding_box()
    assert box and box["width"] > 0 and box["height"] > 0, f"Zero bounding box for {selector}: {box}"
    page.mouse.click(box["x"] + box["width"] / 2, box["y"] + box["height"] / 2)
    return box


def main():
    site_dir = sys.argv[1]
    with open_app(site_dir) as (page, console_logs, console_errors, page_errors, failed_requests):
        cdp = page.context.new_cdp_session(page)
        page.locator('[data-fuju-testid="menu-btn"]').wait_for(state="attached", timeout=15000)
        page.wait_for_function(
            """() => {
                const btn = document.querySelector('[data-fuju-testid="menu-btn"]');
                return btn && btn.getBoundingClientRect().width > 0;
            }""",
            timeout=10000,
        )

        # 1. MenuFlyout popup opens in its own .fuju-popup surface and handles click
        click_center(page, '[data-fuju-testid="menu-btn"]')
        page.wait_for_function(
            """() => {
                const p = document.querySelector('.fuju-popup[data-fuju-popup-id]');
                if (!p || getComputedStyle(p).visibility !== 'visible' || !p.textContent.includes('Action A')) return false;
                const t = p.querySelector('.fuju-transform');
                if (t && getComputedStyle(t).transform !== 'none' && getComputedStyle(t).transform !== 'matrix(1, 0, 0, 1, 0, 0)') return false;
                const spans = Array.from(p.querySelectorAll('span.fuju-text'));
                const a = spans.find(s => s.textContent.trim() === 'Action A');
                if (!a) return false;
                const pr = p.getBoundingClientRect();
                const ar = a.getBoundingClientRect();
                return ar.top > pr.top + 4 && ar.bottom < pr.bottom - 4;
            }""",
            timeout=10000,
        )
        # Ensure zero WebGL/WebGPU canvases in window or popup surfaces too
        assert page.evaluate("() => document.querySelectorAll('.fuju-surface canvas:not(.fuju-image):not(.fuju-glyph-canvas)').length") == 0

        item_box = page.evaluate("""() => {
            const p = document.querySelector('.fuju-popup[data-fuju-popup-id]');
            const spans = Array.from(p.querySelectorAll('span.fuju-text'));
            const a = spans.find(s => s.textContent.trim() === 'Action A');
            if (!a) return null;
            const node = a.closest('.fuju-node') || a;
            const r = node.getBoundingClientRect();
            return { x: r.left, y: r.top, w: r.width, h: r.height };
        }""")
        assert item_box and item_box["w"] > 0, f"MenuFlyout Action A box missing: {item_box}"
        page.mouse.click(item_box["x"] + item_box["w"] / 2, item_box["y"] + item_box["h"] / 2)
        page.wait_for_function(
            """() => {
                const st = document.querySelector('[data-fuju-testid="n6-status"]');
                return st && st.textContent.includes('Menu=Action A') && !document.querySelector('.fuju-popup[data-fuju-popup-id]');
            }""",
            timeout=10000,
        )

        # 2. ToolTip popup opens on hover and closes when pointer leaves
        tip_box = page.locator('[data-fuju-testid="tooltip-btn"]').first.bounding_box()
        assert tip_box, "tooltip-btn bounding box missing"
        page.mouse.move(tip_box["x"] + tip_box["width"] / 2, tip_box["y"] + tip_box["height"] / 2)
        page.wait_for_function(
            """() => {
                const popups = Array.from(document.querySelectorAll('.fuju-popup[data-fuju-popup-id]'));
                return popups.some(p => getComputedStyle(p).visibility === 'visible' && p.textContent.includes('Helpful tooltip text'));
            }""",
            timeout=10000,
        )
        page.mouse.move(2, 2)
        page.wait_for_function(
            "() => !Array.from(document.querySelectorAll('.fuju-popup[data-fuju-popup-id]')).some(p => p.textContent.includes('Helpful tooltip text'))",
            timeout=10000,
        )

        # 3. ContentDialog renders over window and confirms
        click_center(page, '[data-fuju-testid="dialog-btn"]')
        page.wait_for_function(
            """() => {
                if (!document.body.textContent.includes('Confirm Action')) return false;
                const spans = Array.from(document.querySelectorAll('.fuju-surface span.fuju-text'));
                const c = spans.find(s => s.textContent.trim() === 'Confirm');
                if (!c) return false;
                const tr = c.closest('.fuju-transform');
                return !tr || getComputedStyle(tr).transform === 'none' || getComputedStyle(tr).transform === 'matrix(1, 0, 0, 1, 0, 0)';
            }""",
            timeout=10000,
        )
        confirm_box = page.evaluate("""() => {
            const spans = Array.from(document.querySelectorAll('.fuju-surface span.fuju-text'));
            const c = spans.find(s => s.textContent.trim() === 'Confirm');
            if (!c) return null;
            const node = c.closest('.fuju-node') || c;
            const r = node.getBoundingClientRect();
            return { x: r.left, y: r.top, w: r.width, h: r.height };
        }""")
        assert confirm_box and confirm_box["w"] > 0, f"Confirm button box missing: {confirm_box}"
        page.mouse.click(confirm_box["x"] + confirm_box["w"] / 2, confirm_box["y"] + confirm_box["h"] / 2)
        page.wait_for_function(
            """() => {
                const st = document.querySelector('[data-fuju-testid="n6-status"]');
                return st && st.textContent.includes('Dialog=Confirmed') && !document.body.textContent.includes('Proceed with DOM rendering?');
            }""",
            timeout=10000,
        )

        # 4. Secondary window opens, receives pointer click, updates shared state, and closes
        click_center(page, '.fuju-a11y [role="switch"]')
        page.wait_for_function(
            """() => {
                const sec = document.querySelector('.fuju-secondary-window[data-fuju-window-id]');
                return sec && sec.textContent.includes('Secondary clicks:');
            }""",
            timeout=10000,
        )
        click_center(page, '.fuju-secondary-window [data-fuju-testid="secondary-click"]')
        page.wait_for_function(
            """() => {
                const st = document.querySelector('[data-fuju-testid="n6-status"]');
                const secText = document.querySelector('.fuju-secondary-window [data-fuju-testid="secondary-text"]');
                return st && st.textContent.includes('Sec=1') && secText && secText.textContent.includes('Secondary clicks: 1');
            }""",
            timeout=10000,
        )
        click_center(page, '.fuju-secondary-window [data-fuju-testid="secondary-close"]')
        page.wait_for_function(
            "() => !document.querySelector('.fuju-secondary-window[data-fuju-window-id]')",
            timeout=10000,
        )

        # 5. CDP Accessibility Tree check: each interactive control appears once, presentation nodes stay out of AXTree
        ax = cdp.send("Accessibility.getFullAXTree")
        nodes = [n for n in ax.get("nodes", []) if not n.get("ignored")]

        def count_named(role, name):
            return sum(
                1
                for n in nodes
                if (n.get("role") or {}).get("value") == role
                and ((n.get("name") or {}).get("value") or "").strip() == name
            )

        dec_count = count_named("button", "Decrement")
        inc_count = count_named("button", "Increment")
        tip_count = count_named("button", "Tooltip Target")
        dlg_count = count_named("button", "Open Dialog")
        sw_count = count_named("switch", "Secondary Window")
        # Presentation spans must not appear as un-ignored StaticText in addition to any a11y element
        typo_static_count = sum(
            1
            for n in nodes
            if (n.get("role") or {}).get("value") == "StaticText"
            and ((n.get("name") or {}).get("value") or "").strip() == "Typography Showcase"
        )

        print("N6_AX_COUNTS:", {
            "decrement": dec_count,
            "increment": inc_count,
            "tooltip": tip_count,
            "dialog": dlg_count,
            "switch": sw_count,
            "typoStatic": typo_static_count,
        })
        assert dec_count == 1, f"Decrement appeared {dec_count} times in AXTree"
        assert inc_count == 1, f"Increment appeared {inc_count} times in AXTree"
        assert tip_count == 1, f"Tooltip Target appeared {tip_count} times in AXTree"
        assert dlg_count == 1, f"Open Dialog appeared {dlg_count} times in AXTree"
        assert sw_count == 1, f"Secondary Window switch appeared {sw_count} times in AXTree"
        assert typo_static_count == 1, f"Expected single a11y StaticText for 'Typography Showcase', got {typo_static_count}"

        aria_hidden_warns = [l for l in console_logs if "aria-hidden" in l.lower()]
        assert not aria_hidden_warns, f"aria-hidden console warnings: {aria_hidden_warns}"
        assert not failed_requests, f"Failed requests: {failed_requests}"
        assert not page_errors, f"Page errors: {page_errors}"
        assert not console_errors, f"Console errors: {console_errors}"
        print("N6_PASS popups=ok secondary=ok axSingle=True")


if __name__ == "__main__":
    main()
