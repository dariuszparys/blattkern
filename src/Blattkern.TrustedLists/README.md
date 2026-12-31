# Blattkern.TrustedLists

Finds out whether a signature in a PDF was made with a *qualified* certificate, as the EU's eIDAS regulation defines it. Every EU country publishes a signed list of the services that may issue such certificates. This package verifies these lists and looks up the signer's service in them. It works with [Blattkern](https://www.nuget.org/packages/Blattkern) on .NET 10 and .NET 11, needs no other package and supports trimming and Native AOT.

```sh
dotnet add package Blattkern.TrustedLists
```

## Check a signature

```csharp
using Blattkern;
using Blattkern.TrustedLists;

using var client = new HttpClient();
var download = await EuTrustedListDownload.RunAsync(client);
var lists = EuTrustedLists.Open(download.Files);

using var pdf = PdfDocument.Open("signed.pdf");
foreach (var signature in pdf.ReadSignatures())
{
    var check = lists.CheckSignature(signature);
    Console.WriteLine($"Unchanged: {signature.Integrity}, whole file: {signature.CoversWholeDocument}");
    Console.WriteLine($"Trusted: {check.Trust?.Status} {check.Trust?.Message}");
    if (check.Qualification is { } answer)
        Console.WriteLine($"Qualified: {answer.Status} {answer.Purpose} {answer.Message} (list {answer.List?.Territory} of {answer.List?.IssueDate:d})");
}
```

These are separate answers, and a good signature needs all of them:

- **Is the content unchanged?** `PdfSignature.Integrity` and `CoversWholeDocument` tell.
- **Was the certificate valid?** `Trust` tells whether it leads to a service in the lists and had not expired. Set `PdfTrustOptions.CheckRevocation` to ask for revoked certificates too. On Linux, the answer is often `Unknown`, because most listed services are not root authorities. [Trust checks](https://github.com/dariuszparys/blattkern/blob/main/src/Blattkern/README.md#check-the-signer)
- **Is the certificate qualified?** `Qualification` gives the status, the provider and the service, and the list with its issue date.

A *qualified electronic signature* or *seal* also needs a key in a qualified device. `HasQualifiedDevice` is true if the lists confirm that. `Purpose` tells signatures by a person from seals by an organization. The result is technical evidence and not legal advice.

`Qualification.Status` has three values:

| Status | Meaning |
| --- | --- |
| `Qualified` | The certificate is qualified for signatures or seals at `Time`, and was when it was issued. |
| `NotQualified` | No list names the service, it had lost its status, or the certificate is not a qualified one. `Problem` tells which. |
| `NotChecked` | The lists cannot answer. `Problem` is `ListUnavailable` if the list of the country is missing, expired or not verified, and `Unclear` if the list and the certificate contradict each other. |

The time is that of a timestamp from a qualified service or from one that your `PdfTrustOptions` trust, otherwise the current time, or `PdfTrustOptions.Time`. If the list for the timestamp's service is missing, or the service's certificate cannot be read there or has expired since, and the time would change the answer, the answer is `NotChecked`.

## Work offline and repeat a check

Only `EuTrustedListDownload` downloads lists, and only when you call it. Save the files and open them later:

```csharp
Directory.CreateDirectory("lists");
var saved = Directory.GetFiles("lists").Select(path => new EuTrustedListFile(Path.GetFileName(path), File.ReadAllBytes(path))).ToList();
var download = await EuTrustedListDownload.RunAsync(client, saved: saved);
foreach (var file in download.Files) File.WriteAllBytes(Path.Combine("lists", file.Name), file.Content.ToArray());

saved = Directory.GetFiles("lists").Select(path => new EuTrustedListFile(Path.GetFileName(path), File.ReadAllBytes(path))).ToList();
var lists = EuTrustedLists.Open(saved, new EuTrustedListOptions { Time = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero) });
var check = lists.CheckSignature(signature, new PdfTrustOptions { Time = new DateTimeOffset(2026, 11, 15, 0, 0, 0, TimeSpan.Zero) });
```

With both times set, the same files give the same answers every time. Without them, the lists have to be current today.

All lists have about 40 MB. `RunAsync(client, ["DE", "AT"])` downloads only some countries. Countries can publish a new list on any day, and every list states when the next one is due at the latest. Downloading once a day is a good start. Some servers refuse a request now and then. `download.Failures` names these countries, and you can keep using the file you saved before. With `saved`, an older list cannot replace a newer one. A new list that this package cannot read is in `Failures` too, and the saved one counts until it expires. So look at the failures if a recent withdrawal matters to you. Opening all lists takes a few seconds, so keep the `EuTrustedLists` object.

## If a list has a problem

`EuTrustedLists.Lists` names every country and the state of its list: missing, expired, changed, signed by someone else, or in an unsupported form. The other countries stay usable. The newest genuine file of a country counts, even if it cannot be used, because an older one could name a service that was withdrawn since. A signature from an affected country gets `NotChecked` with the reason, not `NotQualified`. `Trust` is null then, unless your options name certificates that you trust. A few services are in the list of another country than the one in their certificate. If only that list cannot be used, the answer is `NotQualified`, and the message names the lists that are missing. A list that expires while you use it counts as expired from then on. `AcceptExpiredLists` uses expired lists anyway. The United Kingdom's list was closed at the end of 2020 and gives no answer for later times.

## The EU's certificates

The European Commission signs a list that names the country lists and their signers. This package contains the certificates for it from the [Official Journal, C/2026/1944](https://eur-lex.europa.eu/eli/C/2026/1944/oj). The Commission can announce new certificates in the list itself. `RunAsync` then downloads the earlier issues that prove the change, and you have to save them with the others.

After a new publication in the Official Journal, the list has the status `UnknownSigner`. Update this package, or set `EuTrustedListOptions.ListOfListsCertificates` to the new certificates.

## What is supported

- Lists in version 6 of the format in [ETSI TS 119 612](https://www.etsi.org/deliver/etsi_ts/119600_119699/119612/), signed with one enveloped signature, exclusive canonicalization, SHA-256, SHA-384 or SHA-512, and RSA from 2048 bits, RSA-PSS or ECDSA from 256 bits. The list of trusted lists and all 31 country lists that it named on 30 December 2026 pass.
- The decision follows clauses 4.4 and 4.5 of [ETSI TS 119 615](https://www.etsi.org/deliver/etsi_ts/119600_119699/119615/) V1.2.1, including the rules for certificates from before July 2016. A service is recognized by its name and key in any list, and the list of the issuer's country comes first. If a list also names the authority above a service, both entries count, as in the standard. A withdrawn entry that does not say for what it was counts for every purpose. This is stricter than the standard, and the answer can be `NotChecked` then. The provider's name in the certificate is not compared with the list. A certificate that states that it is qualified under the law of certain countries, instead of the EU regulation, does not count as stated.
- Certificates for websites count as `NotQualified`. For timestamps, the lists decide only whether to trust the service. There is no answer about qualified timestamps.
- A file can have up to 64 MB.

The [checks](https://github.com/dariuszparys/blattkern/tree/main/fixtures/trusted-lists) compare the answers with the Commission's own [Digital Signature Service](https://github.com/esig/dss).
