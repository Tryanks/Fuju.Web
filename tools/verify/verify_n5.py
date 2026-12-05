import sys
import os

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from harness import open_app


def main():
    site_dir = sys.argv[1]
    with open_app(site_dir) as (page, console_logs, console_errors, page_errors, failed_requests):
        page.locator('[data-fuju-testid="raster-image"]').wait_for(state="attached", timeout=15000)
        # Images decode asynchronously; wait until both SVG and raster images have non-empty canvases.
        page.wait_for_function(
            """() => {
                const svgImg = document.querySelector('[data-fuju-testid="svg-image"] canvas.fuju-image');
                const rasImg = document.querySelector('[data-fuju-testid="raster-image"] canvas.fuju-image');
                return svgImg && rasImg && svgImg.width > 0 && rasImg.width > 0;
            }""",
            timeout=15000,
        )

        dom = page.evaluate("""() => {
            const iconPath = document.querySelector('[data-fuju-testid="fluent-icon"] svg.fuju-svg path');
            const ringPaths = Array.from(document.querySelectorAll('[data-fuju-testid="progress-ring"] svg.fuju-svg path'));
            const strokePath = document.querySelector('[data-fuju-testid="stroke-canvas"] svg.fuju-svg path');
            const svgCanvas = document.querySelector('[data-fuju-testid="svg-image"] canvas.fuju-image');
            const rasterCanvas = document.querySelector('[data-fuju-testid="raster-image"] canvas.fuju-image');

            const sampleCenterPixel = (canvas) => {
                if (!canvas) return null;
                const ctx = canvas.getContext('2d');
                if (!ctx) return null;
                const x = Math.floor(canvas.width / 2);
                const y = Math.floor(canvas.height / 2);
                return Array.from(ctx.getImageData(x, y, 1, 1).data);
            };

            return {
                iconDLen: iconPath ? (iconPath.getAttribute('d') || '').length : 0,
                iconFill: iconPath ? iconPath.getAttribute('fill') : '',
                ringCount: ringPaths.length,
                ringFills: ringPaths.map(p => p.getAttribute('fill')),
                strokeAttr: strokePath ? strokePath.getAttribute('stroke') : '',
                strokeWidth: strokePath ? strokePath.getAttribute('stroke-width') : '',
                svgPixel: sampleCenterPixel(svgCanvas),
                rasterPixel: sampleCenterPixel(rasterCanvas),
                rasterRadius: rasterCanvas ? rasterCanvas.style.borderRadius : '',
                svgCount: document.querySelectorAll('svg.fuju-svg').length,
                imgCount: document.querySelectorAll('canvas.fuju-image').length,
            };
        }""")

        print("N5_DOM:", dom)
        assert dom["iconDLen"] > 10, f"Fluent icon path empty: {dom}"
        assert dom["ringCount"] >= 1 and any(f and f != "none" for f in dom["ringFills"]), f"ProgressRing missing path fill: {dom}"
        assert dom["strokeAttr"] and dom["strokeAttr"] != "none" and dom["strokeWidth"] == "3", f"Stroke path missing stroke attrs: {dom}"
        assert dom["svgPixel"] and dom["svgPixel"][3] > 0, f"SVG image canvas has transparent center pixel: {dom}"
        assert dom["rasterPixel"] and dom["rasterPixel"][3] > 0, f"Raster image canvas has transparent center pixel: {dom}"
        assert dom["rasterRadius"] == "6px", f"Raster image missing corner radius: {dom}"
        assert not failed_requests, f"Failed requests: {failed_requests}"
        assert not page_errors, f"Page errors: {page_errors}"
        assert not console_errors, f"Console errors: {console_errors}"
        print(f"N5_PASS svgs={dom['svgCount']} images={dom['imgCount']}")


if __name__ == "__main__":
    main()
