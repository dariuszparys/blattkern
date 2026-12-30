# Signed files

pyHanko 0.38.2 and OpenSSL signed a small PDF with invented names. The names say what each file tests. Some contain a deliberate defect, such as a swapped certificate. The reader checks compare Blattkern's results and change copies of the files. [Checks](../../tests/ReaderChecks/SignatureReadingChecks.cs)

To write a new set, run the following command. It creates new keys and discards them, so the bytes change, and with them the seed digest of the [fuzz run](../fuzz/README.md).

```sh
python3 fixtures/signed/generate.py OUTPUT-DIRECTORY
```
