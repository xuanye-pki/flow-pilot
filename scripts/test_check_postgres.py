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


DB_ATTRIBUTE = r"(?:PostgresRequired|PostgresAcceptance|DisposableSpectralPreviewDatabase|FolderDeleteAcceptance)(?:Fact|Theory)(?:Attribute)?"
DB_SIGNAL = re.compile(r"\[[^\]]*" + DB_ATTRIBUTE + r"\b|FLOWPILOT_TEST_POSTGRES|RequiresPostgres|PostgresIsolation")
CLASS = re.compile(r"^public (?:sealed |abstract |partial )*class (\w+)\b[^{;]*\{", re.M)
TRAIT = re.compile(r'\[Trait\s*\(\s*"(RequiresPostgres|PostgresIsolation)"\s*,\s*"(\w+)"\s*\)\s*\]')
ATTRIBUTE = re.compile(r"\[\s*" + DB_ATTRIBUTE + r"\s*\]")
COLLECTION = re.compile(r'\[Collection\s*\(\s*"Postgres"\s*\)\s*\]')
HELPERS = {
    ("TestSupport", "PostgresRequiredAttributes.cs"),
    ("Host.FunctionalTests", "MethodApiTestBase.cs"),
    ("ScientificData.Tests", "ManagedSpectrumStorageTestFixture.cs"),
}


def test_sources():
    tests = Path(__file__).resolve().parents[1] / "tests"
    for path in sorted(tests.rglob("*.cs")):
        if not {"bin", "obj"} & set(path.parts):
            yield path, path.read_text(encoding="utf-8-sig")


def database_classes(sources):
    classes = {}
    partial_keys = set()
    for path, source in sources:
        if not DB_SIGNAL.search(source):
            continue
        if (path.parent.name, path.name) in HELPERS and not re.search(
            r"RequiresPostgres|PostgresIsolation|\[[^\]]*" + DB_ATTRIBUTE, source
        ):
            continue
        unsupported = f"{path}: use top-level public classes and one database attribute per bracket"
        # Keep offsets while ignoring braces in comments and strings.
        tokens = re.compile(
            r'//[^\n]*|/\*.*?\*/|""".*?"""|@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|'
            r"'(?:\\.|[^'\\])*'",
            flags=re.S,
        )
        source = tokens.sub(lambda m: " " * len(m[0]) if m[0].startswith("/") else m[0], source)
        masked = tokens.sub(lambda m: " " * len(m[0]), source)
        namespace = re.search(r"\bnamespace\s+([\w.]+)\s*;", masked)
        declarations = list(CLASS.finditer(masked))
        if not declarations or re.search(r"\bnamespace\s+[\w.]+\s*\{", masked):
            raise AssertionError(unsupported)
        start = 0
        for declaration in declarations:
            depth = 1
            for brace in re.finditer(r"[{}]", masked[declaration.end():]):
                depth += 1 if brace[0] == "{" else -1
                if not depth:
                    break
            if depth or declaration.start() < start:
                raise AssertionError(unsupported)
            end = declaration.end() + brace.end()
            header = source[start:declaration.start()]
            body = source[declaration.end():end]
            if DB_SIGNAL.search(
                TRAIT.sub("", header) + source[declaration.start():declaration.end()]
            ):
                raise AssertionError(unsupported)
            remaining = ATTRIBUTE.sub("", TRAIT.sub("", body))
            if DB_SIGNAL.search(remaining.replace("FLOWPILOT_TEST_POSTGRES", "")) or re.search(
                r'\[\s*Collection\b[^\]]*"Postgres"', COLLECTION.sub("", header)
            ):
                raise AssertionError(unsupported)
            prefix = re.sub(r"^public sealed class \w+;\s*", "", masked[start:declaration.start()], flags=re.M)
            if re.search(r"\b(?:class|struct|record|interface)\s+\w+", prefix):
                raise AssertionError(unsupported)
            key = (path.parent, namespace[1] if namespace else "", declaration[1])
            partial = "partial " in declaration[0]
            if key in classes and (not partial or key not in partial_keys):
                raise AssertionError(unsupported)
            if partial:
                partial_keys.add(key)
            classes.setdefault(key, []).append((path, header, body))
            start = end
        if DB_SIGNAL.search(source[start:]):
            raise AssertionError(unsupported)
    return classes


def require_database_traits(classes):
    for (project, _, name), parts in classes.items():
        headers = "\n".join(header for _, header, _ in parts)
        traits = TRAIT.findall(headers)
        marked = ("RequiresPostgres", "true") in traits
        if any(key == "RequiresPostgres" and value != "true" for key, value in traits):
            raise AssertionError(f"{name}: expected RequiresPostgres=true")
        # These mixed suites also contain ordinary backend tests. A class trait would move them.
        mixed = (project.name, name) in {
            ("Host.FunctionalTests", "PostgresMigrationTests"),
            ("Host.FunctionalTests", "SignalRHubIntegrationTests"),
            ("ScientificData.Tests", "ManagedSpectrumStorageCrashWindowTests"),
            ("ScientificData.Tests", "ManagedSpectrumStoragePhaseCTests"),
        }
        if mixed and not marked:
            for path, _, body in parts:
                for match in ATTRIBUTE.finditer(body):
                    preceding = body[:match.start()].rstrip().splitlines()[-1:]
                    if not preceding or not re.fullmatch(
                        r'\[Trait\("RequiresPostgres",\s*"true"\)\]', preceding[0].strip()
                    ):
                        raise AssertionError(f"{path}: database method requires RequiresPostgres")
                if "FLOWPILOT_TEST_POSTGRES" in body and not ATTRIBUTE.search(body):
                    raise AssertionError(f"{path}: missing RequiresPostgres")
            marked = any(ATTRIBUTE.search(body) for _, _, body in parts)
        for path, _, body in parts:
            if ATTRIBUTE.search(body) or "FLOWPILOT_TEST_POSTGRES" in body or (
                project.name == "Host.FunctionalTests" and TRAIT.search(body)
            ):
                if not marked:
                    raise AssertionError(f"{path}: {name} requires class-level RequiresPostgres")
        if marked and project.name == "Host.FunctionalTests":
            if sum(key == "PostgresIsolation" for key, _ in traits) != 1:
                raise AssertionError(f"{name}: expected exactly one PostgresIsolation")


def require_host_collections(classes):
    allowed = {"Exclusive", "Isolated", "WorkflowManagedSpectraA", "WorkflowManagedSpectraB"}
    seen = {}
    for (project, _, name), parts in classes.items():
        if project.name != "Host.FunctionalTests":
            continue
        headers = "\n".join(header for _, header, _ in parts)
        groups = [value for key, value in TRAIT.findall(headers) if key == "PostgresIsolation"]
        if not groups:
            continue
        if len(groups) != 1 or groups[0] not in allowed:
            raise AssertionError(f"{name}: invalid PostgresIsolation {groups}")
        if bool(COLLECTION.search(headers)) != (groups[0] != "Isolated"):
            raise AssertionError(f"{name}: incorrect Postgres collection")
        seen[name] = groups[0]
    return seen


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
        require_database_traits(database_classes(test_sources()))

    def test_host_postgres_classes_have_valid_isolation_traits_and_collections(self):
        seen_classes = require_host_collections(database_classes(test_sources()))
        self.assertEqual(seen_classes["WorkflowRunApiTests"], "Isolated")
        self.assertEqual(seen_classes["WorkflowRunExclusiveApiTests"], "Exclusive")
        for shard in "AB":
            self.assertEqual(seen_classes["WorkflowRunManagedSpectraApiTests" + shard], "WorkflowManagedSpectra" + shard)

    def test_invalid_database_classifications(self):
        host = Path("Host.FunctionalTests/Example.cs")
        other = Path("Other.Tests/Example.cs")
        required = '[Trait("RequiresPostgres", "true")]'
        isolated = '[Trait("PostgresIsolation", "Isolated")]'
        declaration = "public sealed class Example"
        method = "[PostgresRequiredFact] public void Run() {}"
        example = f"{declaration} {{ {method} }}"
        valid = f"{required}\n{isolated}\n{example}"
        for case, path, source, error in [
            ("a", other, example, "RequiresPostgres"),
            ("b", host, f"{required}\n{example}", "PostgresIsolation"),
            ("c", host, f"{isolated}\n{valid}", "PostgresIsolation"),
            ("d", host, f"{isolated}\n{declaration} {{ {required} {method} }}", "RequiresPostgres"),
            ("e", other, f'{declaration} {{ string value = Environment.GetEnvironmentVariable("FLOWPILOT_TEST_POSTGRES"); }}', "RequiresPostgres"),
            ("f1", host, f'[Collection("Postgres")]\n{valid}', "collection"),
            ("f2", host, valid.replace("Isolated", "Exclusive"), "collection"),
            ("g", host, f"namespace X {{\n    {example}\n}}", "top-level"),
            ("comment", other, f"// {required}\n{example}", "RequiresPostgres"),
            ("unrecognized", other, f"internal sealed class Example {{ {method} }}", "top-level"),
            ("shared", host, f"{valid}\npublic sealed class Other {{ {method} }}", "RequiresPostgres"),
            ("mixed", host, f"{isolated}\n{example.replace('Example', 'PostgresMigrationTests')}", "RequiresPostgres"),
            ("h", host, f'[{required[1:-1]}, {isolated[1:-1]}]\n{example}', "one database attribute"),
        ]:
            with self.subTest(case=case), self.assertRaisesRegex(AssertionError, error):
                classes = database_classes([(path, source)])
                require_database_traits(classes)
                require_host_collections(classes)

    def test_partial_database_class_combines_attributes_across_files(self):
        sources = [
            (Path("Host.FunctionalTests/A.cs"), '[Trait("RequiresPostgres", "true")]\n'
             '[Trait("PostgresIsolation", "Isolated")]\npublic sealed partial class Example {}'),
            (Path("Host.FunctionalTests/B.cs"), "public sealed partial class Example {\n"
             "    [PostgresRequiredFact] public void Run() {}\n}"),
        ]
        classes = database_classes(sources)
        require_database_traits(classes)
        self.assertEqual(require_host_collections(classes), {"Example": "Isolated"})

    def test_only_database_class_in_shared_file_requires_traits(self):
        source = """public sealed class Plain { [Fact] public void Run() {} }
[Trait("RequiresPostgres", "true")]
[Trait("PostgresIsolation", "Isolated")]
public sealed class Database { [PostgresRequiredFact] public void Run() {} }
"""
        classes = database_classes([(Path("Host.FunctionalTests/Shared.cs"), source)])
        require_database_traits(classes)
        self.assertEqual(require_host_collections(classes), {"Database": "Isolated"})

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
            for shard in "ab":
                write_trx(results / "remaining" / ("wfrun_" + shard), {("WorkflowRunManagedSpectraApiTests" + shard.upper(), "Dummy"): "Passed"})
            write_trx(results / "remaining" / "isolated", {("WorkflowDefinitionApiTests", "PublishedRevisionFreezesTheOrderedPlanAcrossLayoutAndDraftEdits"): "Passed"})
            write_trx(results / "remaining" / "scidata", {("ManagedSpectrumStoragePhaseATests", "DuplicateChunkSameKeySameContentReturnsOriginalDurableAckIdempotently"): "Passed"})
            self.assertEqual(
                verify(results, PARALLEL_REQUIRED_TESTS, require_groups=True, required_groups=PARALLEL_GROUPS),
                4,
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
