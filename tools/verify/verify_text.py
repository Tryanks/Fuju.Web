"""The Typography tab's DOM text against HarfRust's layout: each span's width and baseline (see README.md)."""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from checks import check_text_spans
from harness import argument_parser, open_app

ARABIC_WORDS = ("العربية", "مرحبا", "بالعالم")

# For each Arabic word: its span, and the width the browser gives a copy of the span uncorrected, with the word and
# with a zero-width non-joiner between every two letters (each letter in its isolated form).
ARABIC_SCRIPT = """(words) => words.map((word) => {
    const spans = Array.from(document.querySelectorAll('.fuju-surface span.fuju-text')).filter(s => (s.textContent || '').includes(word.slice(0, 2)));
    const span = spans.find(s => s.textContent === word);
    if (!span) return { word, spans: spans.map(s => s.textContent) };
    const measure = (text) => {
        const probe = span.cloneNode(false);
        probe.style.transform = 'none';
        probe.style.letterSpacing = 'normal';
        probe.style.paddingRight = '0px';
        probe.style.visibility = 'hidden';
        probe.dir = 'rtl';
        probe.textContent = text;
        document.body.appendChild(probe);
        const w = probe.getBoundingClientRect().width;
        probe.remove();
        return w;
    };
    return { word, spans: spans.map(s => s.textContent), family: span.style.fontFamily,
        browserFont: !!span.__fujuText.browserFont, syntheticBold: !!span.__fujuText.syntheticBold,
        letterSpacing: span.style.letterSpacing, natural: span.__fujuNatural,
        joined: measure(word), isolated: measure(Array.from(word).join('\\u200c')) };
})"""


def main():
    args = argument_parser().parse_args()
    with open_app(args.site_dir, args.browser) as app:
        page = app.page
        page.locator('[data-fuju-testid="typo-cjk"]').wait_for(state="attached", timeout=15000)
        res = check_text_spans(page, minimum=8, verbose=True, remote=app.remote, estimated=args.estimated_text)
        items = res["items"]
        texts = [it["text"] for it in items]
        canvases = page.evaluate("() => document.querySelectorAll('.fuju-surface canvas:not(.fuju-image):not(.fuju-glyph-image)').length")
        assert canvases == 0, f"Unexpected presentation canvases: {canvases}"
        assert any("…" in t for t in texts), f"Missing ellipsis span: {texts}"
        assert any("你好" in t for t in texts), f"Missing CJK span: {texts}"
        assert not any("\t" in t for t in texts), "A tab reached a DOM span"

        # Synthetic bold over ligatures: a span per cluster, so the ligature stays one glyph that the page widens by
        # padding after it, neither letter-spaced (which would break it apart) nor scaled.
        ligatures = [it for it in items if it["text"] == "ffi"]
        assert len(ligatures) == 3, f"Expected the three ffi ligatures of the sample as spans of their own: {texts}"
        for it in ligatures:
            assert it["syntheticBold"] and it["cluster"], f"Not a synthetic-bold cluster span: {it}"
            assert it["letterSpacing"] in ("", "normal"), f"Letter-spaced ligature: {it}"
        scaled = [it for it in items if it["syntheticBold"] and not it["joining"] and it["transform"] not in ("", "none")]
        assert not scaled, f"Synthetic-bold spans without joined letters that are scaled: {scaled}"

        # Synthetic-bold Arabic in the bundled Noto Sans Arabic: each word one span in that font, not letter-spaced,
        # its letters joined (the browser's width for it is the joined word's, not the isolated letters'), and its width
        # HarfRust's (check_text_spans).
        for word in page.evaluate(ARABIC_SCRIPT, list(ARABIC_WORDS)):
            print(f"  ARABIC {word}")
            assert "natural" in word, f"{word['word']!r} is not one span: {word['spans']}"
            assert word["family"].startswith("fuju-face-") and not word["browserFont"], f"Not in a bundled font: {word}"
            assert word["syntheticBold"], f"Not synthetic bold: {word}"
            assert word["letterSpacing"] in ("", "normal"), f"Letter-spaced Arabic: {word}"
            assert abs(word["natural"] - word["joined"]) <= 0.5, f"The span is not laid out as the joined word: {word}"
            assert abs(word["isolated"] - word["joined"]) > 2, f"Joining makes no difference to measure by: {word}"

        app.assert_clean()
        print(f"TEXT_METRICS_PASS browser={args.browser} spans={res['count']}")


if __name__ == "__main__":
    main()
