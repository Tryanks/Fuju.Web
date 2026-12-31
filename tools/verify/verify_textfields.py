"""The Text Fields tab's native and inline fields: editing, focus, composition, selection, keys, settings and accessibility (see
README.md)."""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from checks import (click_center, verify_composition, verify_disabled_focused_field, verify_field_focused_as_it_is_disabled,
                    verify_focused_field_removal, verify_inline_field, verify_keys_after_tab, verify_purpose_selection, verify_refused_edit, verify_rewritten_typing, verify_scrolled_text_area_keys, verify_taken_paste,
                    verify_typing_into_replaced_text, verify_settings, verify_text_fields_tab,
                    verify_window_blur_order)
from harness import argument_parser, open_app

SETTINGS_PREFIX = "dev.tryanks.fuju.web.showcase"  # The Showcase's FujuBundleIdentifier.


def main():
    args = argument_parser().parse_args()
    with open_app(args.site_dir, args.browser, debug={"exposeApi": True}) as app:
        click_center(app.page, '[data-fuju-testid="tab-textfields"]')
        verify_text_fields_tab(app)
        verify_inline_field(app)
        verify_taken_paste(app)
        verify_composition(app)
        verify_rewritten_typing(app)
        verify_typing_into_replaced_text(app)
        verify_keys_after_tab(app)
        verify_purpose_selection(app)
        verify_disabled_focused_field(app)
        verify_field_focused_as_it_is_disabled(app)
        verify_window_blur_order(app)
        verify_scrolled_text_area_keys(app)
        verify_refused_edit(app)
        verify_settings(app, SETTINGS_PREFIX)
        verify_focused_field_removal(app, "tab-typography")
        app.assert_clean()
        print(f"TEXT_FIELDS_PASS browser={args.browser}")


if __name__ == "__main__":
    main()
