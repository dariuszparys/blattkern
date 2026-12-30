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

    private const int MaximumPivots = 32;
    private const int ParallelDownloads = 6;

    private EuTrustedListDownload(IEnumerable<EuTrustedListFile> files, IEnumerable<EuTrustedListFailure> failures)
    {
        Files = [.. files];
        Failures = [.. failures];
    }

    /// <summary>The files, named after their country, such as <c>DE.xml</c>. The list of trusted lists is <c>EU.xml</c>.</summary>
    public IReadOnlyList<EuTrustedListFile> Files { get; }

    /// <summary>The lists that could not be downloaded. The others can still be used.</summary>
    public IReadOnlyList<EuTrustedListFailure> Failures { get; }

    /// <summary>Downloads the list of trusted lists, verifies it and downloads the country lists that it names.</summary>
    /// <param name="client">The client to use. Its timeout applies to each file.</param>
    /// <param name="territories">The countries to download, such as <c>DE</c> and <c>AT</c>, or null for all. All lists together have about 40 MB.</param>
    /// <param name="options">How to verify the list of trusted lists.</param>
    /// <param name="location">Another address for the list of trusted lists.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <remarks>The country lists are not verified here. Some countries offer theirs only over http, which is safe because
    /// <see cref="EuTrustedLists.Open"/> verifies every signature.</remarks>
    public static async Task<EuTrustedListDownload> RunAsync(HttpClient client, IReadOnlyCollection<string>? territories = null,
        EuTrustedListOptions? options = null, string location = ListOfListsLocation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrEmpty(location);
        options ??= new EuTrustedListOptions();
        var files = new List<EuTrustedListFile>();
        var (main, problem) = await FetchAsync(client, "EU.xml", location, cancellationToken).ConfigureAwait(false);
        if (main is null) return new EuTrustedListDownload([], [new EuTrustedListFailure("EU", location, problem!)]);
        files.Add(main);

        var failures = new List<EuTrustedListFailure>();
        var lists = EuTrustedLists.Open(files, options, cancellationToken);
        if (lists.Lists[0].Status == EuTrustedListStatus.UnknownSigner)
        {
            // The Commission announces new certificates in earlier issues. The addresses are not verified yet, so stay on its own server.
            int number = 0;
            foreach (string pivot in ReadPivots(main, location).Take(MaximumPivots))
            {
                var (file, why) = await FetchAsync(client, $"EU-pivot-{++number}.xml", pivot, cancellationToken).ConfigureAwait(false);
                if (file is null) failures.Add(new EuTrustedListFailure("EU", pivot, why!));
                else files.Add(file);
            }
            lists = EuTrustedLists.Open(files, options, cancellationToken);
        }

        // An older issue can be usable although the current one is not.
        if ((lists.UnusedFiles.GetValueOrDefault(main.Name) ?? lists.Lists[0].Message) is { } reason) failures.Add(new EuTrustedListFailure("EU", location, reason));
        var chosen = territories?.Select(EuTrustedLists.ToTerritory).ToHashSet();
        var wanted = lists.Lists.Skip(1).Where(list => chosen is null || chosen.Contains(list.Territory)).ToList();
        using var gate = new SemaphoreSlim(ParallelDownloads);
        var results = await Task.WhenAll(wanted.Select(async list =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { return await FetchAsync(client, list.Territory + ".xml", list.Location!, cancellationToken).ConfigureAwait(false); }
            finally { gate.Release(); }
        })).ConfigureAwait(false);
        for (int i = 0; i < results.Length; i++)
        {
            // A server can answer with a web page. It must not replace a saved list.
            string? why = results[i].Problem;
            if (results[i].File is { } file && EuTrustedLists.TryRead(file, out _, out why)) files.Add(file);
            else failures.Add(new EuTrustedListFailure(wanted[i].Territory, wanted[i].Location!, why!));
        }
        foreach (string territory in chosen ?? [])
            if (lists.Lists.Count > 1 && !lists.Lists.Any(list => list.Territory == territory))
                failures.Add(new EuTrustedListFailure(territory, "", "The list of trusted lists does not name this country."));
        return new EuTrustedListDownload(files, failures);
    }

    private static List<string> ReadPivots(EuTrustedListFile file, string location)
    {
        var main = new Uri(location);
        return [.. TrustedListDocument.Read(file).SchemeInformation.TakeWhile(address => address.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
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
        catch (Exception error) when (error is HttpRequestException or IOException || (error is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (null, error is OperationCanceledException ? "The server took too long." : error.Message);
        }
    }
}
