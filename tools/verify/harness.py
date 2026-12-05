import functools
import glob
import http.server
import mimetypes
import os
import socketserver
import threading
from contextlib import contextmanager
from playwright.sync_api import sync_playwright

mimetypes.add_type("application/wasm", ".wasm")
mimetypes.add_type("application/javascript", ".js")
mimetypes.add_type("application/json", ".json")
mimetypes.add_type("font/ttf", ".ttf")


def find_chromium():
    override = os.environ.get("FUJU_CHROMIUM_BIN")
    if override and os.path.exists(override):
        return override
    cache = os.path.expanduser("~/.cache/ms-playwright")
    for pattern in (
        "chromium-*/chrome-linux*/chrome",
        "chromium_headless_shell-*/chrome-linux*/headless_shell",
    ):
        matches = sorted(glob.glob(os.path.join(cache, pattern)), reverse=True)
        for m in matches:
            if os.access(m, os.X_OK):
                return m
    return None


class _QuietHandler(http.server.SimpleHTTPRequestHandler):
    def log_message(self, format, *args):
        pass


@contextmanager
def open_app(site_dir, viewport=(960, 680)):
    handler = functools.partial(_QuietHandler, directory=site_dir)
    chrome_bin = find_chromium()
    with socketserver.TCPServer(("127.0.0.1", 0), handler) as httpd:
        port = httpd.server_address[1]
        thread = threading.Thread(target=httpd.serve_forever, daemon=True)
        thread.start()
        try:
            with sync_playwright() as p:
                launch_kwargs = {
                    "headless": True,
                    "args": ["--enable-unsafe-swiftshader", "--use-gl=angle", "--no-sandbox"],
                }
                if chrome_bin:
                    launch_kwargs["executable_path"] = chrome_bin
                browser = p.chromium.launch(**launch_kwargs)
                page = browser.new_page(viewport={"width": viewport[0], "height": viewport[1]})
                page_errors = []
                console_errors = []
                console_logs = []
                failed_requests = []
                page.on("pageerror", lambda err: page_errors.append(str(err)))
                page.on("console", lambda msg: (
                    console_logs.append(f"[{msg.type}] {msg.text}"),
                    console_errors.append(msg.text) if msg.type == "error" else None,
                ))
                page.on("response", lambda resp: failed_requests.append(f"{resp.status} {resp.url}") if resp.status >= 400 else None)
                page.add_init_script("""
                    window.__fujuFirstFrameSeen = false;
                    window.__fujuErrorSeen = null;
                    window.__fujuExitSeen = null;
                    window.addEventListener('fuju:first-frame', (e) => { window.__fujuFirstFrameSeen = e.detail || true; });
                    window.addEventListener('fuju:error', (e) => { window.__fujuErrorSeen = e.detail; });
                    window.addEventListener('fuju:exit', (e) => { window.__fujuExitSeen = e.detail; });
                """)
                page.goto(f"http://127.0.0.1:{port}/index.html", wait_until="domcontentloaded", timeout=60000)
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
                            innerHtml: document.body.innerHTML.slice(0, 1500),
                            firstFrame: window.__fujuFirstFrameSeen,
                            errorSeen: window.__fujuErrorSeen,
                            exitSeen: window.__fujuExitSeen,
                        };
                    }""")
                    print("DIAG_TIMEOUT STATE:", state)
                    print("DIAG_LOGS:", console_logs)
                    print("DIAG_PAGE_ERRORS:", page_errors)
                    print("DIAG_FAILED_HTTP:", failed_requests)
                    raise
                yield page, console_logs, console_errors, page_errors, failed_requests
                browser.close()
        finally:
            httpd.shutdown()
