namespace Blattkern;

internal static class PdfWriteProtection
{
    internal static void Check(PdfIndex index, PdfSyntax syntax, HashSet<PdfRef?>? fieldsWithAdditionalActions = null)
    {
        if (FindSignature(index, syntax, fieldsWithAdditionalActions) is { } reason) throw Protected(reason);
    }

    /// <summary>
    /// Returns why the writer refuses the document as signed, or null when no revision has a signature.
    /// Certification, document timestamps, signed fields and an unclear status all count as signed.
    /// </summary>
    internal static string? FindSignature(PdfIndex index, PdfSyntax syntax, HashSet<PdfRef?>? fieldsWithAdditionalActions = null)
    {
        syntax.Cancellation.ThrowIfCancellationRequested();
        try
        {
            index.VisitRevisions(syntax, (root, resolve) =>
            {
                // Revisions are visited oldest first. Only the current field tree can be inspected or repaired.
                fieldsWithAdditionalActions?.Clear();
                CheckCatalog(root, resolve, syntax.Cancellation, fieldsWithAdditionalActions);
            });
            return null;
        }
        catch (PdfException error) when (error.Code == PdfErrorCode.ProtectedDocument)
        {
            fieldsWithAdditionalActions?.Clear();
            return error.Message;
        }
        catch (PdfException error) when (error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature)
        {
            fieldsWithAdditionalActions?.Clear();
            return "Cannot establish signature status from the form or permissions in a revision.";
        }
    }

    private static void CheckCatalog(PdfRef root, Func<PdfRef, PdfIndirect> resolve, CancellationToken token,
        HashSet<PdfRef?>? fieldsWithAdditionalActions)
    {
        if (Read(root, resolve) is not PdfDictionary catalog ||
            Read(catalog.Entries.GetValueOrDefault("Type"), resolve) is not PdfName { Value: "Catalog" })
            throw Protected("Cannot establish signature status of the catalog.");
        if (Read(catalog.Entries.GetValueOrDefault("Perms"), resolve) is { } perms)
        {
            if (perms is not PdfDictionary permissions ||
                permissions.Entries.Values.Any(value => value is not PdfNull))
                throw Protected("Catalog permissions indicate a protected document.");
        }
        var fieldsVisited = new HashSet<PdfRef>();
        int remainingFields = PdfSyntax.MaxValueCount;
        bool hasSignatureField = false;
        if (Read(catalog.Entries.GetValueOrDefault("AcroForm"), resolve) is { } acroForm)
        {
            if (acroForm is not PdfDictionary form ||
                form.Entries.GetValueOrDefault("XFA") is not (null or PdfNull) ||
                Read(form.Entries.GetValueOrDefault("Fields"), resolve) is not PdfArray fields)
                throw Protected("Cannot establish signature status of the interactive form.");
            // ISO 32000-1, Table 219. SignaturesExist can describe an empty field.
            // AppendOnly and unknown flags both preclude an update.
            var flags = Read(form.Entries.GetValueOrDefault("SigFlags"), resolve);
            if (flags is not (null or PdfInteger { Value: 0 or 1 }))
                throw Protected("Interactive form signature flags indicate a protected document.");
            foreach (var field in fields.Items) CheckField(field, null, null, null, 1);
            if (flags is PdfInteger { Value: 1 } && !hasSignatureField)
                throw Protected("The interactive form declares a signature field but none was found.");
        }
        CheckPages(catalog, fieldsVisited, resolve, token);

        void CheckField(PdfValue field, PdfRef? parent, string? inheritedType, PdfValue? inheritedValue, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > PdfSyntax.MaxDepth)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Form field depth exceeds the limit.");
            if (--remainingFields < 0)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Form field count exceeds the limit.");
            if ((field is PdfRef reference && !fieldsVisited.Add(reference)) || Read(field, resolve) is not PdfDictionary node)
                throw Protected("Ambiguous field hierarchy.");
            if (node.Entries.ContainsKey("AA")) fieldsWithAdditionalActions?.Add(field as PdfRef);
            if (node.Entries.GetValueOrDefault("Parent") is { } declaredParent && declaredParent is not PdfNull &&
                (declaredParent is not PdfRef declaredRef || declaredRef != parent))
                throw Protected("Inconsistent form field parent.");
            var type = Read(node.Entries.GetValueOrDefault("FT"), resolve) switch
            {
                null => inheritedType,
                PdfName { Value: "Btn" or "Ch" or "Sig" or "Tx" } name => name.Value,
                _ => throw Protected("Invalid field type.")
            };
            if (type == "Sig") hasSignatureField = true;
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

    private static void CheckPages(PdfDictionary catalog, HashSet<PdfRef> fields,
        Func<PdfRef, PdfIndirect> resolve, CancellationToken token)
    {
        var visited = new HashSet<PdfRef>();
        CheckNode(catalog.Entries.GetValueOrDefault("Pages"), 0);

        void CheckNode(PdfValue? value, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > PdfSyntax.MaxDepth || visited.Count >= PdfSyntax.MaxValueCount)
                throw new PdfException(PdfErrorCode.LimitExceeded, "Page tree exceeds the operation limit.");
            if (value is not PdfRef reference || !visited.Add(reference) ||
                Read(value, resolve) is not PdfDictionary node)
                throw Protected("Cannot establish signature status from the page tree.");

            switch (Read(node.Entries.GetValueOrDefault("Type"), resolve))
            {
                case PdfName { Value: "Pages" }:
                    if (Read(node.Entries.GetValueOrDefault("Kids"), resolve) is not PdfArray kids)
                        throw Protected("Cannot establish signature status from the page tree.");
                    foreach (var kid in kids.Items) CheckNode(kid, depth + 1);
                    break;
                // The repair planner follows /Kids. A leaf with children is ambiguous.
                case PdfName { Value: "Page" } when depth > 0 && Read(node.Entries.GetValueOrDefault("Kids"), resolve) == null:
                    CheckAnnotations(node);
                    break;
                default:
                    throw Protected("Cannot establish signature status from the page tree.");
            }
        }

        void CheckAnnotations(PdfDictionary page)
        {
            var value = Read(page.Entries.GetValueOrDefault("Annots"), resolve);
            if (value == null) return;
            if (value is not PdfArray annotations)
                throw Protected("Cannot establish signature status from page annotations.");
            foreach (var annotationValue in annotations.Items)
            {
                token.ThrowIfCancellationRequested();
                if (Read(annotationValue, resolve) is not PdfDictionary annotation)
                    throw Protected("Cannot establish signature status from page annotations.");
                if (Read(annotation.Entries.GetValueOrDefault("Subtype"), resolve) is PdfName { Value: "Widget" })
                {
                    if (annotationValue is not PdfRef reference || !fields.Contains(reference))
                        throw Protected("A page widget is outside the interactive form field hierarchy.");
                    continue;
                }

                var type = Read(annotation.Entries.GetValueOrDefault("FT"), resolve);
                var fieldValue = Read(annotation.Entries.GetValueOrDefault("V"), resolve);
                if (fieldValue != null &&
                    (type is PdfName { Value: "Sig" } || IsSignatureDictionary(fieldValue)))
                    throw Protected("A page annotation contains a signature or document timestamp.");
            }
        }
    }

    internal static bool IsSignatureDictionary(PdfValue value) => value is PdfDictionary dictionary &&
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
