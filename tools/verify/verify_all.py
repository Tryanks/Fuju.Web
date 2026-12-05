import argparse
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from harness import open_app


def get_box(page, selector):
    loc = page.locator(selector).first
    loc.wait_for(state="attached", timeout=15000)
    box = loc.bounding_box()
    assert box and box["width"] > 0 and box["height"] > 0, f"Zero box for {selector}: {box}"
    return box


def click_center(page, selector, x_ratio=0.5, y_ratio=0.5):
    box = get_box(page, selector)
    page.mouse.click(box["x"] + box["width"] * x_ratio, box["y"] + box["height"] * y_ratio)
    return box


def wait_settled(page, selector):
    page.wait_for_function(
        f"""() => {{
            const el = document.querySelector({selector!r});
            if (!el) return false;
            const t = getComputedStyle(el).transform;
            return t === 'none' || t === 'matrix(1, 0, 0, 1, 0, 0)';
        }}""",
        timeout=5000,
    )


def save_shot(page, shots_dir, name):
    if not shots_dir:
        return
    os.makedirs(shots_dir, exist_ok=True)
    path = os.path.join(shots_dir, name)
    page.screenshot(path=path)
    print(f"SHOT_SAVED: {path}")


def check_typography_spans(page):
    res = page.evaluate("""() => {
        const surf = document.querySelector('.fuju-surface');
        const spans = Array.from(surf.querySelectorAll('span.fuju-text'));
        const canvas = document.createElement('canvas');
        const ctx = canvas.getContext('2d');
        const surfRect = surf.getBoundingClientRect();

        const widthFailures = [];
        const baselineFailures = [];
        let checked = 0;

        for (const s of spans) {
            const text = s.textContent || '';
            const adv = s.__fujuAdvance;
            const expBaseline = s.__fujuBaselineY;
            const rect = s.getBoundingClientRect();
            if (rect.width <= 0) continue;
            checked++;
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

            if (Number.isFinite(adv) && adv > 0 && widthErr > widthTol) {
                widthFailures.push({ text, adv, rectW: rect.width, widthErr, widthTol });
            }
            if (Number.isFinite(expBaseline) && tRect.height > 0 && baselineErr > 0.5) {
                baselineFailures.push({ text, expBaseline, actualBaseline, baselineErr });
            }
        }
        return { checked, widthFailures, baselineFailures };
    }""")
    print(f"TYPOGRAPHY_SPANS_CHECKED={res['checked']} widthFails={len(res['widthFailures'])} baselineFails={len(res['baselineFailures'])}")
    assert res["checked"] > 10, f"Too few DOM text spans checked: {res}"
    assert not res["widthFailures"], f"Text width failures: {res['widthFailures'][:5]}"
    assert not res["baselineFailures"], f"Text baseline failures: {res['baselineFailures'][:5]}"


def verify_textfields_tab(page, cdp):
    primary_sel = 'input[data-fuju-field][data-testid="tf-primary"]'
    second_sel = 'input[data-fuju-field][data-testid="tf-second"]'
    pw_sel = 'input[data-fuju-field][data-testid="tf-password"]'
    multi_sel = 'textarea[data-fuju-field][data-testid="tf-multiline"]'

    counts = page.evaluate("""() => ({
        primary: document.querySelectorAll('[data-testid="tf-primary"]').length,
        second: document.querySelectorAll('[data-testid="tf-second"]').length,
        password: document.querySelectorAll('[data-testid="tf-password"]').length,
        multiline: document.querySelectorAll('[data-testid="tf-multiline"]').length,
        a11yInputs: document.querySelectorAll('.fuju-a11y input[data-testid], .fuju-a11y textarea[data-testid]').length,
    })""")
    assert counts == {"primary": 1, "second": 1, "password": 1, "multiline": 1, "a11yInputs": 0}, f"Unexpected field counts: {counts}"

    click_center(page, primary_sel)
    page.wait_for_function(f"() => document.activeElement === document.querySelector({primary_sel!r})", timeout=5000)
    page.keyboard.type("Hello World")
    for _ in range(5):
        page.keyboard.press("Backspace")
    page.wait_for_function(
        f"() => document.querySelector({primary_sel!r}).value === 'Hello ' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Mirror=[Hello ]')",
        timeout=5000,
    )

    page.keyboard.press("Control+a")
    page.evaluate("""(pasteText) => {
        const el = document.querySelector('input[data-fuju-field][data-testid="tf-primary"]');
        el.setRangeText(pasteText, el.selectionStart, el.selectionEnd, 'end');
        el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertFromPaste', data: pasteText }));
    }""", "NativeWeb!")
    page.wait_for_function(
        f"() => document.querySelector({primary_sel!r}).value === 'NativeWeb!' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Mirror=[NativeWeb!]')",
        timeout=5000,
    )

    edits_before = page.evaluate("""() => {
        const el = document.querySelector('input[data-fuju-field][data-testid="tf-primary"]');
        window.__domInputCount = 0;
        window.__onDomInput = () => { window.__domInputCount++; };
        el.addEventListener('input', window.__onDomInput);
        const m = document.querySelector('[data-fuju-testid="tf-mirror"]').textContent;
        return Number(/Edits=(\\d+)/.exec(m)[1]);
    }""")
    assert edits_before > 0

    click_center(page, '[data-fuju-testid="tf-set-btn"]')
    page.wait_for_function(
        f"() => document.querySelector({primary_sel!r}).value === 'Programmatic 42' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Mirror=[Programmatic 42]')",
        timeout=5000,
    )
    page.wait_for_timeout(100)
    assert page.evaluate("() => window.__domInputCount") == 0, "Programmatic SetText echoed DOM input"
    edits_after_set = page.evaluate("() => Number(/Edits=(\\d+)/.exec(document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent)[1])")
    assert edits_after_set <= edits_before + 1, f"SetText echoed: {edits_before} -> {edits_after_set}"

    click_center(page, '[data-fuju-testid="tf-clear-btn"]')
    page.wait_for_function(
        f"() => document.querySelector({primary_sel!r}).value === '' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Mirror=[]')",
        timeout=5000,
    )
    page.wait_for_timeout(100)
    assert page.evaluate("() => window.__domInputCount") == 0, "Programmatic Clear echoed DOM input"

    # Tab traversal
    click_center(page, primary_sel)
    page.wait_for_function(f"() => document.activeElement === document.querySelector({primary_sel!r})", timeout=5000)
    page.keyboard.press("Tab")
    page.wait_for_function(f"() => document.activeElement === document.querySelector({second_sel!r})", timeout=5000)
    page.keyboard.type("Second")
    page.wait_for_function(
        f"() => document.querySelector({second_sel!r}).value === 'Second' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Second=[Second]')",
        timeout=5000,
    )

    # Password reveal
    click_center(page, pw_sel)
    page.wait_for_function(f"() => document.activeElement === document.querySelector({pw_sel!r})", timeout=5000)
    assert page.evaluate(f"() => document.querySelector({pw_sel!r}).type") == "password"
    page.keyboard.type("secret123")
    page.wait_for_function(
        """() => {
            const host = document.querySelector('[data-fuju-testid="tf-password"]');
            const svgs = host ? Array.from(host.querySelectorAll('svg.fuju-svg')) : [];
            return svgs.some(s => s.getBoundingClientRect().width > 0);
        }""",
        timeout=5000,
    )
    reveal_box = page.evaluate("""() => {
        const host = document.querySelector('[data-fuju-testid="tf-password"]');
        const svg = Array.from(host.querySelectorAll('svg.fuju-svg')).find(s => s.getBoundingClientRect().width > 0);
        const r = svg.closest('.fuju-node').getBoundingClientRect();
        return { x: r.left, y: r.top, w: r.width, h: r.height };
    }""")
    page.mouse.move(reveal_box["x"] + reveal_box["w"] / 2, reveal_box["y"] + reveal_box["h"] / 2)
    page.mouse.down()
    try:
        page.wait_for_function(f"() => document.querySelector({pw_sel!r}).type === 'text'", timeout=5000)
    finally:
        page.mouse.up()
    page.wait_for_function(f"() => document.querySelector({pw_sel!r}).type === 'password'", timeout=5000)

    # Multiline
    click_center(page, multi_sel)
    page.wait_for_function(f"() => document.activeElement === document.querySelector({multi_sel!r})", timeout=5000)
    page.keyboard.type("Line 1")
    page.keyboard.press("Enter")
    page.keyboard.type("Line 2")
    page.wait_for_function(
        f"() => document.querySelector({multi_sel!r}).value === 'Line 1\\nLine 2' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Multi=[Line 1\\\\nLine 2]')",
        timeout=5000,
    )

    ax = cdp.send("Accessibility.getFullAXTree")
    nodes = [n for n in ax.get("nodes", []) if not n.get("ignored")]
    for name in ("Primary Input", "Second Input", "Password", "Multiline"):
        count = sum(
            1
            for n in nodes
            if (n.get("role") or {}).get("value") == "textbox"
            and ((n.get("name") or {}).get("value") or "").strip() == name
        )
        assert count == 1, f"Expected exactly 1 AX textbox for {name}, got {count}"


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("site_dir")
    parser.add_argument("--screenshots-dir", default="")
    parser.add_argument("--nav-boxes-out", default="")
    args = parser.parse_args()

    with open_app(args.site_dir) as (page, console_logs, console_errors, page_errors, failed_requests):
        page.set_viewport_size({"width": 1280, "height": 720})
        cdp = page.context.new_cdp_session(page)

        # Wait for first DOM text spans on Tab 1
        page.locator('[data-fuju-testid="typo-cjk"]').wait_for(state="attached", timeout=15000)
        page.wait_for_timeout(150)

        # Structural check: real DOM text nodes, zero WebGL/WebGPU/scene presentation canvases
        struct = page.evaluate("""() => ({
            windowAttr: document.querySelector('[data-fuju-window-id]')?.getAttribute('data-fuju-window-id'),
            failed: !!document.querySelector('[data-fuju-failed]'),
            sceneCanvases: document.querySelectorAll('.fuju-surface canvas:not(.fuju-image):not(.fuju-glyph-canvas)').length,
            textSpans: document.querySelectorAll('.fuju-surface span.fuju-text').length,
        })""")
        print("STRUCTURE:", struct)
        assert struct["windowAttr"], "Missing data-fuju-window-id"
        assert not struct["failed"], "Unexpected data-fuju-failed"
        assert struct["sceneCanvases"] == 0, f"Unexpected scene canvases: {struct}"
        assert struct["textSpans"] > 10, f"Expected real DOM text spans: {struct}"

        nav_ids = ["tab-typography", "tab-controls", "tab-textfields", "tab-list", "tab-overlays", "tab-graphics", "theme-toggle"]
        nav_boxes = {}
        for tid in nav_ids:
            b = get_box(page, f'[data-fuju-testid="{tid}"]')
            nav_boxes[tid] = {"cx": b["x"] + b["width"] / 2, "cy": b["y"] + b["height"] / 2}
        if args.nav_boxes_out:
            os.makedirs(os.path.dirname(os.path.abspath(args.nav_boxes_out)), exist_ok=True)
            with open(args.nav_boxes_out, "w", encoding="utf-8") as f:
                json.dump(nav_boxes, f, indent=2)

        # 1. Typography tab
        check_typography_spans(page)
        assert page.evaluate("""() => {
            const st = document.querySelector('[data-fuju-testid="typo-static"]');
            const rtl = document.querySelector('[data-fuju-testid="typo-rtl"]');
            const ell = document.querySelector('[data-fuju-testid="typo-ellipsis"]');
            return !!st && !!rtl && !!ell && !!rtl.querySelector('.fuju-text');
        }"""), "Missing expected typography nodes"
        save_shot(page, args.screenshots_dir, "01-typography.png")

        link_box = page.evaluate("""() => {
            const link = document.querySelector('.fuju-a11y a, .fuju-a11y [role="link"]');
            if (!link) return null;
            const r = link.getBoundingClientRect();
            return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
        }""")
        assert link_box, "Inline hyperlink missing from accessibility mirror"
        page.mouse.click(link_box["x"], link_box["y"])
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"typo-link-count\"]')?.textContent === 'Inline link clicks: 1'", timeout=5000)

        # 2. Controls tab
        click_center(page, '[data-fuju-testid="tab-controls"]')
        page.locator('[data-fuju-testid="btn-inc"]').wait_for(state="attached", timeout=10000)
        page.wait_for_timeout(120)
        save_shot(page, args.screenshots_dir, "02-controls.png")

        inc_before = page.evaluate("""() => {
            const quad = document.querySelector('[data-fuju-testid="btn-inc"] .fuju-quad');
            window.__incQuad = quad;
            return quad ? getComputedStyle(quad).backgroundColor : null;
        }""")
        inc_box = get_box(page, '[data-fuju-testid="btn-inc"]')
        page.mouse.move(inc_box["x"] + inc_box["width"] / 2, inc_box["y"] + inc_box["height"] / 2)
        page.wait_for_function(
            f"() => getComputedStyle(document.querySelector('[data-fuju-testid=\"btn-inc\"] .fuju-quad')).backgroundColor !== {inc_before!r}",
            timeout=5000,
        )
        same_quad = page.evaluate("() => window.__incQuad === document.querySelector('[data-fuju-testid=\"btn-inc\"] .fuju-quad')")
        assert same_quad, "Hover mutated DOM quad by replacing element instead of in-place style mutation!"

        click_center(page, '[data-fuju-testid="btn-inc"]')
        click_center(page, '[data-fuju-testid="btn-inc"]')
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"counter-value\"]')?.textContent === 'Clicked 2 times'", timeout=5000)
        click_center(page, '[data-fuju-testid="btn-dec"]')
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"counter-value\"]')?.textContent === 'Clicked 1 times'", timeout=5000)

        click_center(page, '[data-fuju-testid="switch-toggle"]')
        click_center(page, '[data-fuju-testid="checkbox-agree"]')
        click_center(page, '[data-fuju-testid="radio-choice"]', x_ratio=0.5, y_ratio=0.84)
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"controls-state\"]')?.textContent === 'Switch=True; Agreed=True; Radio=2'", timeout=5000)

        click_center(page, '[data-fuju-testid="slider-val"]', x_ratio=0.85, y_ratio=0.5)
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"slider-status\"]')?.textContent !== 'Level: 45%'", timeout=5000)

        metrics_tab_box = page.evaluate("""() => {
            const tab = Array.from(document.querySelectorAll('.fuju-a11y [role="tab"]'))
                .find(el => (el.getAttribute('aria-label') || el.textContent || '').includes('Metrics'));
            if (!tab) return null;
            const r = tab.getBoundingClientRect();
            return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
        }""")
        assert metrics_tab_box, "Metrics TabViewItem missing"
        page.mouse.click(metrics_tab_box["x"], metrics_tab_box["y"])
        page.wait_for_function("() => document.body.textContent.includes('Live slider=')", timeout=5000)

        # 3. Text Fields tab
        click_center(page, '[data-fuju-testid="tab-textfields"]')
        page.locator('input[data-fuju-field][data-testid="tf-primary"]').wait_for(state="attached", timeout=10000)
        page.wait_for_timeout(120)
        save_shot(page, args.screenshots_dir, "03-textfields.png")
        verify_textfields_tab(page, cdp)

        # 4. List tab (250-item virtualized ListView)
        click_center(page, '[data-fuju-testid="tab-list"]')
        page.locator('[data-fuju-testid="list-virtual"]').wait_for(state="attached", timeout=10000)
        page.locator('[data-fuju-testid="list-row-0"]').wait_for(state="attached", timeout=10000)
        page.wait_for_timeout(120)
        save_shot(page, args.screenshots_dir, "04-list.png")

        list_init_count = page.evaluate("() => document.querySelectorAll('[data-fuju-testid^=\"list-row-\"]').length")
        print("LIST_INITIAL_RENDERED_ROWS:", list_init_count)
        assert 5 <= list_init_count < 40, f"Expected virtualized subset (<40 out of 250), got {list_init_count}"

        click_center(page, '[data-fuju-testid="list-row-2"]')
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"list-selected\"]')?.textContent.includes('Selected=2')", timeout=5000)

        lbox = get_box(page, '[data-fuju-testid="list-virtual"]')
        page.mouse.move(lbox["x"] + lbox["width"] / 2, lbox["y"] + lbox["height"] / 2)
        for _ in range(4):
            page.mouse.wheel(0, 600)
            page.wait_for_timeout(80)

        page.wait_for_function(
            """() => {
                const rows = Array.from(document.querySelectorAll('[data-fuju-testid^="list-row-"]'));
                const ids = rows.map(r => Number(r.getAttribute('data-fuju-testid').replace('list-row-', '')));
                return ids.length > 0 && Math.max(...ids) >= 20 && !ids.includes(0);
            }""",
            timeout=5000,
        )
        list_after_count = page.evaluate("() => document.querySelectorAll('[data-fuju-testid^=\"list-row-\"]').length")
        print("LIST_SCROLLED_RENDERED_ROWS:", list_after_count)
        assert list_after_count < 40, f"List virtualization leaked rows after scroll: {list_after_count}"

        # 5. Overlays tab
        click_center(page, '[data-fuju-testid="tab-overlays"]')
        page.locator('[data-fuju-testid="menu-btn"]').wait_for(state="attached", timeout=10000)
        page.wait_for_timeout(120)
        save_shot(page, args.screenshots_dir, "05-overlays.png")

        click_center(page, '[data-fuju-testid="menu-btn"]')
        page.locator('.fuju-popup').first.wait_for(state="attached", timeout=5000)
        page.wait_for_timeout(300)
        wait_settled(page, '.fuju-popup')
        action_a = page.evaluate("""() => {
            const p = document.querySelector('.fuju-popup');
            const span = Array.from(p.querySelectorAll('span.fuju-text')).find(s => s.textContent.trim() === 'Action A');
            if (!span) return null;
            const r = span.getBoundingClientRect();
            return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
        }""")
        assert action_a, "MenuFlyout Action A item missing"
        page.mouse.click(action_a["x"], action_a["y"])
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"n6-status\"]')?.textContent.includes('Menu=Action A')", timeout=5000)

        # ToolTip
        tip_box = get_box(page, '[data-fuju-testid="tooltip-btn"]')
        page.mouse.move(tip_box["x"] + tip_box["width"] / 2, tip_box["y"] + tip_box["height"] / 2)
        page.wait_for_function("() => Array.from(document.querySelectorAll('.fuju-popup')).some(p => p.textContent.includes('Helpful tooltip text'))", timeout=5000)

        # Dialog
        click_center(page, '[data-fuju-testid="dialog-btn"]')
        page.wait_for_function("() => Array.from(document.querySelectorAll('span.fuju-text')).some(s => s.textContent.trim() === 'Confirm')", timeout=5000)
        page.wait_for_timeout(320)
        confirm_box = page.evaluate("""() => {
            const span = Array.from(document.querySelectorAll('span.fuju-text')).find(s => s.textContent.trim() === 'Confirm');
            if (!span) return null;
            const r = span.getBoundingClientRect();
            return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
        }""")
        assert confirm_box, "Dialog Confirm button missing"
        page.mouse.click(confirm_box["x"], confirm_box["y"])
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"n6-status\"]')?.textContent.includes('Dialog=Confirmed')", timeout=5000)

        # Secondary window
        click_center(page, '[data-fuju-testid="secondary-switch"]')
        page.locator('.fuju-secondary-window [data-fuju-testid="secondary-click"]').wait_for(state="attached", timeout=5000)
        page.wait_for_timeout(120)
        click_center(page, '.fuju-secondary-window [data-fuju-testid="secondary-click"]')
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"n6-status\"]')?.textContent.includes('Sec=1')", timeout=5000)
        click_center(page, '.fuju-secondary-window [data-fuju-testid="secondary-close"]')
        page.wait_for_function("() => !document.querySelector('.fuju-secondary-window')", timeout=5000)

        # 6. Graphics tab + Light & Dark theme switch
        click_center(page, '[data-fuju-testid="tab-graphics"]')
        page.locator('[data-fuju-testid="raster-image"]').wait_for(state="attached", timeout=10000)
        page.locator('[data-fuju-testid="gfx-bitmap-canvas"]').wait_for(state="attached", timeout=10000)
        page.wait_for_timeout(180)

        gfx = page.evaluate("""() => {
            const svgs = ['fluent-icon-reg', 'fluent-icon', 'fluent-icon-color', 'fluent-icon-settings', 'progress-ring', 'stroke-canvas'];
            const svgOk = svgs.every(id => (document.querySelectorAll(`[data-fuju-testid="${id}"] svg.fuju-svg path`).length) > 0);
            const sampleCenter = (id) => {
                const c = document.querySelector(`[data-fuju-testid="${id}"] canvas.fuju-image`);
                if (!c || c.width === 0 || c.height === 0) return null;
                const ctx = c.getContext('2d');
                const d = ctx.getImageData(Math.floor(c.width / 2), Math.floor(c.height / 2), 1, 1).data;
                return [d[0], d[1], d[2], d[3]];
            };
            const svgImg = sampleCenter('svg-image');
            const rasImg = sampleCenter('raster-image');
            const mutImg = sampleCenter('gfx-bitmap-canvas');
            const lightBg = getComputedStyle(document.querySelector('.fuju-surface')).backgroundColor;
            return { svgOk, svgImg, rasImg, mutImg, lightBg };
        }""")
        print("GRAPHICS_LIGHT:", gfx)
        assert gfx["svgOk"], f"Missing vector SVG paths: {gfx}"
        assert gfx["svgImg"] and gfx["svgImg"][3] > 0, f"Empty svg-image canvas: {gfx}"
        assert gfx["rasImg"] and gfx["rasImg"][3] > 0, f"Empty raster-image canvas: {gfx}"
        assert gfx["mutImg"] and gfx["mutImg"][3] > 0, f"Empty gfx-bitmap-canvas: {gfx}"
        save_shot(page, args.screenshots_dir, "06-graphics-light.png")

        # Mutable bitmap update
        click_center(page, '[data-fuju-testid="bmp-update"]')
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"bmp-phase\"]')?.textContent === 'BitmapPhase=1'", timeout=5000)
        page.wait_for_timeout(100)
        mut_after = page.evaluate("""() => {
            const c = document.querySelector('[data-fuju-testid="gfx-bitmap-canvas"] canvas.fuju-image');
            const d = c.getContext('2d').getImageData(Math.floor(c.width / 2), Math.floor(c.height / 2), 1, 1).data;
            return [d[0], d[1], d[2], d[3]];
        }""")
        assert mut_after != gfx["mutImg"], f"Bitmap canvas pixels did not change after Bitmap.Update(): {gfx['mutImg']} -> {mut_after}"

        # Dark theme switch
        click_center(page, '[data-fuju-testid="theme-toggle"]')
        page.wait_for_function(
            f"() => document.querySelector('[data-fuju-testid=\"theme-label\"]')?.textContent === 'Dark' && getComputedStyle(document.querySelector('.fuju-surface')).backgroundColor !== {gfx['lightBg']!r}",
            timeout=5000,
        )
        page.wait_for_timeout(150)
        dark_bg = page.evaluate("() => getComputedStyle(document.querySelector('.fuju-surface')).backgroundColor")
        print(f"THEME_SWITCH: light={gfx['lightBg']} dark={dark_bg}")
        save_shot(page, args.screenshots_dir, "07-graphics-dark.png")

        aria_warns = [l for l in console_logs if "aria-hidden" in l.lower()]
        assert not aria_warns, f"aria-hidden warnings: {aria_warns}"
        assert not console_errors, f"Console errors: {console_errors}"
        assert not page_errors, f"Page errors: {page_errors}"
        assert not failed_requests, f"Failed requests: {failed_requests}"
        print("N9_VERIFY_ALL_PASS tabs=6 theme=dark graphics=ok list_virtualized=ok textfields=ok typography=ok")


if __name__ == "__main__":
    main()
