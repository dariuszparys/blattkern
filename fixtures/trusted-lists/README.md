# Invented trusted lists

`generate.py` wrote these lists, certificates and signed PDFs. The countries XA to XH and all companies are invented. [Checks](../../tests/ReaderChecks/TrustedListChecks.cs)

| File | Content |
| --- | --- |
| `EU.xml`, `EU-next.xml` | Two issues of the list of trusted lists. The first is signed with the key of `commission.cer` and announces the signer of the second. |
| `EU-new-journal.xml` | A third issue, signed with the key of `commission-new.cer`, which no earlier issue announces. |
| `EU-unannounced.xml` | A later issue that does not announce its own signer. |
| `EU-version.xml` | A later issue with a version that does not exist yet. |
| `EU-changed.xml`, `EU-changed-again.xml` | Two more issues. The first one is signed with a certificate from `EU.xml`, the second with one that only the first announces. |
| `EU-retired-signer.xml` | A fourth issue, signed with the key of `commission.cer`, which the second issue no longer announces. |
| `XA.xml` | Services with every set of qualifiers that matters, some of them withdrawn or contradictory. |
| `XA-next.xml`, `XA-damaged.xml`, `XA-short.xml`, `XA-version.xml`, `XA-date.xml`, `XA-unnumbered.xml`, `XA-old-version.xml` | Other issues of the same list. `XA-damaged.xml` has a wrong date, `XA-short.xml` expires before the others, and `XA-version.xml` has a version that does not exist yet. `XA-date.xml` has a wrong date in its head, `XA-unnumbered.xml` has no number, and `XA-old-version.xml` repeats issue 7 in version 5. |
| `XB.xml` to `XH.xml` | One problem each: version 5 (XB), an unknown signer (XC), an unsupported canonical form (XD), a closed list (XE), a wrong date (XF) and an expired list (XH). XG has no file. |
| `certificates.txt` | A name and a certificate per line. The name gives the qualifiers in the list, whether the certificate states that it is qualified, and its types: 1 for signatures, 2 for seals and 3 for websites. |
| `dss.txt` | The answers of the Commission's Digital Signature Service for 1 December 2026, now and at the time of issue. [How to repeat this](../../tests/dss/README.md) |
| `*.pdf` | Small PDFs signed by pyHanko 0.38.2. |

lxml writes the canonical form for the signatures, so the checks compare two implementations.

To write a new set, run the following command and then the comparison with DSS. It creates new keys and discards them, so the bytes change, and with them the seed digest of the [fuzz run](../fuzz/README.md).

```sh
python3 fixtures/trusted-lists/generate.py fixtures/trusted-lists
```
