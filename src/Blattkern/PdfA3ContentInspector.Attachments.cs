// Adapted from Raitung's Attachments.cs (Copyright 2026 Dariusz Parys, Apache-2.0).

namespace Blattkern;

internal sealed partial class PdfA3ContentInspector
{
    // Catalog /AF, the Names dictionary and EmbeddedFiles tree will be rewritten during conversion.
    internal HashSet<PdfRef> HandledFilespecOwners()
    {
        var handled = new HashSet<PdfRef> { _objects.Root };
        var catalog = _objects.Dictionary(_objects.Root);
        var names = catalog?.Entries.GetValueOrDefault("Names");
        if (names is PdfRef namesRef) handled.Add(namesRef);
        var tree = _objects.Dictionary(names)?.Entries.GetValueOrDefault("EmbeddedFiles");
        if (tree is not null) VisitTree(tree, handled, 0);
        return handled;
    }

    private void VisitTree(PdfValue token, HashSet<PdfRef> handled, int depth)
    {
        CheckDepth(depth);
        if (token is PdfRef reference && !handled.Add(reference)) return;
        var node = _objects.Dictionary(token);
        foreach (var kid in _objects.Get<PdfArray>(node, "Kids")?.Items ?? [])
            VisitTree(kid, handled, depth + 1);
    }

    private static bool ContainsDirectFilespec(PdfValue token, int depth)
    {
        CheckDepth(depth);
        return token switch
        {
            PdfDictionary dict => (depth > 0 && dict.Entries.ContainsKey("EF")) ||
                dict.Entries.Values.Any(value => ContainsDirectFilespec(value, depth + 1)),
            PdfArray array => array.Items.Any(value => ContainsDirectFilespec(value, depth + 1)),
            _ => false
        };
    }

    private static void CheckDepth(int depth)
    {
        if (depth > PdfSyntax.MaxDepth)
            throw new PdfException(PdfErrorCode.LimitExceeded, "PDF/A carrier inspection exceeds the nesting limit.");
    }
}
