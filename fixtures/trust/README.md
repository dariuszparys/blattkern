# Files for the trust check

pyHanko 0.38.2 signed a small PDF with certificates from invented authorities. Test Root issued Test Issuer, which issued the certificates of the signers. The names of the PDFs say what each one tests. `test-issuer.crl` revokes the signer of `revoked.pdf`. [Checks](../../tests/ReaderChecks/SignatureTrustChecks.cs)

The certificates name an address below `http://127.0.0.1:18139/` for their issuers' certificates and revocation lists. The checks start a server there, so that they can see whether the library uses the network.

To write a new set, run the following command. It creates new keys and discards them, so the bytes change, and with them the seed digest of the [fuzz run](../fuzz/README.md).

```sh
python3 fixtures/trust/generate.py OUTPUT-DIRECTORY
```
