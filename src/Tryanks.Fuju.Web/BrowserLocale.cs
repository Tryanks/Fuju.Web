using Fuju;

namespace Tryanks.Fuju.Web;

/// <summary>The page supplies the same preference list over the WebAssembly bridge and the socket.</summary>
internal static class BrowserLocale
{
    internal static UiLocale? Read(string text)
    {
        string[] fields = text.Split(',');
        if (fields.Length is < 3 or > 34 || fields[1] is not ("12" or "24"))
            return null;
        var languages = new string[fields.Length - 2];
        Array.Copy(fields, 2, languages, 0, languages.Length);
        return UiLocale.FromPreferences(languages, fields[0], fields[1] == "24");
    }
}
