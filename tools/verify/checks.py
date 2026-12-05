"""Checks shared by the verification scripts."""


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


def check_text_spans(page, minimum=10, verbose=False):
    res = page.evaluate(TEXT_SPANS_SCRIPT)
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
    primary_sel = 'input[data-fuju-field][data-testid="tf-primary"]'
    second_sel = 'input[data-fuju-field][data-testid="tf-second"]'
    pw_sel = 'input[data-fuju-field][data-testid="tf-password"]'
    multi_sel = 'textarea[data-fuju-field][data-testid="tf-multiline"]'
    for sel in (primary_sel, second_sel, pw_sel, multi_sel):
        page.locator(sel).wait_for(state="attached", timeout=15000)

    counts = page.evaluate("""() => ({
        primary: document.querySelectorAll('[data-testid="tf-primary"]').length,
        second: document.querySelectorAll('[data-testid="tf-second"]').length,
        password: document.querySelectorAll('[data-testid="tf-password"]').length,
        multiline: document.querySelectorAll('[data-testid="tf-multiline"]').length,
        a11yInputs: document.querySelectorAll('.fuju-a11y input[data-testid], .fuju-a11y textarea[data-testid]').length,
    })""")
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
        const el = document.querySelector('input[data-fuju-field][data-testid="tf-primary"]');
        el.setRangeText(pasteText, el.selectionStart, el.selectionEnd, 'end');
        el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertFromPaste', data: pasteText }));
    }""", "Pasted!")
    wait_mirror(page, primary_sel, "Pasted!", "Mirror=[Pasted!]")

    # Text set by the application reaches the element without coming back as a user edit.
    edits_before = page.evaluate("""() => {
        const el = document.querySelector('input[data-fuju-field][data-testid="tf-primary"]');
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

    # Tab out of the last field goes to a button: the focus moves to the window's hidden input without the window
    # reporting a loss of focus, and the button has Fuju's focus (Space presses it).
    reports_before = page.evaluate(reports)
    page.keyboard.press("Tab")
    page.wait_for_function(
        "() => { const a = document.activeElement; return a && a.closest('.fuju-main-window') && !a.hasAttribute('data-fuju-field'); }",
        timeout=5000,
    )
    page.keyboard.press("Space")
    wait_mirror(page, primary_sel, "Programmatic 42", "Mirror=[Programmatic 42]")
    reports_after = page.evaluate(reports)
    assert reports_after == reports_before, f"The window reported {reports_after - reports_before} focus changes on Tab out of a field"

    # One accessible text box per field, and no unnamed one (such as the window's hidden input).
    ax_counts = {name: count_textboxes(app, name) for name in ("Primary Input", "Second Input", "Password", "Multiline")}
    print("FIELD_AX_COUNTS:", ax_counts, "source:", "CDP" if app.is_chromium else "Playwright roles")
    assert all(c == 1 for c in ax_counts.values()), f"Duplicate or missing accessible text boxes: {ax_counts}"
    unnamed = unnamed_textboxes(app)
    assert unnamed == 0, f"{unnamed} unnamed text boxes are exposed"


def verify_focused_field_removal(app, other_tab_testid):
    """A field removed while it has focus (here by switching tabs through the accessibility mirror, which moves no
    DOM focus) hands the focus to the window's hidden input, and the window reports no loss of focus."""
    page = app.page
    primary_sel = 'input[data-fuju-field][data-testid="tf-primary"]'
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
