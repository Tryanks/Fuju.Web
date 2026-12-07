"""Two pages of one served application (see README.md): each has a window of its own, what the application keeps outside
its components is shared, and a page that leaves takes only its own window."""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from checks import click_center
from harness import argument_parser, open_app

COUNTER = "() => document.querySelector('[data-fuju-testid=\"counter-value\"]')?.textContent.trim() || ''"


def counter(page):
    return page.evaluate(COUNTER)


def wait_counter(page, text, what):
    try:
        page.wait_for_function(f"() => ({COUNTER})() === {text!r}", timeout=5000)
    except Exception:
        raise AssertionError(f"{what}: the counter reads {counter(page)!r}, not {text!r}") from None


def main():
    args = argument_parser().parse_args()
    with open_app(args.site_dir, args.browser) as app:
        assert app.remote, "Two pages share an application only when it serves them: give the address it prints"
        first = app.page
        second = first.context.browser.new_page(viewport={"width": 960, "height": 680})
        second.goto(first.url, wait_until="domcontentloaded", timeout=60000)
        for page in (first, second):
            page.wait_for_function("() => Boolean(document.querySelector('[data-fuju-testid=\"tab-controls\"]'))", timeout=25000)
            click_center(page, '[data-fuju-testid="tab-controls"]')
            page.locator('[data-fuju-testid="counter-value"]').wait_for(state="attached", timeout=10000)

        # The count is a signal in a static field: a click in one page shows in the other.
        start = counter(first)
        assert start.startswith("Clicked ") and counter(second) == start, f"The pages start apart: {start!r}, {counter(second)!r}"
        n = int(start.split()[1])
        click_center(first, '[data-fuju-testid="btn-inc"]')
        wait_counter(first, f"Clicked {n + 1} times", "the page clicked")
        wait_counter(second, f"Clicked {n + 1} times", "the other page")

        # Which tab a window shows is its own.
        click_center(second, '[data-fuju-testid="tab-textfields"]')
        second.locator('[data-fuju-testid="tf-primary"] [data-fuju-field]').wait_for(state="attached", timeout=10000)
        first.wait_for_timeout(300)
        assert counter(first), "The other page's window changed tab with it"
        assert not first.evaluate("() => Boolean(document.querySelector('[data-fuju-field]'))"), "The first page shows the other's tab"

        # A page that leaves takes its window only: the first goes on.
        second.close()
        click_center(first, '[data-fuju-testid="btn-inc"]')
        wait_counter(first, f"Clicked {n + 2} times", "after the other page left")
        assert not first.evaluate("() => document.getElementById('fuju').hasAttribute('data-fuju-exited')"), "The page's connection ended"
        app.assert_clean()
        print(f"TWO_PAGES_PASS browser={args.browser}")


if __name__ == "__main__":
    main()
