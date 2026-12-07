namespace Blattkern;

internal static class PdfWriteProtection
{
    internal static void Check(PdfIndex index, PdfSyntax syntax)
    {
        syntax.Cancellation.ThrowIfCancellationRequested();
        if (index.IsLinearized || HasLinearizationDictionary(syntax))
            throw new PdfException(PdfErrorCode.UnsupportedFeature, "Linearized PDFs are read-only.");
        try
        {
            index.VisitRevisions(syntax, (root, resolve) => CheckCatalog(root, resolve, syntax.Cancellation));
        }
        catch (PdfException error) when (error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature)
        {
            throw Protected("Cannot establish signature status from the form or permissions in a revision.");
        }
    }

    private static bool HasLinearizationDictionary(PdfSyntax syntax)
    {
        syntax.Position = 0;
        string first = syntax.ReadToken();
        if (first[0] is < '0' or > '9') return false;
        var obj = syntax.ReadIndirect(syntax.Position - first.Length);
        return obj.Value is PdfDictionary dictionary &&
            dictionary.Entries.GetValueOrDefault("Linearized") is not (null or PdfNull);
    }

    private static void CheckCatalog(PdfRef root, Func<PdfRef, PdfIndirect> resolve, CancellationToken token)
    {
        if (Read(root, resolve) is not PdfDictionary catalog ||
            catalog.Entries.GetValueOrDefault("Type") is not PdfName { Value: "Catalog" })
            throw Protected("Cannot establish signature status of the catalog.");
        if (Read(catalog.Entries.GetValueOrDefault("Perms"), resolve) is { } perms)
        {
            if (perms is not PdfDictionary permissions ||
                permissions.Entries.Values.Any(value => value is not PdfNull))
                throw Protected("Catalog permissions indicate a protected document.");
        }
        if (Read(catalog.Entries.GetValueOrDefault("AcroForm"), resolve) is not { } acroForm) return;
        if (acroForm is not PdfDictionary form ||
            form.Entries.GetValueOrDefault("XFA") is not (null or PdfNull) ||
            Read(form.Entries.GetValueOrDefault("Fields"), resolve) is not PdfArray fields)
            throw Protected("Cannot establish signature status of the interactive form.");

        var visited = new HashSet<PdfRef>();
        foreach (var field in fields.Items) CheckField(field, null, null, null, 1);

        void CheckField(PdfValue field, PdfRef? parent, string? inheritedType, PdfValue? inheritedValue, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 64) throw new PdfException(PdfErrorCode.LimitExceeded, "Form field depth exceeds the limit.");
            if ((field is PdfRef reference && !visited.Add(reference)) || Read(field, resolve) is not PdfDictionary node)
                throw Protected("Ambiguous field hierarchy.");
            if (node.Entries.GetValueOrDefault("Parent") is { } declaredParent && declaredParent is not PdfNull &&
                (declaredParent is not PdfRef declaredRef || declaredRef != parent))
                throw Protected("Inconsistent form field parent.");
            var type = Read(node.Entries.GetValueOrDefault("FT"), resolve) switch
            {
                null => inheritedType,
                PdfName { Value: "Btn" or "Ch" or "Sig" or "Tx" } name => name.Value,
                _ => throw Protected("Invalid field type.")
            };
            PdfValue? value = Read(node.Entries.GetValueOrDefault("V"), resolve) ?? inheritedValue;
            if (value != null && (type == "Sig" || IsSignatureDictionary(value)))
                throw Protected("A form field contains a signature or document timestamp.");
            var children = Read(node.Entries.GetValueOrDefault("Kids"), resolve);
            if (children == null)
            {
                if (type == null && value != null) throw Protected("A populated field has no identifiable type.");
                return;
            }
            if (children is not PdfArray kids) throw Protected("Invalid form field children.");
            foreach (var child in kids.Items) CheckField(child, field as PdfRef, type, value, depth + 1);
        }
    }

    private static bool IsSignatureDictionary(PdfValue value) => value is PdfDictionary dictionary &&
        (dictionary.Entries.GetValueOrDefault("Type") is PdfName { Value: "Sig" or "DocTimeStamp" } ||
         dictionary.Entries.GetValueOrDefault("SubFilter") is PdfName { Value: "ETSI.RFC3161" } ||
         dictionary.Entries.ContainsKey("ByteRange"));

    private static PdfValue? Read(PdfValue? value, Func<PdfRef, PdfIndirect> resolve)
    {
        if (value is PdfRef reference)
        {
            var obj = resolve(reference);
            if (obj.StreamOffset != null || obj.Value is PdfRef)
                throw Protected("Unexpected object in a signature-related field.");
            value = obj.Value;
        }
        return value is PdfNull ? null : value;
    }

    private static PdfException Protected(string message) => new(PdfErrorCode.ProtectedDocument, message);
}
