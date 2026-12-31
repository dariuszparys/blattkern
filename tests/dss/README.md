# Compare with the Commission's validator

This program asks the European Commission's [Digital Signature Service (DSS)](https://github.com/esig/dss) 6.5.2 about the certificates in [`fixtures/trusted-lists`](../../fixtures/trusted-lists/README.md) and writes its answers to `dss.txt` there. The [checks](../ReaderChecks/TrustedListChecks.cs) compare them with the answers of Blattkern.TrustedLists. Run it with Java 17 or later and Maven after you change the fixtures:

```sh
mvn -q -f tests/dss/pom.xml compile exec:java -Dexec.mainClass=DssCheck -Dexec.args=fixtures/trusted-lists
```

It is not part of CI, because it downloads DSS.
