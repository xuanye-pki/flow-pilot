import os
import re
import shutil
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

from check_platform_sensitive_results import REQUIRED_TESTS as PLATFORM_SENSITIVE_TESTS
from check_postgres_results import (
    EXCLUSIVE_GROUPS,
    EXCLUSIVE_REQUIRED_TESTS,
    PARALLEL_GROUPS,
    PARALLEL_REQUIRED_TESTS,
    REQUIRED_GROUPS,
    REQUIRED_TESTS,
    SPECTRAL_PREVIEW_TEST,
    STARTUP_TEST,
    verify,
    verify_backend,
)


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

    def test_duplicate_test_execution_does_not_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            (results / "a").mkdir()
            (results / "b").mkdir()
            write_trx(results / "a", dict.fromkeys(REQUIRED_TESTS, "Passed"))
            write_trx(results / "b", {STARTUP_TEST: "Passed"})
            with self.assertRaisesRegex(ValueError, r"duplicate \(1\)"):
                verify(results)

    def test_distinct_test_ids_with_truncated_same_display_name_in_one_trx_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            root = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
            definitions = ET.SubElement(root, "TestDefinitions")
            res_el = ET.SubElement(root, "Results")
            idx = 0
            for (cls, meth) in REQUIRED_TESTS:
                qc = f"FlowPilot.Tests.{cls}"
                t = ET.SubElement(definitions, "UnitTest", id=str(idx))
                ET.SubElement(t, "TestMethod", className=f"{qc}, FlowPilot.Tests", name=f"{qc}.{meth}")
                ET.SubElement(res_el, "UnitTestResult", testId=str(idx), testName=f"{qc}.{meth}", outcome="Passed")
                idx += 1
            # Two distinct theory rows whose TRX testName is truncated identically by xUnit.
            for _ in range(2):
                qc = "FlowPilot.Tests.MethodApiTests"
                t = ET.SubElement(definitions, "UnitTest", id=str(idx))
                ET.SubElement(t, "TestMethod", className=f"{qc}, FlowPilot.Tests", name=f"{qc}.TheoryRow")
                ET.SubElement(res_el, "UnitTestResult", testId=str(idx), testName=f'{qc}.TheoryRow(payload: "truncated···")', outcome="Passed")
                idx += 1
            ET.ElementTree(root).write(results / "one.trx", encoding="utf-8")
            self.assertEqual(verify(results), len(REQUIRED_TESTS) + 2)

    def test_require_groups_rejects_missing_or_empty_group(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            for rel in REQUIRED_GROUPS[:-1]:
                group_dir = results / rel
                group_dir.mkdir(parents=True)
                write_trx(group_dir, {("G" + rel.replace("/", "_"), "T"): "Passed"})
            # Put required markers in startup for simplicity
            write_trx(results / "startup", dict.fromkeys(REQUIRED_TESTS, "Passed"))
            with self.assertRaisesRegex(ValueError, r"remaining/scidata"):
                verify(results, require_groups=True)

    def test_backend_rejects_missing_or_unsuccessful_results(self):
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            with self.assertRaises(ValueError):
                verify_backend(results)
            for outcome in ("Passed", "NotExecuted", "Failed"):
                write_trx(results, {("BackendTests", "Check"): outcome})
                report = results / "test.trx"
                root = ET.parse(report).getroot()
                summary = ET.SubElement(root, "ResultSummary")
                counters = ET.SubElement(summary, "Counters", total="1", executed="1",
                                         passed="1", failed="0", notExecuted="0")
                ET.ElementTree(root).write(report)
                if outcome == "Passed":
                    verify_backend(results)
                    counters.set("notExecuted", "1")
                    ET.ElementTree(root).write(report)
                with self.assertRaises(ValueError):
                    verify_backend(results)

    def test_database_attributes_and_environment_require_traits(self):
        tests = Path(__file__).resolve().parents[1] / "tests"
        attribute = r"\[\s*(?:PostgresRequired|PostgresAcceptance|DisposableSpectralPreviewDatabase|FolderDeleteAcceptance)(?:Fact|Theory)\b"
        trait = r'Trait\s*\(\s*"RequiresPostgres"\s*,\s*"true"\s*\)'
        helpers = {"PostgresRequiredAttributes.cs", "MethodApiTestBase.cs", "ManagedSpectrumStorageTestFixture.cs"}
        classes = {}
        for path in sorted(tests.rglob("*.cs")):
            if {"bin", "obj"} & set(path.parts):
                continue
            source = path.read_text(encoding="utf-8-sig")
            if not re.search(attribute + "|FLOWPILOT_TEST_POSTGRES|" + trait, source):
                continue
            declarations = list(re.finditer(r"^public (?:sealed |abstract |partial )*class (\w+)", source, re.M))
            if path.name in helpers and not re.search(attribute, source):
                continue
            self.assertTrue(declarations, str(path))
            start = 0
            for index, declaration in enumerate(declarations):
                end = len(source)
                if index + 1 < len(declarations):
                    limit = declarations[index + 1].start()
                    end = max(source.rfind("}", declaration.end(), limit),
                              source.rfind(";", declaration.end(), limit)) + 1
                part = source[start:end]
                if re.search(attribute + "|FLOWPILOT_TEST_POSTGRES|" + trait, part):
                    classes.setdefault((path.parent, declaration[1]), []).append((path, part))
                start = end
        for (project, name), parts in classes.items():
            headers = "\n".join(source.split("class " + name, 1)[0].rsplit("}", 1)[-1] for _, source in parts)
            class_trait = re.search(trait, headers)
            if project.name == "Host.FunctionalTests":
                self.assertTrue(class_trait or any(re.search(trait, part) for _, part in parts), name)
                self.assertEqual(len(re.findall(r'Trait\s*\(\s*"PostgresIsolation"', headers)), 1, name)
            for path, source in parts:
                if "FLOWPILOT_TEST_POSTGRES" in source:
                    self.assertTrue(class_trait or re.search(attribute, source), str(path))
                for match in re.finditer(attribute, source):
                    prefix = source[:match.start()].rsplit("}", 1)[-1]
                    self.assertTrue(class_trait or re.search(trait, prefix), f"{path}:{source.count(chr(10), 0, match.start()) + 1}")

    def test_host_postgres_classes_have_valid_isolation_traits_and_collections(self):
        host_dir = Path(__file__).resolve().parent.parent / "tests" / "Host.FunctionalTests"
        allowed_groups = {"Exclusive", "Isolated", "WorkflowManagedSpectra"}
        seen_classes = {}
        for cs_file in sorted(host_dir.glob("*.cs")):
            text = cs_file.read_text(encoding="utf-8")
            if 'Trait("RequiresPostgres", "true")' not in text:
                continue
            class_match = re.search(r'public sealed(?: partial)? class (\w+)(?:\([^\n]*\))?(?:\s*:\s*[^\n]+)?\s*\{', text)
            if cs_file.name == "MethodEquationSpectrumApiTests.cs":
                class_match = re.search(r"public sealed class (MethodEquationSpectrumApiTests)", text)
            self.assertIsNotNone(class_match, f"Could not find class declaration in {cs_file.name}")
            cls_name = class_match.group(1)
            groups = re.findall(r'\[Trait\("PostgresIsolation",\s*"([^"]+)"\)\]', text)
            self.assertEqual(len(groups), 1, f"{cs_file.name} ({cls_name}) must declare exactly one PostgresIsolation trait, found {groups}")
            group = groups[0]
            self.assertIn(group, allowed_groups, f"{cs_file.name} ({cls_name}) has unknown PostgresIsolation group '{group}'")
            has_collection = bool(re.search(r'\[Collection\("Postgres"\)\]', text))
            if group == "Isolated":
                self.assertFalse(has_collection, f"{cs_file.name} ({cls_name}) is Isolated and must not use [Collection(\"Postgres\")]")
            else:
                self.assertTrue(has_collection, f"{cs_file.name} ({cls_name}) is {group} and must keep [Collection(\"Postgres\")]")
            seen_classes[cls_name] = group
        self.assertIn("WorkflowRunApiTests", seen_classes)
        self.assertEqual(seen_classes["WorkflowRunApiTests"], "Isolated")
        self.assertEqual(seen_classes["WorkflowRunExclusiveApiTests"], "Exclusive")
        self.assertEqual(seen_classes["WorkflowRunManagedSpectraApiTests"], "WorkflowManagedSpectra")

    def test_lane_partitions_are_disjoint_and_complete(self):
        self.assertEqual(EXCLUSIVE_REQUIRED_TESTS & PARALLEL_REQUIRED_TESTS, set())
        self.assertEqual(EXCLUSIVE_REQUIRED_TESTS | PARALLEL_REQUIRED_TESTS, REQUIRED_TESTS)
        self.assertEqual(EXCLUSIVE_GROUPS + PARALLEL_GROUPS, REQUIRED_GROUPS)
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            (results / "startup").mkdir()
            (results / "remaining" / "exclusive").mkdir(parents=True)
            write_trx(results / "startup", {STARTUP_TEST: "Passed"})
            write_trx(results / "remaining" / "exclusive", dict.fromkeys(EXCLUSIVE_REQUIRED_TESTS - {STARTUP_TEST}, "Passed"))
            self.assertEqual(
                verify(results, EXCLUSIVE_REQUIRED_TESTS, require_groups=True, required_groups=EXCLUSIVE_GROUPS),
                len(EXCLUSIVE_REQUIRED_TESTS),
            )
        with tempfile.TemporaryDirectory() as directory:
            results = Path(directory)
            for rel in PARALLEL_GROUPS:
                (results / rel).mkdir(parents=True)
            write_trx(results / "remaining" / "wfrun", {("WorkflowRunManagedSpectraApiTests", "Dummy"): "Passed"})
            write_trx(results / "remaining" / "isolated", {("WorkflowDefinitionApiTests", "PublishedRevisionFreezesTheOrderedPlanAcrossLayoutAndDraftEdits"): "Passed"})
            write_trx(results / "remaining" / "scidata", {("ManagedSpectrumStoragePhaseATests", "DuplicateChunkSameKeySameContentReturnsOriginalDurableAckIdempotently"): "Passed"})
            self.assertEqual(
                verify(results, PARALLEL_REQUIRED_TESTS, require_groups=True, required_groups=PARALLEL_GROUPS),
                3,
            )

    def test_invalid_lane_argument_fails_before_any_tools(self):
        wrapper = Path(__file__).with_name("check-postgres.sh")
        bash = shutil.which("bash")
        self.assertIsNotNone(bash, "bash is required for the PostgreSQL wrapper tests")
        result = subprocess.run([bash, wrapper, "--lane", "bogus"], capture_output=True, text=True, check=False)
        self.assertEqual(result.returncode, 1)
        self.assertIn("invalid --lane value", result.stderr)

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
