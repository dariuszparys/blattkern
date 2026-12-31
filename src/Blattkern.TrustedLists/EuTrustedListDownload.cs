namespace Blattkern.TrustedLists;

/// <summary>A list that could not be downloaded.</summary>
/// <param name="Territory">The country, or <c>EU</c>.</param>
/// <param name="Location">The address.</param>
/// <param name="Message">What went wrong.</param>
public sealed record EuTrustedListFailure(string Territory, string Location, string Message);

/// <summary>Downloads the current lists. Save <see cref="Files"/> to work offline.</summary>
public sealed class EuTrustedListDownload
{
    /// <summary>The address of the list of trusted lists, as published in the Official Journal.</summary>
    public const string ListOfListsLocation = "https://ec.europa.eu/tools/lotl/eu-lotl.xml";

    private const string SavedPrefix = "saved/";
    private const int MaximumPivots = 32;
    private const int ParallelDownloads = 6;

    private EuTrustedListDownload(IEnumerable<EuTrustedListFile> files, IEnumerable<EuTrustedListFailure> failures)
    {
        Files = [.. files];
        Failures = [.. failures];
    }

    /// <summary>The files that can be used, named after their country, such as <c>DE.xml</c>. The list of trusted lists is <c>EU.xml</c>, and
    /// earlier issues that prove its signer have their number in the name, such as <c>EU-400.xml</c>.</summary>
    public IReadOnlyList<EuTrustedListFile> Files { get; }

    /// <summary>The lists that could not be downloaded or cannot be used. If you saved an earlier file for one of them, keep it.</summary>
    public IReadOnlyList<EuTrustedListFailure> Failures { get; }

    /// <summary>Downloads the list of trusted lists, verifies it and downloads the country lists that it names.</summary>
    /// <param name="client">The client to use. Its timeout applies to each file.</param>
    /// <param name="territories">The countries to download, such as <c>DE</c> and <c>AT</c>, or null for all. All lists together have about 40 MB.</param>
    /// <param name="options">How to verify the list of trusted lists.</param>
    /// <param name="location">Another address for the list of trusted lists.</param>
    /// <param name="saved">The files of an earlier download. A list that is older than the one among them is not returned, so that nobody on the
    /// way can bring back a service that a newer list withdrew.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <remarks>Some countries offer their list only over http, which is safe because every signature is verified here and again by
    /// <see cref="EuTrustedLists.Open"/>.</remarks>
    public static async Task<EuTrustedListDownload> RunAsync(HttpClient client, IReadOnlyCollection<string>? territories = null,
        EuTrustedListOptions? options = null, string location = ListOfListsLocation, IEnumerable<EuTrustedListFile>? saved = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrEmpty(location);
        options ??= new EuTrustedListOptions();
        var known = (saved ?? []).Select(file => file with { Name = SavedPrefix + file.Name }).ToList();
        var files = new List<EuTrustedListFile>();
        var failures = new List<EuTrustedListFailure>();
        var addresses = new Dictionary<string, string>(StringComparer.Ordinal) { ["EU.xml"] = location };
        var (main, problem) = await FetchAsync(client, "EU.xml", location, cancellationToken).ConfigureAwait(false);
        if (main is null) failures.Add(new EuTrustedListFailure("EU", location, problem!));
        else files.Add(main);

        // The new files should be complete without the saved ones, so this does not look at those.
        var lists = EuTrustedLists.Open(files, options, cancellationToken);
        if (main is not null && (lists.Lists[0].FileName != main.Name || lists.Lists[0].Status == EuTrustedListStatus.UnknownSigner) && EuTrustedLists.TryRead(main, out var document, out _))
        {
            // The Commission announces new certificates in earlier issues. The addresses are not verified yet, so stay on its own server.
            foreach (string pivot in ReadPivots(document!, location).Take(MaximumPivots))
            {
                var (file, why) = await FetchAsync(client, "EU-pivot.xml", pivot, cancellationToken).ConfigureAwait(false);
                if (file is null)
                {
                    failures.Add(new EuTrustedListFailure("EU", pivot, why!));
                    continue;
                }
                // The place among the others changes with every new issue, but the number does not. So a new file never replaces another issue.
                string name = "EU-" + (EuTrustedLists.TryRead(file, out var issue, out _) ? issue!.SequenceNumber : null);
                while (!addresses.TryAdd(name + ".xml", pivot)) name += "-again";
                // The main file stays the last one, because the Commission can also name a copy of it.
                files.Insert(files.Count - 1, file with { Name = name + ".xml" });
            }
        }

        // The saved files can hold what the new ones lack. If two issues have the same number, the later one here counts.
        lists = EuTrustedLists.Open([.. known, .. files], options, cancellationToken);
        if (main is not null && lists.Lists.Count == 1 && EuTrustedLists.Open(known, options, cancellationToken) is { Lists.Count: > 1 } before)
        {
            // The new list cannot be used, for example because of a new version. Until the saved one expires, it still names the countries.
            failures.Add(new EuTrustedListFailure("EU", location, lists.Lists[0].Message ?? "The list cannot be used."));
            files.Clear();
            main = null;
            lists = before;
        }

        var chosen = territories?.Select(EuTrustedLists.ToTerritory).ToHashSet();
        var wanted = lists.Lists.Skip(1).Where(list => chosen is null || chosen.Contains(list.Territory)).ToList();
        foreach (var list in wanted) addresses[list.Territory + ".xml"] = list.Location!;
        using var gate = new SemaphoreSlim(ParallelDownloads);
        var results = await Task.WhenAll(wanted.Select(async list =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { return await FetchAsync(client, list.Territory + ".xml", list.Location!, cancellationToken).ConfigureAwait(false); }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        for (int i = 0; i < results.Length; i++)
            if (results[i].File is { } file)
            {
                // The genuine list of another country must not replace the right one.
                if (EuTrustedLists.TryRead(file, out var answer, out _) && (answer!.IsListOfLists || answer.Territory != wanted[i].Territory))
                    failures.Add(new EuTrustedListFailure(wanted[i].Territory, wanted[i].Location!, "The server sent another list."));
                else files.Add(file);
            }
            else failures.Add(new EuTrustedListFailure(wanted[i].Territory, wanted[i].Location!, results[i].Problem!));

        // A server can answer with a web page or an old list, and http can be changed on the way. Such a file must not replace a saved one.
        var result = EuTrustedLists.Open([.. known, .. files], options, cancellationToken);
        if (main is not null && result.Lists[0].FileName != main.Name && files.Remove(main))
            failures.Add(new EuTrustedListFailure("EU", location, result.UnusedFiles.GetValueOrDefault(main.Name) ?? "There is a newer issue of this list."));
        foreach (var file in files.ToList())
        {
            var info = result.Lists.FirstOrDefault(list => list.FileName == file.Name);
            bool isRejected = info is null ? result.UnusedFiles.ContainsKey(file.Name) : !EuTrustedLists.CanUse(info, options.AcceptExpiredLists);
            if (!isRejected) continue;
            files.Remove(file);
            failures.Add(new EuTrustedListFailure(file.Name.StartsWith("EU", StringComparison.Ordinal) ? "EU" : file.Name[..2], addresses[file.Name],
                result.UnusedFiles.GetValueOrDefault(file.Name) ?? info?.Message ?? "The list cannot be used."));
        }
        // The main file can depend on a saved issue that announces its signer. Return that one too, because the caller may overwrite or drop it.
        var issues = files.Where(file => file.Name.StartsWith("EU", StringComparison.Ordinal)).ToList();
        if (main is not null && files.Contains(main) && EuTrustedLists.Open(issues, options, cancellationToken).Lists[0] is var alone &&
            (alone.FileName != main.Name || alone.Status == EuTrustedListStatus.UnknownSigner))
            foreach (var file in known.Where(file => !result.UnusedFiles.ContainsKey(file.Name)))
                if (EuTrustedLists.TryRead(file, out var issue, out _) && issue!.IsListOfLists && issue.SequenceNumber < result.Lists[0].SequenceNumber && !files.Any(other => other.Name == $"EU-{issue.SequenceNumber}.xml"))
                    files.Insert(0, file with { Name = $"EU-{issue.SequenceNumber}.xml" });
        foreach (string territory in chosen ?? [])
            if (!lists.Lists.Any(list => list.Territory == territory))
                failures.Add(new EuTrustedListFailure(territory, "", lists.Lists.Count > 1 ? "The list of trusted lists does not name this country."
                    : "Without the list of trusted lists, the address is unknown."));
        return new EuTrustedListDownload(files, failures);
    }

    private static List<string> ReadPivots(TrustedListDocument document, string location)
    {
        var main = new Uri(location);
        return [.. document.SchemeInformation.TakeWhile(address => address.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .Where(address => Uri.TryCreate(address, UriKind.Absolute, out var pivot) && pivot.Scheme == main.Scheme && pivot.Authority == main.Authority)];
    }

    private static async Task<(EuTrustedListFile? File, string? Problem)> FetchAsync(HttpClient client, string name, string location, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(location, UriKind.Absolute, out var address) || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp))
            return (null, "The address is not a web address.");
        try
        {
            using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return (null, $"The server answered with status {(int)response.StatusCode}.");
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                // The timeout of the client ends with the headers.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(client.Timeout);
                using var content = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false)) > 0)
                {
                    if (content.Length + read > TrustedListDocument.MaximumLength) return (null, "The file is too large.");
                    content.Write(buffer, 0, read);
                }
                return (new EuTrustedListFile(name, content.ToArray()), null);
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException ||
            // This is how damaged Brotli data fails.
            error is InvalidOperationException and not ObjectDisposedException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (null, error is OperationCanceledException ? "The server took too long." : error.Message);
        }
    }
}
