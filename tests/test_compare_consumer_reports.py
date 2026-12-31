import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from compare_consumer_reports import FONT_SHA256, REPORT_INPUTS


class ConsumerReportComparison(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        for name, rid, runtime in (("osx-arm64", "osx-arm64", ".NET 10.0.14"), ("linux-x64", "linux-x64", ".NET 10.0.14"),
                                   ("linux-x64-net11.0", "linux-x64", ".NET 11.0.1"), ("win-x64", "win-x64", ".NET 10.0.14")):
            path = self.root / f"consumer-{name}" / "report.json"
            path.parent.mkdir()
            fresh = {mode: dict(culture=culture, uiCulture=culture, sha256="b" * 64, runtime=runtime)
                     for mode, culture in (("jit", "en-US"), ("native-aot", "de-DE"))}
            report = dict(rid=rid, package="Blattkern.1.0.nupkg", packageSha256="a" * 64,
                          trustedListsPackage="Blattkern.TrustedLists.1.0.nupkg", trustedListsPackageSha256="7" * 64,
                          fontSha256=FONT_SHA256, offlineGeneration=True, freshPdf=fresh,
                          reportInputSha256=REPORT_INPUTS,
                          flowReport={mode: dict(entry, sha256="f" * 64, xmpSha256="e" * 64, completeSha256="9" * 64,
                                                 pumpSha256="8" * 64)
                                      for mode, entry in fresh.items()})
            path.write_text(json.dumps(report), encoding="utf-8")
        self.windows = self.root / "consumer-win-x64" / "report.json"

    def run_comparison(self):
        script = Path(__file__).with_name("compare_consumer_reports.py")
        return subprocess.run([sys.executable, script, self.root], capture_output=True, text=True)

    def check_rejection(self, message):
        result = self.run_comparison()
        self.assertNotEqual(result.returncode, 0)
        self.assertIn(message, result.stderr)
        return result

    def test_matching_outputs(self):
        result = self.run_comparison()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(len(result.stdout.splitlines()), 8)
        self.assertIn(f"win-x64 native-aot de-DE {'b' * 64}", result.stdout)
        self.assertIn(f"report {'f' * 64} XMP {'e' * 64} complete {'9' * 64} pump {'8' * 64}", result.stdout)

    def test_missing_or_differing_report_digests(self):
        original = self.windows.read_text(encoding="utf-8")
        for field in ("sha256", "xmpSha256", "completeSha256", "pumpSha256"):
            with self.subTest(field=field):
                report = json.loads(original)
                modes = report["flowReport"]
                del modes["jit"][field]
                self.windows.write_text(json.dumps(report), encoding="utf-8")
                self.check_rejection("SHA-256")
                for mode in ("jit", "native-aot"):
                    modes[mode][field] = "c" * 64
                    self.windows.write_text(json.dumps(report), encoding="utf-8")
                    self.check_rejection("Report PDF or XMP digests differ")

    def test_mismatch_within_one_host_or_between_hosts(self):
        report = json.loads(self.windows.read_text(encoding="utf-8"))
        for mode in ("native-aot", "jit"):
            with self.subTest(mode=mode):
                # The second iteration leaves Windows JIT and AOT agreeing with each other.
                report["freshPdf"][mode]["sha256"] = "c" * 64
                self.windows.write_text(json.dumps(report), encoding="utf-8")
                result = self.check_rejection("Fresh PDF digests differ")
                self.assertEqual(len(result.stdout.splitlines()), 8)
                self.assertIn(f"win-x64 native-aot de-DE {'c' * 64}", result.stdout)

    def test_incomplete_or_unexpected_hosts(self):
        self.windows.parent.rename(self.root / "consumer-linux-arm64")
        result = self.check_rejection("missing ['consumer-win-x64']")
        self.assertIn("unexpected ['consumer-linux-arm64']", result.stderr)

    def test_invalid_report_evidence(self):
        original = self.windows.read_text(encoding="utf-8")
        changes = (
            (("rid",), "linux-x64", "RID win-x64"),
            (("package",), "Blattkern.2.0.nupkg", "Consumer packages differ"),
            (("packageSha256",), "d" * 64, "Consumer packages differ"),
            (("trustedListsPackage",), None, "invalid package name"),
            (("trustedListsPackageSha256",), "d" * 64, "Consumer packages differ"),
            (("fontSha256",), "d" * 64, "pinned Lato"),
            (("offlineGeneration",), False, "offlineGeneration"),
            (("freshPdf",), {}, "exactly jit, native-aot"),
            (("freshPdf", "extra"), {}, "exactly jit, native-aot"),
            (("freshPdf", "jit", "sha256"), "bad", "SHA-256"),
            (("freshPdf", "jit", "culture"), "de-DE", "culture and uiCulture"),
            (("freshPdf", "native-aot", "uiCulture"), "en-US", "culture and uiCulture"),
            (("reportInputSha256",), {}, "pinned report inputs"),
            (("reportInputSha256", "flow.csv"), "1" * 64, "pinned report inputs"),
            (("reportInputSha256", "method.txt"), "2" * 64, "pinned report inputs"),
            (("reportInputSha256", "sRGB-v2-magic.icc"), "3" * 64, "pinned report inputs"),
            (("flowReport",), {}, "exactly jit, native-aot"),
            (("flowReport", "jit", "culture"), "de-DE", "culture and uiCulture"),
            (("flowReport", "native-aot", "runtime"), "", "runtime version"),
            (("freshPdf", "jit", "runtime"), ".NET 11.0.1", "requires a .NET 10 runtime version"),
        )
        for keys, value, message in changes:
            with self.subTest(keys=keys):
                report = json.loads(original)
                target = report
                for key in keys[:-1]:
                    target = target[key]
                target[keys[-1]] = value
                self.windows.write_text(json.dumps(report), encoding="utf-8")
                self.check_rejection(message)


if __name__ == "__main__":
    unittest.main()
