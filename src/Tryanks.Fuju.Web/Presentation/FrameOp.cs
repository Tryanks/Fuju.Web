namespace Tryanks.Fuju.Web.Presentation;

/// <summary>
/// Binary frame protocol opcodes shared between <see cref="DomPaintSink"/> and <c>fuju_domweb.core.js</c>.
/// </summary>
internal enum FrameOp : byte
{
    Reset = 1,
    FrameClear = 2,
    BeginNode = 3,
    EndNode = 4,
    RetainNode = 5,
    DropNode = 6,
    FillQuad = 7,
    DrawShadow = 8,
    DrawUnderline = 9,
    PushClip = 10,
    PopClip = 11,
    PushLayer = 12,
    PopLayer = 13,
    PushTransform = 14,
    PopTransform = 15,
    DrawGlyphSpan = 16,
    DrawGlyphImage = 17,
    DefineGlyphImage = 18,
    DrawPath = 19,
    DrawImage = 20,
    ReleaseBitmap = 21,
    PlaceTextField = 22,
    ReleaseGlyphImage = 23,

    /// <summary>
    /// A node whose own content the page keeps as it is: only the children painted afresh inside it follow, as
    /// <see cref="BeginNode"/>s, up to its <see cref="EndNode"/>.
    /// </summary>
    KeepNode = 24,

    /// <summary>
    /// A clip to a vector path, ended by <see cref="PopClip"/>: the path's data as <see cref="DrawPath"/> writes it, its
    /// fill rule and placement, and its bounds in the node's coordinates.
    /// </summary>
    PushClipPath = 25,

    /// <summary>A glyph image as an alpha mask, then the gradient kind, geometry and stops in node coordinates.</summary>
    DrawGradientGlyphImage = 26,
}

/// <summary>What <see cref="DomPaintSink"/> does with the core's <c>contentChanged</c> hint.</summary>
internal enum ContentHintMode
{
    /// <summary>A node begun unchanged that the sink holds keeps its content: nothing of it is encoded or sent.</summary>
    Use,

    /// <summary>As <see cref="Use"/>, and the content of each kept node is still encoded and compared with what it sent.</summary>
    Verify,

    /// <summary>Every node is sent in full, as if the hint were always true.</summary>
    Ignore,
}
