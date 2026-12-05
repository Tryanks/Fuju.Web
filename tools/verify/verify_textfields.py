import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from harness import open_app


def click_center(page, selector):
    loc = page.locator(selector).first
    loc.wait_for(state="attached", timeout=10000)
    box = loc.bounding_box()
    assert box and box["width"] > 0 and box["height"] > 0, f"Zero box for {selector}: {box}"
    page.mouse.click(box["x"] + box["width"] / 2, box["y"] + box["height"] / 2)
    return box


def main():
    site_dir = sys.argv[1]
    with open_app(site_dir) as (page, console_logs, console_errors, page_errors, failed_requests):
        cdp = page.context.new_cdp_session(page)
        click_center(page, '[data-fuju-testid="tab-textfields"]')
        page.locator('input[data-fuju-field][data-testid="tf-primary"]').wait_for(state="attached", timeout=15000)
        page.locator('input[data-fuju-field][data-testid="tf-second"]').wait_for(state="attached", timeout=15000)
        page.locator('input[data-fuju-field][data-testid="tf-password"]').wait_for(state="attached", timeout=15000)
        page.locator('textarea[data-fuju-field][data-testid="tf-multiline"]').wait_for(state="attached", timeout=15000)

        # Ensure unique data-testid per native field (no duplicate .fuju-a11y input)
        counts = page.evaluate("""() => ({
            primary: document.querySelectorAll('[data-testid="tf-primary"]').length,
            second: document.querySelectorAll('[data-testid="tf-second"]').length,
            password: document.querySelectorAll('[data-testid="tf-password"]').length,
            multiline: document.querySelectorAll('[data-testid="tf-multiline"]').length,
            a11yInputs: document.querySelectorAll('.fuju-a11y input[data-testid], .fuju-a11y textarea[data-testid]').length,
        })""")
        print("N7_FIELD_COUNTS:", counts)
        assert counts == {"primary": 1, "second": 1, "password": 1, "multiline": 1, "a11yInputs": 0}, f"Unexpected field counts: {counts}"

        # 1. Focus, type, backspace, select-all, paste -> bound mirror agrees
        primary_sel = 'input[data-fuju-field][data-testid="tf-primary"]'
        click_center(page, primary_sel)
        page.wait_for_function(f"() => document.activeElement === document.querySelector({primary_sel!r})", timeout=5000)

        page.keyboard.type("Hello World")
        for _ in range(5):
            page.keyboard.press("Backspace")
        page.wait_for_function(
            f"() => document.querySelector({primary_sel!r}).value === 'Hello ' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Mirror=[Hello ]')",
            timeout=5000,
        )

        # Select-all and paste via clipboard event / Control+a + insert
        page.keyboard.press("Control+a")
        page.evaluate("""(pasteText) => {
            const el = document.querySelector('input[data-fuju-field][data-testid="tf-primary"]');
            const start = el.selectionStart;
            const end = el.selectionEnd;
            el.setRangeText(pasteText, start, end, 'end');
            el.dispatchEvent(new InputEvent('input', { bubbles: true, inputType: 'insertFromPaste', data: pasteText }));
        }""", "NativeWeb!")
        page.wait_for_function(
            f"() => document.querySelector({primary_sel!r}).value === 'NativeWeb!' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Mirror=[NativeWeb!]')",
            timeout=5000,
        )

        # 2. Programmatic SetText and Clear must update DOM without echoing back from JS
        edits_before = page.evaluate("""() => {
            const el = document.querySelector('input[data-fuju-field][data-testid="tf-primary"]');
            window.__domInputCount = 0;
            window.__onDomInput = () => { window.__domInputCount++; };
            el.addEventListener('input', window.__onDomInput);
            const m = document.querySelector('[data-fuju-testid="tf-mirror"]').textContent;
            return Number(/Edits=(\\d+)/.exec(m)[1]);
        }""")
        assert edits_before > 0, f"Expected UserEditCount > 0 after typing, got {edits_before}"

        click_center(page, '[data-fuju-testid="tf-set-btn"]')
        page.wait_for_function(
            f"() => document.querySelector({primary_sel!r}).value === 'Programmatic 42' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Mirror=[Programmatic 42]')",
            timeout=5000,
        )
        page.wait_for_timeout(100)
        dom_inputs_set = page.evaluate("() => window.__domInputCount")
        assert dom_inputs_set == 0, f"Programmatic SetText triggered DOM input event! {dom_inputs_set}"
        edits_after_set = page.evaluate("() => Number(/Edits=(\\d+)/.exec(document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent)[1])")
        assert edits_after_set <= edits_before + 1, f"Programmatic SetText echoed via OnTextReplaced! {edits_before} -> {edits_after_set}"

        click_center(page, '[data-fuju-testid="tf-clear-btn"]')
        page.wait_for_function(
            f"() => document.querySelector({primary_sel!r}).value === '' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Mirror=[]')",
            timeout=5000,
        )
        page.wait_for_timeout(100)
        dom_inputs_clear = page.evaluate("() => window.__domInputCount")
        assert dom_inputs_clear == 0, f"Programmatic Clear triggered DOM input event! {dom_inputs_clear}"
        edits_after_clear = page.evaluate("() => Number(/Edits=(\\d+)/.exec(document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent)[1])")
        assert edits_after_clear <= edits_after_set + 1, f"Programmatic Clear echoed via OnTextReplaced! {edits_after_set} -> {edits_after_clear}"

        # 3. Tab traversal between tf-primary and tf-second
        click_center(page, primary_sel)
        page.wait_for_function(f"() => document.activeElement === document.querySelector({primary_sel!r})", timeout=5000)
        page.keyboard.press("Tab")
        second_sel = 'input[data-fuju-field][data-testid="tf-second"]'
        page.wait_for_function(f"() => document.activeElement === document.querySelector({second_sel!r})", timeout=5000)
        page.keyboard.type("Second")
        page.wait_for_function(
            f"() => document.querySelector({second_sel!r}).value === 'Second' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Second=[Second]')",
            timeout=5000,
        )

        # 4. PasswordBox type='password' and Reveal while held switches to type='text'
        pw_sel = 'input[data-fuju-field][data-testid="tf-password"]'
        click_center(page, pw_sel)
        page.wait_for_function(f"() => document.activeElement === document.querySelector({pw_sel!r})", timeout=5000)
        assert page.evaluate(f"() => document.querySelector({pw_sel!r}).type") == "password"
        page.keyboard.type("secret123")
        page.wait_for_function(
            f"""() => {{
                const host = document.querySelector('[data-fuju-testid="tf-password"]');
                const svgs = host ? Array.from(host.querySelectorAll('svg.fuju-svg')) : [];
                return svgs.some(s => s.getBoundingClientRect().width > 0);
            }}""",
            timeout=5000,
        )
        reveal_box = page.evaluate("""() => {
            const host = document.querySelector('[data-fuju-testid="tf-password"]');
            const svg = Array.from(host.querySelectorAll('svg.fuju-svg')).find(s => s.getBoundingClientRect().width > 0);
            const node = svg.closest('.fuju-node');
            const r = node.getBoundingClientRect();
            return { x: r.left, y: r.top, w: r.width, h: r.height };
        }""")
        assert reveal_box and reveal_box["w"] > 0, f"Password Reveal button missing: {reveal_box}"
        page.mouse.move(reveal_box["x"] + reveal_box["w"] / 2, reveal_box["y"] + reveal_box["h"] / 2)
        page.mouse.down()
        try:
            page.wait_for_function(f"() => document.querySelector({pw_sel!r}).type === 'text'", timeout=5000)
        finally:
            page.mouse.up()
        page.wait_for_function(f"() => document.querySelector({pw_sel!r}).type === 'password'", timeout=5000)

        # 5. Multiline TextArea handles Enter and syncs \n to Fuju
        multi_sel = 'textarea[data-fuju-field][data-testid="tf-multiline"]'
        click_center(page, multi_sel)
        page.wait_for_function(f"() => document.activeElement === document.querySelector({multi_sel!r})", timeout=5000)
        page.keyboard.type("Line 1")
        page.keyboard.press("Enter")
        page.keyboard.type("Line 2")
        page.wait_for_function(
            f"() => document.querySelector({multi_sel!r}).value === 'Line 1\\nLine 2' && document.querySelector('[data-fuju-testid=\"tf-mirror\"]').textContent.includes('Multi=[Line 1\\\\nLine 2]')",
            timeout=5000,
        )

        # 6. CDP Accessibility tree: each native text field appears once, zero aria-hidden focus warnings
        ax = cdp.send("Accessibility.getFullAXTree")
        nodes = [n for n in ax.get("nodes", []) if not n.get("ignored")]

        def count_textbox(name):
            return sum(
                1
                for n in nodes
                if (n.get("role") or {}).get("value") == "textbox"
                and ((n.get("name") or {}).get("value") or "").strip() == name
            )

        ax_counts = {
            "primary": count_textbox("Primary Input"),
            "second": count_textbox("Second Input"),
            "password": count_textbox("Password"),
            "multiline": count_textbox("Multiline"),
        }
        print("N7_AX_COUNTS:", ax_counts)
        assert ax_counts == {"primary": 1, "second": 1, "password": 1, "multiline": 1}, f"Duplicate or missing AX textbox nodes: {ax_counts}"

        aria_hidden_warns = [l for l in console_logs if "aria-hidden" in l.lower()]
        assert not aria_hidden_warns, f"aria-hidden console warnings: {aria_hidden_warns}"
        assert not failed_requests, f"Failed requests: {failed_requests}"
        assert not page_errors, f"Page errors: {page_errors}"
        assert not console_errors, f"Console errors: {console_errors}"
        print("N7_PASS fields=4 passwordReveal=True tab=True echoFree=True axSingle=True")


if __name__ == "__main__":
    main()
