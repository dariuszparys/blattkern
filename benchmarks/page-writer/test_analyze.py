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

    def test_rejects_inconsistent_writer_metadata(self):
        path = self.results / "outputs.json"
        original = json.loads(path.read_bytes())
        for update in (dict(subset=False, pageWriter="0.5.2+wrong"), dict(subset=True, pageWriter=None),
                       dict(subset=0, pageWriter=original["blattkern"]), dict(subset=False),
                       dict(pageWriter=original["blattkern"])):
            with self.subTest(update=update):
                path.write_text(json.dumps(original | update), encoding="utf-8")
                result = self.analyze()
                self.assertEqual(result.returncode, 2, result.stderr)
                self.assertNotIn("Traceback", result.stderr)

    def test_subset_metadata_requires_boolean_mode_and_integer_sizes(self):
        subset = RESULTS.parent / "2026-12-13-font-subsetting/subset"
        shutil.copytree(subset, self.results, dirs_exist_ok=True)
        path = self.results / "outputs.json"
        data = json.loads(path.read_bytes())
        self.assertEqual(self.analyze().returncode, 0)
        path.write_text(json.dumps(data | {"subset": "false"}), encoding="utf-8")
        self.assertEqual(self.analyze().returncode, 2)
        data["workloads"][0]["fontStreamBytes"] = True
        path.write_text(json.dumps(data), encoding="utf-8")
        self.assertEqual(self.analyze().returncode, 2)

    def test_compression_requires_decoded_program_and_correct_control(self):
        compressed = RESULTS.parent / "2026-12-13-stream-compression/full-flate"
        shutil.copytree(compressed, self.results, dirs_exist_ok=True)
        self.assertEqual(self.analyze().returncode, 0)
        path = self.results / "outputs.json"
        original = path.read_bytes()
        for update in ({"fontProgramBytes": True}, {"fontProgramSha256": "0" * 64}, {"fontStreamBytes": 656568}):
            with self.subTest(update=update):
                data = json.loads(original)
                data["workloads"][0].update(update)
                path.write_text(json.dumps(data), encoding="utf-8")
                self.assertEqual(self.analyze().returncode, 2)
        data = json.loads(original)
        path.write_text(json.dumps(data | {"compression": False}), encoding="utf-8")
        self.assertIn("Control source", self.analyze().stderr)

    def test_compression_keeps_the_same_decoded_program_in_each_pair(self):
        root = RESULTS.parent / "2026-12-13-stream-compression"
        for mode in ("full", "subset"):
            programs = []
            for run in (mode, mode + "-flate"):
                outputs = json.loads((root / run / "outputs.json").read_bytes())
                programs.append({w["id"]: (w["fontProgramBytes"], w["fontProgramSha256"])
                                 for w in outputs["workloads"]})
            self.assertEqual(*programs)

    def test_accepts_a_host_without_load_average(self):
        path = self.results / "environment.json"
        environment = json.loads(path.read_bytes())
        environment["loadAverageAtStart"] = None
        path.write_text(json.dumps(environment), encoding="utf-8")
        result = self.analyze()
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("**VALID.**", result.stdout)
