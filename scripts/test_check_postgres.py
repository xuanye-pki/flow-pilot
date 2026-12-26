import os
import re
import shutil
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

from check_platform_sensitive_results import REQUIRED_TESTS as PLATFORM_SENSITIVE_TESTS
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

    def test_results_dir_override_does_not_bypass_external_database_guard(self):
        wrapper = Path(__file__).with_name("check-postgres.sh")
        bash = shutil.which("bash")
        self.assertIsNotNone(bash, "bash is required for the PostgreSQL wrapper tests")
        with tempfile.TemporaryDirectory() as directory:
            results_dir = Path(directory) / "custom-trx"
            result = subprocess.run(
                [bash, wrapper],
                env=os.environ | {
                    "FLOWPILOT_TEST_RESULTS_DIR": str(results_dir),
                    "FLOWPILOT_TEST_POSTGRES": "do-not-use",
                },
                capture_output=True, text=True, check=False,
            )
            self.assertEqual(result.returncode, 1)
            self.assertIn("unset external test/development database", result.stderr)
            self.assertFalse(results_dir.exists())

    def test_skipped_spectral_preview_does_not_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            outcomes = dict.fromkeys(REQUIRED_TESTS, "Passed") | {SPECTRAL_PREVIEW_TEST: "NotExecuted"}
            write_trx(results, outcomes)
            with self.assertRaisesRegex(ValueError, SPECTRAL_PREVIEW_TEST[1]):
                verify(results)

    def test_non_marker_skipped_or_failed_test_does_not_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            outcomes = dict.fromkeys(REQUIRED_TESTS, "Passed") | {("MethodApiTests", "SomeOtherTest"): "NotExecuted"}
            write_trx(results, outcomes)
            with self.assertRaisesRegex(ValueError, r"skipped \(1\).*SomeOtherTest"):
                verify(results)
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            outcomes = dict.fromkeys(REQUIRED_TESTS, "Passed") | {("MethodApiTests", "SomeOtherTest"): "Failed"}
            write_trx(results, outcomes)
            with self.assertRaisesRegex(ValueError, r"unsuccessful \(1\).*SomeOtherTest"):
                verify(results)

    def test_platform_sensitive_all_three_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            write_trx(results, dict.fromkeys(PLATFORM_SENSITIVE_TESTS, "Passed"))
            verify(results, PLATFORM_SENSITIVE_TESTS)

    def test_platform_sensitive_empty_skipped_or_failed_does_not_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            with self.assertRaisesRegex(ValueError, "EndToEndStartupOfflineAutoRecoverPollingTimeoutHoldAndRebuildViaHttpEndpoint"):
                verify(results, PLATFORM_SENSITIVE_TESTS)
            first = next(iter(sorted(PLATFORM_SENSITIVE_TESTS)))
            write_trx(results, dict.fromkeys(PLATFORM_SENSITIVE_TESTS, "Passed") | {first: "NotExecuted"})
            with self.assertRaisesRegex(ValueError, first[1]):
                verify(results, PLATFORM_SENSITIVE_TESTS)
            write_trx(results, dict.fromkeys(PLATFORM_SENSITIVE_TESTS, "Passed") | {first: "Failed"})
            with self.assertRaisesRegex(ValueError, first[1]):
                verify(results, PLATFORM_SENSITIVE_TESTS)

    def test_trait_project_lists_match_source(self):
        tests_dir = Path(__file__).resolve().parent.parent / "tests"

        def projects_with_trait(trait_name):
            pattern = re.compile(rf'\[\s*Trait\(\s*"{re.escape(trait_name)}"\s*,')
            matched = set()
            for cs_file in tests_dir.rglob("*.cs"):
                if "bin" in cs_file.parts or "obj" in cs_file.parts:
                    continue
                if pattern.search(cs_file.read_text(encoding="utf-8")):
                    matched.add(cs_file.relative_to(tests_dir).parts[0])
            return matched

        self.assertEqual(
            projects_with_trait("RequiresPostgres"),
            {"Host.FunctionalTests", "ScientificData.Tests"},
        )
        self.assertEqual(
            projects_with_trait("PlatformSensitive"),
            {"Host.FunctionalTests", "DeviceHost.Tests", "FlowPilot.S0Probe.Tests"},
        )


if __name__ == "__main__":
    unittest.main()
