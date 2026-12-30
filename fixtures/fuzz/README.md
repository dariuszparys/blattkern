# Reader fuzz run

The fuzz run feeds mutated PDFs to the public reader API and checks that every failure is a `PdfException`. Each input is derived from a run seed and a case index, so the same command produces the same inputs and the same report on every platform. [Fuzz program](../../tests/ReaderFuzz/Program.cs) · [Regression cases](regressions)

## Run it

Use the .NET 10 SDK. From the repository root, build the solution and start the run.

```sh
dotnet build Blattkern.slnx -c Release
dotnet run --project tests/ReaderFuzz -c Release --no-build -- fixtures
```

The run replays all unchanged mutation seeds and retained regression cases, then runs cases 0 to 199,999 of seed 1. It exits with code 0 when all checks pass. Windows and Linux CI compare the seed-set digest with the published report. CI prints the report on success and a generic message on failure. Rerun a failed check locally to get the input and diagnostics.

| Option | Effect |
| --- | --- |
| `--seed N` | Run seed. The default is 1. |
| `--first N`, `--cases N` | Nonnegative first case index and count. The defaults are 0 and 200,000. A count of 0 runs only the unchanged inputs. |
| `--time-limit SECONDS` | Positive, finite time allowed to run all stages on one input. The default is 10 seconds. |
| `--artifacts DIR` | Directory for the report, saved inputs and the progress file. The default is `artifacts/fuzz`. |
| `--write-case INDEX FILE` | Write the input of one case to a file instead of running. |
| `--minimize INPUT OUTPUT` | Remove bytes from an input while it still triggers the same defect. |
| `--list-seeds` | Print each seed, the mutations that apply to it and the refusals of the unchanged file. |

## Scope

Each case opens one input from memory. Every eighth case uses a seekable stream. The case then calls these operations in order and continues after a `PdfException`:

1. `PdfDocument.Open`. If it reports `ProtectedDocument`, `OpenReadOnlyWithEmptyPassword`.
2. `ListAttachments`, then `ReadAttachment` and `CopyAttachmentTo` for the first eight attachments.
3. `ListFileSpecifications`, then `ReadEmbeddedFile` for the first eight specifications.
4. `TryCopyCatalogXmpTo`, `ReadInformation`, `ReadPageEvidence` and `InspectPdfA3Carrier`.
5. `WriteWithAttachment` with a small text file. If the original attachments were listable, reopen the output, find the added file by its raw name-tree key and verify its payload. Compare each original attachment’s metadata, aliases and order, and the payload hashes of the files read in step 2.
6. `ListPageAttachments`, then `ReadAttachment` for the first eight files. Check that a file registered in the document has the same handle as in step 2.
7. `ListFigureAttachments`, with the same reads and handle check as in step 6.
8. `ReadSignatures`.

The run does not cover `RepairPdfA3Carrier`, the archival conversion options, the page writer or the TrueType parser for fonts that the caller supplies. It does not measure code coverage, and the mutations are not guided by it. The table of outcomes in the report shows how many cases reach each operation.

### Seeds

The mutation seeds are all PDFs of up to 100,000 bytes below `fixtures/`, read in ordinal path order, followed by three documents that the program builds. The report prints the number of mutation seeds and a SHA-256 over their names and contents. Changing this set can change the inputs generated for the same run seed and case index.

| Seeds | Count | Purpose |
| --- | ---: | --- |
| Synthetic reader fixtures | 28 | Small files with uncompressed objects for every supported cross-reference layout |
| Reader corpus | 40 | Fonts, CMaps, content streams, metadata and structural controls. One corpus file exceeds the size limit. |
| Encrypted files | 16 | One plain file and its RC4, AES-128 and AES-256 versions from qpdf |
| Signed files | 31 | Signatures and timestamps by pyHanko and OpenSSL |
| Trust files | 16 | Signatures by pyHanko with certificates from invented authorities |
| Regression cases | 2 | Inputs of confirmed defects |
| Built-in documents | 3 | An uncompressed object stream with an uncompressed xref stream, attachments behind ASCIIHex, Flate, ASCII85 and LZW filters, and an AES-256 file with an empty user password |

### Mutations

A case applies one to eight edits to one seed. Four of five edit positions lie outside stream data. Most edits keep the file length, because one shifted offset stops the reader at the cross-reference table: bit flips, byte and token overwrites, numbers replaced at the same width, and names replaced by PDF names of the same length. The other edits delete, insert or duplicate bytes, resize numbers, truncate the file or splice in the tail of another seed. After a length change in a file with a classic table, three of four cases move the table offsets and the `startxref` pointer accordingly.

For 15% of the edits on a seed with Flate streams, the program decodes a stream, edits the decoded bytes, stores them in a zlib container without compression and updates `/Length`. These cases reach the object-stream, CMap and page-content parsers with changed syntax instead of damaged compressed data.

### Defects

A case is a defect when one of the following happens:

- An operation throws anything other than `PdfException`.
- One operation allocates more than 1 GiB, four times the documented decoding budget of an operation.
- The case runs longer than the time limit.
- The process ends, for example through a stack overflow. Cases run on a thread with a 1 MiB stack.
- `ReadAttachment` and `CopyAttachmentTo` return different bytes.
- An accepted update does not start with the unchanged input, or loses an attachment that the input listed, or does not return the added file.

The run saves the input of each distinct defect in the artifacts directory and exits with code 1. A case that exceeds the time limit ends the run with code 4. Before running each input, the program records its identity in `current-case.txt`. If the process ends inside that case, the next run recovers the input and exits with code 3.

## Results

The run found one defect. A Flate stream whose zlib header requests a preset dictionary made the reader throw the runtime's non-public `ZLibException`, an `IOException`, from `Open`, `ListAttachments` and `ReadPageEvidence`. The reader now rejects that header as `MalformedPdf`. The defect did not exceed a resource limit, hang or change an input, so it was fixed as a bug and not handled as a vulnerability.

| Run | Cases | Result |
| --- | ---: | --- |
| Seeds 2 to 13, 2,000,000 cases each, before the fix | 24,000,000 | The `ZLibException` defect in 4 of the 12 seeds. No other defect, no case over the time or allocation limit, no ended process. |
| Seeds 2 to 13, 2,000,000 cases each, with the fix and both regression cases as seeds | 24,000,000 | No defect |
| Seed 1, cases 0 to 199,999, the default run | 200,000 | No defect |

The default run includes the encrypted, signed, trust and trusted-list files. About 50% of the cases open, 2% only for reading, and 12% reach a successful update that passes the round-trip check. The new seed set changes the generated inputs.

```text
Seeds: 148 files up to 100000 bytes, SHA-256 d229916f7224d05a8cd1697f76e01fa47007edd75459e63112944076b45d203b
Regression cases replayed: 2
Run seed 1, cases 0 to 199999

| Operation | ok | MalformedPdf | UnsupportedFeature | LimitExceeded | ProtectedDocument | DuplicateAttachment |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| `Open` | 101849 | 80560 | 1192 | 187 | 16212 | 0 |
| `OpenReadOnlyWithEmptyPassword` | 4643 | 4648 | 56 | 0 | 6865 | 0 |
| `ListAttachments` | 90674 | 15371 | 228 | 219 | 0 | 0 |
| `ReadAttachment + CopyAttachmentTo` | 79660 | 1470 | 361 | 0 | 0 | 0 |
| `ListFileSpecifications` | 93719 | 12506 | 48 | 219 | 0 | 0 |
| `ReadEmbeddedFile` | 83503 | 3818 | 340 | 0 | 0 | 0 |
| `TryCopyCatalogXmpTo` | 100264 | 6196 | 32 | 0 | 0 | 0 |
| `ReadInformation` | 104996 | 1490 | 6 | 0 | 0 | 0 |
| `ReadPageEvidence` | 92759 | 12544 | 23 | 0 | 1166 | 0 |
| `InspectPdfA3Carrier` | 42322 | 62748 | 1414 | 8 | 0 | 0 |
| `WriteWithAttachment` | 22901 | 3604 | 3938 | 208 | 75841 | 0 |
| `ListPageAttachments` | 89066 | 17185 | 23 | 218 | 0 | 0 |
| `ListFigureAttachments` | 88453 | 17798 | 23 | 218 | 0 | 0 |
| `ReadSignatures` | 100449 | 6031 | 11 | 1 | 0 | 0 |

Decoded attachment bytes: 29488571. Page glyphs read: 7090479.
Defects: 0
```

## Regression cases

The run replays every PDF in `regressions/` unchanged from memory and a stream. Regression files up to 100,000 bytes also participate in mutation.

| Case | Origin | Defect |
| --- | --- | --- |
| `flate-preset-dictionary-xref-stream.pdf` | Seed 5, case 198781 of the first campaign. It differs from `reader/xref-png-11.pdf` in 24 bytes. | `Open` threw `ZLibException` while decoding the xref stream. |
| `flate-preset-dictionary-object-stream.pdf` | Seed 9, case 358042 of the first campaign. It differs from `reader/hybrid-empty-table.pdf` in 18 bytes. | `ListAttachments` threw `ZLibException` while decoding an object stream. |

The case numbers refer to the seed set before these two files were added. The reader checks cover the same header on an attachment stream. [Attachment filter checks](../../tests/ReaderChecks/AttachmentFilterChecks.cs)

## Handle a finding

1. Decide whether the finding is a vulnerability. The security policy lists what counts: memory or CPU use beyond the documented limits, a hang, access to other files or URLs, or an update that changes the input or modifies a protected PDF. A run that ends with code 3 or 4, an allocation defect and a changed-input defect belong here. [Security policy](../../SECURITY.md)
2. For a vulnerability in a published version, report it privately as the policy describes. Keep the input and its description out of issues, pull requests and commit messages until the advisory is public.
3. For any other defect, fix the reader and add the input to `regressions/`. Reduce it first:

   ```sh
   dotnet run --project tests/ReaderFuzz -c Release --no-build -- fixtures --minimize artifacts/fuzz/defect-1.pdf fixtures/fuzz/regressions/NAME.pdf
   ```

   Replace `NAME` with a name that describes the defect. Reduce the input before you fix the reader, because the reduction needs the defect to occur.
4. Record the case in the table above. An input derived from a corpus file keeps the license of that file, so prefer an input derived from a synthetic fixture.
