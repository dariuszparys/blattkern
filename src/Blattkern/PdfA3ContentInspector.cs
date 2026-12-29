// Adapted from Raitung's ContentCheck.cs (Copyright 2026 Dariusz Parys, Apache-2.0).
namespace Blattkern;

/// <summary>
/// Checks the carrier's content for what PDF/A-3b forbids and an appended update cannot fix. Two passes:
/// <list type="bullet">
/// <item>the pages, with their content streams interpreted far enough to know which fonts, colour spaces, images,
/// forms, patterns and graphics states are used, and their annotations;</item>
/// <item>every object of the file, for features forbidden wherever they appear: LZW and external streams,
/// interpolated and PostScript XObjects, forbidden actions.</item>
/// </list>
/// It is a pre-flight check, not a validator: it does not inspect font programs, ICC profiles or image data.
/// </summary>
internal sealed partial class PdfA3ContentInspector
{

    private static readonly HashSet<string> s_standardBlendModes =
    [
        "Normal", "Compatible", "Multiply", "Screen", "Overlay", "Darken", "Lighten", "ColorDodge", "ColorBurn",
        "HardLight", "SoftLight", "Difference", "Exclusion", "Hue", "Saturation", "Color", "Luminosity",
    ];

    private static readonly HashSet<string> s_forbiddenActions =
    [
        "Launch", "Sound", "Movie", "ResetForm", "ImportData", "Hide", "SetOCGState", "Rendition", "Trans", "GoTo3DView",
        "JavaScript",
    ];

    private static readonly HashSet<string> s_allowedNamedActions = ["NextPage", "PrevPage", "FirstPage", "LastPage"];

    private static readonly HashSet<string> s_allowedAnnotations =
    [
        "Text", "Link", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline",
        "Squiggly", "StrikeOut", "Stamp", "Caret", "Ink", "Popup", "FileAttachment", "Widget", "PrinterMark", "TrapNet",
        "Watermark", "Redact",
    ];

    private readonly PdfInspectionObjects _objects;
    private readonly PdfActionChains _actions;
    private readonly List<PdfA3Finding> _problems = [];
    private readonly HashSet<string> _reported = [];
    private readonly HashSet<PdfRef> _activeStreams = [];
    // A first use in mode 3 must not hide a later use that paints or clips, even on another page.
    private readonly HashSet<(PdfRef Font, bool Invisible)> _checkedFonts = [];
    private readonly long _intentComponents;
    private string _location = "the document";

    private readonly Action<PdfRef, int, PdfPageObjectKind>? locate;
    private readonly Dictionary<PdfRef, HashSet<byte>>? fontsToEmbed;
    private readonly Dictionary<PdfRef, HashSet<byte>> _unembeddedCodes = [];
    private readonly record struct FontSelection(PdfValue? Font, PdfDictionary? Resources, PdfTextRenderingMode Mode);
    private FontSelection selectedFont;
    private Stack<FontSelection> savedFonts = [];
    private int pageNumber;
    private readonly PdfWidthCorrection? textUses;
    private PdfWidthCorrection.Visit? visit;
    private bool inGlyphProcedure;
    // The glyph procedures of a Type 3 font without /Resources resolve names on the page that shows the glyph.
    private bool usesPageResources;

    internal PdfA3ContentInspector(PdfInspectionObjects objects, Action<PdfRef, int, PdfPageObjectKind>? locate = null,
        Dictionary<PdfRef, HashSet<byte>>? fontsToEmbed = null, PdfWidthCorrection? textUses = null)
    {
        this.locate = locate;
        this.fontsToEmbed = fontsToEmbed;
        this.textUses = textUses;
        _objects = objects;
        _actions = new(objects, CheckActionDictionary);
        _intentComponents = OutputIntentComponents(objects);
    }

    internal IReadOnlyList<PdfA3Finding> InspectContent(HashSet<PdfRef> handledFilespecOwners, HashSet<PdfRef?> fieldsWithAdditionalActions)
    {
        CheckCatalog();
        foreach (var field in fieldsWithAdditionalActions)
            Report(PdfA3FindingKind.ForbiddenAction, field is null ? "A direct form field has additional actions (/AA)." :
                $"The form field {Describe(field)} has additional actions (/AA).");
        CheckPages();
        var placement = new List<PdfA3Finding>();
        CheckAllObjects(handledFilespecOwners, placement);
        placement.AddRange(_problems);
        return placement.AsReadOnly();
    }

    /// <summary>
    /// The number of colour components of the output intent the converted PDF will have: the carrier's PDF/A intent,
    /// else the profile of its other intents (the update reuses it), else 3 for the bundled sRGB profile.
    /// </summary>
    private static long OutputIntentComponents(PdfInspectionObjects objects)
    {
        var catalog = objects.Dictionary(objects.Root);
        var intents = objects.Get<PdfArray>(catalog, "OutputIntents");
        long? other = null;
        foreach (var entry in intents?.Items ?? [])
        {
            var intent = objects.Dictionary(entry);
            var profile = objects.Dictionary(intent?.Entries.GetValueOrDefault("DestOutputProfile"));
            if (profile is null || objects.Get<PdfInteger>(profile, "N") is not { } components)
            {
                continue;
            }

            if (objects.Name(intent, "S") == "GTS_PDFA1")
            {
                return components.Value;
            }

            other ??= components.Value;
        }

        return other ?? 3;
    }

    private void Report(PdfA3FindingKind kind, string message)
    {
        if (_reported.Add($"{kind}|{message}"))
        {
            _problems.Add(new PdfA3Finding(kind, message));
        }
    }

    private void CheckCatalog()
    {
        var catalog = _objects.Dictionary(_objects.Root);
        if (catalog is null)
        {
            return;
        }

        // For catalog /AA and form /XFA, veraPDF's 3b profile accepts a literal null.
        // A reference to a null object still counts as a present entry.
        if (catalog.Entries.GetValueOrDefault("AA") is not (null or PdfNull))
        {
            Report(PdfA3FindingKind.ForbiddenAction, "The document catalog has additional actions (/AA).");
        }

        if (catalog.Entries.TryGetValue("OpenAction", out var openAction))
        {
            _actions.Check(openAction, _objects.Root);
        }

        var form = _objects.Dictionary(catalog.Entries.GetValueOrDefault("AcroForm"));
        if (form is not null)
        {
            if (_objects.Resolve(form.Entries.GetValueOrDefault("NeedAppearances")) is PdfBoolean { Value: true })
            {
                Report(PdfA3FindingKind.ForbiddenFormSetting, "The interactive form sets NeedAppearances to true.");
            }

            if (form.Entries.GetValueOrDefault("XFA") is not (null or PdfNull))
            {
                Report(PdfA3FindingKind.ForbiddenFormSetting, "The interactive form contains XFA.");
            }
        }
    }

    internal List<int> PagesToRevise { get; } = [];

    internal void CheckPages()
    {
        foreach (var page in Pages(_objects, _objects.Dictionary(_objects.Root)))
        {
            pageNumber++;
            Locate(page.Token, PdfPageObjectKind.Page);
            if (page.InheritedResources is not null && page.Token is PdfRef reference)
                PagesToRevise.Add(reference.Number);
            CheckPage(page.Dictionary, page.Resources, pageNumber, page.Owner);
        }
    }

    internal readonly record struct Page(PdfValue Token, PdfRef Owner, PdfDictionary Dictionary,
        PdfDictionary? Resources, PdfValue? InheritedResources, TreeNode? Parent);
    internal sealed record TreeNode(PdfDictionary Dictionary, TreeNode? Parent);
    private readonly record struct PageResources(PdfValue Source, PdfDictionary Dictionary);

    // Keep the original token as well as the resolved dictionary. Inspection follows the
    // effective resources, while archival updates can reuse an indirect dictionary as-is.
    internal static IEnumerable<Page> Pages(PdfInspectionObjects objects, PdfDictionary? catalog, HashSet<PdfRef>? visited = null)
    {
        if (catalog?.Entries.GetValueOrDefault("Pages") is not { } root) yield break;

        visited ??= [];
        var resources = new Dictionary<PdfRef, PageResources?>();
        var pending = new Stack<(PdfValue Node, PdfRef Owner, PageResources? Resources, TreeNode? Parent, int Depth)>();
        pending.Push((root, objects.Root, null, null, 0));
        while (pending.TryPop(out var item))
        {
            var (token, container, inherited, parent, depth) = item;
            objects.Syntax.Cancellation.ThrowIfCancellationRequested();
            CheckDepth(depth);
            if (token is PdfRef reference && !visited.Add(reference)) continue;
            if (objects.Dictionary(token) is not { } node) continue;

            var owner = token as PdfRef ?? container;
            var local = ResolveResources(node.Entries.GetValueOrDefault("Resources"));
            var effective = local ?? inherited;
            var children = node.Entries.GetValueOrDefault("Kids");
            if (objects.Resolve(children) is PdfArray kids)
            {
                var current = new TreeNode(node, parent);
                for (var i = kids.Items.Count - 1; i >= 0; i--)
                    pending.Push((kids.Items[i], children as PdfRef ?? owner, effective, current, depth + 1));
                continue;
            }

            bool needsResources = local is null && node.Entries.GetValueOrDefault("Contents") is not (null or PdfNull);
            yield return new Page(token, owner, node, effective?.Dictionary, needsResources ? inherited?.Source : null, parent);
        }

        PageResources? ResolveResources(PdfValue? entry)
        {
            if (entry is null or PdfNull) return null;
            if (entry is PdfDictionary direct) return new(entry, direct);
            if (entry is not PdfRef reference) throw InvalidResources();
            // Siblings often share a large resource dictionary. Charge it once per walk.
            if (!resources.TryGetValue(reference, out var result))
            {
                result = objects.Indirect(reference) switch
                {
                    { Value: PdfNull } => null,
                    { Value: PdfDictionary dictionary, StreamOffset: null } => new(reference, dictionary),
                    _ => throw InvalidResources()
                };
                resources.Add(reference, result);
            }
            return result;
        }

        static PdfException InvalidResources() => new(PdfErrorCode.MalformedPdf, "Invalid page resource dictionary.");
    }

    private void Locate(PdfValue? token, PdfPageObjectKind kind)
    {
        if (token is PdfRef reference) locate?.Invoke(reference, pageNumber, kind);
    }

    private void CheckPage(PdfDictionary page, PdfDictionary? resources, int number, PdfRef owner)
    {
        _location = $"Page {number}";
        selectedFont = default;
        savedFonts.Clear();
        if (page.Entries.ContainsKey("AA"))
        {
            Report(PdfA3FindingKind.ForbiddenAction, $"{_location} has additional actions (/AA).");
        }

        CheckGroup(page, resources);

        var contents = page.Entries.GetValueOrDefault("Contents");
        if (_objects.Stream(contents) is { } single)
        {
            ScanStream(single, resources, 0);
        }
        else if (_objects.Resolve(contents) is PdfArray parts)
        {
            var ranges = textUses is null ? null : new List<PdfWidthCorrection.Part>();
            ScanContent(_objects.DecodeContents(parts, SkipStream, ranges), resources, 0, ranges);
        }

        // An annotation appearance starts with its own graphics state.
        selectedFont = default;
        savedFonts.Clear();
        var annotations = page.Entries.GetValueOrDefault("Annots");
        foreach (var annotation in (_objects.Resolve(annotations) as PdfArray)?.Items ?? [])
        {
            if (_objects.Dictionary(annotation) is { } dictionary)
            {
                Locate(annotation, PdfPageObjectKind.Annotation);
                CheckAnnotation(dictionary, resources, annotation as PdfRef ?? annotations as PdfRef ?? owner);
            }
        }
    }

    private void CheckAnnotation(PdfDictionary annotation, PdfDictionary? resources, PdfRef owner)
    {
        var subtype = _objects.Name(annotation, "Subtype") ?? "(none)";
        if (!s_allowedAnnotations.Contains(subtype))
        {
            Report(PdfA3FindingKind.ForbiddenAnnotation, $"{_location} has a {subtype} annotation, which PDF/A forbids.");
            if (annotation.Entries.ContainsKey("AP")) LeaveUninterpreted();
            return;
        }

        // Repair uses this page pass only for locations and font usage. It checks actions in its own pass.
        if (locate is null && annotation.Entries.TryGetValue("A", out var action))
        {
            _actions.Check(action, owner);
        }

        if (subtype != "Popup")
        {
            var flags = _objects.Get<PdfInteger>(annotation, "F")?.Value;
            const int invisible = 1, hidden = 2, print = 4, noView = 32, toggleNoView = 256;
            if (flags is not { } value || (value & print) == 0 || (value & (invisible | hidden | noView | toggleNoView)) != 0)
            {
                Report(
                    PdfA3FindingKind.ForbiddenAnnotation,
                    $"{_location} has a {subtype} annotation whose flags (/F {(flags?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "missing")}) do not set Print or hide it; PDF/A requires printable, visible annotations.");
            }
        }

        if (subtype == "Widget" && (annotation.Entries.ContainsKey("A") || annotation.Entries.ContainsKey("AA")))
        {
            Report(PdfA3FindingKind.ForbiddenAction, $"{_location} has a form field widget with an action.");
        }

        var appearance = _objects.Dictionary(annotation.Entries.GetValueOrDefault("AP"));
        if (appearance is null)
        {
            if (subtype is not ("Popup" or "Link") && HasArea(annotation))
            {
                Report(PdfA3FindingKind.ForbiddenAnnotation, $"{_location} has a {subtype} annotation without an appearance stream.");
            }

            return;
        }

        if (appearance.Entries.Keys.Any(x => x != "N"))
        {
            Report(PdfA3FindingKind.ForbiddenAnnotation, $"{_location} has a {subtype} annotation whose appearance has other entries than N.");
            LeaveUninterpreted();
        }

        var normal = appearance.Entries.GetValueOrDefault("N");
        if (_objects.Stream(normal) is not null)
        {
            ScanForm(normal!, resources, 0);
        }
        else if (_objects.Dictionary(normal) is { } states)
        {
            foreach (var state in states.Entries.Values)
                ScanForm(state, resources, 0);
        }
    }

    private bool HasArea(PdfDictionary annotation)
    {
        if (_objects.Get<PdfArray>(annotation, "Rect") is not { Items.Count: 4 } rect)
        {
            return false;
        }

        double Value(int i) => _objects.Resolve(rect.Items[i]) switch
        {
            PdfInteger n => n.Value, PdfReal r => r.Value, _ => 0
        };
        return Math.Abs(Value(2) - Value(0)) > 0 && Math.Abs(Value(3) - Value(1)) > 0;
    }

    private void CheckGroup(PdfDictionary owner, PdfDictionary? resources)
    {
        var group = _objects.Dictionary(owner.Entries.GetValueOrDefault("Group"));
        if (group is not null && group.Entries.TryGetValue("CS", out var space))
        {
            UseColourSpace(space, resources, 0);
        }
    }

    private void ScanForm(PdfValue token, PdfDictionary? parentResources, int depth, bool inheritTextState = true)
    {
        CheckDepth(depth);
        if (token is not PdfRef reference) return;
        if (!_activeStreams.Add(reference))
        {
            // A form that draws itself is entered again with whatever font it selected last.
            LeaveUninterpreted();
            return;
        }
        var selected = selectedFont;
        var saved = savedFonts;
        bool borrowed = usesPageResources;
        if (!inheritTextState) selectedFont = default;
        savedFonts = [];
        try
        {
            if (_objects.Stream(token) is not { } form) return;
            var dictionary = (PdfDictionary)form.Value;
            var ownResources = _objects.Dictionary(dictionary.Entries.GetValueOrDefault("Resources"));
            var resources = ownResources ?? parentResources;
            if (ownResources is not null) usesPageResources = false;
            CheckGroup(dictionary, resources);
            ScanStream(form, resources, depth + 1);
        }
        finally
        {
            // A shared form can draw with a different inherited font on each invocation.
            selectedFont = selected;
            savedFonts = saved;
            usesPageResources = borrowed;
            _activeStreams.Remove(reference);
        }
    }

    // Global stream checks report these even when their page contents cannot be decoded.
    private bool IsForbiddenStream(PdfIndirect stream)
    {
        var dict = (PdfDictionary)stream.Value;
        if (dict.Entries.ContainsKey("F") || dict.Entries.ContainsKey("FFilter") || dict.Entries.ContainsKey("FDecodeParms"))
            return true;
        return _objects.Resolve(dict.Entries.GetValueOrDefault("Filter")) switch
        {
            PdfName { Value: "LZWDecode" or "LZW" } => true,
            PdfArray filters => filters.Items.Any(item => _objects.Resolve(item) is PdfName { Value: "LZWDecode" or "LZW" }),
            _ => false
        };
    }

    // Width correction replaces every use of a font. Content this walk leaves out, or a name it cannot
    // resolve, could still draw with it.
    private void LeaveUninterpreted()
    {
        if (textUses is not null) textUses.RefusesAll = true;
    }

    private bool SkipStream(PdfIndirect stream)
    {
        if (!IsForbiddenStream(stream)) return false;
        LeaveUninterpreted();
        return true;
    }

    private void ScanStream(PdfIndirect stream, PdfDictionary? resources, int depth)
    {
        if (SkipStream(stream)) return;
        var content = _objects.Decode(stream);
        ScanContent(content, resources, depth, textUses is null ? null :
            [new(stream.Reference, 0, content.Length, PdfWidthCorrection.IsContent(stream))]);
    }

    private void ScanContent(ReadOnlyMemory<byte> content, PdfDictionary? resources, int depth,
        IReadOnlyList<PdfWidthCorrection.Part>? parts)
    {
        // A form drawn in the middle of this stream has its own visit.
        var outer = visit;
        visit = parts is null ? null : textUses?.Begin(content, parts);
        PdfContentScanner.Scan(content, (operation, operands, start, end) =>
            Operate(operation, operands, resources, depth, start, end), _objects.Syntax);
        if (visit is not null) textUses!.End(visit, pageNumber);
        visit = outer;
    }

    private void RecordText(string operation, IReadOnlyList<PdfValue> operands, int start, int end)
    {
        if (visit is null) return;
        // Some readers look a missing name up in enclosing resources or keep the previous font.
        if (selectedFont.Font is null && PdfWidthCorrection.ShowsGlyph(operands)) LeaveUninterpreted();
        if (selectedFont.Font is not PdfRef font) return;
        // A glyph procedure is interpreted once, for the first page that uses its font.
        if (inGlyphProcedure) textUses!.Refuse(font);
        else textUses!.Add(visit, start, end, font, operation, operands, _unembeddedCodes.ContainsKey(font));
    }

    private void Operate(string operation, IReadOnlyList<PdfValue> operands, PdfDictionary? resources, int depth,
        int start, int end)
    {
        var name = operands.Count > 0 ? operands[^1] as PdfName : null;
        // This walk enters a glyph procedure once, with the resources of the first page that uses its font.
        // On another page the same name can select another font or draw other content.
        if (usesPageResources && operation is "Tf" or "gs" or "Do" or "scn" or "SCN" && operands.Any(operand => operand is PdfName))
            LeaveUninterpreted();
        switch (operation)
        {
            case "q":
                if (savedFonts.Count >= PdfSyntax.MaxDepth) throw new PdfException(PdfErrorCode.LimitExceeded, "Graphics state nesting exceeds the limit.");
                savedFonts.Push(selectedFont);
                break;
            case "Q":
                // Readers disagree on what an unmatched Q restores.
                if (savedFonts.Count == 0) LeaveUninterpreted();
                selectedFont = savedFonts.TryPop(out var previous) ? previous : default;
                break;
            case "Tr":
                if (operands is not [PdfInteger { Value: >= 0 and <= 7 } mode])
                    throw new PdfException(PdfErrorCode.MalformedPdf, "Invalid text rendering mode.");
                selectedFont = selectedFont with { Mode = (PdfTextRenderingMode)mode.Value };
                break;
            case "Tj" or "'" or "\"":
                if (operands.LastOrDefault() is PdfString text) ShowText(text, depth);
                RecordText(operation, operands, start, end);
                break;
            case "TJ":
                if (operands.LastOrDefault() is PdfArray runs)
                    foreach (var run in runs.Items.OfType<PdfString>()) ShowText(run, depth);
                RecordText(operation, operands, start, end);
                break;
            case "k" or "K":
                UseDevice("DeviceCMYK", resources);
                break;
            case "rg" or "RG":
                UseDevice("DeviceRGB", resources);
                break;
            case "cs" or "CS" when name is not null:
                UseColourSpace(name, resources, 0);
                break;
            case "scn" or "SCN":
                if (HasEarlierName(operands)) LeaveUninterpreted();
                if (name is not null) UsePattern(Resource(resources, "Pattern", name.Value), resources, depth);
                break;
            case "sh" when name is not null:
                UseShading(Resource(resources, "Shading", name.Value), resources);
                break;
            case "Do":
                if (operands is not [PdfName]) LeaveUninterpreted();
                if (name is not null) UseXObject(Resource(resources, "XObject", name.Value), resources, depth);
                break;
            case "Tf":
                if (operands is not [PdfName, PdfInteger or PdfReal]) LeaveUninterpreted();
                if (operands.Count > 0 && operands[0] is PdfName font)
                    selectedFont = new(Resource(resources, "Font", font.Value), resources, selectedFont.Mode);
                break;
            case "gs":
                if (operands is not [PdfName]) LeaveUninterpreted();
                if (name is not null) UseGraphicsState(Resource(resources, "ExtGState", name.Value), resources, depth);
                break;
            case "ID":
                UseInlineImage(operands, resources);
                break;
        }
    }

    // This walk takes a pattern name from the last operand. Other readers can take an earlier one.
    private static bool HasEarlierName(IReadOnlyList<PdfValue> operands)
    {
        for (int i = 0; i < operands.Count - 1; i++)
            if (operands[i] is PdfName) return true;
        return false;
    }

    private PdfValue? Resource(PdfDictionary? resources, string category, string name)
        => _objects.Dictionary(resources?.Entries.GetValueOrDefault(category))?.Entries.GetValueOrDefault(name);

    private void UseDevice(string device, PdfDictionary? resources)
    {
        var covered = device switch
        {
            "DeviceRGB" => _intentComponents == 3 || HasDefault(resources, "DefaultRGB"),
            "DeviceCMYK" => _intentComponents == 4 || HasDefault(resources, "DefaultCMYK"),
            _ => true,
        };

        if (!covered)
        {
            var intent = _intentComponents switch
            {
                3 => "RGB",
                4 => "CMYK",
                1 => "grey",
                _ => $"{_intentComponents}-component",
            };
            Report(
                PdfA3FindingKind.DeviceColourNotCovered,
                $"{_location} uses {device}, which the {intent} output intent does not cover.");
        }
    }

    private bool HasDefault(PdfDictionary? resources, string key)
        => _objects.Dictionary(resources?.Entries.GetValueOrDefault("ColorSpace"))?.Entries.ContainsKey(key) == true;

    private void UseColourSpace(PdfValue? token, PdfDictionary? resources, int depth)
    {
        CheckDepth(depth);

        switch (_objects.Resolve(token))
        {
            case PdfName name:
                switch (name.Value)
                {
                    case "DeviceRGB" or "RGB":
                        UseDevice("DeviceRGB", resources);
                        break;
                    case "DeviceCMYK" or "CMYK":
                        UseDevice("DeviceCMYK", resources);
                        break;
                    case "DeviceGray" or "G" or "Pattern":
                        break;
                    default:
                        if (Resource(resources, "ColorSpace", name.Value) is { } named)
                        {
                            UseColourSpace(named, resources, depth + 1);
                        }

                        break;
                }

                break;
            case PdfArray { Items.Count: > 0 } array:
                var family = (_objects.Resolve(array.Items[0]) as PdfName)?.Value;
                switch (family)
                {
                    case "Indexed" or "I" when array.Items.Count > 1:
                        UseColourSpace(array.Items[1], resources, depth + 1);
                        break;
                    case "Separation" or "DeviceN" when array.Items.Count > 2:
                        UseColourSpace(array.Items[2], resources, depth + 1);
                        break;
                    case "Pattern" when array.Items.Count > 1:
                        UseColourSpace(array.Items[1], resources, depth + 1);
                        break;
                }

                break;
        }
    }

    private void UsePattern(PdfValue? token, PdfDictionary? resources, int depth)
    {
        var dictionary = _objects.Dictionary(token);
        if (dictionary is null)
        {
            LeaveUninterpreted();
            return;
        }

        if (_objects.Get<PdfInteger>(dictionary, "PatternType")?.Value == 1)
        {
            // Tiling pattern cells start with the default text state, even after invisible OCR text.
            ScanForm(token!, resources, depth, inheritTextState: false);
        }
        else
        {
            UseShading(dictionary.Entries.GetValueOrDefault("Shading"), resources);
        }
    }

    private void UseShading(PdfValue? token, PdfDictionary? resources)
    {
        var shading = _objects.Dictionary(token);
        if (shading is not null)
        {
            UseColourSpace(shading.Entries.GetValueOrDefault("ColorSpace"), resources, 0);
        }
    }

    private void UseXObject(PdfValue? token, PdfDictionary? resources, int depth)
    {
        if (_objects.Stream(token) is not { } xobject)
        {
            LeaveUninterpreted();
            return;
        }

        var dictionary = (PdfDictionary)xobject.Value;
        switch (_objects.Name(dictionary, "Subtype"))
        {
            case "Image":
                Locate(token, PdfPageObjectKind.Image);
                if (_objects.Resolve(dictionary.Entries.GetValueOrDefault("ImageMask")) is not PdfBoolean { Value: true })
                {
                    UseColourSpace(dictionary.Entries.GetValueOrDefault("ColorSpace"), resources, 0);
                }

                break;
            case "Form":
                ScanForm(token!, resources, depth);
                break;
            default:
                LeaveUninterpreted();
                break;
        }
    }

    private void ShowText(PdfString text, int depth)
    {
        if (text.Bytes.Length == 0 || selectedFont.Font is not { } font) return;
        UseFont(font, selectedFont.Resources, depth);
        if (fontsToEmbed is null || font is not PdfRef reference || !_unembeddedCodes.TryGetValue(reference, out var codes)) return;
        for (int i = 0; i < text.Bytes.Length; i++)
        {
            if ((i & 4095) == 0) _objects.Syntax.Cancellation.ThrowIfCancellationRequested();
            codes.Add(text.Bytes[i]);
        }
    }

    private void UseFont(PdfValue token, PdfDictionary? resources, int depth)
    {
        bool invisible = selectedFont.Mode == PdfTextRenderingMode.Neither;
        if (token is PdfRef reference && !_checkedFonts.Add((reference, invisible)))
        {
            return;
        }

        var font = _objects.Dictionary(token);
        if (font is null)
        {
            LeaveUninterpreted();
            return;
        }

        var subtype = _objects.Name(font, "Subtype");
        if (subtype == "Type3")
        {
            var ownResources = _objects.Dictionary(font.Entries.GetValueOrDefault("Resources"));
            var fontResources = ownResources ?? resources;
            var (nested, borrowed) = (inGlyphProcedure, usesPageResources);
            inGlyphProcedure = true;
            usesPageResources = ownResources is null;
            foreach (var glyph in _objects.Dictionary(font.Entries.GetValueOrDefault("CharProcs"))?.Entries.Values ?? [])
            {
                ScanForm(glyph, fontResources, depth + 1);
            }

            (inGlyphProcedure, usesPageResources) = (nested, borrowed);
            return;
        }

        var described = font;
        if (subtype == "Type0" && _objects.Get<PdfArray>(font, "DescendantFonts") is { Items.Count: > 0 } descendants)
        {
            described = _objects.Dictionary(descendants.Items[0]) ?? font;
        }

        var descriptor = _objects.Dictionary(described.Entries.GetValueOrDefault("FontDescriptor"));
        var embedded = descriptor is not null &&
            (_objects.Stream(descriptor.Entries.GetValueOrDefault("FontFile")) is not null ||
             _objects.Stream(descriptor.Entries.GetValueOrDefault("FontFile2")) is not null ||
             _objects.Stream(descriptor.Entries.GetValueOrDefault("FontFile3")) is not null);
        if (embedded) return;

        // Repair replaces the program for the entire font. Keep all codes, but only
        // submit the font for repair on its first use outside mode 3 (PDF/A-3 §6.2.11.4.1).
        if (fontsToEmbed is not null && token is PdfRef missing)
        {
            if (!_unembeddedCodes.TryGetValue(missing, out var codes))
                _unembeddedCodes.Add(missing, codes = []);
            if (!invisible)
            {
                fontsToEmbed.Add(missing, codes);
                Locate(missing, PdfPageObjectKind.Font);
            }
        }
        if (!invisible)
        {
            var baseFont = _objects.Name(font, "BaseFont") ?? "(unnamed)";
            Report(PdfA3FindingKind.FontNotEmbedded, $"{_location} uses the font {baseFont}, which is not embedded.");
        }
    }

    private void UseGraphicsState(PdfValue? token, PdfDictionary? resources, int depth)
    {
        var state = _objects.Dictionary(token);
        if (state is null)
        {
            LeaveUninterpreted();
            return;
        }

        var blend = _objects.Resolve(state.Entries.GetValueOrDefault("BM"));
        var modes = blend switch
        {
            PdfName mode => [mode.Value],
            PdfArray array => array.Items.Select(x => (_objects.Resolve(x) as PdfName)?.Value ?? "(invalid)").ToList(),
            _ => new List<string>(),
        };
        foreach (var mode in modes.Where(x => !s_standardBlendModes.Contains(x)))
        {
            Report(PdfA3FindingKind.ForbiddenGraphicsState, $"{_location} uses the blend mode {mode}, which is not a standard one.");
        }

        if (state.Entries.ContainsKey("TR"))
        {
            Report(PdfA3FindingKind.ForbiddenGraphicsState, $"{_location} uses a transfer function (/TR).");
        }

        if (state.Entries.TryGetValue("TR2", out var transfer) && (_objects.Resolve(transfer) as PdfName)?.Value != "Default")
        {
            Report(PdfA3FindingKind.ForbiddenGraphicsState, $"{_location} uses a transfer function (/TR2).");
        }

        if (_objects.Get<PdfArray>(state, "Font") is { Items.Count: 2 } setting)
            selectedFont = new(setting.Items[0], resources, selectedFont.Mode);

        if (_objects.Dictionary(state.Entries.GetValueOrDefault("SMask")) is { } mask && mask.Entries.TryGetValue("G", out var group))
        {
            ScanForm(group, resources, depth);
        }
    }

    private void UseInlineImage(IReadOnlyList<PdfValue> operands, PdfDictionary? resources)
    {
        var entries = new Dictionary<string, PdfValue>();
        for (var i = 0; i + 1 < operands.Count; i += 2)
        {
            if (operands[i] is PdfName key)
            {
                entries[key.Value] = operands[i + 1];
            }
        }

        var isMask = (entries.GetValueOrDefault("IM") ?? entries.GetValueOrDefault("ImageMask")) is PdfBoolean { Value: true };
        var space = entries.GetValueOrDefault("CS") ?? entries.GetValueOrDefault("ColorSpace");
        if (!isMask && space is not null)
        {
            UseColourSpace(space, resources, 0);
        }

        var filters = (entries.GetValueOrDefault("F") ?? entries.GetValueOrDefault("Filter")) switch
        {
            PdfName filter => [filter.Value],
            PdfArray array => array.Items.OfType<PdfName>().Select(x => x.Value).ToList(),
            _ => new List<string>(),
        };
        if (filters.Any(x => x is "LZW" or "LZWDecode"))
        {
            Report(PdfA3FindingKind.ForbiddenFilter, $"{_location} has an inline image compressed with LZW.");
        }

        if ((entries.GetValueOrDefault("I") ?? entries.GetValueOrDefault("Interpolate")) is PdfBoolean { Value: true })
        {
            Report(PdfA3FindingKind.ForbiddenXObject, $"{_location} has an inline image with interpolation switched on.");
        }
    }

    /// <summary>Checks every object of the file, also those no page refers to: validators check them too.</summary>
    private void CheckAllObjects(HashSet<PdfRef> handled, List<PdfA3Finding> placement)
    {
        _location = "the document";
        foreach (var reference in _objects.LiveReferences())
        {
            _objects.Syntax.Cancellation.ThrowIfCancellationRequested();
            var obj = _objects.InspectObject(reference);
            if (obj.StreamOffset.HasValue)
                CheckStream((PdfDictionary)obj.Value, reference);
            else if (!handled.Contains(reference) && ContainsDirectFilespec(obj.Value, 0))
                placement.Add(new PdfA3Finding(PdfA3FindingKind.UnsupportedAttachment,
                    $"The object {Describe(reference)} holds an embedded file's specification as a direct dictionary."));
            Visit(obj.Value, reference, 0);
        }
    }

    private void Visit(PdfValue token, PdfRef owner, int depth)
    {
        CheckDepth(depth);
        switch (token)
        {
            case PdfDictionary dictionary:
                CheckDictionary(dictionary, owner);
                foreach (var value in dictionary.Entries.Values)
                {
                    if (value is PdfDictionary or PdfArray)
                    {
                        Visit(value, owner, depth + 1);
                    }
                }

                break;
            case PdfArray array:
                foreach (var value in array.Items)
                {
                    if (value is PdfDictionary or PdfArray)
                    {
                        Visit(value, owner, depth + 1);
                    }
                }

                break;
        }
    }

    private void CheckStream(PdfDictionary dictionary, PdfRef owner)
    {
        var filters = _objects.Resolve(dictionary.Entries.GetValueOrDefault("Filter")) switch
        {
            PdfName filter => [filter.Value],
            PdfArray array => array.Items.Select(x => (_objects.Resolve(x) as PdfName)?.Value).OfType<string>().ToList(),
            _ => new List<string>(),
        };
        if (filters.Any(x => x is "LZWDecode" or "LZW"))
        {
            Report(PdfA3FindingKind.ForbiddenFilter, $"The stream {Describe(owner)} is compressed with LZW.");
        }

        if (dictionary.Entries.ContainsKey("F") || dictionary.Entries.ContainsKey("FFilter") || dictionary.Entries.ContainsKey("FDecodeParms"))
        {
            Report(PdfA3FindingKind.ForbiddenFilter, $"The stream {Describe(owner)} refers to an external file.");
        }

        var subtype = _objects.Name(dictionary, "Subtype");
        if (subtype == "Image")
        {
            if (_objects.Resolve(dictionary.Entries.GetValueOrDefault("Interpolate")) is PdfBoolean { Value: true })
            {
                Report(PdfA3FindingKind.ForbiddenXObject, $"The image {Describe(owner)} has interpolation switched on.");
            }

            if (dictionary.Entries.ContainsKey("Alternates") || dictionary.Entries.ContainsKey("OPI"))
            {
                Report(PdfA3FindingKind.ForbiddenXObject, $"The image {Describe(owner)} has alternate images or OPI information.");
            }
        }
        else if (subtype == "PS")
        {
            Report(PdfA3FindingKind.ForbiddenXObject, $"The XObject {Describe(owner)} is a PostScript XObject.");
        }
        else if (subtype == "Form")
        {
            if (_objects.Name(dictionary, "Subtype2") == "PS" || dictionary.Entries.ContainsKey("PS"))
            {
                Report(PdfA3FindingKind.ForbiddenXObject, $"The form {Describe(owner)} carries PostScript.");
            }

            if (dictionary.Entries.ContainsKey("Ref") || dictionary.Entries.ContainsKey("OPI"))
            {
                Report(PdfA3FindingKind.ForbiddenXObject, $"The form {Describe(owner)} is a reference XObject or has OPI information.");
            }
        }
    }

    private void CheckDictionary(PdfDictionary dictionary, PdfRef owner)
    {
        // /P is not an action discriminator: action dictionaries may contain arbitrary keys.
        // A structure element is identified by its declared dictionary type instead.
        if (_objects.Name(dictionary, "Type") == "StructElem")
        {
            return;
        }

        CheckActionDictionary(dictionary, owner);
    }

    private void CheckActionDictionary(PdfDictionary dictionary, PdfRef owner)
    {
        var action = _objects.Name(dictionary, "S");
        if (action is not null)
        {
            if (s_forbiddenActions.Contains(action))
            {
                Report(PdfA3FindingKind.ForbiddenAction, $"The object {Describe(owner)} is a {action} action.");
            }
            else if (action == "Named" && _objects.Name(dictionary, "N") is { } named && !s_allowedNamedActions.Contains(named))
            {
                Report(PdfA3FindingKind.ForbiddenAction, $"The object {Describe(owner)} is the named action {named}.");
            }
        }
    }

    private static string Describe(PdfRef reference) => $"{reference.Number} {reference.Generation} R";
}
