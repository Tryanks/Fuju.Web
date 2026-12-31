using System.Runtime.InteropServices;

namespace Tryanks.Fuju.Web.Interop;

/// <summary>
/// Direct WebAssembly P/Invoke imports implemented in <c>js/fuju_domweb.lib.js</c> over the page's core,
/// <c>js/fuju_domweb.core.js</c>.
/// </summary>
internal static unsafe class Browser
{
    /// <summary>Flags returned by <see cref="fuju_domweb_init"/>.</summary>
    [Flags]
    public enum PageFlags
    {
        None = 0,

        /// <summary>The page is a secure context (HTTPS or localhost).</summary>
        SecureContext = 1,

        /// <summary>The user agent runs on an Apple system: shortcuts use Command.</summary>
        ApplePlatform = 2,

        /// <summary>
        /// The page asks the sinks to check every node kept as unchanged (<c>FujuDomWebDebug.contentHint = 'verify'</c>,
        /// set before the application starts).
        /// </summary>
        VerifyContentHint = 4,

        /// <summary>The page asks the sinks to send every node in full (<c>FujuDomWebDebug.contentHint = 'ignore'</c>).</summary>
        IgnoreContentHint = 8,
    }

    [DllImport(Libraries.Browser)]
    public static extern PageFlags fuju_domweb_init(void** callbacks, int count, char* scratch, int scratchChars);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_window_create(int id, char* title, int titleLength,
        double width, double height, int flags, double* metrics);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_window_destroy(int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_window_request_frame(int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_window_request_frame_after(int id, double delayMs);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_window_viewport_rect(int id, double* rect);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_popup_create(int id, int ownerId,
        double left, double top, double width, double height, int zIndex, int opaque, double* metrics);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_popup_move(int id, double left, double top, double width, double height, double* metrics);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_popup_show(int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_popup_destroy(int id);

    [DllImport(Libraries.Browser)]
    public static extern int fuju_domweb_apply_frame(int surfaceId, byte* ops, int opsLength, char* strings, int stringChars);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_bitmap_upload(int surfaceId, int bitmapId, int width, int height, byte* pixels, int byteLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_textfield_create(int id, int surfaceId, int rootWindowId);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_textfield_update(
        int id,
        int* values,
        double fontSize,
        double lineHeight,
        char* family,
        int familyLength,
        char* lang,
        int langLength,
        double letterSpacing,
        char* features,
        int featuresLength,
        char* variations,
        int variationsLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_textfield_set_text(int id, char* text, int length);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_textfield_set_selection(int id, int anchor, int caret);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_textfield_set_focused(int id, int focused);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_textfield_destroy(int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_text_measure(char* text, int length, char* family, int familyLength, char* language, int languageLength,
        int weight, int italic, int rightToLeft, double size, double* metrics);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_text_draw(char* text, int length, char* family, int familyLength, char* language, int languageLength,
        int weight, int italic, int rightToLeft, double size, double x, double y, int width, int height, byte* pixels);

    [DllImport(Libraries.Browser)]
    public static extern int fuju_domweb_storage_get(char* key, int keyLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_storage_set(char* key, int keyLength, char* value, int valueLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_storage_remove(char* key, int keyLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_a11y_sync(int id, char* json, int jsonLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_a11y_destroy(int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_window_set_title(int id, char* title, int titleLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_window_set_state(int id, int state);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_window_set_cursor(int id, int shape);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_window_set_text_input(int id, int active, int purpose, double x, double y, double width, double height);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_post_wake();

    [DllImport(Libraries.Browser)]
    public static extern int fuju_domweb_clipboard_write(int request, char* text, int length);

    [DllImport(Libraries.Browser)]
    public static extern int fuju_domweb_clipboard_write_html(int request, char* text, int length, char* html, int htmlLength);

    [DllImport(Libraries.Browser)]
    public static extern int fuju_domweb_clipboard_read(int request, int kind);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_clipboard_read_files(int request, int image);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_clipboard_write_image(int request, byte* data, int length);

    [DllImport(Libraries.Browser)]
    public static extern int fuju_domweb_open_uri(char* uri, int length);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_report_exit(int kind, int code, char* message, int messageLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_appearance(double* values);

    [DllImport(Libraries.Browser)]
    public static extern int fuju_domweb_locale();

    public const int AppearanceValues = 1 + 9 * 4;

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_observe_appearance(int observe);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_fetch_bytes(int request, char* url, int urlLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_font_register(int request, char* family, int familyLength, byte* data, int dataLength,
        int isVariable, double minWeight, double maxWeight, int weight, int italic);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_image_info(int request, byte* data, int length);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_image_decode(int request, byte* data, int length, int desiredWidth, int desiredHeight);

    [DllImport(Libraries.Browser)]
    public static extern int fuju_domweb_file_features();

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_enable_drop(int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_drop_read(int request, int batch);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_file_pick(int request, int kind, int multiple, char* options, int optionsLength,
        char* accept, int acceptLength, int startIn);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_file_cancel(int request);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_file_release(int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_file_read(int request, int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_file_take(int id, byte* destination, int length);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_file_write_open(int request, int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_writable_write(int request, int id, byte* data, int length);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_writable_flush(int request, int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_writable_close(int request, int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_folder_list(int request, int id);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_folder_create_file(int request, int id, char* name, int nameLength);

    [DllImport(Libraries.Browser)]
    public static extern int fuju_domweb_file_remember(int id, char* key, int keyLength, char* database, int databaseLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_file_restore(int request, char* key, int keyLength, char* database, int databaseLength);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_file_download(char* name, int nameLength, byte* data, int length);

    [DllImport(Libraries.Browser)]
    public static extern void fuju_domweb_log(int level, char* text, int length);

    public static void Log(int level, string message)
    {
        fixed (char* text = message)
            fuju_domweb_log(level, text, message.Length);
    }

    /// <summary>The order of callback function pointers passed to <see cref="fuju_domweb_init"/>; mirrored in <c>fuju_domweb.core.js</c>.</summary>
    public static class Callbacks
    {
        public const int Frame = 0;
        public const int Resize = 1;
        public const int Pointer = 2;
        public const int Wheel = 3;
        public const int Key = 4;
        public const int Text = 5;
        public const int Focus = 6;
        public const int Clipboard = 7;
        public const int Posted = 8;
        public const int Scratch = 9;
        public const int Appearance = 10;
        public const int Fetch = 11;
        public const int Image = 12;
        public const int CloseRequested = 13;
        public const int SafeArea = 14;
        public const int Accessibility = 15;
        public const int State = 16;
        public const int File = 17;
        public const int Font = 18;
        public const int TextField = 19;
        public const int Pinch = 20;
        public const int Drop = 21;
        public const int Count = 22;
    }
}
