import json
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest


ANALYZER = Path(__file__).with_name("analyze.py")
RESULTS = ANALYZER.parent.parent / "results/2026-12-11-page-writer"


class EvidenceTests(unittest.TestCase):
    def setUp(self):
        temporary = TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.results = shutil.copytree(RESULTS, Path(temporary.name) / "results")

    def analyze(self):
        return subprocess.run([sys.executable, "-X", "utf8", ANALYZER, self.results],
                              capture_output=True, encoding="utf-8")

    def test_requires_long_workload_even_when_all_its_evidence_is_absent(self):
        for filename in ("outputs.json", "validation.json"):
            path = self.results / filename
            data = json.loads(path.read_bytes())
            data["workloads"] = [w for w in data["workloads"] if w["id"] != "sixteen-page"]
            path.write_text(json.dumps(data), encoding="utf-8")
        raw = self.results / "raw.csv"
        lines = raw.read_bytes().splitlines(keepends=True)
        raw.write_bytes(b"".join(line for line in lines if not line.startswith(b"sixteen-page,")))
        shutil.rmtree(self.results / "sixteen-page")

        result = self.analyze()
        self.assertEqual(result.returncode, 2)
        self.assertIn("sixteen-page", result.stderr)

    def test_requires_environment_record(self):
        (self.results / "environment.json").unlink()
        result = self.analyze()
        self.assertEqual(result.returncode, 2)
        self.assertIn("environment.json", result.stderr)

    def test_subset_requires_matching_revision_and_smaller_font(self):
        path = self.results / "outputs.json"
        data = json.loads(path.read_bytes())
        data.update(subset=True, pageWriter="0.5.2+wrong")
        path.write_text(json.dumps(data), encoding="utf-8")
        self.assertIn("revision", self.analyze().stderr)
        commit = json.loads((self.results / "environment.json").read_bytes())["harnessCommit"]
        data["pageWriter"] = "0.5.2+" + commit
        path.write_text(json.dumps(data), encoding="utf-8")
        result = self.analyze()
        self.assertEqual(result.returncode, 2)
        self.assertIn("expected one subset", result.stderr)

    def test_accepts_a_host_without_load_average(self):
        path = self.results / "environment.json"
        environment = json.loads(path.read_bytes())
        environment["loadAverageAtStart"] = None
        path.write_text(json.dumps(environment), encoding="utf-8")
        result = self.analyze()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("**VALID.**", result.stdout)
