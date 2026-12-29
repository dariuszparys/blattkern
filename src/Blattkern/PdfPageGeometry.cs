namespace Blattkern;

/// <summary>The visible area of a page and the matrix from its user space to displayed page coordinates.</summary>
internal readonly record struct PdfPageGeometry(PdfPageBounds Bounds, int Rotation, PdfTextMatrix Transform)
{
    /// <param name="property">Returns the resolved, inherited value of a page entry, or null.</param>
    /// <param name="resolve">Returns the object behind a reference, and any other value unchanged.</param>
    internal static PdfPageGeometry Create(Func<string, PdfValue?> property, Func<PdfValue, PdfValue?> resolve)
    {
        var media = Box(property("MediaBox"), resolve);
        var crop = property("CropBox") is { } rectangle ? Box(rectangle, resolve) : media;
        double left = Math.Max(media.Left, crop.Left), right = Math.Min(media.Right, crop.Right);
        double bottom = Math.Max(media.Bottom, crop.Bottom), top = Math.Min(media.Top, crop.Top);
        if (right < left || top < bottom) throw PdfPageInterpreter.Bad("Invalid displayed crop box.");
        long degrees = property("Rotate") switch
        {
            null => 0,
            PdfInteger angle => angle.Value,
            _ => throw PdfPageInterpreter.Bad("Invalid page rotation.")
        };
        int rotation = (int)(((degrees % 360) + 360) % 360);
        var transform = rotation switch
        {
            0 => new PdfTextMatrix(1, 0, 0, 1, -left, -bottom),
            90 => new PdfTextMatrix(0, -1, 1, 0, -bottom, right),
            180 => new PdfTextMatrix(-1, 0, 0, -1, right, top),
            270 => new PdfTextMatrix(0, 1, -1, 0, top, -left),
            _ => throw PdfPageInterpreter.Bad("Page rotation is not a multiple of 90 degrees.")
        };
        bool sideways = rotation is 90 or 270;
        return new(new(0, 0, sideways ? top - bottom : right - left, sideways ? right - left : top - bottom), rotation, transform);
    }

    /// <summary>Converts a rectangle in user space to displayed page coordinates.</summary>
    internal PdfPageBounds Display(PdfPageBounds box)
    {
        var a = Transform.Point(box.Left, box.Bottom);
        var b = Transform.Point(box.Right, box.Top);
        return new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }

    /// <summary>Converts a rectangle in displayed page coordinates to user space.</summary>
    internal PdfPageBounds UserSpace(PdfPageBounds box)
    {
        // The transform is a quarter turn and a translation, so its inverse swaps B and C.
        var a = Point(box.Left - Transform.E, box.Bottom - Transform.F);
        var b = Point(box.Right - Transform.E, box.Top - Transform.F);
        return new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }

    private PdfPagePoint Point(double x, double y) => new(Transform.A * x + Transform.B * y, Transform.C * x + Transform.D * y);

    internal static PdfPageBounds Box(PdfValue? box, Func<PdfValue, PdfValue?> resolve)
    {
        if (box is not PdfArray { Items.Count: 4 } a) throw PdfPageInterpreter.Bad("Missing or invalid page rectangle.");
        double x1 = Side(0), y1 = Side(1), x2 = Side(2), y2 = Side(3);
        return new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));

        double Side(int i) => PdfPageInterpreter.Number(resolve(a.Items[i]) ?? new PdfNull());
    }
}
