// Adapted from Raitung (Apache-2.0), src/Raitung.Pdf/Internal/PageTextReader.cs.
using System.Text;
using Blattkern;

namespace Raitung.Pdf.Internal;

/// <summary>
/// Reads the visible text of a PDF as lines per page and judges whether it can be trusted. A person sees letters, not
/// the order in which the content stream draws them, so the lines are built from the letters' positions.
/// </summary>
/// <remarks>
/// A letter is visible when it is drawn (its rendering mode is neither <see cref="PdfTextRenderingMode.Neither"/> nor
/// <see cref="PdfTextRenderingMode.NeitherClip"/>, as in the text layer of a scan), its text is not white space, it runs
/// horizontally, and its baseline starts inside the page's crop box. Text that is present but not readable by a
/// person, such as white text on white, is still read.
/// </remarks>
internal static class PageTextReader
{
    /// <summary>Below this number of visible letters in the document, the result is <see cref="TextReadability.NoText"/>.</summary>
    public const int MinimumVisibleLetters = 20;

    /// <summary>
    /// When more than this percentage of the visible letters is unreliable, the result is
    /// <see cref="TextReadability.UnreliableText"/>. Without a Unicode mapping the reader can return a glyph's code as its
    /// character, and low codes come out as control characters.
    /// </summary>
    public const int UnreliableLetterPercent = 10;

    /// <summary>
    /// Letters whose baselines differ by at most this fraction of the font size are on one line. Lines are at least
    /// a font size apart, so they do not merge; small offsets between fonts on one line stay together.
    /// </summary>
    public const double BaselineTolerance = 0.2;

    /// <summary>
    /// A gap between two letters of a line wider than this fraction of the font size is a word gap and becomes one
    /// space. It lies below the width of a space (0.243 of the font size in Lato Bold) and above kerning, which
    /// moves letters closer together.
    /// </summary>
    public const double WordGap = 0.15;

    /// <summary>Reads every page of an opened PDF.</summary>
    public static DocumentText Read(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var evidence = document.ReadPageEvidence();
        return Read(evidence.Count, number => evidence[number - 1]);
    }

    /// <summary>
    /// Reads pages 1 to <paramref name="pageCount"/>. A page whose content cannot be read is recorded as such, and the
    /// next page is read.
    /// </summary>
    internal static DocumentText Read(int pageCount, Func<int, PdfPageEvidence> getPage)
    {
        ArgumentNullException.ThrowIfNull(getPage);
        var pages = new PageText[pageCount];
        for (var number = 1; number <= pageCount; number++)
        {
            pages[number - 1] = ReadPage(number, getPage);
        }

        var readability = Classify(
            pages.Sum(x => x.VisibleLetters),
            pages.Sum(x => x.UnreliableLetters),
            pages.Any(x => !x.IsReadable));
        return new DocumentText([.. pages], readability);
    }

    /// <summary>
    /// Judges the text of a document. The order of the checks decides when several apply: a page that was not read
    /// at all comes first, and with too few letters a share of unreliable ones says little.
    /// </summary>
    internal static TextReadability Classify(int visibleLetters, int unreliableLetters, bool anyPageUnreadable)
    {
        if (anyPageUnreadable)
        {
            return TextReadability.PageNotReadable;
        }

        if (visibleLetters < MinimumVisibleLetters)
        {
            return TextReadability.NoText;
        }

        // In integers, so that exactly the threshold is not above it.
        return (long)unreliableLetters * 100 > (long)visibleLetters * UnreliableLetterPercent
            ? TextReadability.UnreliableText
            : TextReadability.Readable;
    }

    /// <summary>Whether a letter is visible on a page with the given crop box, in the coordinates of the letter.</summary>
    internal static bool IsVisible(string? value, PdfTextRenderingMode mode, PdfGlyphOrientation orientation, PdfPagePoint start, PdfPageBounds cropBox)
        => mode is not (PdfTextRenderingMode.Neither or PdfTextRenderingMode.NeitherClip)
            && !string.IsNullOrWhiteSpace(value)
            && orientation == PdfGlyphOrientation.Horizontal
            && start.X >= Math.Min(cropBox.Left, cropBox.Right)
            && start.X <= Math.Max(cropBox.Left, cropBox.Right)
            && start.Y >= Math.Min(cropBox.Bottom, cropBox.Top)
            && start.Y <= Math.Max(cropBox.Bottom, cropBox.Top);

    /// <summary>
    /// Whether a letter's text cannot be trusted: one of its characters is a control character (below U+0020), the
    /// replacement character U+FFFD or a private-use character (U+E000 to U+F8FF). One such character makes the whole
    /// letter unreliable.
    /// </summary>
    internal static bool IsUnreliable(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (var c in value)
        {
            if (c < '\u0020' || c == '\uFFFD' || c is >= '\uE000' and <= '\uF8FF')
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Builds the lines of a page from its visible letters: letters on one baseline form a line, from left to right,
    /// with one space at each word gap. The lines run from top to bottom and are normalised.
    /// </summary>
    internal static ValueList<string> BuildLines(IEnumerable<PlacedLetter> letters)
    {
        ArgumentNullException.ThrowIfNull(letters);

        // OrderBy is a stable sort; the sequence makes the order total, so the same letters give the same lines.
        var ordered = letters
            .OrderByDescending(x => x.BaselineY)
            .ThenBy(x => x.StartX)
            .ThenBy(x => x.Sequence)
            .ToList();

        var lines = new List<string>();
        var line = new List<PlacedLetter>();
        foreach (var letter in ordered)
        {
            if (line.Count > 0)
            {
                var first = line[0];
                if (first.BaselineY - letter.BaselineY > BaselineTolerance * Math.Max(first.Size, letter.Size))
                {
                    lines.Add(Join(line));
                    line.Clear();
                }
            }

            line.Add(letter);
        }

        if (line.Count > 0)
        {
            lines.Add(Join(line));
        }

        return [.. lines];
    }

    private static string Join(List<PlacedLetter> line)
    {
        var builder = new StringBuilder();
        PlacedLetter? previous = null;

        // The gap is measured from the right-most end so far, so that a narrow glyph drawn over a wider one, such as a
        // separate accent, does not open a gap inside a word.
        var end = double.NegativeInfinity;
        foreach (var letter in line.OrderBy(x => x.StartX).ThenBy(x => x.Sequence))
        {
            if (previous is { } before && letter.StartX - end > WordGap * Math.Max(before.Size, letter.Size))
            {
                builder.Append(' ');
            }

            builder.Append(letter.Value);
            previous = letter;
            end = Math.Max(end, letter.EndX);
        }

        return TextNormalization.Normalize(builder.ToString());
    }

    private static PageText ReadPage(int number, Func<int, PdfPageEvidence> getPage)
    {
        var page = getPage(number);
        if (page.Error is not null)
        {
            return new PageText(number, [], 0, 0, 0, IsReadable: false);
        }

        var visible = new List<PlacedLetter>();
        var unreliable = 0;
        foreach (var glyph in page.Glyphs)
        {
            if (IsVisible(glyph.Unicode, glyph.RenderingMode, glyph.Orientation, glyph.Start, page.CropBox))
            {
                visible.Add(new PlacedLetter(glyph.Unicode, glyph.Start.X, glyph.End.X, glyph.Start.Y, glyph.PointSize, glyph.Sequence));
                if (IsUnreliable(glyph.Unicode))
                {
                    unreliable++;
                }
            }
        }

        return new PageText(number, BuildLines(visible), visible.Count, unreliable, page.ImageCount, IsReadable: true);
    }
}
