"""What a frame sends while only one node changes, and what the page does with it (see README.md).

The Graphics tab's busy ring animates; every other node stays as it is. The page is opened three times: with the
sinks using the core's hint of which nodes changed (as an application runs), with the sinks checking each node they
keep against its content (verify), and with the hint ignored. Each frame's numbers come from the page's frame log.
"""

import os
import statistics
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from checks import click_center
from harness import argument_parser, open_app

SAMPLE_MS = 1500

# Records every element the page adds, removes or changes outside the busy ring.
OBSERVE_SCRIPT = """() => {
    const ring = document.querySelector('[data-fuju-testid="busy-ring"]');
    window.__outside = [];
    window.__inside = 0;
    window.__observer = new MutationObserver((records) => {
        for (const r of records) {
            const target = r.target.nodeType === 1 ? r.target : r.target.parentElement;
            const current = document.querySelector('[data-fuju-testid="busy-ring"]');
            if (current && (current.contains(target) || target === current)) { window.__inside++; continue; }
            window.__outside.push((target.getAttribute && (target.closest('[data-fuju-testid]')?.getAttribute('data-fuju-testid') || target.className)) + ' ' + r.type + ' ' + (r.attributeName || ''));
        }
    });
    window.__observer.observe(document.querySelector('.fuju-main-window .fuju-surface'), { subtree: true, childList: true, attributes: true, characterData: true });
    FujuDomWebDebug.frameLog.length = 0;
}"""


def sample(site_dir, browser, hint):
    debug = {"frameLog": True}
    if hint != "use":
        debug["contentHint"] = hint
    with open_app(site_dir, browser, viewport=(1280, 720), debug=debug) as app:
        page = app.page
        click_center(page, '[data-fuju-testid="tab-graphics"]')
        page.locator('[data-fuju-testid="spin-toggle"]').wait_for(state="attached", timeout=10000)
        click_center(page, '[data-fuju-testid="spin-toggle"]')
        page.locator('[data-fuju-testid="busy-ring"]').wait_for(state="attached", timeout=5000)
        page.mouse.move(5, 715)
        page.wait_for_timeout(600)
        page.evaluate(OBSERVE_SCRIPT)
        page.wait_for_timeout(SAMPLE_MS)
        result = page.evaluate("""() => {
            window.__observer.disconnect();
            const main = Number(document.querySelector('.fuju-main-window').getAttribute('data-fuju-window-id'));
            return { frames: FujuDomWebDebug.frameLog.filter(f => f.surface === main), outside: window.__outside, inside: window.__inside };
        }""")

        # Bitmap pixels updated with no node painting them again still reach the page.
        sample_pixel = """() => {
            const c = document.querySelector('[data-fuju-testid="gfx-bitmap-canvas"] canvas.fuju-image');
            const d = c.getContext('2d').getImageData(Math.floor(c.width / 2), Math.floor(c.height / 2), 1, 1).data;
            return [d[0], d[1], d[2], d[3]];
        }"""
        before = page.evaluate(sample_pixel)
        click_center(page, '[data-fuju-testid="bmp-update-only"]')
        page.wait_for_function(f"() => JSON.stringify(({sample_pixel})()) !== {repr(str(before).replace(' ', ''))}", timeout=5000)
        app.assert_clean()
        return result


def main():
    args = argument_parser().parse_args()
    rows = {}
    for hint in ("use", "verify", "ignore"):
        res = sample(args.site_dir, args.browser, hint)
        frames = res["frames"]
        assert len(frames) >= 10, f"{hint}: only {len(frames)} frames while the ring turned"
        row = {
            "frames": len(frames),
            "bytes": statistics.median(f["bytes"] for f in frames),
            "chars": statistics.median(f["chars"] for f in frames),
            "contentOps": statistics.median(f["contentOps"] for f in frames),
            "begun": statistics.median(f["begun"] for f in frames),
            "kept": statistics.median(f["kept"] for f in frames),
            "retained": statistics.median(f["retained"] for f in frames),
            "outside": len(res["outside"]),
            "inside": res["inside"],
        }
        rows[hint] = row
        print(f"FRAMES {args.browser} {hint}: " + " ".join(f"{k}={v}" for k, v in row.items()))
        assert not res["outside"], f"{hint}: elements outside the ring changed: {res['outside'][:10]}"
        assert res["inside"] > 0, f"{hint}: the ring did not change"
    use, verify, ignore = rows["use"], rows["verify"], rows["ignore"]
    assert use["kept"] > 0 and use["contentOps"] < ignore["contentOps"], f"The hint kept nothing: {use} against {ignore}"
    assert use["bytes"] < ignore["bytes"], f"The hint saved no bytes: {use} against {ignore}"
    assert verify["kept"] == use["kept"], f"Verify kept other nodes than the hint: {verify} against {use}"
    print(f"FRAMES_PASS browser={args.browser} bytes {ignore['bytes']}->{use['bytes']} contentOps {ignore['contentOps']}->{use['contentOps']}")


if __name__ == "__main__":
    main()
