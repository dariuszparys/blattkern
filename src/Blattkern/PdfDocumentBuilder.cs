namespace Blattkern;

/// <summary>Builds a new PDF 1.7 document in memory. Use the document and its pages on one thread at a time.</summary>
public sealed class PdfDocumentBuilder
{
    private const int MaxPages = 256;
    private const int MaxDrawingCalls = 4096;
    private const int MaxFonts = 8;
    private const int MaxFontBytes = 8 * 1024 * 1024;
    private const int MaxTotalFontBytes = 32 * 1024 * 1024;
    private readonly List<PdfPageBuilder> pages = [];
    private readonly List<PdfFontHandle> fonts = [];
    private int drawingCalls;
    private int totalFontBytes;

    /// <summary>Registers a private copy of a static TrueType font for use with this document.</summary>
    public PdfFontHandle RegisterFont(ReadOnlySpan<byte> fontBytes)
    {
        if (fonts.Count == MaxFonts)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A document can register at most {MaxFonts} fonts.");
        if (fontBytes.Length > MaxFontBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A font can contain at most {MaxFontBytes} bytes.");
        if (fontBytes.Length > MaxTotalFontBytes - totalFontBytes)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"Registered fonts can total at most {MaxTotalFontBytes} bytes.");

        var handle = new PdfFontHandle(TrueTypeFont.Parse(fontBytes));
        fonts.Add(handle);
        totalFontBytes += fontBytes.Length;
        return handle;
    }

    /// <summary>Measures the baseline advance, ascent and descent of a run in points, before or after creating pages.</summary>
    public PdfTextMetrics MeasureText(PdfFontHandle font, double pointSize, string text)
    {
        ArgumentNullException.ThrowIfNull(font);
        ArgumentNullException.ThrowIfNull(text);
        if (!fonts.Contains(font))
            throw new ArgumentException("The font belongs to another document.", nameof(font));

        double roundedSize = RoundGeometry(pointSize, nameof(pointSize), minimum: 0.000001);
        return font.Measure((decimal)roundedSize, text);
    }

    /// <summary>Appends an unrotated page with the given dimensions in points, from 3 to 14,400 inclusive.</summary>
    public PdfPageBuilder AddPage(double width, double height)
    {
        width = RoundGeometry(width, nameof(width), minimum: 3);
        height = RoundGeometry(height, nameof(height), minimum: 3);
        if (pages.Count == MaxPages)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A document can contain at most {MaxPages} pages.");

        var page = new PdfPageBuilder(this, width, height);
        pages.Add(page);
        return page;
    }

    /// <summary>Returns an independently owned PDF snapshot. Further drawing can continue on any page.</summary>
    public byte[] Finish()
    {
        if (pages.Count == 0) throw new InvalidOperationException("Add at least one page before finishing the document.");
        return PdfPageWriter.Write(pages);
    }

    internal void CountDrawingCall()
    {
        if (drawingCalls == MaxDrawingCalls)
            throw new PdfException(PdfErrorCode.LimitExceeded, $"A document can contain at most {MaxDrawingCalls} drawing calls.");
        drawingCalls++;
    }

    internal static double RoundGeometry(double value, string parameter, double minimum = -14400)
    {
        if (!double.IsFinite(value) || Math.Abs(value) > 14400)
            throw new ArgumentOutOfRangeException(parameter, value, "Geometry must be finite and at most 14,400 points in magnitude.");

        double rounded = Math.Round(value, 6, MidpointRounding.ToEven);
        if (rounded < minimum)
            throw new ArgumentOutOfRangeException(parameter, value, $"The rounded value must be at least {minimum} points.");
        return rounded == 0 ? 0 : rounded;
    }
}

/// <summary>A page in a new PDF. Coordinates are in points from its lower-left corner.</summary>
public sealed class PdfPageBuilder
{
    private readonly PdfDocumentBuilder document;
    private readonly List<PdfLineSegment> lines = [];

    internal PdfPageBuilder(PdfDocumentBuilder document, double width, double height)
    {
        this.document = document;
        Width = width;
        Height = height;
    }

    internal double Width { get; }
    internal double Height { get; }
    internal IReadOnlyList<PdfLineSegment> Lines => lines;

    /// <summary>Draws a solid black line with flat ends and a centered stroke, clipped to the page.</summary>
    public void DrawLine(double x1, double y1, double x2, double y2, double strokeWidth)
    {
        var line = new PdfLineSegment(
            PdfDocumentBuilder.RoundGeometry(x1, nameof(x1)),
            PdfDocumentBuilder.RoundGeometry(y1, nameof(y1)),
            PdfDocumentBuilder.RoundGeometry(x2, nameof(x2)),
            PdfDocumentBuilder.RoundGeometry(y2, nameof(y2)),
            PdfDocumentBuilder.RoundGeometry(strokeWidth, nameof(strokeWidth), minimum: 0.000001));
        document.CountDrawingCall();
        lines.Add(line);
    }
}

internal readonly record struct PdfLineSegment(double X1, double Y1, double X2, double Y2, double StrokeWidth);
