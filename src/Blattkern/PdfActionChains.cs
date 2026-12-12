namespace Blattkern;

// One traversal per operation. An indirect action can be a root, a shared tail, or part of a cycle.
internal sealed class PdfActionChains(PdfInspectionObjects reader, Action<PdfDictionary, PdfRef>? inspect = null)
{
    private readonly Dictionary<PdfRef, Node> nodes = [];

    private sealed class Node(PdfRef? reference, bool isArray)
    {
        internal readonly PdfRef? Reference = reference;
        internal readonly bool IsArray = isArray;
        internal int Height;
        internal bool Removable;
        internal List<Node>? Next;
        internal List<Node>? Parents;
    }

    internal void Check(PdfValue token, PdfRef owner) => Visit(token, owner, false, 0);

    internal bool TrackRemoval(PdfValue token, HashSet<PdfRef> candidates)
    {
        var root = Visit(token, reader.Root, false, 0);
        if (root is not { Removable: true }) return false;
        if (root.Reference is { } known && candidates.Contains(known)) return true;

        // Even allowed siblings belong to a removed chain. RetireUnused checks for surviving uses.
        var pending = new Stack<Node>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            reader.Syntax.Cancellation.ThrowIfCancellationRequested();
            if (node.Reference is { } reference && !candidates.Add(reference)) continue;
            if (node.Next is not null)
                foreach (var child in node.Next) pending.Push(child);
        }
        return true;
    }

    private Node? Visit(PdfValue token, PdfRef owner, bool allowArray, int depth)
    {
        reader.Syntax.Cancellation.ThrowIfCancellationRequested();
        CheckDepth(depth);
        var reference = token as PdfRef;
        if (reference is not null)
        {
            if (nodes.TryGetValue(reference, out var cached))
            {
                if (cached.IsArray && !allowArray) return null;
                CheckDepth(depth + cached.Height);
                return cached;
            }
            owner = reference;
            token = reader.Indirect(reference).Value;
        }

        // An /OpenAction destination array is not a list of actions. Only /Next accepts one.
        if (token is not PdfDictionary && (!allowArray || token is not PdfArray)) return null;
        var node = new Node(reference, token is PdfArray);
        if (reference is not null) nodes.Add(reference, node);
        // A back edge stops here. Only completed subtrees contribute their height on a cache hit.
        int height = 0;
        if (token is PdfDictionary dictionary)
        {
            if (inspect is not null) inspect(dictionary, owner);
            else if (reader.Name(dictionary, "S") is "JavaScript" or "Launch") MarkRemovable(node);
            if (dictionary.Entries.TryGetValue("Next", out var next))
                Link(Visit(next, owner, true, depth + 1));
        }
        else if (token is PdfArray array)
        {
            foreach (var item in array.Items) Link(Visit(item, owner, false, depth + 1));
        }
        node.Height = height;
        return node;

        void Link(Node? child)
        {
            height = Math.Max(height, 1 + (child?.Height ?? 0));
            if (inspect is not null || child is null) return;
            (node.Next ??= []).Add(child);
            if (child.Removable) MarkRemovable(node);
            else if (!node.Removable) (child.Parents ??= []).Add(node);
        }
    }

    // A back edge may have been visited before the forbidden branch of a /Next array.
    private void MarkRemovable(Node start)
    {
        if (start.Removable) return;
        if (start.Parents is null)
        {
            start.Removable = true;
            return;
        }
        var pending = new Stack<Node>();
        pending.Push(start);
        while (pending.TryPop(out var node))
        {
            reader.Syntax.Cancellation.ThrowIfCancellationRequested();
            if (node.Removable) continue;
            node.Removable = true;
            if (node.Parents is not null)
                foreach (var parent in node.Parents) pending.Push(parent);
            node.Parents = null;
        }
    }

    private static void CheckDepth(int depth)
    {
        if (depth > PdfSyntax.MaxDepth)
            throw new PdfException(PdfErrorCode.LimitExceeded, "Action chain exceeds the nesting limit.");
    }
}
