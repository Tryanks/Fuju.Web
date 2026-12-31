"""Checks shared by the verification scripts."""

import base64
import sys

from playwright.sync_api import TimeoutError as PlaywrightTimeoutError


def get_box(page, selector):
    loc = page.locator(selector).first
    loc.wait_for(state="attached", timeout=15000)
    box = loc.bounding_box()
    assert box and box["width"] > 0 and box["height"] > 0, f"Zero box for {selector}: {box}"
    return box


def sample_pixels(page, selector, points):
    """The colours (r, g, b) the page shows at points given in fractions of an element's box, read from a screenshot."""
    box = get_box(page, selector)
    png = page.screenshot(clip={"x": box["x"], "y": box["y"], "width": box["width"], "height": box["height"]})
    return page.evaluate("""async ([data, points]) => {
        const bitmap = await createImageBitmap(new Blob([Uint8Array.from(atob(data), c => c.charCodeAt(0))], { type: 'image/png' }));
        const canvas = document.createElement('canvas');
        canvas.width = bitmap.width;
        canvas.height = bitmap.height;
        const context = canvas.getContext('2d');
        context.drawImage(bitmap, 0, 0);
        return points.map(([x, y]) => Array.from(context.getImageData(Math.floor(x * bitmap.width), Math.floor(y * bitmap.height), 1, 1).data.slice(0, 3)));
    }""", [base64.b64encode(png).decode("ascii"), points])


def text_center_when_still(page, container, text):
    """The centre of the text span ``text`` in the first ``container`` once it lies inside the container and has not
    moved for 300 ms. A popup or a dialog opens with an animation Fuju draws (a menu's items slide in from above the
    popup), which can start late when the browser is busy: a click at a position read before it ends misses. The next
    press records its target and where the span was then (``window.__fujuPress``), which ``click_and_wait`` reports."""
    handle = page.wait_for_function(
        """([container, text]) => {
            const c = document.querySelector(container);
            const span = c && Array.from(c.querySelectorAll('span.fuju-text')).find(s => s.textContent.trim() === text);
            if (!span) return null;
            // A busy server can pause for several frames halfway through a menu's slide.
            // The translation layer is removed at rest, even when the last frame arrives late.
            if (c.classList.contains('fuju-popup') && span.closest('.fuju-transform')) {
                window.__fujuStill = null;
                return null;
            }
            const r = span.getBoundingClientRect(), b = c.getBoundingClientRect();
            const key = container + '|' + text + '|' + r.left + ',' + r.top + ',' + r.width;
            const now = performance.now(), last = window.__fujuStill;
            if (r.left < b.left || r.top < b.top || r.right > b.right || r.bottom > b.bottom || !last || last.key !== key) {
                window.__fujuStill = { key, since: now };
                return null;
            }
            if (now - last.since < 300) return null;
            window.__fujuPress = null;
            window.addEventListener('mousedown', (e) => {
                const s = c.isConnected && span.isConnected ? span.getBoundingClientRect() : null;
                window.__fujuPress = {
                    target: e.target.tagName.toLowerCase() + (e.target.className ? '.' + String(e.target.className).replace(/ /g, '.') : ''),
                    inPopup: !!e.target.closest('.fuju-popup'),
                    span: s ? `${s.left},${s.top} ${s.width}x${s.height}` : 'gone',
                };
            }, { capture: true, once: true });
            return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
        }""",
        arg=[container, text],
        timeout=5000,
    )
    return handle.json_value()


def click_and_wait(page, point, condition, shown, timeout=5000):
    """Clicks at ``point`` and waits for ``condition`` (a page function). When it does not hold in time, fails with what
    the page shows then: the element at the point, each popup with its text and place, the focused element, the text of
    ``shown`` (a selector), and, after ``text_center_when_still``, what the press hit and where the span was then."""
    page.mouse.click(point["x"], point["y"])
    try:
        page.wait_for_function(condition, timeout=timeout)
    except PlaywrightTimeoutError:
        state = page.evaluate(
            """([x, y, shown]) => {
                const describe = (e) => e ? e.tagName.toLowerCase() + (e.className ? '.' + String(e.className).replace(/ /g, '.') : '')
                    + (e.closest('[data-fuju-testid]') ? ' in ' + e.closest('[data-fuju-testid]').getAttribute('data-fuju-testid') : '') : null;
                return {
                    at: describe(document.elementFromPoint(x, y)),
                    popups: Array.from(document.querySelectorAll('.fuju-popup')).map(p => {
                        const r = p.getBoundingClientRect();
                        return `${Math.round(r.left)},${Math.round(r.top)} ${Math.round(r.width)}x${Math.round(r.height)} ${p.textContent.trim().slice(0, 60)}`;
                    }),
                    focused: describe(document.activeElement),
                    shown: document.querySelector(shown)?.textContent,
                    press: window.__fujuPress,
                };
            }""",
            [point["x"], point["y"], shown],
        )
        raise AssertionError(f"{condition} did not hold {timeout} ms after a click at {point}: {state}") from None


def click_center(page, selector, x_ratio=0.5, y_ratio=0.5):
    box = get_box(page, selector)
    page.mouse.click(box["x"] + box["width"] * x_ratio, box["y"] + box["height"] * y_ratio)
    return box


# Every span's width against the advance HarfRust gave it, and its baseline (found with a zero-size inline-block
# placed on it) against the baseline Fuju laid it out on. The page corrects a span's width to HarfRust's (or, for text
# in the browser's own fonts, to the width the browser measured it at), so the width the browser gave it before that
# correction (__fujuNatural) is checked too, within the same tolerance, for every span but synthetic bold, which the
# browsers draw narrower or wider than HarfRust does. A span without these values fails: the check never counts missing
# data as a match.
TEXT_SPANS_SCRIPT = """() => {
    const surfaces = Array.from(document.querySelectorAll('.fuju-surface'));
    const spans = surfaces.flatMap(s => Array.from(s.querySelectorAll('span.fuju-text')));
    const failures = [];
    const items = [];
    for (const s of spans) {
        const text = s.textContent || '';
        if (text.trim() === '') continue;
        const adv = s.__fujuAdvance;
        const expBaseline = s.__fujuBaselineY;
        const rect = s.getBoundingClientRect();
        const nodeEl = s.closest('.fuju-node') || s.closest('.fuju-surface');
        const nodeRect = nodeEl.getBoundingClientRect();
        const probe = document.createElement('span');
        probe.style.cssText = 'display:inline-block;width:0;height:0;vertical-align:baseline;';
        s.appendChild(probe);
        const actualBaseline = probe.getBoundingClientRect().bottom - nodeRect.top;
        probe.remove();
        const widthTol = Math.max(0.5, (Number.isFinite(adv) ? adv : 0) * 0.01);
        const widthErr = Number.isFinite(adv) ? Math.abs(rect.width - adv) : NaN;
        const natural = s.__fujuNatural;
        const syntheticBold = !!(s.__fujuText && s.__fujuText.syntheticBold);
        const browserFont = !!(s.__fujuText && s.__fujuText.browserFont);
        const cluster = !!(s.__fujuText && s.__fujuText.cluster);
        const joining = /[\u0600-\u08FF\u1800-\u18AF\uA840-\uA87F\uFB50-\uFDFF\uFE70-\uFEFF\u200C\u200D]/.test(text);
        const naturalErr = Number.isFinite(adv) && Number.isFinite(natural) ? Math.abs(natural - adv) : NaN;
        const baselineErr = Number.isFinite(expBaseline) ? Math.abs(actualBaseline - expBaseline) : NaN;
        const info = { text, family: s.style.fontFamily, size: s.style.fontSize, weight: s.style.fontWeight,
            letterSpacing: s.style.letterSpacing, transform: s.style.transform, natural, naturalErr, syntheticBold, browserFont, cluster, joining,
            adv, rectW: rect.width, widthErr, widthTol, expBaseline, actualBaseline, baselineErr };
        items.push(info);
        const problems = [];
        if (!Number.isFinite(adv) || adv <= 0) problems.push('no advance');
        else if (!(widthErr <= widthTol)) problems.push('width');
        if (!Number.isFinite(natural)) problems.push('no natural width');
        else if (!syntheticBold && !(naturalErr <= widthTol)) problems.push('natural width');
        if (!Number.isFinite(expBaseline)) problems.push('no baseline');
        else if (!(baselineErr <= 0.5)) problems.push('baseline');
        if (problems.length > 0) failures.push(Object.assign({ problems }, info));
    }
    return { count: items.length, items, failures };
}"""


def check_text_spans(page, minimum=10, verbose=False, remote=False, estimated=False):
    """``remote``: the page is served by a desktop application, which measures text the bundled fonts lack with its own
    text system and fonts; the browser draws it in its own at that advance, so such a span's natural width may differ
    from it by what two fonts differ by (bounded here at 15%), and the span is corrected to it all the same.
    ``estimated``: the serving application measures that text with no font (a server without font files estimates by
    script), so the browser's natural width is not compared with the advance; the span is still drawn at it."""
    res = page.evaluate(TEXT_SPANS_SCRIPT)
    if remote:
        kept = []
        for it in res["failures"]:
            if it["problems"] == ["natural width"] and it["browserFont"] and (estimated or it["naturalErr"] <= 0.15 * it["adv"]):
                print(f"REMOTE_FALLBACK_WIDTH text={it['text']!r} desktop={it['adv']:.2f} browser={it['natural']:.2f} drawn={it['rectW']:.2f}")
            else:
                kept.append(it)
        res["failures"] = kept
    if verbose:
        for it in res["items"]:
            print(f"  span={it['text']!r} fam={it['family']} size={it['size']} w={it['weight']} adv={it['adv']} "
                  f"rectW={it['rectW']:.2f} natural={it['natural']} wErr={it['widthErr']} bErr={it['baselineErr']} "
                  f"synBold={it['syntheticBold']} ls={it['letterSpacing']} tr={it['transform']}")
    worst_w = max((it["widthErr"] for it in res["items"]), default=0)
    bundled = [it for it in res["items"] if not it["syntheticBold"] and not it["browserFont"]]
    worst_n = max((it["naturalErr"] for it in bundled), default=0)
    worst_f = max((it["naturalErr"] for it in res["items"] if it["browserFont"]), default=0)
    worst_b = max((it["baselineErr"] for it in res["items"]), default=0)
    print(f"TEXT_SPANS checked={res['count']} failures={len(res['failures'])} worstWidthErr={worst_w:.3f} "
          f"worstUncorrectedWidthErr={worst_n:.3f} (bundled fonts, {len(bundled)} spans) "
          f"worstBrowserFontUncorrectedErr={worst_f:.3f} worstBaselineErr={worst_b:.3f}")
    assert res["count"] >= minimum, f"Too few DOM text spans checked: {res['count']}"
    assert not res["failures"], f"Text span failures: {res['failures'][:8]}"
    return res


def count_textboxes(app, name):
    """How many text boxes the accessibility tree has with this name: Chromium's own tree through CDP, elsewhere
    Playwright's role computation (which leaves out aria-hidden elements as the browsers do)."""
    if app.is_chromium:
        ax = app.cdp().send("Accessibility.getFullAXTree")
        nodes = [n for n in ax.get("nodes", []) if not n.get("ignored")]
        return sum(
            1
            for n in nodes
            if (n.get("role") or {}).get("value") == "textbox"
            and ((n.get("name") or {}).get("value") or "").strip() == name
        )
    return app.page.get_by_role("textbox", name=name, exact=True).count()


def unnamed_textboxes(app):
    """Text boxes exposed to assistive technology without a name."""
    if app.is_chromium:
        ax = app.cdp().send("Accessibility.getFullAXTree")
        nodes = [n for n in ax.get("nodes", []) if not n.get("ignored")]
        return sum(
            1
            for n in nodes
            if (n.get("role") or {}).get("value") == "textbox"
            and not ((n.get("name") or {}).get("value") or "").strip()
        )
    return app.page.evaluate("""() => Array.from(document.querySelectorAll('input, textarea'))
        .filter(el => !el.closest('[aria-hidden="true"]') && el.getAttribute('role') !== 'none'
            && !el.getAttribute('aria-label') && !el.getAttribute('aria-labelledby') && el.type !== 'file'
            && getComputedStyle(el).display !== 'none').length""")


def wait_mirror(page, selector, value, mirror_part):
    page.wait_for_function(
        f"() => document.querySelector({selector!r}).value === {value!r} && "
        f"(document.querySelector('[data-fuju-testid=\"tf-mirror\"]')?.textContent || '').includes({mirror_part!r})",
        timeout=5000,
    )


def verify_text_fields_tab(app):
    """The Text Fields tab: typing, deleting, select-all and paste, programmatic text without echo, Tab between fields
    without the window losing focus, password reveal, multiline input, and one accessible text box per field."""
    page = app.page
    primary_sel = '[data-fuju-testid="tf-primary"] input[data-fuju-field]'
    second_sel = '[data-fuju-testid="tf-second"] input[data-fuju-field]'
    pw_sel = '[data-fuju-testid="tf-password"] input[data-fuju-field]'
    multi_sel = '[data-fuju-testid="tf-multiline"] textarea[data-fuju-field]'
    for sel in (primary_sel, second_sel, pw_sel, multi_sel):
        page.locator(sel).wait_for(state="attached", timeout=15000)

    # Each field is one element, which the mirror names and does not repeat.
    counts = page.evaluate("""() => {
        const count = (id) => document.querySelectorAll(`[data-fuju-testid="${id}"] [data-fuju-field]`).length
            + document.querySelectorAll(`[data-testid="${id}"]:not([data-fuju-field])`).length;
        return {
            primary: count('tf-primary'), second: count('tf-second'), password: count('tf-password'), multiline: count('tf-multiline'),
            a11yInputs: document.querySelectorAll('.fuju-a11y input[data-testid], .fuju-a11y textarea[data-testid]').length,
        };
    }""")
    print("FIELD_COUNTS:", counts)
    assert counts == {"primary": 1, "second": 1, "password": 1, "multiline": 1, "a11yInputs": 0}, f"Unexpected field counts: {counts}"

    # Typing, deleting, select-all and paste.
    click_center(page, primary_sel)
    page.wait_for_function(f"() => document.activeElement === document.querySelector({primary_sel!r})", timeout=5000)
    page.keyboard.type("Hello World")
    for _ in range(5):
        page.keyboard.press("Backspace")
    wait_mirror(page, primary_sel, "Hello ", "Mirror=[Hello ]")
    caret = page.evaluate(f"() => document.querySelector({primary_sel!r}).selectionStart")
    assert caret == 6, f"Caret after typing is {caret}, expected 6"

    page.keyboard.press("ControlOrMeta+a")
    page.wait_for_function(f"() => {{ const el = document.querySelector({primary_sel!r}); return el.selectionStart === 0 && el.selectionEnd === el.value.length; }}", timeout=5000)
    page.evaluate("""(pasteText) => {
        const el = document.querySelector('[data-fuju-testid="tf-primary"] input[data-fuju-field]');
        el.setRangeText(pasteText, el.selectionStart, el.selectionEnd, 'end');
        el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertFromPaste', data: pasteText }));
    }""", "Pasted!")
    wait_mirror(page, primary_sel, "Pasted!", "Mirror=[Pasted!]")

    # Text set by the application reaches the element without coming back as a user edit.
    edits_before = page.evaluate("""() => {
        const el = document.querySelector('[data-fuju-testid="tf-primary"] input[data-fuju-field]');
        window.__domInputCount = 0;
        el.addEventListener('input', () => { window.__domInputCount++; });
        return Number(/Edits=(\\d+)/.exec(document.querySelector('[data-fuju-testid="tf-mirror"]').textContent)[1]);
    }""")
    assert edits_before > 0, f"Expected user edits after typing, got {edits_before}"
    click_center(page, '[data-fuju-testid="tf-set-btn"]')
    wait_mirror(page, primary_sel, "Programmatic 42", "Mirror=[Programmatic 42]")
    page.wait_for_timeout(100)
    assert page.evaluate("() => window.__domInputCount") == 0, "Programmatic SetText raised a DOM input event"
    edits_after_set = page.evaluate("() => Number(/Edits=(\\d+)/.exec(document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent)[1])")
    assert edits_after_set <= edits_before + 1, f"Programmatic SetText echoed: {edits_before} -> {edits_after_set}"
    click_center(page, '[data-fuju-testid="tf-clear-btn"]')
    wait_mirror(page, primary_sel, "", "Mirror=[]")
    page.wait_for_timeout(100)
    assert page.evaluate("() => window.__domInputCount") == 0, "Programmatic Clear raised a DOM input event"

    # Tab moves to the next field; the window keeps focus throughout.
    click_center(page, primary_sel)
    page.wait_for_function(f"() => document.activeElement === document.querySelector({primary_sel!r})", timeout=5000)
    # The window's element counts the focus changes it reports to Fuju (__fujuFocusReports).
    reports = "() => document.querySelector('.fuju-main-window').__fujuFocusReports || 0"
    reports_before = page.evaluate(reports)
    page.keyboard.press("Tab")
    page.wait_for_function(f"() => document.activeElement === document.querySelector({second_sel!r})", timeout=5000)
    page.keyboard.type("Second")
    wait_mirror(page, second_sel, "Second", "Second=[Second]")
    reports_after = page.evaluate(reports)
    assert reports_after == reports_before, f"The window reported {reports_after - reports_before} focus changes on Tab"

    # Password reveal while the button is held.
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

    # Multiline input.
    click_center(page, multi_sel)
    page.wait_for_function(f"() => document.activeElement === document.querySelector({multi_sel!r})", timeout=5000)
    page.keyboard.type("Line 1")
    page.keyboard.press("Enter")
    page.keyboard.type("Line 2")
    wait_mirror(page, multi_sel, "Line 1\nLine 2", "Multi=[Line 1\\nLine 2]")

    # A multiline field with more lines than it shows scrolls itself under the wheel.
    for i in range(3, 13):
        page.keyboard.press("Enter")
        page.keyboard.type(f"Line {i}")
    page.wait_for_function(f"() => document.querySelector({multi_sel!r}).value.endsWith('Line 12')", timeout=5000)
    page.evaluate(f"() => {{ document.querySelector({multi_sel!r}).scrollTop = 0; }}")
    box = get_box(page, multi_sel)
    page.mouse.move(box["x"] + box["width"] / 2, box["y"] + box["height"] / 2)
    page.mouse.wheel(0, 120)
    page.wait_for_function(f"() => document.querySelector({multi_sel!r}).scrollTop > 0", timeout=5000)

    # Tab out of the last field goes to a button: the focus moves to the button's element in the accessibility mirror
    # without the window reporting a loss of focus, and the button has Fuju's focus (Space presses it).
    reports_before = page.evaluate(reports)
    page.keyboard.press("Tab")
    page.wait_for_function(
        "() => { const a = document.activeElement; return a && a.closest('.fuju-a11y') && a.tagName === 'BUTTON' && a.hasAttribute('data-fuju-focused'); }",
        timeout=5000,
    )
    page.keyboard.press("Space")
    wait_mirror(page, primary_sel, "Programmatic 42", "Mirror=[Programmatic 42]")
    reports_after = page.evaluate(reports)
    assert reports_after == reports_before, f"The window reported {reports_after - reports_before} focus changes on Tab out of a field"

    # One accessible text box per field (the field itself, which no mirror element repeats), and no unnamed one.
    ax_counts = {name: count_textboxes(app, name) for name in ("Primary Input", "Second Input", "Password", "Multiline")}
    print("FIELD_AX_COUNTS:", ax_counts, "source:", "CDP" if app.is_chromium else "Playwright roles")
    assert all(c == 1 for c in ax_counts.values()), f"Duplicate or missing accessible text boxes: {ax_counts}"
    unnamed = unnamed_textboxes(app)
    assert unnamed == 0, f"{unnamed} unnamed text boxes are exposed"


def verify_focused_field_removal(app, other_tab_testid):
    """A field removed while it has focus (here by switching tabs through the accessibility mirror, which moves no
    DOM focus) hands the page's focus to the window's element in the mirror, and the window reports no loss of focus."""
    page = app.page
    primary_sel = '[data-fuju-testid="tf-primary"] input[data-fuju-field]'
    click_center(page, primary_sel)
    page.wait_for_function(f"() => document.activeElement === document.querySelector({primary_sel!r})", timeout=5000)
    reports = "() => document.querySelector('.fuju-main-window').__fujuFocusReports || 0"
    reports_before = page.evaluate(reports)
    page.evaluate(f"() => document.querySelector('.fuju-a11y [data-testid=\"{other_tab_testid}\"]').click()")
    page.wait_for_function(f"() => !document.querySelector({primary_sel!r})", timeout=5000)
    page.wait_for_function(
        "() => { const a = document.activeElement; return a && a.closest('.fuju-main-window') && !a.hasAttribute('data-fuju-field'); }",
        timeout=5000,
    )
    reports_after = page.evaluate(reports)
    assert reports_after == reports_before, f"The window reported {reports_after - reports_before} focus changes when a focused field went away"


PRIMARY = '[data-fuju-testid="tf-primary"] input[data-fuju-field]'
SECOND = '[data-fuju-testid="tf-second"] input[data-fuju-field]'
MIRROR = "() => document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent"
WINDOW_HAS_FOCUS = "() => { const a = document.activeElement; return !!a && !!a.closest('.fuju-main-window') && !a.hasAttribute('data-fuju-field'); }"
FOCUS_REPORTS = "() => document.querySelector('.fuju-main-window').__fujuFocusReports || 0"


def field_value(page, selector):
    return page.evaluate(f"() => document.querySelector({selector!r}).value")


def mirror(page):
    return page.evaluate(MIRROR)


def focus_field(page, selector):
    click_center(page, selector)
    page.wait_for_function(f"() => document.activeElement === document.querySelector({selector!r})", timeout=5000)


def clear_primary(page):
    click_center(page, '[data-fuju-testid="tf-clear-btn"]')
    wait_mirror(page, PRIMARY, "", "Mirror=[]")


def compose(app, steps, commit):
    """A composition of ``steps`` (the composed text as it grows) committed as ``commit``, or left open when ``commit``
    is None: in Chromium the browser's own IME path through the DevTools Protocol, elsewhere the events a browser sends
    for one, dispatched by the page."""
    page = app.page
    if app.is_chromium:
        cdp = app.cdp()
        for text in steps:
            cdp.send("Input.imeSetComposition", {"text": text, "selectionStart": len(text), "selectionEnd": len(text)})
        if commit is not None:
            cdp.send("Input.insertText", {"text": commit})
        return
    page.evaluate("""([steps, commit]) => {
        const el = document.activeElement;
        if (!el.__testComposition) {
            el.__testComposition = { start: el.selectionStart, composed: '' };
            el.dispatchEvent(new CompositionEvent('compositionstart', { bubbles: true, data: '' }));
        }
        const c = el.__testComposition;
        const put = (text) => {
            el.setRangeText(text, c.start, c.start + c.composed.length, 'end');
            c.composed = text;
            el.dispatchEvent(new InputEvent('input', { bubbles: true, isComposing: true, inputType: 'insertCompositionText', data: text }));
        };
        for (const text of steps) {
            el.dispatchEvent(new CompositionEvent('compositionupdate', { bubbles: true, data: text }));
            put(text);
        }
        if (commit !== null) {
            put(commit);
            el.__testComposition = null;
            el.dispatchEvent(new CompositionEvent('compositionend', { bubbles: true, data: commit }));
        }
    }""", [steps, commit])


def verify_inline_field(app):
    """A field with an inline button uses the browser's hidden input. The mirror exposes the text and the button."""
    page = app.page
    field = '[data-fuju-testid="tf-message"]'
    mirror = '.fuju-a11y [role="textbox"][data-testid="tf-message"]'

    def expect_value(value):
        page.wait_for_function("([sel, value]) => document.querySelector(sel)?.textContent === value",
                               arg=[mirror, value], timeout=5000)

    expect_value("@Ada")
    assert not page.locator(field + ' [data-fuju-field]').count()
    click_center(page, field, x_ratio=0.75)
    page.wait_for_function("""() => document.activeElement.matches('textarea:not([data-fuju-field])')
                              && !document.activeElement.readOnly""", timeout=5000)
    compose(app, ["n", "ni"], "你")
    expect_value("@Ada你")
    page.keyboard.type("!")
    expect_value("@Ada你!")
    page.evaluate("""() => document.querySelector('.fuju-a11y [data-testid="tf-remove"]').click()""")
    expect_value("你!")
    if app.is_chromium:
        # The paste key delivers a browser event. The editor's menu reads asynchronously after opening a popup.
        page.context.grant_permissions(["clipboard-read", "clipboard-write"])
        page.evaluate("() => navigator.clipboard.writeText('ok')")
        box = click_center(page, field, x_ratio=0.75)
        page.wait_for_function("() => document.activeElement.matches('textarea:not([data-fuju-field])')")
        page.keyboard.press("ControlOrMeta+v")
        expect_value("你!ok")
        page.mouse.click(box["x"] + box["width"] * 0.75, box["y"] + box["height"] / 2, button="right")
        page.get_by_role("menuitem", name="Paste", exact=True).evaluate("item => item.click()", timeout=5000)
        expect_value("你!okok")
        page.context.clear_permissions()


def verify_composition(app):
    """Text composed with an input method stays out of the bound value until it is committed, each commit is one edit
    and one undo step (Chromium, whose IME path the DevTools Protocol drives), Tab and Escape act as usual after it, and
    a composition cut short by the field's loss of focus ends: the bound value is the field's text and the next key
    edits it at once."""
    page = app.page
    clear_primary(page)
    focus_field(page, PRIMARY)
    page.keyboard.type("ab")
    wait_mirror(page, PRIMARY, "ab", "Mirror=[ab]")
    edits = lambda: int(mirror(page).split("Edits=")[1].split(";")[0])
    edits_before = edits()

    compose(app, ["に", "にほ"], None)
    page.wait_for_function(f"() => document.querySelector({PRIMARY!r}).value === 'abにほ'", timeout=5000)
    page.wait_for_timeout(150)
    assert "Mirror=[ab];" in mirror(page), f"The composed text reached the bound value: {mirror(page)}"
    compose(app, [], "日本")
    wait_mirror(page, PRIMARY, "ab日本", "Mirror=[ab日本]")
    compose(app, ["ご"], "語")
    wait_mirror(page, PRIMARY, "ab日本語", "Mirror=[ab日本語]")
    page.wait_for_timeout(100)
    assert edits() == edits_before + 2, f"Two commits made {edits() - edits_before} edits"
    if app.is_chromium:
        page.keyboard.press("ControlOrMeta+z")
        wait_mirror(page, PRIMARY, "ab日本", "Mirror=[ab日本]")
        page.keyboard.press("ControlOrMeta+z")
        wait_mirror(page, PRIMARY, "ab", "Mirror=[ab]")
        page.keyboard.press("ControlOrMeta+Shift+z")
        wait_mirror(page, PRIMARY, "ab日本", "Mirror=[ab日本]")
        page.keyboard.press("End")

    # Escape leaves the text and the focus as they are; Tab moves on to the next field.
    text = field_value(page, PRIMARY)
    page.keyboard.press("Escape")
    page.wait_for_timeout(150)
    assert page.evaluate(f"() => document.activeElement === document.querySelector({PRIMARY!r})"), "Escape after a composition moved the focus"
    assert field_value(page, PRIMARY) == text and f"Mirror=[{text}]" in mirror(page), f"Escape changed the text: {mirror(page)}"
    page.keyboard.press("Tab")
    page.wait_for_function(f"() => document.activeElement === document.querySelector({SECOND!r})", timeout=5000)

    # A composition the loss of focus cuts short.
    focus_field(page, PRIMARY)
    page.keyboard.press("End")
    compose(app, ["か", "かな"], None)
    page.wait_for_function(f"() => document.querySelector({PRIMARY!r}).value.endsWith('かな')", timeout=5000)
    click_center(page, '[data-fuju-testid="tf-read-selection"]')
    page.wait_for_function(WINDOW_HAS_FOCUS, timeout=5000)
    # Elsewhere no compositionend follows (the page's events have no browser behind them): the field's blur ends it.
    if not app.is_chromium:
        page.evaluate(f"() => {{ document.querySelector({PRIMARY!r}).__testComposition = null; }}")
    after_blur = field_value(page, PRIMARY)
    wait_mirror(page, PRIMARY, after_blur, f"Mirror=[{after_blur}]")
    focus_field(page, PRIMARY)
    page.keyboard.press("End")
    page.keyboard.type("z")
    wait_mirror(page, PRIMARY, after_blur + "z", f"Mirror=[{after_blur}z]")

    verify_composition_ended_by_the_core(app)
    print(f"COMPOSITION_PASS source={'CDP IME' if app.is_chromium else 'page events'} after-blur={after_blur!r}")


def verify_composition_ended_by_the_core(app):
    """A composition the core ends: by setting the text, or by taking the focus of a field it disables."""
    page = app.page
    # Text the application sets during a composition ends it: the composed text is gone, the end is not reported (the
    # core ended it), nothing composed comes back later (not even with a compositionend the browser might still send),
    # and the field takes keys at once.
    compose(app, ["に", "にほ"], None)
    page.wait_for_function(f"() => document.querySelector({PRIMARY!r}).value.endsWith('にほ')", timeout=5000)
    page.evaluate("""() => {
        const api = FujuDomWebDebug.api;
        const call = window.__realFieldCall = api.call;
        window.__endReports = 0;
        api.call = function (fn, ...args) {
            if (fn === api.TEXT_FIELD && args[1] === 3 && args[2] === 0) window.__endReports++;
            return call.call(this, fn, ...args);
        };
        document.querySelector('.fuju-a11y [data-testid="tf-set-btn"]').click();
    }""")
    wait_mirror(page, PRIMARY, "Programmatic 42", "Mirror=[Programmatic 42]")
    assert page.evaluate(f"() => document.activeElement === document.querySelector({PRIMARY!r})"), "Setting the text took the focus"
    page.evaluate(f"""() => {{
        const el = document.querySelector({PRIMARY!r});
        el.__testComposition = null;
        el.dispatchEvent(new CompositionEvent('compositionend', {{ bubbles: true, data: 'にほ' }}));
    }}""")
    page.wait_for_timeout(300)
    end_reports = page.evaluate("() => { FujuDomWebDebug.api.call = window.__realFieldCall; return window.__endReports; }")
    assert end_reports == 0, f"The end of a composition the core ended by setting the text was reported {end_reports} times"
    assert field_value(page, PRIMARY) == "Programmatic 42" and "Mirror=[Programmatic 42];" in mirror(page), \
        f"The composition came back after the text was set: {field_value(page, PRIMARY)!r} {mirror(page)}"
    page.keyboard.press("End")
    page.keyboard.type("x")
    wait_mirror(page, PRIMARY, "Programmatic 42x", "Mirror=[Programmatic 42x]")

    # A field disabled while it composes: the core takes the focus, which ends the composition and commits what was
    # composed; the field and the bound value agree, and stay so.
    focus_field(page, SECOND)
    page.keyboard.press("End")
    second_before = field_value(page, SECOND)
    compose(app, ["か", "かな"], None)
    page.wait_for_function(f"() => document.querySelector({SECOND!r}).value.endsWith('かな')", timeout=5000)
    page.evaluate("() => document.querySelector('.fuju-a11y [data-testid=\"tf-toggle-second\"]').click()")
    page.wait_for_function(f"() => document.querySelector({SECOND!r}).disabled", timeout=5000)
    # The page's focus leaves the disabled field for what Fuju focuses in its place, inside the window.
    page.wait_for_function(f"() => {{ const a = document.activeElement; return !!a && a !== document.querySelector({SECOND!r}) && !!a.closest('.fuju-main-window'); }}",
                           timeout=5000)
    page.evaluate(f"() => {{ document.querySelector({SECOND!r}).__testComposition = null; }}")
    page.wait_for_timeout(300)
    second_after = field_value(page, SECOND)
    assert f"Second=[{second_after}]" in mirror(page), f"The disabled field and its value differ: {second_after!r} {mirror(page)}"
    page.evaluate("() => document.querySelector('.fuju-a11y [data-testid=\"tf-toggle-second\"]').click()")
    page.wait_for_function(f"() => !document.querySelector({SECOND!r}).disabled", timeout=5000)
    focus_field(page, SECOND)
    page.keyboard.press("End")
    page.keyboard.type("y")
    wait_mirror(page, SECOND, second_after + "y", f"Second=[{second_after}y]")
    assert second_after == second_before + "かな", f"What was composed was not committed: {second_before!r} -> {second_after!r}"


def verify_refused_edit(app):
    """An edit the application did not take, setting no text, is undone with the caret it moved. The core sets the
    field's text itself where it refuses an edit, so the answer is made here: in WebAssembly the call's result, on a served
    page the message that undoes the last edit, after which the field and the application no longer count alike, so
    nothing else of the page's uses it. Needs ``exposeApi``."""
    page = app.page
    second = '[data-fuju-testid="tf-second"] input[data-fuju-field]'
    focus_field(page, second)
    page.keyboard.press("ControlOrMeta+a")
    page.keyboard.type("kept")
    page.wait_for_function(f"() => document.querySelector({second!r}).value === 'kept'")
    if app.remote:
        page.evaluate("""() => {
            window.__fujuRefuse = () => {
                const sent = new DataView(window.__fujuSent), api = FujuDomWebDebug.api;
                const at = (i) => sent.getFloat64(3 + 8 * i, true);
                if (sent.getUint8(0) !== 2 || sent.getUint8(1) !== api.TEXT_FIELD || at(1) !== 0) return false;
                const refused = new DataView(new ArrayBuffer(13));
                refused.setUint8(0, 27);
                refused.setInt32(1, at(0), true);
                refused.setInt32(5, at(6) + 1, true);
                refused.setInt32(9, at(5), true);
                window.__fujuReceive(new Uint8Array(refused.buffer));
                return true;
            };
            document.addEventListener('input', () => { window.__fujuRefused = window.__fujuRefuse(); }, { once: true });
        }""")
    else:
        page.evaluate("""() => {
            const api = FujuDomWebDebug.api, call = api.port.call;
            api.port.call = (slot, ...args) => {
                if (slot !== api.TEXT_FIELD || args[1] !== 0) return call(slot, ...args);
                api.port.call = call;
                window.__fujuRefused = true;
                return 0;
            };
        }""")
    page.keyboard.type("x")
    assert page.evaluate("() => window.__fujuRefused"), "no edit was refused"
    held, caret = page.evaluate("(s) => { const e = document.querySelector(s); return [e.value, e.selectionStart]; }", second)
    assert (held, caret) == ("kept", 4), f"after a refused edit the field holds {held!r} with the caret at {caret}"
    print("REFUSED_EDIT_PASS")


def verify_rewritten_typing(app):
    """Typing fast into a field whose binding rewrites every edit (the Showcase's upper-case field) keeps every letter in
    its place, leaves out the ones the binding refuses, and ends with the rewritten text. On a served page what the application sends is held back meanwhile, so
    each rewritten text reaches the field after more was typed: it applies to what the application had read and does
    not overwrite what was typed since; so does a field the application empties as the user types on."""
    page = app.page
    upper = '[data-fuju-testid="tf-upper"] input[data-fuju-field]'
    value = "() => document.querySelector('[data-fuju-testid=\"tf-upper-value\"]').textContent"
    focus_field(page, upper)
    # The arrows move the caret in every browser (Home and End do not on macOS).
    for keys, expected in ((["abc def"], "ABC DEF"), (["ArrowLeft"] * 7 + ["xy"] + ["ArrowRight"] * 7 + ["!"], "XYABC DEF!"),
                           # Digits are refused.
                           (["1"], "XYABC DEF!"), (["g"], "XYABC DEF!G")):
        page.evaluate("() => { window.__fujuSocketDelay = 250; }")
        for key in keys:
            if key.startswith("Arrow"):
                page.keyboard.press(key)
            else:
                page.keyboard.type(key, delay=40)
        page.evaluate("() => { window.__fujuSocketDelay = 0; }")
        try:
            page.wait_for_function(f"() => document.querySelector({upper!r}).value === {expected!r} && ({value})().includes('Upper=[{expected}]')",
                                   timeout=5000)
        except Exception:
            raise AssertionError(f"Typed {keys}: the field holds {field_value(page, upper)!r}, the application {page.evaluate(value)!r}, "
                                 f"expected {expected!r}") from None
    if app.remote:
        # Letters typed after the application was asked to empty the field, before what it sends arrives: the field is
        # emptied and keeps them. The button is pressed through its element in the accessibility mirror, which leaves the
        # focus in the field; a click would move it to the button, and the keys after a click wait for that.
        clear_primary(page)
        focus_field(page, PRIMARY)
        page.keyboard.type("hello")
        wait_mirror(page, PRIMARY, "hello", "Mirror=[hello]")
        page.evaluate("() => { window.__fujuSocketDelay = 250; }")
        page.evaluate("() => document.querySelector('.fuju-a11y [data-testid=\"tf-clear-btn\"]').click()")
        page.keyboard.type("xy", delay=20)
        page.evaluate("() => { window.__fujuSocketDelay = 0; }")
        try:
            wait_mirror(page, PRIMARY, "xy", "Mirror=[xy]")
        except Exception:
            raise AssertionError(f"Typed after emptying: the field holds {field_value(page, PRIMARY)!r}, the application {mirror(page)!r}") from None
    print(f"REWRITTEN_TYPING_PASS delayed={app.remote}")


def verify_typing_into_replaced_text(app):
    """Letters typed inside text the application has just replaced, before the new text reaches the field (in
    WebAssembly before a frame, on a served page while what the application sends is held back): the field holds
    "hello" with the caret at 2, the application sets "Programmatic 42" (pressed through the accessibility mirror, which
    leaves the focus in the field) and "x" and "y" are typed at once. The core reads the first letter's report in the
    new text, at its offset in the part replaced, and puts the caret after it, where WebAssembly's field takes the
    second; on a served page the page makes the second, which the application had not read, again on the text it is
    sent, mapped as the core maps a report. Either way both stay, in order, where the caret was."""
    page = app.page
    clear_primary(page)
    focus_field(page, PRIMARY)
    page.keyboard.type("hello")
    wait_mirror(page, PRIMARY, "hello", "Mirror=[hello]")
    page.evaluate(f"() => document.querySelector({PRIMARY!r}).setSelectionRange(2, 2)")
    page.wait_for_timeout(200)
    if app.remote:
        page.evaluate("() => { window.__fujuSocketDelay = 250; }")
    page.evaluate(f"""() => {{
        document.querySelector('.fuju-a11y [data-testid="tf-set-btn"]').click();
        const field = document.querySelector({PRIMARY!r});
        for (const letter of ['x', 'y']) document.execCommand('insertText', false, letter);
    }}""")
    if app.remote:
        page.evaluate("() => { window.__fujuSocketDelay = 0; }")
    expected = "Prxyogrammatic 42"
    try:
        wait_mirror(page, PRIMARY, expected, f"Mirror=[{expected}]")
    except Exception:
        raise AssertionError(f"Typed into replaced text: the field holds {field_value(page, PRIMARY)!r}, the application {mirror(page)!r}, "
                             f"expected {expected!r}") from None
    print(f"TYPED_INTO_REPLACED_TEXT_PASS delayed={app.remote} text={expected!r}")


def read_selection(page):
    """Fuju's selection of the primary field, as the Showcase reads it: "anchor,caret"."""
    state = "() => document.querySelector('[data-fuju-testid=\"tf-state\"]').textContent"
    reads = int(page.evaluate(state).split("Reads=")[1].split(";")[0])
    click_center(page, '[data-fuju-testid="tf-read-selection"]')
    page.wait_for_function(f"() => ({state})().includes('Reads={reads + 1};')", timeout=5000)
    state = page.evaluate(state)
    return state.split("Selection=")[1].split(";")[0]


def verify_purpose_selection(app):
    """An email or number field (the Showcase's Purpose button gives the primary field each purpose in turn) stays an
    input of type text with the keyboard of its purpose, so the browser keeps its selection API: a selection made with
    the keyboard reaches Fuju."""
    page = app.page
    attrs = f"() => {{ const el = document.querySelector({PRIMARY!r}); return el.type + ' ' + el.getAttribute('inputmode'); }}"

    def next_purpose(expected):
        # Through the accessibility mirror, which moves no focus.
        page.evaluate("() => document.querySelector('.fuju-a11y [data-testid=\"tf-purpose\"]').click()")
        try:
            page.wait_for_function(f"() => ({attrs})() === {expected!r}", timeout=5000)
        except Exception:
            raise AssertionError(f"The field's purpose: expected {expected!r}, got {page.evaluate(attrs)!r}") from None

    for mode, text, keys, expected in (("email", "a@b.c", ["End", "Shift+ArrowLeft", "Shift+ArrowLeft"], "5,3"),
                                       ("decimal", "12345", ["ArrowLeft"] * 3 + ["Shift+ArrowLeft"] * 2, "2,0")):
        clear_primary(page)
        next_purpose("text " + mode)
        focus_field(page, PRIMARY)
        page.keyboard.type(text)
        wait_mirror(page, PRIMARY, text, f"Mirror=[{text}]")
        for key in keys:
            page.keyboard.press(key)
        page.wait_for_timeout(100)
        dom = page.evaluate(f"() => {{ const el = document.querySelector({PRIMARY!r}); return [el.selectionStart, el.selectionEnd, el.selectionDirection]; }}")
        selection = read_selection(page)
        print(f"  {mode}: the field's selection {dom}, Fuju's {selection}")
        assert selection == expected, f"{mode}: Fuju's selection is {selection}, the field's {expected}"
        print(f"PURPOSE_SELECTION {mode}: {selection}")
    next_purpose("text text")


def verify_keys_after_tab(app):
    """Keys typed right after Tab go where Tab moved the focus, though the page learns it a round trip later on a
    served page (the connection is slowed meanwhile): the field Tab left keeps its text, and the next one takes the
    keys, Backspace included."""
    page = app.page
    focus_field(page, PRIMARY)
    page.keyboard.press("End")
    primary = field_value(page, PRIMARY)
    page.evaluate("() => { window.__fujuSocketDelay = 250; }")
    page.keyboard.press("Tab")
    for key in ("q", "z", "x", "Backspace"):
        page.keyboard.press(key)
    page.evaluate("() => { window.__fujuSocketDelay = 0; }")
    page.wait_for_function(f"() => document.activeElement === document.querySelector({SECOND!r})", timeout=5000)
    try:
        page.wait_for_function(f"() => document.querySelector({SECOND!r}).value.endsWith('qz')", timeout=5000)
        second = field_value(page, SECOND)
        wait_mirror(page, SECOND, second, f"Second=[{second}]")
    except Exception:
        raise AssertionError(f"Keys typed after Tab: the second field holds {field_value(page, SECOND)!r}, the application {mirror(page)!r}") from None
    assert field_value(page, PRIMARY) == primary, f"The field Tab left took keys: {primary!r} -> {field_value(page, PRIMARY)!r}"

    # A Tab among the keys held holds those after it in turn: Tab and Shift+Tab come back to the field, which takes the
    # letter typed after them.
    page.wait_for_timeout(300)
    page.evaluate("() => { window.__fujuSocketDelay = 250; }")
    page.keyboard.press("Tab")
    page.keyboard.press("Shift+Tab")
    page.keyboard.press("w")
    page.evaluate("() => { window.__fujuSocketDelay = 0; }")
    try:
        page.wait_for_function(f"() => document.activeElement === document.querySelector({SECOND!r}) && "
                               f"document.querySelector({SECOND!r}).value.endsWith('w')", timeout=5000)
    except Exception:
        raise AssertionError(f"Keys typed after Tab and Shift+Tab: the second field holds {field_value(page, SECOND)!r}") from None
    second = field_value(page, SECOND)
    wait_mirror(page, SECOND, second, f"Second=[{second}]")
    print(f"KEYS_AFTER_TAB: second={second!r}")


def verify_disabled_focused_field(app):
    """A focused field that is disabled (through the accessibility mirror's button, which moves no DOM focus) gives the
    focus back to what had it before, here the Read Selection button, whose element in the accessibility mirror has
    the page's focus, and the window reports no loss of focus; enabled again, the field takes the focus on a click. Runs after
    verify_purpose_selection, which clicks that button last."""
    page = app.page
    focus_field(page, SECOND)
    text = field_value(page, SECOND)
    reports_before = page.evaluate(FOCUS_REPORTS)
    page.evaluate("() => document.querySelector('.fuju-a11y [data-testid=\"tf-toggle-second\"]').click()")
    page.wait_for_function(f"() => document.querySelector({SECOND!r}).disabled", timeout=5000)
    page.wait_for_function(WINDOW_HAS_FOCUS, timeout=5000)
    assert page.evaluate(FOCUS_REPORTS) == reports_before, "The window reported a focus change when its focused field was disabled"
    page.keyboard.type("x")
    page.wait_for_timeout(100)
    assert field_value(page, SECOND) == text, "A disabled field took a key"
    page.evaluate("() => document.querySelector('.fuju-a11y [data-testid=\"tf-toggle-second\"]').click()")
    page.wait_for_function(f"() => !document.querySelector({SECOND!r}).disabled", timeout=5000)
    focus_field(page, SECOND)
    page.keyboard.press("End")
    page.keyboard.type("y")
    wait_mirror(page, SECOND, text + "y", f"Second=[{text}y]")


def verify_field_focused_as_it_is_disabled(app):
    """A field the page focuses after Fuju disabled it but before the frame that disables its element (the user clicks
    or tabs into it in between): Fuju refuses it the focus (and the primary field, which the user left, loses it), and
    the page's focus goes off the field, at once or with that frame, to the window's element, Fuju's focused one, without the window
    reporting a loss of focus; the disabled field takes no key. The page's frames are held so the focus comes in between."""
    page = app.page
    focus_field(page, PRIMARY)
    page.wait_for_timeout(300)  # no frame pending
    reports_before = page.evaluate(FOCUS_REPORTS)
    text = field_value(page, SECOND)
    held = page.evaluate(f"""() => {{
        const api = FujuDomWebDebug.api;
        const held = [];
        const runFrame = api.runFrame;
        api.runFrame = (w, time) => {{ held.push([w, time]); }};
        return new Promise((resolve) => {{
            document.querySelector('.fuju-a11y [data-testid="tf-toggle-second"]').click();
            // The frame the change asked for is held: at the next animation frame in WebAssembly, once the application has
            // had the click and asked for it on a served page.
            const until = performance.now() + 3000;
            const focusWhenHeld = () => {{
                if (!held.length && performance.now() < until) {{ setTimeout(focusWhenHeld, 10); return; }}
                const second = document.querySelector({SECOND!r});
                second.focus();
                const state = [second.disabled, held.length];
                api.runFrame = runFrame;
                for (const [w, time] of held.splice(0)) runFrame.call(api, w, time);
                resolve(state);
            }};
            requestAnimationFrame(() => setTimeout(focusWhenHeld, 0));
        }});
    }}""")
    assert not held[0] and held[1] >= 1, f"The field was not focused between the change and its frame: {held}"
    page.wait_for_function(f"() => document.querySelector({SECOND!r}).disabled", timeout=5000)
    page.wait_for_timeout(300)
    where = page.evaluate("""() => { const a = document.activeElement, f = document.querySelector('[data-fuju-focused]');
        return [a.outerHTML.slice(0, 120), f ? f.outerHTML.slice(0, 120) : null, a === f]; }""")
    assert page.evaluate(WINDOW_HAS_FOCUS) and where[2], f"The page's focus did not leave the disabled field for Fuju's focused element: {where}"
    assert page.evaluate(FOCUS_REPORTS) == reports_before, "The window reported a focus change when the field was disabled"
    page.keyboard.type("x")
    page.wait_for_timeout(100)
    assert field_value(page, SECOND) == text, "A disabled field took a key"
    page.evaluate("() => document.querySelector('.fuju-a11y [data-testid=\"tf-toggle-second\"]').click()")
    page.wait_for_function(f"() => !document.querySelector({SECOND!r}).disabled", timeout=5000)
    print("FIELD_FOCUSED_AS_DISABLED: the focus went to", where[0][:60])


def verify_window_blur_order(app):
    """When the page loses focus while a field has it, the window's loss of focus reaches Fuju before the field's, so
    the field's loss is not taken for the user's (Fuju's focus stays on the field); when the page gets the focus back,
    Fuju focuses the field again itself (the page moves no focus here) and the field takes keys. Needs ``exposeApi``;
    the page's focus is simulated (document.hasFocus and the window's blur and focus events), since a headless browser
    always has it."""
    page = app.page
    focus_field(page, PRIMARY)
    page.evaluate("""() => {
        const api = FujuDomWebDebug.api;
        window.__focusLog = [];
        const call = window.__realCall = api.call;
        api.call = function (fn, ...args) {
            if (fn === api.FOCUS) window.__focusLog.push('window:' + args[1]);
            else if (fn === api.TEXT_FIELD && args[1] === 2) window.__focusLog.push('field:' + args[2]);
            return call.call(this, fn, ...args);
        };
        window.__realHasFocus = document.hasFocus;
        document.hasFocus = () => false;
        document.activeElement.blur();
        window.dispatchEvent(new Event('blur'));
    }""")
    page.wait_for_function("() => window.__focusLog.length >= 2", timeout=5000)
    page.wait_for_timeout(200)
    # Fuju's focus is still the field's: the mirror marks it as the focused element.
    marked = page.evaluate(f"() => document.querySelector({PRIMARY!r}).hasAttribute('data-fuju-focused')")
    assert marked, "The field's loss of focus as the page lost it was taken for the user's: Fuju's focus left the field"
    # The page gets the focus back; nothing focuses the field but Fuju.
    page.evaluate("""() => {
        document.hasFocus = window.__realHasFocus;
        window.dispatchEvent(new Event('focus'));
    }""")
    try:
        page.wait_for_function(f"() => document.activeElement === document.querySelector({PRIMARY!r})", timeout=5000)
    except Exception:
        where = page.evaluate("() => document.activeElement && document.activeElement.outerHTML.slice(0, 120)")
        raise AssertionError(f"The field did not get the focus back when the page did; the focus is on {where}") from None
    log = page.evaluate("() => { FujuDomWebDebug.api.call = window.__realCall; return window.__focusLog; }")
    text = field_value(page, PRIMARY)
    page.keyboard.press("End")
    page.keyboard.type("q")
    wait_mirror(page, PRIMARY, text + "q", f"Mirror=[{text}q]")
    print("WINDOW_BLUR_ORDER:", log)
    assert log[:2] == ["window:0", "field:0"], f"The window's loss of focus did not come first: {log}"
    assert "window:1" in log[2:], f"The window's focus was not reported back: {log}"


def verify_scrolled_text_area_keys(app):
    """The keys that move the caret in a text area inside a scrolled view are left to the text area, and the view stays
    where it is: arrows move the caret; Home, End, PageUp and PageDown move it too except on macOS, whose text areas
    scroll themselves on those keys instead (the text area has more lines than it shows, and its own scroll offset must
    change). The wheel then scrolls the view, so the check can see it move."""
    page = app.page
    area = '[data-fuju-testid="tf-scrolled-area"] textarea[data-fuju-field]'
    focus_field(page, area)
    page.keyboard.type("one\ntwo\nthree\nfour\nfive\nsix\nseven\neight\nnine\nten\neleven\ntwelve")
    page.wait_for_function(f"() => document.querySelector({area!r}).value.endsWith('twelve')", timeout=5000)
    assert page.evaluate(f"() => {{ const el = document.querySelector({area!r}); return el.scrollHeight > el.clientHeight + 40; }}"), \
        "The text area does not overflow"
    page.wait_for_timeout(200)
    page.evaluate("""() => {
        window.__keyDefaults = [];
        document.addEventListener('keydown', (e) => setTimeout(() => window.__keyDefaults.push([e.key, e.defaultPrevented]), 0), true);
    }""")
    top = lambda: page.evaluate(f"() => document.querySelector({area!r}).getBoundingClientRect().top")
    caret = lambda: page.evaluate(f"() => document.querySelector({area!r}).selectionStart")
    own_scroll = lambda: page.evaluate(f"() => document.querySelector({area!r}).scrollTop")
    top_before = top()
    mac = sys.platform == "darwin"
    moves = []
    for key in ("ArrowUp", "ArrowLeft", "ArrowRight", "ArrowDown", "Home", "End", "PageUp", "PageDown"):
        before, scrolled_before = caret(), own_scroll()
        page.keyboard.press(key)
        page.wait_for_timeout(120)
        after, scrolled_after = caret(), own_scroll()
        moves.append(f"{key}:{before}->{after}" + (f"(scrollTop {scrolled_before:.0f}->{scrolled_after:.0f})" if scrolled_after != scrolled_before else ""))
        if key.startswith("Arrow") or not mac:
            assert after != before, f"{key} did not move the caret ({before})"
        else:
            assert scrolled_after != scrolled_before, f"{key} did not scroll the text area ({scrolled_before})"
        assert abs(top() - top_before) < 0.5, f"{key} scrolled the view: {top_before} -> {top()}"
    prevented = [k for k, p in page.evaluate("() => window.__keyDefaults") if p]
    assert not prevented, f"Keys the text area did not get: {prevented}"
    box = get_box(page, '[data-fuju-testid="tf-scroller"]')
    page.mouse.move(box["x"] + 20, box["y"] + 10)
    page.mouse.wheel(0, 120)
    page.wait_for_function(f"() => Math.abs(document.querySelector({area!r}).getBoundingClientRect().top - {top_before}) > 1", timeout=5000)
    print("SCROLLED_AREA_KEYS:", " ".join(moves))


def verify_pasted_file(app):
    """The paste key gives the application the files of the browser's paste event, in a WebAssembly window and a served
    one. A page cannot put a file on the clipboard, so the event the key brings is given one on its way."""
    page = app.page
    page.evaluate("""() => {
        const give = (e) => {
            if (e.fujuGiven) return;
            e.stopImmediatePropagation();
            e.preventDefault();
            window.removeEventListener('paste', give, true);
            const data = new DataTransfer();
            data.items.add(new File(['pasted'], '貼.txt', { type: 'text/plain' }));
            const event = new Event('paste', { bubbles: true, cancelable: true });
            Object.defineProperties(event, { clipboardData: { value: data }, fujuGiven: { value: true } });
            e.target.dispatchEvent(event);
        };
        window.addEventListener('paste', give, true);
    }""")
    click_center(page, '[data-fuju-testid="files-state"]')
    page.wait_for_timeout(250)
    page.keyboard.press("ControlOrMeta+v")
    page.wait_for_function("""() => document.querySelector('[data-fuju-testid="files-state"]')?.textContent.includes('Paste=貼.txt:6')""", timeout=10000)
    print("PASTED_FILE_PASS: the paste key gave the application the file's name and its bytes")


PASTE = """(sources) => {
    // A 2 x 2 picture, drawn here, as a browser names a copied one.
    const give = async () => {
        const data = new DataTransfer();
        for (const [kind, value] of Object.entries(sources)) {
            if (kind === 'text') data.setData('text/plain', value);
            if (kind === 'file') data.items.add(new File(['pasted'], value, { type: 'text/plain' }));
            if (kind === 'picture') {
                const canvas = document.createElement('canvas');
                canvas.width = canvas.height = 2;
                canvas.getContext('2d').fillRect(0, 0, 2, 2);
                const blob = await new Promise((resolve) => canvas.toBlob(resolve, value));
                data.items.add(new File([blob], 'image.png', { type: value }));
            }
        }
        const event = new Event('paste', { bubbles: true, cancelable: true });
        Object.defineProperty(event, 'clipboardData', { value: data });
        document.activeElement.dispatchEvent(event);
        return event.defaultPrevented;
    };
    return give();
}"""


def verify_taken_paste(app):
    """A paste from the browser's own menu, whose event comes with no key: in a native field the application takes pastes
    in, it gets the picture or the file, and the text it leaves goes in the field at the selection; another native field
    keeps the browser's paste; an editor Fuju draws has its paste command. Then a picture the application copies."""
    page = app.page
    caption = '[data-fuju-testid="tf-caption"] input[data-fuju-field]'

    def attached(expected):
        page.wait_for_function("(t) => document.querySelector('[data-fuju-testid=\"tf-attached\"]').textContent.includes(t)",
                               arg=expected, timeout=10000)

    focus_field(page, caption)
    page.keyboard.type("ab")
    page.keyboard.press("ArrowLeft")
    assert page.evaluate(PASTE, {"text": "日本"}), "The browser's own paste was not held back"
    attached("Caption=[a日本b]")
    page.wait_for_function("(sel) => document.querySelector(sel).value === 'a日本b'", arg=caption, timeout=5000)
    page.keyboard.type("!")
    attached("Caption=[a日本!b]")
    page.evaluate(PASTE, {"file": "貼.txt", "text": "not this"})
    attached("Attached=[貼.txt]; Caption=[a日本!b]")
    page.evaluate(PASTE, {"picture": "image/jpeg"})
    attached("Attached=[picture of")

    # The clipboard is this computer's: the page's write is caught on its way.
    page.evaluate("""() => {
        Object.defineProperty(navigator.clipboard, 'write', { configurable: true, value: async (items) => {
            const png = await items[0].getType('image/png');
            const bitmap = await createImageBitmap(png);
            window.__fujuCopied = `${items[0].types} ${bitmap.width}x${bitmap.height}`;
        } });
    }""")
    click_center(page, '[data-fuju-testid="tf-copy-picture"]')
    attached("Attached=[copied]")
    copied = page.evaluate("() => { delete navigator.clipboard.write; return window.__fujuCopied; }")
    assert copied == "image/png 2x2", f"The copied picture: {copied}"

    focus_field(page, SECOND)
    assert not page.evaluate(PASTE, {"text": "x"}), "A field whose pastes the application does not take lost the browser's paste"

    message = '.fuju-a11y [role="textbox"][data-testid="tf-message"]'
    click_center(page, '[data-fuju-testid="tf-message"]', x_ratio=0.75)
    page.wait_for_function("""() => document.activeElement.matches('textarea:not([data-fuju-field])')
                              && !document.activeElement.readOnly""", timeout=5000)
    before = page.evaluate("(sel) => document.querySelector(sel).textContent", message)
    page.evaluate(PASTE, {"text": "menu"})
    page.wait_for_function("([sel, value]) => document.querySelector(sel).textContent === value", arg=[message, before + "menu"], timeout=5000)
    print("TAKEN_PASTE_PASS: text, a file and a picture pasted in a field, a picture copied, a paste in a drawn editor")


def verify_full_screen(app):
    """A full-screen area puts the page in the browser's full screen, and is back in its place when the browser leaves:
    after the entry is over, and in the middle of it, as soon as the page has its full-screen element and before the
    browser's event says so. An area left before the browser has entered takes the browser out again."""
    page = app.page
    toggle, state = '[data-fuju-testid="fullscreen-toggle"]', '[data-fuju-testid="fullscreen-state"]'
    element = "(document.fullscreenElement || document.webkitFullscreenElement)"
    page.evaluate("""() => {
        const element = () => document.fullscreenElement || document.webkitFullscreenElement;
        const leave = () => (document.exitFullscreen || document.webkitExitFullscreen).call(document);
        window.__leaveFullScreen = (atOnce) => {
            window.__leftFullScreen = false;
            const left = () => { window.__leftFullScreen = true; };
            if (!atOnce) {
                const entered = () => {
                    if (!element()) return; // The event of a full screen left before.
                    document.removeEventListener('fullscreenchange', entered);
                    setTimeout(() => leave().then(left));
                };
                document.addEventListener('fullscreenchange', entered);
                return;
            }
            // Tasks of a channel come between the browser's frames, where the event is sent.
            const channel = new MessageChannel();
            channel.port1.onmessage = () => { if (element()) leave().then(left); else channel.port2.postMessage(0); };
            channel.port2.postMessage(0);
        };
    }""")

    def in_its_place(what):
        try:
            page.wait_for_function(f"([state, text]) => !{element} && document.querySelector(state)?.textContent === text",
                                   arg=[state, "The area is in its place"], timeout=5000)
        except Exception:
            seen = page.evaluate(f"(state) => [document.querySelector(state)?.textContent, {element}?.id]", state)
            raise AssertionError(f"{what}: the area is not back in its place: {seen}") from None

    for at_once in (False, True):
        page.evaluate("(atOnce) => window.__leaveFullScreen(atOnce)", at_once)
        click_center(page, toggle)
        page.wait_for_function("() => window.__leftFullScreen", timeout=5000)
        in_its_place("left at once" if at_once else "left after the entry")
    # The area's own button, as the page asks the browser: the entry goes on to its end, and is then undone.
    page.evaluate("""() => {
        const host = document.getElementById('fuju'), request = host.requestFullscreen;
        window.__entryEnded = false;
        host.requestFullscreen = function (...args) {
            delete host.requestFullscreen;
            const entry = request.apply(host, args);
            setTimeout(() => document.querySelector('.fuju-a11y [data-testid="fullscreen-toggle"]').click());
            entry.finally(() => { window.__entryEnded = true; });
            return entry;
        };
    }""")
    click_center(page, toggle)
    page.wait_for_function("() => window.__entryEnded", timeout=5000)
    in_its_place("left by the area before the entry")
    print("FULL_SCREEN_PASS: the area filled the browser's screen and left with it, also in the middle of the entry")


def verify_settings(app, settings_prefix):
    """A setting is written to the page's storage under the application's id and read back after a reload. On a served
    page the setting is the application's: the page's storage has none of it, and the page reloaded (a new window of the
    application) reads it back."""
    page = app.page
    clear_primary(page)
    focus_field(page, PRIMARY)
    page.keyboard.type("note-7")
    wait_mirror(page, PRIMARY, "note-7", "Mirror=[note-7]")
    click_center(page, '[data-fuju-testid="tf-save-note"]')
    page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"tf-state\"]').textContent.includes('Saved=[note-7]')", timeout=5000)
    stored = page.evaluate("() => Object.fromEntries(Object.keys(localStorage).map(k => [k, localStorage.getItem(k)]))")
    key = settings_prefix + ".settings.note"
    if app.remote:
        assert not any("note-7" in v for v in stored.values()), f"A served page stored the application's setting: {stored}"
    else:
        assert stored.get(key) is not None and "note-7" in stored[key], f"{key} not written: {stored}"
    page.reload(wait_until="domcontentloaded")
    app.wait_started()
    click_center(page, '[data-fuju-testid="tab-textfields"]')
    page.wait_for_function("() => document.querySelector('[data-fuju-testid=\"tf-state\"]')?.textContent.includes('Saved=[note-7]')", timeout=10000)
    print(f"SETTINGS_PASS {'the application' if app.remote else key + '=' + repr(stored[key])} read back after a reload")
