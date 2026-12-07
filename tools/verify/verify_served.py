"""What a page a desktop application serves asks of the browser it is open in, and the application's lifetime.

Runs the served Showcase itself (the executable ``dotnet build samples/ShowcaseServer`` or ``samples/ShowcaseDesktop``
wrote), on a port of its own, and in one browser checks that the clipboard is the browser's (a copy and a cut in one native text field
and a paste in another go through it), that a file picked in the browser is read by the application, that a file the
application saves is offered as the browser's download and read back, that a link opens in a new tab of the browser
and that a link the browser refuses (its popup blocker) is reported refused; that the same three work from a menu's
items, a click in the menu's popup being the user's activation; that a setting saved from the page is the
application's, read back after the application starts again; that quitting the application while two pages are open
(SIGTERM for the server, which is what a service manager or ``docker stop`` sends; ``quit`` on standard input for the
desktop sample, ``--quit stdin``) ends both, each saying the application ended, and that the process exits with 0; and that a page whose application went away
without a word (killed) keeps trying, and says to open the new address once the application is started again.

    uv run --with playwright python3 tools/verify/verify_served.py artifacts/bin/ShowcaseServer/debug/ShowcaseServer --browser webkit

The pages use the browser's ``<input type="file">`` and download (``FujuDomWebDebug.filePickers = 'input'``) in every
browser: Chromium's File System Access pickers cannot be answered by a test.
"""

import argparse
import os
import secrets
import signal
import socket
import subprocess
import sys
import tempfile
import time

from playwright.sync_api import sync_playwright

from checks import click_center, text_center_when_still

PRIMARY = '[data-fuju-testid="tf-primary"]'
SECOND = '[data-fuju-testid="tf-second"]'


class Desktop:
    """The desktop Showcase, started on a port; ``url`` is the address it printed."""

    def __init__(self, executable, port, settings, quit_with):
        # SHOWCASE_SETTINGS: where samples/ShowcaseServer keeps its settings across runs (a desktop platform has its own).
        env = dict(os.environ, SHOWCASE_PORT=str(port), SHOWCASE_SETTINGS=settings)
        self.quit_with = quit_with
        self.process = subprocess.Popen([executable], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                        env=env, text=True, bufsize=1)
        deadline = time.time() + 60
        self.url = None
        while time.time() < deadline:
            line = self.process.stdout.readline()
            if not line:
                break
            if line.startswith("SHOWCASE_URL "):
                self.url = line.split(" ", 1)[1].strip()
                break
        assert self.url, f"The desktop Showcase printed no address (exit {self.process.poll()})"

    def quit(self):
        if self.quit_with == "sigterm":
            self.process.send_signal(signal.SIGTERM)
        else:
            self.process.stdin.write("quit\n")
            self.process.stdin.flush()

    def wait(self, timeout=15):
        return self.process.wait(timeout=timeout)

    def kill(self):
        if self.process.poll() is None:
            self.process.kill()
            self.process.wait(timeout=10)


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def open_page(context, url):
    page = context.new_page()
    errors = []
    page.on("pageerror", lambda e: errors.append(str(e)))
    page.goto(url, wait_until="domcontentloaded")
    page.wait_for_function("() => document.querySelector('.fuju-surface span.fuju-text') && !document.querySelector('#fuju[data-fuju-loading]')",
                           timeout=30000)
    page.errors = errors
    return page


def text_of(page, testid):
    return page.evaluate("(id) => document.querySelector(`[data-fuju-testid=\"${id}\"]`)?.textContent || ''", testid)


def wait_text(page, testid, part, timeout=10000):
    try:
        page.wait_for_function("([id, part]) => (document.querySelector(`[data-fuju-testid=\"${id}\"]`)?.textContent || '').includes(part)",
                               arg=[testid, part], timeout=timeout)
    except Exception:
        raise AssertionError(f"{testid} never showed {part!r}: {text_of(page, testid)!r}")


def tab(page, testid):
    click_center(page, f'[data-fuju-testid="{testid}"]')
    page.wait_for_timeout(150)


def type_into(page, field, text):
    # The page takes text once the application, a round trip after the click, has focused the field.
    click_center(page, field)
    page.wait_for_timeout(250)
    page.keyboard.press("ControlOrMeta+A")
    page.keyboard.press("Backspace")
    if text:
        page.keyboard.type(text)


def check_clipboard(page, browser):
    """A copy in one native field and a paste in another, then a cut and a paste: the fields copy, cut and paste as the
    browser does, and the application, which leaves those keys to a native field, inserts nothing more."""
    tab(page, "tab-textfields")
    text = f"copied {secrets.token_hex(3)}"
    type_into(page, PRIMARY, text)
    wait_text(page, "tf-mirror", f"Mirror=[{text}]")
    page.keyboard.press("ControlOrMeta+A")
    page.keyboard.press("ControlOrMeta+C")
    page.wait_for_timeout(300)
    type_into(page, SECOND, "")
    page.keyboard.press("ControlOrMeta+V")
    wait_text(page, "tf-mirror", f"Second=[{text}]")
    page.wait_for_timeout(300)
    assert f"Second=[{text}]" in text_of(page, "tf-mirror"), f"pasted more than once: {text_of(page, 'tf-mirror')!r}"
    click_center(page, PRIMARY)
    page.wait_for_timeout(250)
    page.keyboard.press("ControlOrMeta+A")
    page.keyboard.press("ControlOrMeta+X")
    wait_text(page, "tf-mirror", "Mirror=[]")
    click_center(page, SECOND)
    page.wait_for_timeout(250)
    page.keyboard.press("ControlOrMeta+A")
    page.keyboard.press("ArrowRight")
    page.keyboard.press("ControlOrMeta+V")
    wait_text(page, "tf-mirror", f"Second=[{text}{text}]")
    page.wait_for_timeout(300)
    assert f"Second=[{text}{text}]" in text_of(page, "tf-mirror"), f"pasted more than once: {text_of(page, 'tf-mirror')!r}"
    print(f"CLIPBOARD_PASS {browser}: copied, cut and pasted {text!r} through the browser's clipboard, once each")


def check_files(page, browser, directory):
    tab(page, "tab-controls")
    picked = os.path.join(directory, "picked.txt")
    with open(picked, "w", encoding="utf-8") as f:
        f.write("first line of the picked file\n" + "x" * 200_000 + "\n")
    expected = os.path.getsize(picked)
    with page.expect_file_chooser(timeout=10000) as chooser:
        click_center(page, '[data-fuju-testid="files-open"]')
    chooser.value.set_files(picked)
    wait_text(page, "files-state", f"Open=picked.txt:{expected}:first line of the picked file", timeout=20000)
    print(f"FILE_PICK_PASS {browser}: the application read the {expected} bytes of the file picked in the browser")

    with page.expect_download(timeout=10000) as download:
        click_center(page, '[data-fuju-testid="files-save"]')
    path = download.value.path()
    with open(path, encoding="utf-8") as f:
        content = f.read()
    assert download.value.suggested_filename == "showcase.txt", download.value.suggested_filename
    assert content == "Saved by the Showcase\n", repr(content)
    wait_text(page, "files-state", "Save=showcase.txt:22")
    print(f"DOWNLOAD_PASS {browser}: the application's file came as the browser's download and reads back")


def check_link(page, browser):
    context = page.context
    context.route("https://example.com/**", lambda route: route.fulfill(status=200, content_type="text/html", body="<p>opened</p>"))
    with context.expect_page(timeout=10000) as popup:
        click_center(page, '[data-fuju-testid="link-open"]')
    popup.value.wait_for_url("https://example.com/fuju-showcase", timeout=10000)
    assert popup.value.evaluate("() => window.opener === null"), "the new tab has an opener"
    wait_text(page, "files-state", "Link=opened")
    popup.value.close()
    # The browser's popup blocker refuses the tab: the application is told.
    page.evaluate("() => { window.__open = window.open; window.open = () => null; }")
    click_center(page, '[data-fuju-testid="link-open"]')
    wait_text(page, "files-state", "Link=refused")
    page.evaluate("() => { window.open = window.__open; }")
    print(f"LINK_PASS {browser}: the link opened in a new tab without an opener, and a refused one was reported")


def menu_item(page, text):
    """Opens the Files & Links card's menu and clicks its item ``text``, in the menu's popup surface. The menu an item
    was last clicked in closes a moment after the application has acted on it: a click on the button before then would
    close it instead."""
    page.wait_for_function("() => !document.querySelector('.fuju-popup')", timeout=5000)
    click_center(page, '[data-fuju-testid="files-menu"]')
    page.locator('.fuju-popup').first.wait_for(state="attached", timeout=5000)
    item = text_center_when_still(page, '.fuju-popup', text)
    page.mouse.click(item["x"], item["y"])


def check_from_menu(page, browser, directory):
    """The picker, the download and the new tab again, asked for from a menu's item: the click in the menu's popup is
    the user's activation the browser asks of them."""
    tab(page, "tab-controls")
    picked = os.path.join(directory, "from menu.txt")
    with open(picked, "w", encoding="utf-8") as f:
        f.write("picked from the menu\n")
    with page.expect_file_chooser(timeout=10000) as chooser:
        menu_item(page, "Open a File")
    chooser.value.set_files(picked)
    wait_text(page, "files-state", "Open=from menu.txt:21:picked from the menu", timeout=20000)

    with page.expect_download(timeout=10000) as download:
        menu_item(page, "Save a File")
    with open(download.value.path(), encoding="utf-8") as f:
        assert f.read() == "Saved by the Showcase\n"

    with page.context.expect_page(timeout=10000) as popup:
        menu_item(page, "Open the Link")
    popup.value.wait_for_url("https://example.com/fuju-showcase", timeout=10000)
    wait_text(page, "files-state", "Link=opened")
    popup.value.close()
    page.wait_for_function("() => !document.querySelector('.fuju-popup')", timeout=5000)
    print(f"MENU_SERVICES_PASS {browser}: a file picked, a file saved and a link opened from a menu's items")


def check_setting_saved(page, browser):
    tab(page, "tab-textfields")
    note = f"note {browser} {secrets.token_hex(3)}"
    type_into(page, PRIMARY, note)
    wait_text(page, "tf-mirror", f"Mirror=[{note}]")
    click_center(page, '[data-fuju-testid="tf-save-note"]')
    wait_text(page, "tf-state", f"Saved=[{note}]")
    return note


def wait_ended(page, text):
    page.wait_for_function("(text) => document.querySelector('#fuju[data-fuju-exited]') && document.querySelector('.fuju-exited').textContent.includes(text)",
                           arg=text, timeout=15000)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("executable")
    parser.add_argument("--browser", default=os.environ.get("FUJU_BROWSER", "chromium"), choices=("chromium", "firefox", "webkit"))
    parser.add_argument("--quit", default="sigterm", choices=("sigterm", "stdin"),
                        help="how the application is quit: SIGTERM (samples/ShowcaseServer) or a line 'quit' on its standard input "
                             "(samples/ShowcaseDesktop)")
    args = parser.parse_args()
    port = free_port()
    with tempfile.TemporaryDirectory() as directory, sync_playwright() as p:
        browser = getattr(p, args.browser).launch()
        context = browser.new_context(accept_downloads=True, viewport={"width": 1100, "height": 760})
        context.add_init_script("window.FujuDomWebDebug = Object.assign(window.FujuDomWebDebug || {}, { filePickers: 'input' });")
        settings = os.path.join(directory, "settings")
        desktop = Desktop(args.executable, port, settings, args.quit)
        try:
            page = open_page(context, desktop.url)
            check_clipboard(page, args.browser)
            check_files(page, args.browser, directory)
            check_link(page, args.browser)
            check_from_menu(page, args.browser, directory)
            note = check_setting_saved(page, args.browser)

            # Quit with two pages open: both are told, and the process ends.
            other = open_page(context, desktop.url)
            desktop.quit()
            code = desktop.wait()
            wait_ended(page, "The application has ended.")
            wait_ended(other, "The application has ended.")
            assert code == 0, f"exit code {code}"
            print(f"QUIT_PASS {args.browser}: quitting with two pages open told both the application ended, and it exited with 0")

            # The setting was the application's: it reads it back when it starts again.
            desktop = Desktop(args.executable, port, settings, args.quit)
            page = open_page(context, desktop.url)
            tab(page, "tab-textfields")
            wait_text(page, "tf-state", f"Saved=[{note}]")
            print(f"SETTINGS_PASS {args.browser}: the note saved from the page was read back by the application after it started again")
            type_into(page, PRIMARY, "")
            click_center(page, '[data-fuju-testid="tf-save-note"]')
            wait_text(page, "tf-state", "Saved=[]")

            # An application that goes away without a word: the page keeps trying, and once the application is started
            # again (with a new token) it says to open the new address.
            desktop.kill()
            page.wait_for_function("() => document.querySelector('.fuju-exited')?.textContent.includes('Reconnecting')", timeout=15000)
            desktop = Desktop(args.executable, port, settings, args.quit)
            wait_ended(page, "open the address it printed")
            print(f"RECONNECT_PASS {args.browser}: a page whose application was killed kept trying and found it started again")
            assert not page.errors, page.errors
            desktop.quit()
            desktop.wait()
        finally:
            desktop.kill()
            browser.close()
    print(f"SERVED_PASS browser={args.browser}")


if __name__ == "__main__":
    sys.exit(main())
