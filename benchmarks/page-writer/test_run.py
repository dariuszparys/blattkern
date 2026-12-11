import os
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

import run


class BenchmarkRunnerTests(unittest.TestCase):
    def test_existing_workload_output_is_preserved(self):
        with TemporaryDirectory() as temporary:
            output = Path(temporary) / "results"
            invoice = output / "one-page" / "invoice.pdf"
            invoice.parent.mkdir(parents=True)
            invoice.write_bytes(b"existing invoice")
            jar = Path(temporary) / "Mustang.jar"
            jar.touch()
            result = subprocess.run(
                [sys.executable, run.__file__, output], capture_output=True, text=True,
                env=os.environ | {"MUSTANG_JAR": str(jar), "PATH": temporary})
            self.assertEqual(result.returncode, 2, result.stderr)
            self.assertIn("new or empty results directory", result.stderr)
            self.assertEqual(invoice.read_bytes(), b"existing invoice")

    def test_load_average(self):
        with patch.object(run.os, "getloadavg", return_value=(0.5, 1.0, 1.5), create=True):
            self.assertEqual(run.load_average(), [0.5, 1.0, 1.5])
        with patch.object(run, "os", spec_set=[]):
            self.assertIsNone(run.load_average())
        with patch.object(run.os, "getloadavg", side_effect=OSError, create=True):
            self.assertIsNone(run.load_average())
