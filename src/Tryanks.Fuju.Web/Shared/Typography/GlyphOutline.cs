using System.Numerics;
using Fuju.Graphics;
using Fuju.Typography.Rasterization;

namespace Tryanks.Fuju.Web.HarfRust;

/// <summary>
/// A glyph's outline kept as its points, so that it can be emboldened before it is rasterised or appended to a path:
/// a synthetic bold is the outline itself made heavier, one shape, which a stroke follows as it follows a real bold's.
/// </summary>
/// <remarks>
/// <see cref="Embolden"/> is FreeType's <c>FT_Outline_EmboldenXY</c>: every point, control points included, moves out
/// along the bisector of the two edges that meet at it, by half the strength, and the whole outline then moves by half
/// the strength, so that it grows to the right and upwards and its left and bottom stay where they were. The
/// direction that is "out" comes from the outline's orientation (the sign of its area): TrueType outlines fill to the
/// right of their contours, PostScript ones to the left, and a counter, wound the other way, shrinks.
/// </remarks>
internal sealed class GlyphOutline
{
    private const byte Move = 0, Line = 1, Quad = 2, Cubic = 3;

    private byte[] _verbs = new byte[64];
    private Vector2[] _points = new Vector2[128];
    private int[] _contours = new int[8]; // each contour's first point
    private int _verbCount, _pointCount, _contourCount;

    /// <summary>The number of points, control points included.</summary>
    public int PointCount => _pointCount;

    /// <summary>The points, in the order they were added.</summary>
    public ReadOnlySpan<Vector2> Points => _points.AsSpan(0, _pointCount);

    public void Clear() => _verbCount = _pointCount = _contourCount = 0;

    public void MoveTo(float x, float y)
    {
        if (_contourCount == _contours.Length)
            Array.Resize(ref _contours, _contourCount * 2);
        _contours[_contourCount++] = _pointCount;
        Add(Move, 1);
        _points[_pointCount++] = new Vector2(x, y);
    }

    public void LineTo(float x, float y)
    {
        Start();
        Add(Line, 1);
        _points[_pointCount++] = new Vector2(x, y);
    }

    public void QuadTo(float cx, float cy, float x, float y)
    {
        Start();
        Add(Quad, 2);
        _points[_pointCount++] = new Vector2(cx, cy);
        _points[_pointCount++] = new Vector2(x, y);
    }

    public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
    {
        Start();
        Add(Cubic, 3);
        _points[_pointCount++] = new Vector2(c1x, c1y);
        _points[_pointCount++] = new Vector2(c2x, c2y);
        _points[_pointCount++] = new Vector2(x, y);
    }

    // A segment with no contour open starts one at the origin, as an outline's pen does.
    private void Start()
    {
        if (_contourCount == 0)
            MoveTo(0, 0);
    }

    private void Add(byte verb, int points)
    {
        if (_verbCount == _verbs.Length)
            Array.Resize(ref _verbs, _verbCount * 2);
        if (_pointCount + points > _points.Length)
            Array.Resize(ref _points, _points.Length * 2);
        _verbs[_verbCount++] = verb;
    }

    /// <summary>
    /// Makes the outline heavier by <paramref name="xStrength"/> across and <paramref name="yStrength"/> up, in its
    /// own units: its left and bottom stay, its right and top move out by the strength, and its stems grow by it.
    /// </summary>
    public void Embolden(float xStrength, float yStrength)
    {
        float xs = xStrength / 2, ys = yStrength / 2;
        if ((xs == 0 && ys == 0) || _pointCount == 0)
            return;
        float area = SignedArea();
        if (area == 0)
            return; // No inside to grow: a line, or contours that cancel.
        bool fillsRight = area < 0; // Clockwise with y up: TrueType's orientation.
        Span<Vector2> points = _points.AsSpan(0, _pointCount);
        for (int c = 0; c < _contourCount; c++)
        {
            int first = _contours[c];
            int last = (c + 1 < _contourCount ? _contours[c + 1] : _pointCount) - 1;
            Vector2 into = default, anchor = default;
            float intoLength = 0, anchorLength = 0;

            // j goes round the points; i follows only when points are moved; k is the first point moved, whose edge
            // closes the round.
            for (int i = last, j = first, k = -1; j != i && i != k; j = j < last ? j + 1 : first)
            {
                Vector2 outOf;
                float outLength;
                if (j != k)
                {
                    outOf = points[j] - points[i];
                    outLength = outOf.Length();
                    if (outLength == 0)
                        continue;
                    outOf /= outLength;
                }
                else
                {
                    outOf = anchor;
                    outLength = anchorLength;
                }

                if (intoLength != 0)
                {
                    if (k < 0)
                    {
                        k = i;
                        anchor = into;
                        anchorLength = intoLength;
                    }

                    float d = Vector2.Dot(into, outOf);
                    Vector2 shift = default;
                    if (d > -0.9375f) // A turn of less than about 160 degrees; a sharper one stays.
                    {
                        d += 1;
                        shift = new Vector2(into.Y + outOf.Y, into.X + outOf.X);
                        float q = (outOf.X * into.Y) - (outOf.Y * into.X);
                        if (fillsRight)
                        {
                            shift.X = -shift.X;
                            q = -q;
                        }
                        else
                        {
                            shift.Y = -shift.Y;
                        }

                        // No farther than the shorter edge allows, so that short segments do not fold over.
                        float l = MathF.Min(intoLength, outLength);
                        shift.X = xs * q <= l * d ? shift.X * xs / d : shift.X * l / q;
                        shift.Y = ys * q <= l * d ? shift.Y * ys / d : shift.Y * l / q;
                    }

                    for (; i != j; i = i < last ? i + 1 : first)
                        points[i] += new Vector2(xs + shift.X, ys + shift.Y);
                }
                else
                {
                    i = j;
                }

                into = outOf;
                intoLength = outLength;
            }
        }
    }

    /// <summary>Twice the area the points enclose, as polygons: positive when they run counter-clockwise with y up.</summary>
    private float SignedArea()
    {
        double area = 0;
        for (int c = 0; c < _contourCount; c++)
        {
            int first = _contours[c];
            int end = c + 1 < _contourCount ? _contours[c + 1] : _pointCount;
            Vector2 previous = _points[end - 1];
            for (int i = first; i < end; i++)
            {
                Vector2 point = _points[i];
                area += ((double)previous.X * point.Y) - ((double)point.X * previous.Y);
                previous = point;
            }
        }

        return (float)area;
    }

    /// <summary>Draws the outline into a rasteriser, every contour closed.</summary>
    public void DrawTo(OutlineRasterizer rasterizer)
    {
        ReadOnlySpan<Vector2> p = _points;
        for (int v = 0, at = 0; v < _verbCount; v++)
        {
            switch (_verbs[v])
            {
                case Move:
                    if (v > 0)
                        rasterizer.Close();
                    rasterizer.MoveTo(p[at].X, p[at].Y);
                    at++;
                    break;
                case Line:
                    rasterizer.LineTo(p[at].X, p[at].Y);
                    at++;
                    break;
                case Quad:
                    rasterizer.QuadTo(p[at].X, p[at].Y, p[at + 1].X, p[at + 1].Y);
                    at += 2;
                    break;
                default:
                    rasterizer.CubicTo(p[at].X, p[at].Y, p[at + 1].X, p[at + 1].Y, p[at + 2].X, p[at + 2].Y);
                    at += 3;
                    break;
            }
        }

        if (_verbCount > 0)
            rasterizer.Close();
    }

    /// <summary>Appends the outline to a path through a transform, every contour closed.</summary>
    public void AppendTo(PathBuilder path, in Matrix3x2 transform)
    {
        ReadOnlySpan<Vector2> p = _points;
        for (int v = 0, at = 0; v < _verbCount; v++)
        {
            switch (_verbs[v])
            {
                case Move:
                {
                    if (v > 0)
                        path.Close();
                    Vector2 a = Vector2.Transform(p[at], transform);
                    path.MoveTo(a.X, a.Y);
                    at++;
                    break;
                }

                case Line:
                {
                    Vector2 a = Vector2.Transform(p[at], transform);
                    path.LineTo(a.X, a.Y);
                    at++;
                    break;
                }

                case Quad:
                {
                    Vector2 a = Vector2.Transform(p[at], transform), b = Vector2.Transform(p[at + 1], transform);
                    path.QuadTo(a.X, a.Y, b.X, b.Y);
                    at += 2;
                    break;
                }

                default:
                {
                    Vector2 a = Vector2.Transform(p[at], transform), b = Vector2.Transform(p[at + 1], transform), c = Vector2.Transform(p[at + 2], transform);
                    path.CubicTo(a.X, a.Y, b.X, b.Y, c.X, c.Y);
                    at += 3;
                    break;
                }
            }
        }

        if (_verbCount > 0)
            path.Close();
    }
}
