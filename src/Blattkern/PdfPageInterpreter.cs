namespace Blattkern;

internal sealed class PdfPageInterpreter(PdfIndex index, PdfSyntax syntax, bool allowInvalidToUnicodeText)
{
    private readonly PdfInspectionObjects objects = new(index, syntax);
    private readonly List<PdfPageEvidence> pages = [];
    private readonly Dictionary<PdfRef, PdfGlyphFont> fonts = [];
    private readonly Dictionary<PdfRef, PdfDictionary> pageResources = [];
    private readonly HashSet<PdfRef> pagesVisited = [];
    private readonly HashSet<PdfRef> activeForms = [];
    private int glyphCount, unicodeLength;
    private int remainingFontMappings = 1_000_000;

    internal IReadOnlyList<PdfPageEvidence> Read(PdfRef catalog)
    {
        var root = objects.Dictionary(catalog)?.Entries.GetValueOrDefault("Pages") ?? throw Bad("Missing page tree.");
        Walk(root, null, 0);
        return pages.AsReadOnly();
    }

    // A stream's Value is its header dictionary, which cannot serve as page resources.
    private readonly record struct PageProperty(PdfValue? Value, bool IsStream = false);

    private sealed record PageNode(PdfDictionary Dictionary, PageNode? Parent)
    {
        internal Dictionary<string, PageProperty> Defaults { get; } = new(4);
    }

    private void Walk(PdfValue node, PageNode? parent, int depth)
    {
        syntax.Cancellation.ThrowIfCancellationRequested();
        if (depth > PdfSyntax.MaxDepth || pagesVisited.Count >= 65_536) throw Limit("Page tree exceeds the operation limit.");
        if (node is not PdfRef reference || !pagesVisited.Add(reference)) throw Bad("Invalid or repeated page reference.");
        var dict = objects.Dictionary(node) ?? throw Bad("Invalid page tree dictionary.");
        var type = objects.Name(dict, "Type");
        if (type == "Pages")
        {
            var current = new PageNode(dict, parent);
            var kids = objects.Get<PdfArray>(dict, "Kids") ?? throw Bad("Missing page tree children.");
            foreach (var kid in kids.Items) Walk(kid, current, depth + 1);
            return;
        }
        if (type != "Page") throw Bad("Invalid page tree node.");
        int number = pages.Count + 1;
        try { pages.Add(ReadPage(number, dict, parent)); }
        catch (PdfException error) when (error.Code is PdfErrorCode.MalformedPdf or PdfErrorCode.UnsupportedFeature)
        {
            pages.Add(new(number, default, 0, Array.Empty<PdfPageGlyph>(), 0, error.Code, error.Message));
        }
    }

    private PageProperty Inherited(PdfDictionary dictionary, PageNode? parent, string key)
    {
        var value = dictionary.Entries.GetValueOrDefault(key);
        if (value is PdfRef reference)
        {
            // Archival updates can put the same resource reference on every page,
            // bypassing the ancestor defaults below. Parse that dictionary once per walk.
            if (key == "Resources" && pageResources.TryGetValue(reference, out var cached)) return new(cached);
            var target = objects.Indirect(reference);
            if (key == "Resources" && target is { Value: PdfDictionary resources, StreamOffset: null })
                pageResources.Add(reference, resources);
            if (target.Value is not PdfNull) return new(target.Value, target.StreamOffset != null);
        }
        else if (value is not (null or PdfNull)) return new(value);

        // Resolve defaults only when used. Cache even an absent result on the shared
        // ancestor so siblings do not reparse the same chain of indirect nulls.
        if (parent == null) return default;
        if (!parent.Defaults.TryGetValue(key, out var inherited))
        {
            inherited = Inherited(parent.Dictionary, parent.Parent, key);
            parent.Defaults.Add(key, inherited);
        }
        return inherited;
    }

    private PdfPageEvidence ReadPage(int number, PdfDictionary page, PageNode? parent)
    {
        var media = Box(Inherited(page, parent, "MediaBox").Value);
        var crop = Inherited(page, parent, "CropBox").Value is { } rectangle ? Box(rectangle) : media;
        double left = Math.Max(media.Left, crop.Left), right = Math.Min(media.Right, crop.Right);
        double bottom = Math.Max(media.Bottom, crop.Bottom), top = Math.Min(media.Top, crop.Top);
        if (right < left || top < bottom) throw Bad("Invalid displayed crop box.");
        long degrees = Inherited(page, parent, "Rotate").Value switch
        {
            null => 0,
            PdfInteger angle => angle.Value,
            _ => throw Bad("Invalid page rotation.")
        };
        int rotation = (int)(((degrees % 360) + 360) % 360);
        var transform = rotation switch
        {
            0 => new PdfTextMatrix(1, 0, 0, 1, -left, -bottom),
            90 => new PdfTextMatrix(0, -1, 1, 0, -bottom, right),
            180 => new PdfTextMatrix(-1, 0, 0, -1, right, top),
            270 => new PdfTextMatrix(0, 1, -1, 0, top, -left),
            _ => throw Bad("Page rotation is not a multiple of 90 degrees.")
        };
        bool sideways = rotation is 90 or 270;
        var bounds = new PdfPageBounds(0, 0, sideways ? top - bottom : right - left, sideways ? right - left : top - bottom);
        var output = new PageOutput();
        var resources = Inherited(page, parent, "Resources");
        if (resources.IsStream || resources.Value is not (null or PdfDictionary)) throw Bad("Invalid page resources.");
        var interpreter = new Content(this, output, (PdfDictionary?)resources.Value, new Graphics(transform));
        if (page.Entries.TryGetValue("Contents", out var contents))
        {
            if (objects.Stream(contents) is { } single) interpreter.Process(single);
            else if (objects.Resolve(contents) is PdfArray list)
                interpreter.Process(objects.DecodeContents(list));
            else if (objects.Resolve(contents) is not PdfNull) throw Bad("Invalid page contents.");
        }
        return new(number, bounds, rotation, output.Glyphs.AsReadOnly(), output.ImageCount, null);
    }

    private static PdfPageBounds Box(PdfValue? box)
    {
        if (box is not PdfArray { Items.Count: 4 } a) throw Bad("Missing or invalid page rectangle.");
        double x1 = Number(a.Items[0]), y1 = Number(a.Items[1]), x2 = Number(a.Items[2]), y2 = Number(a.Items[3]);
        return new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }

    private PdfGlyphFont Font(PdfValue? entry)
    {
        if (entry is PdfRef key && fonts.TryGetValue(key, out var cached)) return cached;
        var font = new PdfGlyphFont(objects, syntax, objects.Dictionary(entry) ?? throw Bad("Missing font resource."),
            ref remainingFontMappings, allowInvalidToUnicodeText);
        if (entry is PdfRef r) fonts.Add(r, font);
        return font;
    }

    private sealed class PageOutput
    {
        internal readonly List<PdfPageGlyph> Glyphs = [];
        internal int ImageCount;
    }

    private record struct Graphics(PdfTextMatrix Transform)
    {
        public PdfGlyphFont? Font;
        public double Size, Leading, WordSpacing, CharSpacing, Rise;
        public double Scale = 1;
        public PdfTextRenderingMode Mode;
    }

    private sealed class Content(PdfPageInterpreter reader, PageOutput output, PdfDictionary? resources, Graphics graphics)
    {
        private PdfTextMatrix text = PdfTextMatrix.Identity, line = PdfTextMatrix.Identity;
        private readonly Stack<Graphics> stack = new();
        private PdfInspectionObjects Objects => reader.objects;
        public void Process(PdfIndirect stream) => Process(Objects.Decode(stream));
        public void Process(ReadOnlyMemory<byte> bytes) => PdfContentScanner.Scan(bytes, Apply, reader.Syntax);

        private PdfValue? Resource(string category, string name) => Objects.Get<PdfDictionary>(resources, category)?.Entries.GetValueOrDefault(name);

        private void Apply(string op, IReadOnlyList<PdfValue> a)
        {
            double N(int i) => Number(Operand(a, i));
            string Name(int i) => Operand(a, i) is PdfName n ? n.Value : throw Bad("Expected a named resource.");
            switch (op)
            {
                case "q":
                    if (stack.Count >= PdfSyntax.MaxDepth) throw Limit("Graphics state nesting exceeds the limit.");
                    stack.Push(graphics); break;
                case "Q": if (stack.TryPop(out var g)) graphics = g; break;
                case "cm": graphics.Transform = Matrix(a).Then(graphics.Transform); break;
                case "BT": text = line = PdfTextMatrix.Identity; break;
                case "Tf": graphics.Font = reader.Font(Resource("Font", Name(0))); graphics.Size = N(1); break;
                case "Tc": graphics.CharSpacing = N(0); break;
                case "Tw": graphics.WordSpacing = N(0); break;
                case "Tz": graphics.Scale = N(0) / 100; break;
                case "TL": graphics.Leading = N(0); break;
                case "Ts": graphics.Rise = N(0); break;
                case "Tr":
                    if (Operand(a, 0) is not PdfInteger { Value: >= 0 and <= 7 } mode) throw Bad("Invalid text rendering mode.");
                    graphics.Mode = (PdfTextRenderingMode)mode.Value; break;
                case "Tm": text = line = Matrix(a); break;
                case "TD": graphics.Leading = -N(1); goto case "Td";
                case "Td": text = line = line.Translate(N(0), N(1)); break;
                case "T*": text = line = line.Translate(0, -graphics.Leading); break;
                case "Tj": Show(Operand(a, 0)); break;
                case "TJ":
                    if (Operand(a, 0) is not PdfArray arr) throw Bad("Invalid TJ operand.");
                    foreach (var value in arr.Items)
                    {
                        if (value is PdfString) Show(value);
                        else text = text.Translate(-Number(value) * graphics.Size * graphics.Scale / 1000, 0);
                    }
                    break;
                case "'": text = line = line.Translate(0, -graphics.Leading); Show(Operand(a, 0)); break;
                case "\"":
                    graphics.WordSpacing = N(0); graphics.CharSpacing = N(1);
                    text = line = line.Translate(0, -graphics.Leading); Show(Operand(a, 2)); break;
                case "gs":
                    if (Objects.Get<PdfArray>(Objects.Dictionary(Resource("ExtGState", Name(0))), "Font") is { Items.Count: 2 } font)
                    {
                        graphics.Font = reader.Font(font.Items[0]); graphics.Size = Number(font.Items[1]);
                    }
                    break;
                case "Do": DrawXObject(Name(0)); break;
                case "BI": output.ImageCount++; break;
            }
        }

        private void DrawXObject(string name)
        {
            if (Resource("XObject", name) is not PdfRef r || Objects.Stream(r) is not { Value: PdfDictionary dict } obj)
                throw Bad("Missing XObject resource.");
            switch (Objects.Name(dict, "Subtype"))
            {
                case "Image": output.ImageCount++; return;
                case "Form":
                    if (reader.activeForms.Count >= PdfSyntax.MaxDepth) throw Limit("Form XObject nesting exceeds the limit.");
                    if (!reader.activeForms.Add(r)) throw Bad("Cyclic form XObject.");
                    try
                    {
                        var state = graphics;
                        if (Objects.Get<PdfArray>(dict, "Matrix") is { } matrix) state.Transform = Matrix(matrix.Items).Then(state.Transform);
                        new Content(reader, output, Objects.Get<PdfDictionary>(dict, "Resources") ?? resources, state).Process(obj);
                    }
                    finally { reader.activeForms.Remove(r); }
                    break;
            }
        }

        private void Show(PdfValue operand)
        {
            var font = graphics.Font ?? throw Bad("Text used before selecting a font.");
            if (operand is not PdfString s) throw Bad("Expected a text string.");
            var bytes = s.Bytes.AsSpan();
            // Measure the font's vertical unit in the current text space. The reported point size,
            // like the reference reader's, is rounded to hundredths of a displayed point.
            var fontTransform = graphics.Transform.Then(text);
            double size = Math.Round(Math.Abs(graphics.Size) * Math.Sqrt(
                fontTransform.C * fontTransform.C + fontTransform.D * fontTransform.D), 2);
            while (!bytes.IsEmpty)
            {
                if ((reader.glyphCount & 255) == 0) reader.Syntax.Cancellation.ThrowIfCancellationRequested();
                var glyph = font.Read(ref bytes);
                if (++reader.glyphCount > 1_000_000 || glyph.Text.Length > 8_000_000 - reader.unicodeLength)
                    throw Limit("Page glyph evidence exceeds the document limit.");
                reader.unicodeLength += glyph.Text.Length;
                var m = text.Then(graphics.Transform);
                var start = m.Point(0, graphics.Rise);
                double width = glyph.Width * graphics.Size / 1000 * graphics.Scale;
                var end = m.Point(width, graphics.Rise);
                double dx = end.X - start.X, dy = end.Y - start.Y;
                if (dx == 0 && dy == 0) { dx = m.A; dy = m.B; }
                const double epsilon = 0.0001;
                var orientation = Math.Abs(dy) < epsilon ? (dx >= 0 ? PdfGlyphOrientation.Horizontal : PdfGlyphOrientation.Rotate180) :
                    Math.Abs(dx) < epsilon ? (dy < 0 ? PdfGlyphOrientation.Rotate90 : PdfGlyphOrientation.Rotate270) : PdfGlyphOrientation.Other;
                if (!double.IsFinite(start.X + start.Y + end.X + end.Y + size)) throw Bad("Non-finite glyph coordinates.");
                output.Glyphs.Add(new(glyph.Text, start, end, size, graphics.Mode, orientation, output.Glyphs.Count)
                    { HasUnicodeMapping = glyph.HasUnicodeMapping });
                double spacing = graphics.CharSpacing + (glyph.WordSpace ? graphics.WordSpacing : 0);
                text = text.Translate(width + spacing * graphics.Scale, 0);
            }
        }
    }

    private PdfSyntax Syntax => syntax;
    private static PdfValue Operand(IReadOnlyList<PdfValue> a, int i) => i < a.Count ? a[i] : throw Bad("Missing content operand.");
    private static PdfTextMatrix Matrix(IReadOnlyList<PdfValue> a) => a.Count == 6 ?
        new(Number(a[0]), Number(a[1]), Number(a[2]), Number(a[3]), Number(a[4]), Number(a[5])) : throw Bad("Invalid matrix.");
    internal static double Number(PdfValue value) => value switch
    {
        PdfInteger i => i.Value,
        PdfReal r when double.IsFinite(r.Value) => r.Value,
        _ => throw Bad("Expected a finite number.")
    };
    internal static PdfException Bad(string message) => new(PdfErrorCode.MalformedPdf, message);
    internal static PdfException Limit(string message) => new(PdfErrorCode.LimitExceeded, message);
}
