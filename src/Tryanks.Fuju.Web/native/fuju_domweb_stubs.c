#include <stddef.h>
#include <stdint.h>

/*
 * Weak trap stubs for desktop-only [LibraryImport("fuju_native")] symbols declared in Fuju.dll
 * (AccessKit tree builders and desktop native image decoders). The browser runtime binds every
 * P/Invoke symbol of a linked native module at link time; weak linkage ensures these never
 * collide with real implementations and -ffunction-sections lets wasm-ld strip unused ones.
 */

#define FUJU_WEAK_TRAP __attribute__((weak))

typedef struct {
    double a, b, c, d, e, f;
} fuju_ak_affine;

typedef struct {
    double x0, y0, x1, y1;
} fuju_ak_rect;

typedef struct {
    uint64_t node;
    size_t character_index;
} fuju_ak_text_position;

typedef struct {
    fuju_ak_text_position anchor;
    fuju_ak_text_position focus;
} fuju_ak_text_selection;

#define STUB_VOID(name, params) \
    FUJU_WEAK_TRAP void name params { __builtin_trap(); }

#define STUB_RET(ret, name, params) \
    FUJU_WEAK_TRAP ret name params { __builtin_trap(); return (ret)0; }

/* ---- Desktop native image decoders (NativeImageDecoder.cs) ---- */
STUB_RET(int32_t, fuju_jpeg_read_info, (const void* data, size_t length, void* info))
STUB_RET(int32_t, fuju_jpeg_decode_rgba, (const void* data, size_t length, void* output, size_t output_length))
STUB_RET(int32_t, fuju_webp_read_info, (const void* data, size_t length, void* info))
STUB_RET(int32_t, fuju_webp_decode, (const void* data, size_t length, void* output, size_t output_length))
STUB_RET(void*, fuju_webp_animation_new, (const void* data, size_t length, int32_t* status))
STUB_RET(int32_t, fuju_webp_animation_next_frame, (void* animation, void* output, size_t output_length, uint32_t* duration_ms))
STUB_VOID(fuju_webp_animation_free, (void* animation))
STUB_RET(void*, fuju_gif_decoder_new, (const void* data, size_t length, int32_t* status))
STUB_RET(int32_t, fuju_gif_decoder_info, (void* decoder, void* info))
STUB_RET(int32_t, fuju_gif_decoder_next_frame, (void* decoder, void* frame))
STUB_RET(int32_t, fuju_gif_decoder_read_frame, (void* decoder, void* output, size_t output_length))
STUB_VOID(fuju_gif_decoder_free, (void* decoder))

/* ---- AccessKit C API (AccessKitNative.cs) ---- */
STUB_RET(void*, accesskit_node_new, (uint8_t role))
STUB_VOID(accesskit_node_free, (void* node))
STUB_RET(void*, accesskit_node_debug, (void* node))
STUB_VOID(accesskit_string_free, (void* value))
STUB_VOID(accesskit_node_add_action, (void* node, uint8_t action))
STUB_VOID(accesskit_node_set_label_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_description_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_value_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_placeholder_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_role_description_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_state_description_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_keyboard_shortcut_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_url_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_language_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_author_id_with_length, (void* node, const void* value, size_t length))
STUB_VOID(accesskit_node_set_numeric_value, (void* node, double value))
STUB_VOID(accesskit_node_set_min_numeric_value, (void* node, double value))
STUB_VOID(accesskit_node_set_max_numeric_value, (void* node, double value))
STUB_VOID(accesskit_node_set_numeric_value_step, (void* node, double value))
STUB_VOID(accesskit_node_set_numeric_value_jump, (void* node, double value))
STUB_VOID(accesskit_node_set_toggled, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_selected, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_expanded, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_disabled, (void* node))
STUB_VOID(accesskit_node_set_read_only, (void* node))
STUB_VOID(accesskit_node_set_required, (void* node))
STUB_VOID(accesskit_node_set_is_spelling_error, (void* node))
STUB_VOID(accesskit_node_set_is_grammar_error, (void* node))
STUB_VOID(accesskit_node_set_is_search_match, (void* node))
STUB_VOID(accesskit_node_set_is_suggestion, (void* node))
STUB_VOID(accesskit_node_set_modal, (void* node))
STUB_VOID(accesskit_node_set_busy, (void* node))
STUB_VOID(accesskit_node_set_hidden, (void* node))
STUB_VOID(accesskit_node_set_multiselectable, (void* node))
STUB_VOID(accesskit_node_set_visited, (void* node))
STUB_VOID(accesskit_node_set_clips_children, (void* node))
STUB_VOID(accesskit_node_set_live_atomic, (void* node))
STUB_VOID(accesskit_node_set_invalid, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_live, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_orientation, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_text_direction, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_has_popup, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_level, (void* node, size_t value))
STUB_VOID(accesskit_node_set_position_in_set, (void* node, size_t value))
STUB_VOID(accesskit_node_set_size_of_set, (void* node, size_t value))
STUB_VOID(accesskit_node_set_row_index, (void* node, size_t value))
STUB_VOID(accesskit_node_set_column_index, (void* node, size_t value))
STUB_VOID(accesskit_node_set_row_count, (void* node, size_t value))
STUB_VOID(accesskit_node_set_column_count, (void* node, size_t value))
STUB_VOID(accesskit_node_set_row_span, (void* node, size_t value))
STUB_VOID(accesskit_node_set_column_span, (void* node, size_t value))
STUB_VOID(accesskit_node_set_scroll_x, (void* node, double value))
STUB_VOID(accesskit_node_set_scroll_x_min, (void* node, double value))
STUB_VOID(accesskit_node_set_scroll_x_max, (void* node, double value))
STUB_VOID(accesskit_node_set_scroll_y, (void* node, double value))
STUB_VOID(accesskit_node_set_scroll_y_min, (void* node, double value))
STUB_VOID(accesskit_node_set_scroll_y_max, (void* node, double value))
STUB_VOID(accesskit_node_set_children, (void* node, size_t length, const uint64_t* values))
STUB_VOID(accesskit_node_push_labelled_by, (void* node, uint64_t item))
STUB_VOID(accesskit_node_push_described_by, (void* node, uint64_t item))
STUB_VOID(accesskit_node_push_controlled, (void* node, uint64_t item))
STUB_VOID(accesskit_node_push_detail, (void* node, uint64_t item))
STUB_VOID(accesskit_node_push_flow_to, (void* node, uint64_t item))
STUB_VOID(accesskit_node_set_aria_current, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_sort_direction, (void* node, uint8_t value))
STUB_VOID(accesskit_node_set_error_message, (void* node, uint64_t value))
STUB_VOID(accesskit_node_set_active_descendant, (void* node, uint64_t value))
STUB_VOID(accesskit_node_set_transform, (void* node, fuju_ak_affine value))
STUB_VOID(accesskit_node_set_bounds, (void* node, fuju_ak_rect value))
STUB_VOID(accesskit_node_set_character_lengths, (void* node, size_t length, const uint8_t* values))
STUB_VOID(accesskit_node_set_character_positions, (void* node, size_t length, const float* values))
STUB_VOID(accesskit_node_set_character_widths, (void* node, size_t length, const float* values))
STUB_VOID(accesskit_node_set_word_starts, (void* node, size_t length, const uint8_t* values))
STUB_VOID(accesskit_node_set_previous_on_line, (void* node, uint64_t value))
STUB_VOID(accesskit_node_set_next_on_line, (void* node, uint64_t value))
STUB_VOID(accesskit_node_set_text_selection, (void* node, fuju_ak_text_selection value))
STUB_RET(void*, accesskit_custom_action_new, (int32_t id))
STUB_VOID(accesskit_custom_action_set_description_with_length, (void* action, const void* value, size_t length))
STUB_VOID(accesskit_node_push_custom_action, (void* node, void* action))
STUB_RET(void*, accesskit_tree_update_with_capacity_and_focus, (size_t capacity, uint64_t focus))
STUB_VOID(accesskit_tree_update_push_node, (void* update, uint64_t id, void* node))
STUB_VOID(accesskit_tree_update_set_tree_info, (void* update, void* tree))
STUB_VOID(accesskit_tree_update_free, (void* update))
STUB_RET(void*, accesskit_tree_update_debug, (void* update))
STUB_RET(void*, accesskit_tree_info_new, (uint64_t root))
STUB_VOID(accesskit_tree_info_set_toolkit_name_with_length, (void* tree, const void* value, size_t length))
STUB_VOID(accesskit_action_request_free, (void* request))
