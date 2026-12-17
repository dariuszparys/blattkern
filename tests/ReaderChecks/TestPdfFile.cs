using System.Globalization;
using System.Text;

internal static class TestPdfFile
{
    internal static string Stream(string content) => FormattableString.Invariant(
        $"<< /Length {content.Length} >>\nstream\n{content}\nendstream");

    internal static byte[] Build(string[] objects, string trailerEntries = "", string version = "1.3",
        string objectPrefix = "", string headerEnd = "\n")
    {
        using var output = new MemoryStream();
        void Write(string text) => output.Write(Encoding.Latin1.GetBytes(text));
        Write($"%PDF-{version}{headerEnd}%\u00ff\u00ff\u00ff\u00ff\n");
        var offsets = new List<long>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(output.Position);
            Write(FormattableString.Invariant($"{objectPrefix}{i + 1} 0 obj\n{objects[i]}\nendobj\n"));
        }
        long xref = output.Position;
        Write(FormattableString.Invariant($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n"));
        foreach (long offset in offsets) Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Write(FormattableString.Invariant($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R {trailerEntries} >>\nstartxref\n{xref}\n%%EOF\n"));
        return output.ToArray();
    }

    // Appends a classic revision that redefines one object of a TestPdfFile carrier.
    internal static byte[] Revise(byte[] carrier, int number, string value, string trailerEntries = "")
    {
        string original = Encoding.Latin1.GetString(carrier);
        long prev = long.Parse(original[(original.LastIndexOf("startxref\n", StringComparison.Ordinal) + 10)..].Split('\n')[0],
            CultureInfo.InvariantCulture);
        string size = original[(original.LastIndexOf("/Size ", StringComparison.Ordinal) + 6)..].Split((char[]?)null, 2)[0];
        var text = new StringBuilder(original);
        long offset = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"{number} 0 obj\n{value}\nendobj\n");
        long xref = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"xref\n{number} 1\n{offset:D10} 00000 n \n");
        if (trailerEntries.Length > 0) trailerEntries += " ";
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {size} /Root 1 0 R /Prev {prev} {trailerEntries}>>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }
}
