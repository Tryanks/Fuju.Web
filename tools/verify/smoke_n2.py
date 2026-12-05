import sys
import os

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from harness import open_app


def main():
    site_dir = sys.argv[1]
    with open_app(site_dir) as (page, console_logs, console_errors, page_errors, failed_requests):
        info = page.evaluate("""() => {
            const host = document.getElementById('fuju') || document.body;
            const win = document.querySelector('[data-fuju-window-id]');
            const surf = document.querySelector('.fuju-surface');
            return {
                title: document.title,
                firstFrame: window.__fujuFirstFrameSeen,
                failed: host.hasAttribute('data-fuju-failed'),
                failedText: document.querySelector('.fuju-failed')?.textContent || '',
                windowId: win ? win.getAttribute('data-fuju-window-id') : null,
                hasSurface: Boolean(surf),
                canvasCount: document.querySelectorAll('canvas').length,
                loadingAttr: host.hasAttribute('data-fuju-loading'),
            };
        }""")
        assert info["firstFrame"] and not info["failed"], f"Boot failed: {info} logs={console_logs}"
        assert not info["loadingAttr"], f"Loading attr still set: {info}"
        assert info["windowId"] == "1", f"Missing data-fuju-window-id: {info}"
        assert info["hasSurface"], f"Missing .fuju-surface: {info}"
        assert info["canvasCount"] == 0, f"Unexpected canvas in N2: {info}"

        # Click the visually-hidden ARIA Increment button (since DOM visuals arrive in N3)
        inc = page.locator('[data-testid="increment"]')
        inc.wait_for(state="attached", timeout=10000)
        box = inc.bounding_box()
        assert box and box["width"] > 0 and box["height"] > 0, f"Increment button missing bounds: {box}"
        page.mouse.click(box["x"] + box["width"] / 2, box["y"] + box["height"] / 2)
        try:
            page.wait_for_function(
                """() => {
                    const c = document.querySelector('[data-testid="count"]');
                    return c && ((c.textContent || '') + (c.getAttribute('aria-label') || '')).includes('1');
                }""",
                timeout=8000,
            )
        except Exception:
            diag = page.evaluate("""() => ({
                a11y: document.querySelector('.fuju-a11y')?.innerHTML || '',
                count: document.querySelector('[data-testid="count"]')?.outerHTML || 'NONE',
                bg: document.querySelector('.fuju-surface')?.style.backgroundColor || ''
            })""")
            print("N2_CLICK_DIAG:", diag, "BOX:", box, "LOGS:", console_logs, "ERRS:", console_errors, page_errors)
            raise
        assert any("N2_CLICKED count=1" in line for line in console_logs), f"Click log missing: {console_logs}"
        assert not failed_requests, f"Failed requests: {failed_requests}"
        assert not page_errors, f"Page errors: {page_errors}"
        assert not console_errors, f"Console errors: {console_errors}"
        print(f"N2_PASS title={info['title']} windowId={info['windowId']} clicks=1 logs={len(console_logs)}")


if __name__ == "__main__":
    main()
