# Signed files

pyHanko 0.38.2 and OpenSSL signed a small PDF with invented names. pyHanko accepts every signature here except the two that it refuses to check: `openssl-own-content`, which contains its own content, and `openssl-no-certificate`. The reader checks compare Blattkern's results and change copies of the files. [Checks](../../tests/ReaderChecks/SignatureReadingChecks.cs)

To write a new set, run the following command. It creates new keys and discards them, so the bytes change, and with them the seed digest of the [fuzz run](../fuzz/README.md).

```sh
python3 fixtures/signed/generate.py OUTPUT-DIRECTORY
```
