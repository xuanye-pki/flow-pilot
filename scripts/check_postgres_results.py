"""Reject a green .NET run without the required PostgreSQL acceptance evidence."""

import argparse
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


# These exercised paths span two projects and two CI lanes. This gate cannot succeed with an empty or unrelated filter.
STARTUP_TEST = ("ProductionProgramSmokeTests", "PersistsWorkflowDraftAcrossProductionProgramRestart")
SPECTRAL_PREVIEW_TEST = ("MethodAcquisitionEndToEndTests", "SpectralFilterPreviewRepeatsFromTheSavedDraftAndSealedSpectrumAfterServerRestart")
EXCLUSIVE_REQUIRED_TESTS = {
    ("PostgresMigrationTests", "MigrationsIdempotentlyCreateS1SchemasTablesAndConstraints"),
    ("WorkflowEndToEndTests", "V1FullStackRunProducesChiantiColourIntensityAndFreezesRevisionAcrossMethodAndDraftChanges"),
    ("S1FaultGatesAndMultiProcessTests", "ManagedSelectionRecoversOnlyTheOriginalInstrumentAndPreselectsAfterIdleRestart"),
    ("MethodRevisionSelectionApiTests", "WorkflowKeepsPublishedV1AcquisitionAndIndependentProcessingAcrossV2AndServerRestarts"),
    SPECTRAL_PREVIEW_TEST,
    STARTUP_TEST,
}
PARALLEL_REQUIRED_TESTS = {
    ("WorkflowDefinitionApiTests", "PublishedRevisionFreezesTheOrderedPlanAcrossLayoutAndDraftEdits"),
    ("ManagedSpectrumStoragePhaseATests", "DuplicateChunkSameKeySameContentReturnsOriginalDurableAckIdempotently"),
}
REQUIRED_TESTS = EXCLUSIVE_REQUIRED_TESTS | PARALLEL_REQUIRED_TESTS
EXCLUSIVE_GROUPS = (
    "startup",
    "remaining/exclusive",
)
PARALLEL_GROUPS = (
    "remaining/wfrun_a",
    "remaining/wfrun_b",
    "remaining/isolated",
    "remaining/scidata",
)
REQUIRED_GROUPS = EXCLUSIVE_GROUPS + PARALLEL_GROUPS


def verify_backend(results_dir):
    total = 0
    for report in results_dir.rglob("*.trx"):
        root = ET.parse(report).getroot()
        counters = root.find("./{*}ResultSummary/{*}Counters")
        results = root.findall("./{*}Results/{*}UnitTestResult")
        # VSTest can reuse a testId for distinct xUnit theory rows.
        if any(result.get("outcome") != "Passed" for result in results):
            raise ValueError(f"Unsuccessful backend tests in {report.name}")
        count = len(results)
        if counters is None or not count or any(
            counters.get(key) != str(value)
            for key, value in {"total": count, "passed": count, "executed": count,
                               "notExecuted": 0, "failed": 0}.items()
        ):
            raise ValueError(f"Unexpected backend counters in {report.name}")
        total += count
    if not total:
        raise ValueError("No backend tests executed")
    print(f"Backend: {total} passed, 0 skipped, 0 failed")


def verify(results_dir, expected=REQUIRED_TESTS, *, fail_on_any_unsuccessful=True, require_groups=False, required_groups=REQUIRED_GROUPS):
    observed = {}
    seen_in_file = set()
    seen_across_files = {}
    duplicates = []
    skipped = []
    failed = []
    total_executed = 0

    for report in sorted(results_dir.rglob("*.trx")):
        root = ET.parse(report).getroot()
        definitions = {
            test.get("id"): (
                method.get("className", "").split(",", 1)[0].rsplit(".", 1)[-1],
                method.get("name", "").rsplit(".", 1)[-1],
                method.get("className", "").split(",", 1)[0].strip(),
            )
            for test in root.findall("./{*}TestDefinitions/{*}UnitTest")
            if (method := test.find("./{*}TestMethod")) is not None
        }
        report_key = str(report.resolve())
        for result in root.findall("./{*}Results/{*}UnitTestResult"):
            test_id = result.get("testId")
            info = definitions.get(test_id)
            test = (info[0], info[1]) if info else None
            full_class = info[2] if info else "<unknown>"
            outcome = result.get("outcome")
            display = result.get("testName") or (".".join(test) if test else "<unknown>")
            total_executed += 1
            file_exec_key = (report_key, test_id)
            if file_exec_key in seen_in_file:
                duplicates.append(f"{display} (duplicate testId in {report.name})")
            else:
                seen_in_file.add(file_exec_key)
            # Track (full_class, display) across distinct TRX files to catch group overlap.
            # Within one file, xUnit truncates long Theory testNames with '···', so testId is authoritative.
            cross_key = (full_class, display)
            previous_file = seen_across_files.get(cross_key)
            if previous_file is not None and previous_file != report_key:
                duplicates.append(f"{display} ({Path(previous_file).name} & {report.name})")
            else:
                seen_across_files.setdefault(cross_key, report_key)
            if test in expected:
                observed.setdefault(test, set()).add(outcome)
            if outcome == "NotExecuted":
                skipped.append(display)
            elif outcome != "Passed":
                failed.append(f"{display} ({outcome})")

    if fail_on_any_unsuccessful and (skipped or failed or duplicates):
        details = []
        if skipped:
            details.append(f"skipped ({len(skipped)}): " + ", ".join(sorted(skipped)[:10]))
        if failed:
            details.append(f"unsuccessful ({len(failed)}): " + ", ".join(sorted(failed)[:10]))
        if duplicates:
            details.append(f"duplicate ({len(duplicates)}): " + ", ".join(sorted(duplicates)[:10]))
        raise ValueError("Unexpected test results: " + "; ".join(details))

    if require_groups:
        empty_groups = []
        for rel in required_groups:
            group_dir = results_dir / rel
            if not group_dir.is_dir():
                empty_groups.append(rel)
                continue
            group_count = 0
            for report in group_dir.rglob("*.trx"):
                root = ET.parse(report).getroot()
                group_count += len(root.findall("./{*}Results/{*}UnitTestResult"))
            if group_count == 0:
                empty_groups.append(rel)
        if empty_groups:
            raise ValueError("Missing or empty PostgreSQL test groups: " + ", ".join(empty_groups))

    missing = sorted(test for test in expected if observed.get(test) != {"Passed"})
    if missing:
        raise ValueError("Missing, skipped, or unsuccessful required tests: " + ", ".join(".".join(test) for test in missing))
    return total_executed


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path)
    parser.add_argument("--startup-only", action="store_true")
    parser.add_argument("--require-groups", action="store_true")
    parser.add_argument("--lane", choices=("all", "exclusive", "parallel"), default="all")
    args = parser.parse_args()
    if args.startup_only:
        expected = {STARTUP_TEST}
        groups = ("startup",)
    elif args.lane == "exclusive":
        expected = EXCLUSIVE_REQUIRED_TESTS
        groups = EXCLUSIVE_GROUPS
    elif args.lane == "parallel":
        expected = PARALLEL_REQUIRED_TESTS
        groups = PARALLEL_GROUPS
    else:
        expected = REQUIRED_TESTS
        groups = REQUIRED_GROUPS
    try:
        total = verify(args.results, expected, require_groups=args.require_groups, required_groups=groups)
    except (OSError, ValueError, ET.ParseError) as error:
        sys.exit(f"PostgreSQL acceptance: {error}")
    print(f"PostgreSQL acceptance ({args.lane}): {len(expected)} required coverage markers passed ({total} total results).")
