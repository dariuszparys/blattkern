import eu.europa.esig.dss.model.DSSDocument;
import eu.europa.esig.dss.model.DSSException;
import eu.europa.esig.dss.model.InMemoryDocument;
import eu.europa.esig.dss.spi.DSSUtils;
import eu.europa.esig.dss.spi.client.http.DSSCacheFileLoader;
import eu.europa.esig.dss.spi.tsl.TrustedListsCertificateSource;
import eu.europa.esig.dss.spi.validation.CommonCertificateVerifier;
import eu.europa.esig.dss.spi.x509.CommonTrustedCertificateSource;
import eu.europa.esig.dss.tsl.function.TLPredicateFactory;
import eu.europa.esig.dss.tsl.job.TLValidationJob;
import eu.europa.esig.dss.tsl.source.LOTLSource;
import eu.europa.esig.dss.validation.CertificateValidator;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.time.Instant;
import java.util.Base64;
import java.util.Date;

/** Asks the European Commission's Digital Signature Service (DSS) about the invented certificates and writes its answers to dss.txt. */
public final class DssCheck {
    private static final String SERVER = "https://example.invalid/";

    public static void main(String[] args) throws IOException {
        Path directory = Path.of(args[0]);
        var files = new DSSCacheFileLoader() {
            @Override public DSSDocument getDocument(String url) {
                try {
                    return new InMemoryDocument(Files.readAllBytes(directory.resolve(url.substring(SERVER.length()))), url);
                } catch (IOException error) {
                    throw new DSSException("No file for " + url, error);
                }
            }
            @Override public DSSDocument getDocument(String url, boolean refresh) { return getDocument(url); }
            @Override public DSSDocument getDocumentFromCache(String url) { return getDocument(url); }
            @Override public boolean remove(String url) { return true; }
        };
        var journal = new CommonTrustedCertificateSource();
        journal.addCertificate(DSSUtils.loadCertificate(directory.resolve("commission.cer").toFile()));
        var lists = new LOTLSource();
        lists.setUrl(SERVER + "EU-next.xml");
        lists.setCertificateSource(journal);
        lists.setLotlPredicate(TLPredicateFactory.createEULOTLPredicate());
        lists.setTlPredicate(TLPredicateFactory.createEUTLPredicate());
        lists.setPivotSupport(true);
        var trusted = new TrustedListsCertificateSource();
        var job = new TLValidationJob();
        job.setListOfTrustedListSources(lists);
        job.setOfflineDataLoader(files);
        job.setTrustedListCertificateSource(trusted);
        job.offlineRefresh();

        var result = new StringBuilder();
        for (String line : Files.readAllLines(directory.resolve("certificates.txt"))) {
            String[] parts = line.split("\t");
            var verifier = new CommonCertificateVerifier(true);
            verifier.setTrustedCertSources(trusted);
            verifier.setAIASource(null);
            var validator = CertificateValidator.fromCertificate(DSSUtils.loadCertificate(Base64.getDecoder().decode(parts[1])));
            validator.setCertificateVerifier(verifier);
            validator.setValidationTime(Date.from(Instant.parse("2026-12-01T00:00:00Z")));
            var report = validator.validate().getSimpleReport();
            result.append(parts[0]).append('\t').append(report.getQualificationAtValidationTime()).append('\t')
                .append(report.getQualificationAtCertificateIssuance()).append('\n');
        }
        Files.writeString(directory.resolve("dss.txt"), result);
    }

    private DssCheck() { }
}
