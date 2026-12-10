namespace Blattkern;

// Tracks simple-font character codes while the carrier inspector visits pages, forms and appearances.
internal sealed class PdfRepairFontUsage
{
    internal readonly Dictionary<PdfRef, HashSet<byte>> Missing = [];
    internal PdfRef? Selected;
    internal Stack<PdfRef?> Saved = [];

    internal void Observe(string op, IReadOnlyList<PdfValue> operands, CancellationToken token)
    {
        switch (op)
        {
            case "q":
                if (Saved.Count >= PdfSyntax.MaxDepth) throw new PdfException(PdfErrorCode.LimitExceeded, "Graphics state nesting exceeds the limit.");
                Saved.Push(Selected);
                break;
            case "Q":
                Selected = Saved.TryPop(out var previous) ? previous : null;
                break;
            case "Tj" or "'" or "\"":
                if (operands.LastOrDefault() is PdfString text) Record(text);
                break;
            case "TJ":
                if (operands.LastOrDefault() is PdfArray runs)
                    foreach (var run in runs.Items.OfType<PdfString>()) Record(run);
                break;
        }

        void Record(PdfString text)
        {
            if (Selected is null || !Missing.TryGetValue(Selected, out var codes)) return;
            for (int i = 0; i < text.Bytes.Length; i++)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                codes.Add(text.Bytes[i]);
            }
        }
    }
}
