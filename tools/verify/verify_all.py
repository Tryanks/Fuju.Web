"""End-to-end check of every Showcase tab in one browser (see README.md)."""

import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from checks import check_text_spans, click_and_wait, click_center, get_box, sample_pixels, text_center_when_still, verify_text_fields_tab
from harness import argument_parser, open_app


def save_shot(page, shots_dir, name):
    if not shots_dir:
        return
    os.makedirs(shots_dir, exist_ok=True)
    path = os.path.join(shots_dir, name)
    page.screenshot(path=path)
    print(f"SHOT_SAVED: {path}")


def check_locale(page):
    """Changing a browser preference updates the written date and leaves the regional date alone."""
    selector = '[data-fuju-testid="typo-locale"]'
    sample = page.locator(selector)
    original = sample.text_content()
    assert "·" in original
    numeric = original.split("·")[-1].strip()
    try:
        for language, month in (("fr-FR", "avril"), ("es-ES", "abril")):
            page.evaluate("""language => {
                Object.defineProperty(navigator, "languages", {value: [language, "en"], configurable: true});
                window.dispatchEvent(new Event("languagechange"));
            }""", language)
            page.wait_for_function("([sel, month]) => document.querySelector(sel)?.textContent.includes(month)",
                                   arg=[selector, month], timeout=5000)
            assert sample.text_content().split("·")[-1].strip() == numeric
    finally:
        page.evaluate("""() => {
            delete navigator.languages;
            window.dispatchEvent(new Event("languagechange"));
        }""")
    page.wait_for_function("([sel, text]) => document.querySelector(sel)?.textContent === text",
                           arg=[selector, original], timeout=5000)


def main():
    parser = argument_parser()
    parser.add_argument("--screenshots-dir", default="")
    parser.add_argument("--nav-boxes-out", default="")
    parser.add_argument("--content-hint", default="use", choices=("use", "verify", "ignore"),
                        help="verify: the sinks check every node they keep against its content and log a difference")
    args = parser.parse_args()

    debug = {"contentHint": args.content_hint} if args.content_hint != "use" else None
    with open_app(args.site_dir, args.browser, viewport=(1280, 720), debug=debug) as app:
        page = app.page
        print("BROWSER:", args.browser)

        # Wait for first DOM text spans on Tab 1
        page.locator('[data-fuju-testid="typo-cjk"]').wait_for(state="attached", timeout=15000)
        page.wait_for_timeout(150)

        # Structural check: real DOM text nodes, zero WebGL/WebGPU/scene presentation canvases
        struct = page.evaluate("""() => ({
            windowAttr: document.querySelector('[data-fuju-window-id]')?.getAttribute('data-fuju-window-id'),
            failed: !!document.querySelector('[data-fuju-failed]'),
            sceneCanvases: document.querySelectorAll('.fuju-surface canvas:not(.fuju-image):not(.fuju-glyph-image)').length,
            textSpans: document.querySelectorAll('.fuju-surface span.fuju-text').length,
        })""")
        print("STRUCTURE:", struct)
        assert struct["windowAttr"], "Missing data-fuju-window-id"
        assert not struct["failed"], "Unexpected data-fuju-failed"
        assert struct["sceneCanvases"] == 0, f"Unexpected scene canvases: {struct}"
        assert struct["textSpans"] > 10, f"Expected real DOM text spans: {struct}"

        nav_ids = ["tab-typography", "tab-controls", "tab-textfields", "tab-list", "tab-overlays", "tab-graphics", "tab-a11y", "theme-toggle"]
        nav_boxes = {}
        for tid in nav_ids:
            b = get_box(page, f'[data-fuju-testid="{tid}"]')
            nav_boxes[tid] = {"cx": b["x"] + b["width"] / 2, "cy": b["y"] + b["height"] / 2}
        if args.nav_boxes_out:
            os.makedirs(os.path.dirname(os.path.abspath(args.nav_boxes_out)), exist_ok=True)
            with open(args.nav_boxes_out, "w", encoding="utf-8") as f:
                json.dump(nav_boxes, f, indent=2)

        # 1. Typography tab
        check_text_spans(page, remote=app.remote, estimated=args.estimated_text)
        check_locale(page)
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

        # File drops go to the same handler in a WebAssembly window and a served window.
        page.evaluate("""() => {
            const target = document.querySelector('[data-fuju-testid="files-state"]');
            const box = target.getBoundingClientRect();
            const transfer = new DataTransfer();
            Object.defineProperties(transfer, {
                effectAllowed: {value: 'copy'}, dropEffect: {value: 'none', writable: true}
            });
            transfer.items.add(new File(['hello'], '名.txt'));
            for (const type of ['dragenter', 'dragover', 'drop']) {
                const event = new DragEvent(type, {bubbles: true, cancelable: true, dataTransfer: transfer,
                    clientX: box.left + box.width / 2, clientY: box.top + box.height / 2});
                if (target.dispatchEvent(event)) throw new Error(type + ' was not handled');
            }
        }""")
        page.wait_for_function("""() => document.querySelector('[data-fuju-testid="files-state"]')?.textContent.includes('Drop=名.txt:5')""", timeout=10000)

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
        page.locator('[data-fuju-testid="tf-primary"] input[data-fuju-field]').wait_for(state="attached", timeout=10000)
        page.wait_for_timeout(120)
        save_shot(page, args.screenshots_dir, "03-textfields.png")
        verify_text_fields_tab(app)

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
        action_a = text_center_when_still(page, '.fuju-popup', 'Action A')
        click_and_wait(page, action_a, "() => document.querySelector('[data-fuju-testid=\"overlay-status\"]')?.textContent.includes('Menu=Action A')",
                       '[data-fuju-testid="overlay-status"]')

        # ToolTip
        tip_box = get_box(page, '[data-fuju-testid="tooltip-btn"]')
        page.mouse.move(tip_box["x"] + tip_box["width"] / 2, tip_box["y"] + tip_box["height"] / 2)
        page.wait_for_function("() => Array.from(document.querySelectorAll('.fuju-popup')).some(p => p.textContent.includes('Helpful tooltip text'))", timeout=5000)

        # A text field in a flyout is a native field of the flyout's surface, owned by its place in the window's mirror;
        # it takes keys, and when Escape closes the flyout the page's focus goes back into the window.
        note = '.fuju-popup [data-fuju-testid="note-field"] input[data-fuju-field]'
        click_center(page, '[data-fuju-testid="note-btn"]')
        page.locator(note).wait_for(state="attached", timeout=5000)
        page.wait_for_timeout(300)
        click_center(page, note)
        page.wait_for_function(f"() => document.activeElement === document.querySelector({note!r})", timeout=5000)
        page.keyboard.type("hi")
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"overlay-status\"]')?.textContent.includes('Note=hi')", timeout=5000)
        page.wait_for_function(f"() => {{ const f = document.querySelector({note!r}); "
                               "return !!f.id && !!document.querySelector('.fuju-a11y [aria-owns=\"' + f.id + '\"]') && f.getAttribute('aria-label') === 'Note'; }",
                               timeout=5000)
        page.keyboard.press("Escape")
        page.wait_for_function("() => !document.querySelector('[data-fuju-field]') && !!document.activeElement.closest('.fuju-main-window')", timeout=5000)

        # Dialog (drawn inside the window, so a served page shows it as well)
        click_center(page, '[data-fuju-testid="dialog-btn"]')
        confirm_box = text_center_when_still(page, 'body', 'Confirm')
        page.mouse.click(confirm_box["x"], confirm_box["y"])
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"overlay-status\"]')?.textContent.includes('Dialog=Confirmed')", timeout=5000)

        # Secondary window
        click_center(page, '[data-fuju-testid="secondary-switch"]')
        page.locator('.fuju-secondary-window [data-fuju-testid="secondary-click"]').wait_for(state="attached", timeout=5000)
        page.wait_for_timeout(120)
        click_center(page, '.fuju-secondary-window [data-fuju-testid="secondary-click"]')
        page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"overlay-status\"]')?.textContent.includes('Sec=1')", timeout=5000)
        click_center(page, '.fuju-secondary-window [data-fuju-testid="secondary-close"]')
        page.wait_for_function("() => !document.querySelector('.fuju-secondary-window')", timeout=5000)

        # 6. Graphics tab + Light & Dark theme switch
        click_center(page, '[data-fuju-testid="tab-graphics"]')
        page.locator('[data-fuju-testid="raster-image"]').wait_for(state="attached", timeout=10000)
        page.locator('[data-fuju-testid="gfx-bitmap-canvas"]').wait_for(state="attached", timeout=10000)
        # The images are decoded after the tab shows, and their canvases come with a later frame.
        for image in ["svg-image"] if args.server else ["svg-image", "raster-image"]:
            page.locator(f'[data-fuju-testid="{image}"] canvas.fuju-image').wait_for(state="attached", timeout=10000)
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
        if args.server:
            print("SKIPPED_SERVER: the raster image, a BMP, which Fuju's own decoders (the server's) do not read")
        else:
            assert gfx["rasImg"] and gfx["rasImg"][3] > 0, f"Empty raster-image canvas: {gfx}"
        assert gfx["mutImg"] and gfx["mutImg"][3] > 0, f"Empty gfx-bitmap-canvas: {gfx}"

        # The paints SVG has none for, drawn on a canvas: a sweep gradient turns clockwise from the right (red there, cyan
        # on the left, yellow-green below), and a picture is drawn out to the edges of its shape. The first pixels a map
        # or an angle got wrong would move are these.
        paints = page.evaluate("""() => {
            const at = (id, x, y) => {
                const c = document.querySelector(`[data-fuju-testid="${id}"] canvas.fuju-path-canvas`);
                if (!c || !c.width) return null;
                return [...c.getContext('2d').getImageData(Math.floor(c.width * x), Math.floor(c.height * y), 1, 1).data];
            };
            const turned = document.querySelector('[data-fuju-testid="turned-text"] .fuju-transform');
            return {
                right: at('sweep-gradient', 0.8, 0.52), left: at('sweep-gradient', 0.2, 0.5), below: at('sweep-gradient', 0.5, 0.8), corner: at('sweep-gradient', 0.04, 0.04),
                pattern: at('pattern-brush', 0.5, 0.5), clamped: at('clamped-image-brush', 0.04, 0.5),
                turned: turned ? getComputedStyle(turned).transform : null,
                blended: [...document.querySelectorAll('[data-fuju-testid="blend-layer"] .fuju-layer')].map(e => getComputedStyle(e).mixBlendMode),
                strokes: [...document.querySelectorAll('[data-fuju-testid="text-stroke"] .fuju-text')].map(e => getComputedStyle(e).webkitTextStrokeWidth),
            };
        }""")
        print("GRAPHICS_PAINTS:", paints)
        assert paints["right"][0] > 200 and paints["right"][2] < 60, f"The sweep gradient is not red on the right: {paints}"
        assert paints["left"][0] < 60 and paints["left"][1] > 200 and paints["left"][2] > 200, f"The sweep gradient is not cyan on the left: {paints}"
        assert paints["below"][1] > 200 and paints["below"][2] < 60, f"The sweep gradient does not turn clockwise: {paints}"
        assert paints["corner"][3] == 0, f"The sweep gradient leaves its shape: {paints}"
        assert paints["pattern"][3] == 255 and paints["clamped"][3] == 255, f"An image brush left its shape empty: {paints}"
        assert paints["turned"] and paints["turned"].startswith("matrix(0.93"), f"The turned text is not turned: {paints}"
        assert paints["blended"] == ["multiply"], f"The blended layer is not blended: {paints}"
        assert sorted(paints["strokes"]) == ["0px", "4px"], f"The text's stroke is not a span of its own: {paints}"

        # Both the mask and its content belong to a small isolated layer. The rest stays in the DOM.
        mask = page.locator('[data-fuju-testid="masked-layer"] canvas.fuju-composite')
        mask.wait_for(state="attached", timeout=5000)
        assert mask.evaluate("c => c.width > 0 && c.style.width === '52px' && !c.closest('.fuju-surface').__fujuOutput")

        # A path clip (an even-odd square ring, placed and scaled) inside which a rounded-rectangle clip cuts the corners:
        # the purple fill shows on the ring only, not in its hole nor at a cut corner. A triangle mirrored in right-to-left
        # layout covers the top-right half of its node, not the top-left.
        clip_box = '[data-fuju-testid="path-clip-box"]'
        clip_dom = page.evaluate("""(selector) => {
            const el = document.querySelector(selector + ' > div.fuju-clip-path');
            const id = el && el.firstElementChild && el.firstElementChild.querySelector('clipPath')?.id;
            return { id, clip: el && getComputedStyle(el).clipPath, rule: id && document.getElementById(id).querySelector('path').getAttribute('clip-rule'),
                     rounded: !!(el && el.querySelector(':scope > div.fuju-clip')) };
        }""", clip_box)
        assert clip_dom["id"] and clip_dom["id"] in (clip_dom["clip"] or "") and clip_dom["rule"] == "evenodd" and clip_dom["rounded"], f"Path clip elements: {clip_dom}"
        ring, hole, corner = sample_pixels(page, clip_box, [(7 / 44, 0.5), (0.5, 0.5), (1.5 / 44, 1.5 / 44)])
        purple = (135, 23, 153)
        near = lambda c: sum(abs(a - b) for a, b in zip(c, purple)) < 40
        print(f"PATH_CLIP: ring={ring} hole={hole} corner={corner}")
        assert near(ring) and not near(hole) and not near(corner), f"Path clip pixels: ring={ring} hole={hole} corner={corner}"
        mirrored_in, mirrored_out = sample_pixels(page, '[data-fuju-testid="mirrored-clip-box"]', [(40 / 44, 20 / 44), (4 / 44, 20 / 44)])
        print(f"MIRRORED_PATH_CLIP: inside={mirrored_in} outside={mirrored_out}")
        assert near(mirrored_in) and not near(mirrored_out), f"Mirrored path clip pixels: inside={mirrored_in} outside={mirrored_out}"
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

        app.assert_clean()
        print(f"SHOWCASE_PASS browser={args.browser} tabs=7 theme=dark graphics=ok list_virtualized=ok textfields=ok typography=ok")


if __name__ == "__main__":
    main()
