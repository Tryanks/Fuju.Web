using Fuju.Platform;

namespace Tryanks.Fuju.Web.TextFields;

/// <summary>
/// A native text field a page holds as an <c>&lt;input&gt;</c> or <c>&lt;textarea&gt;</c> element: the WebAssembly
/// module's (<see cref="WebTextField"/>) or a served page's (<c>RemoteTextField</c>). The sink places it
/// by its id, and the accessibility mirror reads what element it is.
/// </summary>
internal interface IDomTextField : IPlatformNativeTextField
{
    /// <summary>The page's number for the field.</summary>
    int Id { get; }

    /// <summary>The field's element: <c>textarea</c> for a multiline field, <c>input</c> otherwise.</summary>
    string InputTag { get; }

    /// <summary>
    /// The type the page gives an <c>input</c> for the field's purpose: only types that keep the selection API, so an
    /// email or number field is a text field (the page's <c>applyFieldPurpose</c>).
    /// </summary>
    string InputType { get; }
}
