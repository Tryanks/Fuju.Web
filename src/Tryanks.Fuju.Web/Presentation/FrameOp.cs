namespace Tryanks.Fuju.Web.Presentation;

/// <summary>
/// Binary frame protocol opcodes shared between <see cref="DomPaintSink"/> and <c>fuju_domweb.lib.js</c>.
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
}
