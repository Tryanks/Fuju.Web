"""The Accessibility tab read back from the browser's accessibility tree (see README.md): the focus that assistive
technology sees follows Fuju's, typing and a composition keep the field and every mirror element in place, keys on a
mirror element act once, and each control has its role and state, once."""

import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from checks import click_center, compose
from harness import argument_parser, open_app

FOCUSED = "document.querySelector('[data-fuju-focused]')"
ECHO = "() => document.querySelector('.fuju-a11y [data-testid=\"a11y-echo\"]')?.textContent"
# A page without native text fields (one a desktop application serves, until it has them): a text field Fuju draws
# is an element of the mirror with its role, and while it has the focus the window's hidden input, which takes the
# text, has the page's focus and is named after it.
DRAWN_FIELD_FOCUSED = """() => { const a = document.activeElement, f = document.querySelector('[data-fuju-focused]');
    return !!a && !!f && ['TEXTAREA', 'INPUT'].includes(a.tagName) && !a.hasAttribute('data-fuju-field') &&
        !!a.parentElement && a.parentElement.classList.contains('fuju-window') && a.getAttribute('aria-hidden') !== 'true' &&
        ['textbox', 'searchbox', 'spinbutton', 'combobox'].includes(f.getAttribute('role')) &&
        a.getAttribute('aria-label') === (f.getAttribute('aria-label') || f.textContent || '').trim(); }"""


def wait(predicate, what, timeout=10.0):
    end = time.time() + timeout
    while True:
        value = predicate()
        if value:
            return value
        if time.time() > end:
            raise AssertionError("timed out waiting for " + what)
        time.sleep(0.05)


def prop(node, name):
    for p in node.get("properties", []):
        if p["name"] == name:
            return p["value"].get("value")
    return None


def text(node, key):
    return (node.get(key) or {}).get("value") or ""


class Tree:
    """The accessibility tree: Chromium's own through the DevTools Protocol; elsewhere only the page's DOM, which the
    checks then read the same states from."""

    def __init__(self, app):
        self.app = app
        self.page = app.page
        self.cdp = app.cdp()
        if self.cdp:
            self.cdp.send("Accessibility.enable")
            self.cdp.send("DOM.enable")

    def nodes(self):
        return [n for n in self.cdp.send("Accessibility.getFullAXTree")["nodes"] if not n.get("ignored")]

    def backend_id(self, expression):
        result = self.cdp.send("Runtime.evaluate", {"expression": expression})["result"]
        if "objectId" not in result:
            return None
        return self.cdp.send("DOM.describeNode", {"objectId": result["objectId"]})["node"]["backendNodeId"]

    def focused(self):
        focused = [n for n in self.nodes() if prop(n, "focused") and text(n, "role") != "RootWebArea"]
        return focused[0] if len(focused) == 1 else None

    def named(self, role, name):
        return [n for n in self.nodes() if text(n, "role") == role and text(n, "name") == name]


class Checks:
    """Runs each check and records its failure; with --keep-going every check runs and all failures are listed."""

    def __init__(self, keep_going):
        self.keep_going = keep_going
        self.failures = []

    def run(self, name, check):
        try:
            check()
            print(f"  ok   {name}")
        except Exception as error:  # noqa: BLE001 - every failure is reported
            print(f"  FAIL {name}: {error}")
            self.failures.append(name)
            if not self.keep_going:
                raise


def main():
    parser = argument_parser()
    parser.add_argument("--keep-going", action="store_true", help="run every check and list all failures")
    args = parser.parse_args()
    checks = Checks(args.keep_going)
    with open_app(args.site_dir, args.browser) as app:
        page = app.page
        tree = Tree(app)
        click_center(page, '[data-fuju-testid="tab-a11y"]')
        page.locator('[data-fuju-testid="a11y-name"]').wait_for(state="attached", timeout=30000)
        page.locator('[data-fuju-testid="a11y-calendar"]').wait_for(state="attached", timeout=30000)
        drawn_fields = app.remote and not page.evaluate("() => !!document.querySelector('[data-fuju-field]')")

        def drawn_field_focused():
            return drawn_fields and page.evaluate(DRAWN_FIELD_FOCUSED)

        def check_focus(what):
            """The element that has the page's focus is a mirror element or a native field, not inside aria-hidden; it is
            Fuju's focused element; and in Chromium it is what the accessibility tree says is focused."""
            where = """() => { const a = document.activeElement;
                return [a.tagName, a.getAttribute('data-testid'), !!a.closest('.fuju-a11y'), a.hasAttribute('data-fuju-field'),
                        !!a.closest('[aria-hidden=true]')]; }"""
            def settled():
                return page.evaluate("() => { const a = document.activeElement; return !!a.closest('.fuju-a11y') || a.hasAttribute('data-fuju-field'); }") \
                    or drawn_field_focused()
            try:
                wait(settled, "", timeout=5.0)
            except AssertionError:
                raise AssertionError(f"the page's focus is on no mirror element or native field ({what}): {page.evaluate(where)}") from None
            assert not page.evaluate("() => !!document.activeElement.closest('[aria-hidden=true]')"), \
                f"the focused element is inside aria-hidden ({what}): {page.evaluate(where)}"
            wait(lambda: page.evaluate(f"() => document.activeElement === {FOCUSED}") or drawn_field_focused(),
                 f"the page's focus to be Fuju's focused element ({what})")
            if tree.cdp:
                def ax_settled():
                    node = tree.focused()
                    return node if node and node.get("backendDOMNodeId") == tree.backend_id("document.activeElement") else None
                return wait(ax_settled, f"the accessibility tree's focus to be the page's ({what})")
            return None

        def focused_test_id():
            if drawn_field_focused():
                return page.evaluate(f"() => {FOCUSED}.getAttribute('data-testid')")
            return page.evaluate("() => document.activeElement.getAttribute('data-testid')")

        def tab_to(test_id):
            for _ in range(30):
                page.evaluate(f"() => {{ window.__beforeTab = [document.activeElement, {FOCUSED}]; }}")
                page.keyboard.press("Tab")
                try:
                    wait(lambda: page.evaluate(f"() => document.activeElement !== window.__beforeTab[0] || {FOCUSED} !== window.__beforeTab[1]"),
                         "", timeout=3.0)
                except AssertionError:
                    raise AssertionError(f"Tab moved neither the page's focus nor Fuju's (towards {test_id})") from None
                node = check_focus("Tab towards " + test_id)
                if focused_test_id() == test_id:
                    return node
            raise AssertionError("Tab never reached " + test_id)

        def mirror(test_id):
            return "document.querySelector('.fuju-a11y [data-testid=\"" + test_id + "\"]')"

        def press(test_id, x_ratio=0.5, y_ratio=0.5):
            click_center(page, f'[data-fuju-testid="{test_id}"]', x_ratio, y_ratio)

        def focus_follows_tab():
            # From the page's tabs through every control of the page, each Tab.
            tab_to("a11y-name")
            for test_id in ("a11y-toggle", "a11y-agree", "a11y-fruits", "a11y-save", "a11y-menu", "a11y-date"):
                tab_to(test_id)

        def typing_keeps_elements():
            if focused_test_id() != "a11y-name":
                tab_to("a11y-name")
            assert page.evaluate("() => document.activeElement.hasAttribute('data-fuju-field')"), \
                "the focused field is not the native field"
            if tree.cdp:
                field = tree.focused()
                assert text(field, "role") == "textbox" and text(field, "name") == "Name", f"field: {field}"
            page.evaluate("""() => {
                window.__field = document.activeElement;
                window.__mirror = Array.from(document.querySelectorAll('.fuju-a11y [data-fuju-a11y-id], .fuju-a11y [data-fuju-a11y-slot]'));
            }""")
            same = "() => document.activeElement === window.__field && window.__mirror.every(e => e.isConnected)"
            for ch in "ab":
                page.keyboard.type(ch)
                wait(lambda: page.evaluate(same), "the field to keep the focus and the mirror its elements after a keystroke")
            wait(lambda: page.evaluate(ECHO) == "Echo ab", "the text typed to arrive")
            assert page.evaluate(same), "the mirror's elements were replaced while typing"

        def typing_keeps_drawn_field():
            # A field Fuju draws takes the text through the window's hidden input, which keeps the page's focus, named
            # after the field, while every mirror element stays.
            if focused_test_id() != "a11y-name":
                tab_to("a11y-name")
            assert drawn_field_focused(), "the hidden input does not stand for the focused field"
            page.evaluate("""() => {
                window.__field = document.activeElement;
                window.__mirror = Array.from(document.querySelectorAll('.fuju-a11y [data-fuju-a11y-id]'));
            }""")
            same = "() => document.activeElement === window.__field && window.__mirror.every(e => e.isConnected)"
            for ch in "ab":
                page.keyboard.type(ch)
                wait(lambda: page.evaluate(same), "the hidden input to keep the focus and the mirror its elements after a keystroke")
            wait(lambda: page.evaluate(ECHO) == "Echo ab", "the text typed to arrive")
            assert page.evaluate(same) and drawn_field_focused(), "the focus or the mirror's elements changed while typing"

        def composition_commits():
            if focused_test_id() != "a11y-name":
                tab_to("a11y-name")
            page.keyboard.press("End")
            before = page.evaluate("() => document.activeElement.value")
            compose(app, ["に", "にほ"], "日本")
            wait(lambda: page.evaluate(ECHO) == "Echo " + before + "日本", "the composition to commit")
            assert page.evaluate("() => document.activeElement === window.__field && window.__mirror.every(e => e.isConnected)"), \
                "the field lost the focus or the mirror its elements during the composition"
            if tree.cdp:
                wait(lambda: (lambda n: n if n and text(n, "value") == before + "日本" else None)(check_focus("field")),
                     "the field's value to reach the accessibility tree")

        def toggle_is_pressed():
            toggle = mirror("a11y-toggle")
            dom = page.evaluate(f"() => {{ const e = {toggle}; return e && [e.tagName, e.getAttribute('aria-pressed'), e.getAttribute('aria-checked'), e.getAttribute('role')]; }}")
            assert dom == ["BUTTON", "false", None, None], f"toggle button: {dom}"
            press("a11y-toggle")
            wait(lambda: page.evaluate(f"() => {toggle}.getAttribute('aria-pressed') === 'true'"), "the toggle button to be pressed")
            if tree.cdp:
                nodes = tree.named("button", "Bold")
                assert len(nodes) == 1 and prop(nodes[0], "pressed") in ("true", True), f"toggle: {nodes}"

        def check_box_is_checked():
            agree = mirror("a11y-agree")
            dom = page.evaluate(f"() => {{ const e = {agree}; return e && [e.tagName, e.type, e.checked, e.getAttribute('aria-checked'), e.getAttribute('role')]; }}")
            assert dom == ["INPUT", "checkbox", False, None, None], f"check box: {dom}"
            press("a11y-agree", 0.1)
            wait(lambda: page.evaluate(f"() => {agree}.checked === true"), "the check box to be checked")
            if tree.cdp:
                nodes = tree.named("checkbox", "Agree")
                assert len(nodes) == 1 and prop(nodes[0], "checked") in ("true", True), f"check box: {nodes}"

        def list_box_of_options():
            press("a11y-fruits", 0.5, 0.15)
            dom = "() => { const l = " + mirror("a11y-fruits") + "; " \
                  "const o = l ? Array.from(l.querySelectorAll('[role=option]')) : []; " \
                  "return l && [l.getAttribute('role'), o.map(e => e.textContent), o.filter(e => e.getAttribute('aria-selected') === 'true').length, l.querySelectorAll('[role=listitem]').length]; }"
            state = wait(lambda: (lambda s: s if s and s[2] == 1 else None)(page.evaluate(dom)), "one option of the list box to be selected")
            assert state[0] == "listbox" and state[1] == ["Apple", "Banana", "Cherry"] and state[3] == 0, f"fruits: {state}"
            if tree.cdp:
                lists = tree.named("listbox", "Fruits")
                options = [n for n in tree.nodes() if text(n, "role") == "option" and text(n, "name") in ("Apple", "Banana", "Cherry")]
                assert len(lists) == 1 and len(options) == 3, f"list box: {lists} options: {options}"
                assert sum(1 for n in options if prop(n, "selected") in ("true", True)) == 1, f"options: {options}"

        def multiselectable_list_box():
            dom = page.evaluate("() => { const l = " + mirror("a11y-baskets") + "; return l && [l.getAttribute('role'), l.getAttribute('aria-multiselectable')]; }")
            assert dom == ["listbox", "true"], f"baskets: {dom}"
            if tree.cdp:
                baskets = tree.named("listbox", "Baskets")
                assert len(baskets) == 1 and prop(baskets[0], "multiselectable") in ("true", True), f"baskets: {baskets}"

        def announcement_reaches_live_region():
            regions = "() => Array.from(document.querySelectorAll('.fuju-a11y [aria-live]')).map(r => r.textContent)"
            press("a11y-save")
            wait(lambda: "Saved" in page.evaluate(regions), "the announcement to reach a live region of the mirror")

        def menu_headers_name_groups():
            press("a11y-menu")
            menu = "document.querySelector('.fuju-a11y [role=menu]')"
            wait(lambda: page.evaluate(f"() => !!{menu} && !!{menu}.querySelector('[role=menuitem]')"), "the menu to open")
            groups = page.evaluate(f"""() => Array.from({menu}.querySelectorAll('[role=group]')).map(g =>
                [g.getAttribute('aria-label'), Array.from(g.querySelectorAll('[role=menuitem]')).map(i => i.getAttribute('aria-label') || i.textContent)])""")
            assert groups == [["Clipboard", ["Cut", "Copy"]], ["History", ["Undo"]]], f"menu groups: {groups}"
            # Only generic elements between the menu and its groups, and the headers' text is no element of its own.
            between = page.evaluate(f"""() => {{
                const m = {menu};
                const out = [];
                for (const g of m.querySelectorAll('[role=group]')) for (let e = g.parentElement; e !== m; e = e.parentElement) out.push(e.getAttribute('role'));
                const headers = Array.from(m.querySelectorAll('*')).filter(e => !e.closest('[role=menuitem]') && Array.from(e.childNodes).some(n => n.nodeType === 3 && /Clipboard|History/.test(n.data)));
                return [out.filter(r => r !== null), headers.length];
            }}""")
            assert between == [[], 0], f"between the menu and its groups, and header text elements: {between}"
            if tree.cdp:
                assert len(tree.named("group", "Clipboard")) == 1 and len(tree.named("menuitem", "Cut")) == 1, "menu groups in the accessibility tree"
            page.keyboard.press("Escape")
            wait(lambda: page.evaluate(f"() => !{menu}"), "the menu to close")

        def calendar_grid():
            calendar = mirror("a11y-calendar")
            grid = page.evaluate("() => { const g = " + calendar + "?.querySelector('[role=grid]'); return g && [g.getAttribute('aria-rowcount'), g.getAttribute('aria-colcount')]; }")
            assert grid == ["7", "7"], f"grid: {grid}"
            rows = page.evaluate("() => Array.from(" + calendar + ".querySelectorAll('[role=row]')).map(r => r.getAttribute('aria-rowindex'))")
            assert rows == [str(i) for i in range(1, 8)], f"rows: {rows}"
            headers = page.evaluate("() => Array.from(" + calendar + ".querySelectorAll('[role=columnheader]')).map(h => h.getAttribute('aria-label') || h.textContent)")
            days = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"]
            assert headers == days, f"column headers: {headers}"
            fifteenth = page.evaluate("() => { const c = Array.from(" + calendar + ".querySelectorAll('[role=gridcell]')).find(e => (e.getAttribute('aria-label') || e.textContent) === 'March 15, 2025'); return c ? [c.getAttribute('aria-rowindex'), c.getAttribute('aria-colindex'), c.parentElement.getAttribute('role')] : null; }")
            assert fifteenth == ["4", "7", "row"], f"15 March: {fifteenth}"
            if tree.cdp:
                ax_headers = [text(n, "name") for n in tree.nodes() if text(n, "role") == "columnheader"]
                assert ax_headers == days, f"the accessibility tree's column headers: {ax_headers}"

        def picker_controls_its_popup():
            if tree.cdp:
                pickers = tree.named("combobox", "Date")
                assert len(pickers) == 1 and text(pickers[0], "value").strip() == "2025-03-15", f"date picker: {pickers}"
            press("a11y-date")
            controls = "() => { const d = " + mirror("a11y-date") + "; const id = d && d.getAttribute('aria-controls'); " \
                       "return d.getAttribute('aria-expanded') === 'true' && id && document.getElementById(id) && document.getElementById(id).closest('.fuju-a11y') ? id : null; }"
            wait(lambda: page.evaluate(controls), "the open date picker to name its popup with aria-controls")
            page.keyboard.press("Escape")
            wait(lambda: page.evaluate("() => !" + mirror("a11y-date") + ".hasAttribute('aria-controls')"), "aria-controls to go with the popup")

        def settled(expression, what):
            """The expression becomes true and stays so: a key that acted twice would undo its own change."""
            wait(lambda: page.evaluate(expression), what)
            time.sleep(0.4)
            assert page.evaluate(expression), what + " (and stay so)"

        def keys_act_once():
            # Keys reach Fuju from the mirror element that has the focus, and act once: the browser's own action for
            # them (a click on Enter or Space, a scroll on the arrows) is prevented.
            toggle, agree = mirror("a11y-toggle"), mirror("a11y-agree")
            tab_to("a11y-toggle")
            pressed = page.evaluate(f"() => {toggle}.getAttribute('aria-pressed')")
            page.keyboard.press("Space")
            settled(f"() => {toggle}.getAttribute('aria-pressed') === '{'false' if pressed == 'true' else 'true'}'", "Space to toggle the button once")
            # Keys Fuju leaves to the page keep no action of the browser's on a mirror element either.
            kept = page.evaluate("""() => ['ArrowDown', 'ArrowUp', 'ArrowLeft', 'ArrowRight', 'Home', 'End', 'PageUp', 'PageDown']
                .filter(key => document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true })))""")
            assert not kept, f"keys on the toggle button's mirror element kept the browser's action: {kept}"
            if focused_test_id() != "a11y-toggle":
                tab_to("a11y-toggle")
            tab_to("a11y-agree")
            checked = page.evaluate(f"() => {agree}.checked")
            page.keyboard.press("Space")
            settled(f"() => {agree}.checked === {'false' if checked else 'true'}", "Space to check or uncheck the check box once")
            tab_to("a11y-fruits")
            selected = "() => Array.from(" + mirror("a11y-fruits") + ".querySelectorAll('[role=option][aria-selected=true]')).map(o => o.textContent).join()"
            before = page.evaluate(selected)
            page.keyboard.press("ArrowDown")
            settled(f"() => ({selected})() !== {before!r} && ({selected})().split(',').length === 1", "ArrowDown to select the next option once")
            check_focus("ArrowDown in the list box")
            assert focused_test_id() == "a11y-fruits" or page.evaluate("() => document.activeElement.getAttribute('role')") == "option", \
                "the focus left the list box"
            scroll = "() => [document.scrollingElement.scrollTop, document.querySelector('.fuju-a11y').scrollTop]"
            assert page.evaluate(scroll) == [0, 0], f"an arrow scrolled the page: {page.evaluate(scroll)}"
            tab_to("a11y-menu")
            page.keyboard.press("Enter")
            menu = "document.querySelector('.fuju-a11y [role=menu]')"
            settled(f"() => !!{menu} && !!{menu}.querySelector('[role=menuitem]')", "Enter to open the menu once")
            check_focus("the open menu")
            first = page.evaluate("() => document.activeElement.textContent")
            assert page.evaluate("() => document.activeElement.getAttribute('role')") == "menuitem", "the focus is not on a menu item"
            page.keyboard.press("ArrowDown")
            check_focus("ArrowDown in the menu")
            wait(lambda: page.evaluate("() => document.activeElement.textContent") != first, "ArrowDown to move to the next item")
            page.keyboard.press("Escape")
            wait(lambda: page.evaluate(f"() => !{menu}"), "Escape to close the menu")
            check_focus("the menu closed")
            assert focused_test_id() == "a11y-menu", f"the focus is not back on the menu's button: {focused_test_id()}"

        def exposed_once():
            # The painted elements are hidden from assistive technology, all but the native fields, which no mirror
            # element duplicates; each field is owned by its place in the mirror, so it is read where it is.
            dom = page.evaluate("""() => {
                const exposed = Array.from(document.querySelectorAll('.fuju-surface *')).filter(e =>
                    !e.closest('[aria-hidden=true]') && !e.hasAttribute('data-fuju-field') &&
                    (e.hasAttribute('role') || e.hasAttribute('aria-label') || Array.from(e.childNodes).some(n => n.nodeType === 3 && n.data.trim())));
                const mirrorFields = document.querySelectorAll('.fuju-a11y textarea, .fuju-a11y input:not([type=checkbox]):not([type=radio]):not([type=range]), ' +
                    '.fuju-a11y [role=textbox], .fuju-a11y [role=searchbox], .fuju-a11y [role=spinbutton]').length;
                const ids = Array.from(document.querySelectorAll('[data-fuju-a11y-id]')).map(e => e.getAttribute('data-fuju-a11y-id'));
                const fields = Array.from(document.querySelectorAll('[data-fuju-field]'));
                const unowned = fields.filter(f => !f.id || !document.querySelector('.fuju-a11y [aria-owns="' + f.id + '"]')).length;
                return { exposed: exposed.length, sample: exposed.slice(0, 3).map(e => e.outerHTML.slice(0, 120)), mirrorFields,
                         duplicateIds: ids.length - new Set(ids).size, fields: fields.length, unowned };
            }""")
            if drawn_fields:
                # The fields are the mirror's elements of their role, there being no native field.
                assert dom["exposed"] == 0 and dom["mirrorFields"] >= 1 and dom["duplicateIds"] == 0 and dom["fields"] == 0, f"{dom}"
            else:
                assert dom["exposed"] == 0 and dom["mirrorFields"] == 0 and dom["duplicateIds"] == 0 and dom["fields"] >= 1 and dom["unowned"] == 0, f"{dom}"
            if tree.cdp:
                nodes = tree.nodes()
                for role, name in (("textbox", "Name"), ("button", "Bold"), ("checkbox", "Agree"), ("option", "Apple"), ("button", "Save")):
                    count = sum(1 for n in nodes if text(n, "role") == role and text(n, "name") == name)
                    assert count == 1, f"{role} {name!r} is exposed {count} times"
                echo = page.evaluate(ECHO)
                count = sum(1 for n in nodes if text(n, "role") == "StaticText" and text(n, "name").strip() == echo.strip())
                assert count == 1, f"the text {echo!r} is exposed {count} times"
                # The field is read in its place: inside the window's region, between what comes before and after it.
                by_id = {n["nodeId"]: n for n in cdp_all(tree)}
                field = tree.named("textbox", "Name")[0]
                parent, chain = field.get("parentId"), []
                while parent in by_id:
                    chain.append((text(by_id[parent], "role"), text(by_id[parent], "name")))
                    parent = by_id[parent].get("parentId")
                assert ("region", "Showcase") in chain, f"the field is not inside the window's region: {chain}"

        def no_unlabelled_field():
            if tree.cdp:
                unlabelled = [n for n in tree.nodes() if text(n, "role") in ("textbox", "searchbox", "combobox", "spinbutton") and not text(n, "name")]
                assert not unlabelled, f"unlabelled text fields: {unlabelled}"
            dom = page.evaluate("""() => Array.from(document.querySelectorAll('input, textarea')).filter(e =>
                !e.closest('[aria-hidden=true]') && !['checkbox', 'radio', 'range'].includes(e.type) &&
                !e.getAttribute('aria-label') && !e.getAttribute('aria-labelledby')).map(e => e.outerHTML.slice(0, 120))""")
            assert not dom, f"unlabelled text fields: {dom}"

        checks.run("a toggle button is pressed", toggle_is_pressed)
        checks.run("a check box is checked", check_box_is_checked)
        checks.run("a selectable list is a list box of options, one selected", list_box_of_options)
        checks.run("a multiple-selection list box is multiselectable", multiselectable_list_box)
        checks.run("an announcement reaches a live region", announcement_reaches_live_region)
        checks.run("a menu's headers name its groups", menu_headers_name_groups)
        checks.run("a calendar is a grid with row and column places and column headers", calendar_grid)
        checks.run("an open date picker names its popup with aria-controls", picker_controls_its_popup)
        def number_box_field_is_named():
            # A name given to a number box is its field's when the field has none of its own: the field (a spin button)
            # is what has the focus.
            field = "document.getElementById(" + mirror("a11y-quantity") + "?.querySelector('[aria-owns]')?.getAttribute('aria-owns'))"
            dom = page.evaluate("() => { const f = " + field + "; return f && [f.tagName, f.getAttribute('role'), f.getAttribute('aria-label')]; }")
            assert dom == ["INPUT", "spinbutton", "Quantity"], f"the number box's field: {dom}"
            press("a11y-quantity", 0.2)
            wait(lambda: page.evaluate("() => document.activeElement === " + field), "the number box's field to have the focus")
            node = check_focus("number box")
            if tree.cdp:
                assert text(node, "role") == "spinbutton" and text(node, "name") == "Quantity", f"the focused number box's field: {node}"

        def needs_native_fields(name, check):
            if drawn_fields:
                print(f"  skip {name}: the page has no native text fields")
            else:
                checks.run(name, check)

        checks.run("no node is exposed twice", exposed_once)
        checks.run("no text field is unlabelled", no_unlabelled_field)
        needs_native_fields("a number box's field has the number box's name", number_box_field_is_named)
        page.keyboard.press("Escape")
        checks.run("focus follows Fuju's on every Tab, never inside aria-hidden", focus_follows_tab)
        if drawn_fields:
            checks.run("typing keeps a field Fuju draws, the focus and every mirror element", typing_keeps_drawn_field)
        else:
            checks.run("typing keeps the field, the focus and every mirror element", typing_keeps_elements)
        needs_native_fields("a composition commits in place", composition_commits)
        checks.run("keys on a mirror element reach Fuju and act once", keys_act_once)
        if not checks.failures:
            app.assert_clean()
        source = "CDP accessibility tree and DOM" if tree.cdp else "DOM"
        if checks.failures:
            print(f"ACCESSIBILITY_FAIL browser={args.browser} failed={len(checks.failures)}")
            sys.exit(1)
        print(f"ACCESSIBILITY_PASS browser={args.browser} source={source}")


def cdp_all(tree):
    return tree.cdp.send("Accessibility.getFullAXTree")["nodes"]


if __name__ == "__main__":
    main()
