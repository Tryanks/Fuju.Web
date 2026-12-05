"""The Text Fields tab's native fields: editing, focus, password reveal and accessibility (see README.md)."""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from checks import click_center, verify_focused_field_removal, verify_text_fields_tab
from harness import argument_parser, open_app


def main():
    args = argument_parser().parse_args()
    with open_app(args.site_dir, args.browser) as app:
        click_center(app.page, '[data-fuju-testid="tab-textfields"]')
        verify_text_fields_tab(app)
        verify_focused_field_removal(app, "tab-typography")
        app.assert_clean()
        print(f"TEXT_FIELDS_PASS browser={args.browser}")


if __name__ == "__main__":
    main()
