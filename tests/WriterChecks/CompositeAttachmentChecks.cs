using Blattkern;
using static TestFontFile;

internal static partial class FontMeasurementChecks
{
    private static void CheckCompositeAttachments(byte[] lato)
    {
        int GlyphStart(int glyph) => Table(lato, "glyf") + (int)U32(lato, Table(lato, "loca") + 4 * glyph);
        var document = new PdfDocumentBuilder();
        void InvalidAttachment(byte[] bytes)
        {
            var error = Expect<ArgumentException>(() => document.RegisterFont(bytes));
            Check(error.ParamName == "fontBytes" && error.Message.Contains("glyf"), "Expected malformed glyph.");
        }

        // Glyph 54 has 132 contour points. Glyph 70 has word XY arguments for its first
        // component and byte arguments for its second. Attach using the last phantom points.
        const int simple = 54, lastBytePoint = 132 + 3;
        int first = GlyphStart(70) + 10, second = first + 8;
        byte[] byteAttachment = Edit(lato, bytes =>
        {
            Put16(bytes, first + 2, simple);
            Put16(bytes, second, 0); // unsigned byte indices
            Put16(bytes, second + 2, simple);
            bytes[second + 4] = bytes[second + 5] = lastBytePoint;
        });
        document.RegisterFont(byteAttachment);
        InvalidAttachment(Edit(byteAttachment, bytes => bytes[second + 4]++));
        InvalidAttachment(Edit(byteAttachment, bytes => bytes[second + 5]++));
        InvalidAttachment(Edit(byteAttachment, bytes =>
        {
            Put16(bytes, first, 0x21); // first record uses point attachment and has another component
            Put16(bytes, first + 4, 0);
            Put16(bytes, first + 6, 0);
        }));

        // Glyph 23 references glyph 56 twice. Glyph 56 also repeats a child, giving
        // it 264 contour points. Its four phantom points count only for alignment.
        int outer = GlyphStart(23), inner = GlyphStart(56);
        const int lastWordPoint = 2 * 132 + 3;
        byte[] wordAttachment = Edit(lato, bytes =>
        {
            Put16(bytes, inner + 12, simple);
            Put16(bytes, inner + 18, simple);
            Put16(bytes, outer + 12, 56);
            Put16(bytes, outer + 16, 1); // unsigned word indices
            Put16(bytes, outer + 18, 56);
            Put16(bytes, outer + 20, lastWordPoint);
            Put16(bytes, outer + 22, lastWordPoint);
        });
        document.RegisterFont(wordAttachment);
        var nested = TrueTypeFont.Parse(WithCmap(wordAttachment, (3, 1, Map4('A', 23))));
        byte[] subset = nested.PageProgram(['A']).Program.ToArray();
        Check(U16(subset, Table(subset, "maxp") + 4) == 4 && TrueTypeFont.Parse(subset).GlyphId('A') != 0,
            "Expected .notdef, the nested composite, and exactly one copy of each shared component.");
        InvalidAttachment(Edit(wordAttachment, bytes => Put16(bytes, outer + 20, lastWordPoint + 1)));
        InvalidAttachment(Edit(wordAttachment, bytes => Put16(bytes, outer + 22, lastWordPoint + 1)));
    }
}
