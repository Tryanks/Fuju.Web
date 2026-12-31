"""Serves a published wwwroot and opens it in a Playwright browser.

``site_dir`` may instead be an http:// address: the page a desktop application serves (RemoteBrowserServer), with its
token, which is opened as it is; ``App.remote`` is then true, and checks of what such a page does not have yet are
skipped and say so.

The browser is chosen with --browser (chromium, firefox or webkit) or the FUJU_BROWSER environment variable; the
default is chromium. Checks that need the Chrome DevTools Protocol run only in Chromium and print that they were not
run elsewhere.
"""

import argparse
import functools
import http.server
import json
import mimetypes
import os
import threading
from contextlib import contextmanager

from playwright.sync_api import sync_playwright

mimetypes.add_type("application/wasm", ".wasm")
mimetypes.add_type("application/javascript", ".js")
mimetypes.add_type("application/json", ".json")
mimetypes.add_type("font/ttf", ".ttf")

BROWSERS = ("chromium", "firefox", "webkit")


def argument_parser():
    parser = argparse.ArgumentParser()
    parser.add_argument("site_dir")
    parser.add_argument("--browser", default=os.environ.get("FUJU_BROWSER", "chromium"), choices=BROWSERS)
    parser.add_argument("--server", action="store_true",
                        help="the page is served by an application with no desktop (samples/ShowcaseServer, "
                             "RemoteBrowserServer.Run), which decodes images with Fuju's own decoders (PNG; JPEG, WebP and "
                             "GIF on Linux), so the BMP sample, which only a system decoder reads, is not decoded")
    parser.add_argument("--estimated-text", action="store_true",
                        help="the serving application measures the text the bundled fonts lack with no font (a server "
                             "with no font files, which estimates by script), so the browser's natural width of such text "
                             "is not compared with the advance")
    return parser


class _QuietHandler(http.server.SimpleHTTPRequestHandler):
    def log_message(self, format, *args):
        pass


class App:
    """The page under test and what it reported."""

    def __init__(self, page, browser_name, remote=False):
        self.page = page
        self.browser_name = browser_name
        self.remote = remote
        self.console_logs = []
        self.console_errors = []
        self.page_errors = []
        self.failed_requests = []
        page.on("pageerror", lambda err: self.page_errors.append(str(err)))
        page.on("console", self._on_console)
        page.on("response", lambda resp: self.failed_requests.append(f"{resp.status} {resp.url}") if resp.status >= 400 else None)

    # WebKit on Linux reports, as an error, a key of the page's viewport tag it does not support (interactive-widget,
    # which Chromium and Firefox use to resize the page for a virtual keyboard); it is not an error of the page.
    _BROWSER_NOTICES = ('Viewport argument key "interactive-widget" not recognized and ignored.',)

    def _on_console(self, msg):
        self.console_logs.append(f"[{msg.type}] {msg.text}")
        if msg.type == "error" and msg.text not in self._BROWSER_NOTICES:
            self.console_errors.append(msg.text)

    @property
    def is_chromium(self):
        return self.browser_name == "chromium"

    def cdp(self):
        return self.page.context.new_cdp_session(self.page) if self.is_chromium else None

    def assert_clean(self):
        aria_warnings = [line for line in self.console_logs if "aria-hidden" in line.lower()]
        assert not aria_warnings, f"aria-hidden console warnings: {aria_warnings}"
        assert not self.failed_requests, f"Failed requests: {self.failed_requests}"
        assert not self.page_errors, f"Page errors: {self.page_errors}"
        assert not self.console_errors, f"Console errors: {self.console_errors}"


@contextmanager
def open_app(site_dir, browser_name="chromium", viewport=(960, 680), debug=None):
    """Opens the site and waits for its first frame. ``debug`` becomes the page's ``FujuDomWebDebug`` before the
    application starts: ``contentHint`` ('verify' or 'ignore'), ``frameLog`` (true: an array of each frame's numbers)
    and ``exposeApi`` (true: ``FujuDomWebDebug.api`` is the page's library)."""
    with _site(site_dir) as url:
        if True:
            with sync_playwright() as p:
                launcher = getattr(p, browser_name)
                launch_kwargs = {"headless": True}
                if browser_name == "chromium":
                    launch_kwargs["args"] = ["--no-sandbox"]
                browser = launcher.launch(**launch_kwargs)
                try:
                    page = browser.new_page(viewport={"width": viewport[0], "height": viewport[1]})
                    app = App(page, browser_name, remote=_is_address(site_dir))
                    if app.remote:
                        page.add_init_script(_SOCKET_DELAY)
                    if debug:
                        page.add_init_script(
                            "window.FujuDomWebDebug = Object.assign({}, %s, { frameLog: %s ? [] : null });"
                            % (json.dumps({k: v for k, v in debug.items() if k != "frameLog"}),
                               "true" if debug.get("frameLog") else "false"))
                    page.add_init_script("""
                        window.__fujuFirstFrameSeen = false;
                        window.__fujuErrorSeen = null;
                        window.__fujuExitSeen = null;
                        window.addEventListener('fuju:first-frame', (e) => { window.__fujuFirstFrameSeen = e.detail || true; });
                        window.addEventListener('fuju:error', (e) => { window.__fujuErrorSeen = e.detail; });
                        window.addEventListener('fuju:exit', (e) => { window.__fujuExitSeen = e.detail; });
                    """)
                    page.goto(url, wait_until="domcontentloaded", timeout=60000)
                    app.wait_started = lambda: page.wait_for_function(
                        "() => Boolean(window.__fujuFirstFrameSeen) && Boolean(document.querySelector('.fuju-surface span.fuju-text'))",
                        timeout=25000)
                    try:
                        page.wait_for_function(
                            "() => Boolean(window.__fujuFirstFrameSeen) || Boolean(document.querySelector('[data-fuju-failed]')) || Boolean(document.querySelector('[data-fuju-exited]'))",
                            timeout=25000,
                        )
                    except Exception:
                        state = page.evaluate("""() => {
                            const host = document.getElementById('fuju') || document.body;
                            return {
                                attrs: Array.from(host.attributes || []).map(a => `${a.name}=${a.value}`),
                                failedText: document.querySelector('.fuju-failed')?.textContent || '',
                                firstFrame: window.__fujuFirstFrameSeen,
                                errorSeen: window.__fujuErrorSeen,
                                exitSeen: window.__fujuExitSeen,
                            };
                        }""")
                        print("DIAG_TIMEOUT STATE:", state)
                        print("DIAG_LOGS:", app.console_logs)
                        print("DIAG_PAGE_ERRORS:", app.page_errors)
                        print("DIAG_FAILED_HTTP:", app.failed_requests)
                        raise
                    failed = page.evaluate("() => document.querySelector('.fuju-failed')?.textContent || ''")
                    assert not page.evaluate("() => Boolean(document.querySelector('[data-fuju-failed]'))"), f"The application failed: {failed}"
                    yield app
                finally:
                    browser.close()


# A served page's socket hands on what it receives window.__fujuSocketDelay milliseconds late, in order: the checks'
# stand-in for a slow network. window.__fujuReceive(bytes) hands on a message of the check's own, and window.__fujuSent is
# the last message the page sent.
_SOCKET_DELAY = """(() => {
    const Socket = window.WebSocket;
    window.__fujuSocketDelay = 0;
    window.WebSocket = class extends Socket {
        send(data) {
            window.__fujuSent = data;
            super.send(data);
        }
        get onmessage() { return super.onmessage; }
        set onmessage(handle) {
            const held = [];
            let timer = 0;
            window.__fujuReceive = (bytes) => handle.call(this, { data: bytes.buffer });
            const release = () => {
                timer = 0;
                while (held.length > 0 && held[0].due <= performance.now()) handle.call(this, held.shift().event);
                if (held.length > 0) timer = setTimeout(release, held[0].due - performance.now());
            };
            super.onmessage = (event) => {
                const delay = window.__fujuSocketDelay;
                if (!delay && held.length === 0) {
                    handle.call(this, event);
                    return;
                }
                held.push({ event, due: performance.now() + delay });
                if (!timer) timer = setTimeout(release, Math.max(0, held[0].due - performance.now()));
            };
        }
    };
})();"""


def _is_address(site_dir):
    return site_dir.startswith("http://") or site_dir.startswith("https://")


class _SiteServer(http.server.ThreadingHTTPServer):
    """Answers each connection on a thread of its own, with room for the connections the .NET runtime opens at once
    for its files: a server that answers one at a time, with the default backlog of 5, has the system reset one of
    them now and then, and the runtime's fetch of that file fails the page ("Failed to fetch")."""

    request_queue_size = 128
    daemon_threads = True


@contextmanager
def _site(site_dir):
    """The address to open: a served page as given, else the published wwwroot served here."""
    if _is_address(site_dir):
        yield site_dir
        return
    handler = functools.partial(_QuietHandler, directory=site_dir)
    with _SiteServer(("127.0.0.1", 0), handler) as httpd:
        thread = threading.Thread(target=httpd.serve_forever, daemon=True)
        thread.start()
        try:
            yield f"http://127.0.0.1:{httpd.server_address[1]}/index.html"
        finally:
            httpd.shutdown()
