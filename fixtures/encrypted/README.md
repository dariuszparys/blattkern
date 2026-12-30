# Encrypted files

qpdf 11.9.0 encrypted `plain.pdf` in each way that the reader supports, and once in a way that it refuses (`aes-256-revision-5.pdf`). The reader checks compare the attachment, metadata and page text of every file with `plain.pdf`. [Checks](../../tests/ReaderChecks/EncryptionChecks.cs)

The owner password is `owner`. The user password is `secret` for `rc4-40-password` and `aes-128-plain-metadata`, `Prüfung` for `rc4-128-password` and `aes-256-password`, `owner` for the two `same-password` files, and empty for the others.

To write a new set, run the following command. qpdf picks random salts for AES-256, so the bytes change, and with them the seed digest of the [fuzz run](../fuzz/README.md).

```sh
python3 fixtures/encrypted/generate.py OUTPUT-DIRECTORY
```
