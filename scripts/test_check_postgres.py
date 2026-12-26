import os
import shutil
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

from check_postgres_results import REQUIRED_TESTS, SPECTRAL_PREVIEW_TEST, STARTUP_TEST, verify


def write_trx(directory, outcomes):
    root = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
    definitions = ET.SubElement(root, "TestDefinitions")
    results = ET.SubElement(root, "Results")
    for i, ((test_class, test_method), outcome) in enumerate(outcomes.items()):
        qualified_class = f"FlowPilot.Tests.{test_class}"
        test = ET.SubElement(definitions, "UnitTest", id=str(i))
        ET.SubElement(test, "TestMethod", className=f"{qualified_class}, FlowPilot.Tests", name=f"{qualified_class}.{test_method}")
        ET.SubElement(results, "UnitTestResult", testId=str(i), outcome=outcome)
    ET.ElementTree(root).write(directory / "test.trx", encoding="utf-8")


class PostgresResultTests(unittest.TestCase):
    def test_all_markers_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            write_trx(results, dict.fromkeys(REQUIRED_TESTS, "Passed"))
            verify(results)

    def test_empty_or_skipped_startup_results_do_not_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            with self.assertRaisesRegex(ValueError, STARTUP_TEST[1]):
                verify(results, {STARTUP_TEST})
            write_trx(results, {STARTUP_TEST: "NotExecuted"})
            with self.assertRaisesRegex(ValueError, STARTUP_TEST[1]):
                verify(results, {STARTUP_TEST})
            write_trx(results, {STARTUP_TEST: "Passed"})
            verify(results, {STARTUP_TEST})
            with self.assertRaisesRegex(ValueError, "WorkflowEndToEndTests"):
                verify(results)

    def test_external_database_override_fails_before_any_tools(self):
        wrapper = Path(__file__).with_name("check-postgres.sh")
        # Windows CreateProcess can prefer the WSL launcher over Git Bash on PATH.
        bash = shutil.which("bash")
        self.assertIsNotNone(bash, "bash is required for the PostgreSQL wrapper tests")
        with tempfile.TemporaryDirectory() as directory:
            fake_docker = Path(directory) / "docker"
            fake_docker.write_text("#!/bin/sh\nprintf 'Docker unexpectedly invoked' >&2\nexit 42\n", encoding="utf-8")
            fake_docker.chmod(0o700)
            for variable in ("FLOWPILOT_TEST_POSTGRES", "FLOWPILOT_TEST_POSTGRES_SECOND", "FLOWPILOT_TEST_POSTGRES_SPECTRAL_PREVIEW"):
                with self.subTest(variable=variable):
                    result = subprocess.run(
                        [bash, wrapper],
                        env=os.environ | {"PATH": directory + os.pathsep + os.environ["PATH"], variable: "do-not-use"},
                        capture_output=True, text=True, check=False,
                    )
                    self.assertEqual(result.returncode, 1)
                    self.assertIn("unset external test/development database", result.stderr)
                    self.assertNotIn("Docker unexpectedly invoked", result.stderr)

    def test_skipped_spectral_preview_does_not_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            outcomes = dict.fromkeys(REQUIRED_TESTS, "Passed") | {SPECTRAL_PREVIEW_TEST: "NotExecuted"}
            write_trx(results, outcomes)
            with self.assertRaisesRegex(ValueError, SPECTRAL_PREVIEW_TEST[1]):
                verify(results)


if __name__ == "__main__":
    unittest.main()
