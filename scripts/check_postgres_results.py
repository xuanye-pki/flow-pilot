"""Reject a green .NET run without the required PostgreSQL acceptance evidence."""

import argparse
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


# These exercised paths span two projects. This gate cannot succeed with an empty or unrelated filter.
STARTUP_TEST = ("ProductionProgramSmokeTests", "PersistsWorkflowDraftAcrossProductionProgramRestart")
SPECTRAL_PREVIEW_TEST = ("MethodAcquisitionEndToEndTests", "SpectralFilterPreviewRepeatsFromTheSavedDraftAndSealedSpectrumAfterServerRestart")
REQUIRED_TESTS = {
    ("PostgresMigrationTests", "MigrationsIdempotentlyCreateS1SchemasTablesAndConstraints"),
    ("WorkflowDefinitionApiTests", "PublishedRevisionFreezesTheOrderedPlanAcrossLayoutAndDraftEdits"),
    ("WorkflowEndToEndTests", "V1FullStackRunProducesChiantiColourIntensityAndFreezesRevisionAcrossMethodAndDraftChanges"),
    ("S1FaultGatesAndMultiProcessTests", "ManagedSelectionRecoversOnlyTheOriginalInstrumentAndPreselectsAfterIdleRestart"),
    ("ManagedSpectrumStoragePhaseATests", "DuplicateChunkSameKeySameContentReturnsOriginalDurableAckIdempotently"),
    ("MethodRevisionSelectionApiTests", "WorkflowKeepsPublishedV1AcquisitionAndIndependentProcessingAcrossV2AndServerRestarts"),
    SPECTRAL_PREVIEW_TEST,
    STARTUP_TEST,
}


def verify(results_dir, expected=REQUIRED_TESTS, *, fail_on_any_unsuccessful=True):
    observed = {}
    skipped = []
    failed = []
    for report in results_dir.rglob("*.trx"):
        root = ET.parse(report).getroot()
        definitions = {
            test.get("id"): (
                method.get("className", "").split(",", 1)[0].rsplit(".", 1)[-1],
                method.get("name", "").rsplit(".", 1)[-1],
            )
            for test in root.findall("./{*}TestDefinitions/{*}UnitTest")
            if (method := test.find("./{*}TestMethod")) is not None
        }
        for result in root.findall("./{*}Results/{*}UnitTestResult"):
            test = definitions.get(result.get("testId"))
            outcome = result.get("outcome")
            display = result.get("testName") or (".".join(test) if test else "<unknown>")
            if test in expected:
                observed.setdefault(test, set()).add(outcome)
            if outcome == "NotExecuted":
                skipped.append(display)
            elif outcome != "Passed":
                failed.append(f"{display} ({outcome})")
    if fail_on_any_unsuccessful and (skipped or failed):
        details = []
        if skipped:
            details.append(f"skipped ({len(skipped)}): " + ", ".join(sorted(skipped)[:10]))
        if failed:
            details.append(f"unsuccessful ({len(failed)}): " + ", ".join(sorted(failed)[:10]))
        raise ValueError("Unexpected non-passing test results: " + "; ".join(details))
    missing = sorted(test for test in expected if observed.get(test) != {"Passed"})
    if missing:
        raise ValueError("Missing, skipped, or unsuccessful required tests: " + ", ".join(".".join(test) for test in missing))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path)
    parser.add_argument("--startup-only", action="store_true")
    args = parser.parse_args()
    expected = {STARTUP_TEST} if args.startup_only else REQUIRED_TESTS
    try:
        verify(args.results, expected)
    except (OSError, ValueError, ET.ParseError) as error:
        sys.exit(f"PostgreSQL acceptance: {error}")
    print(f"PostgreSQL acceptance: {len(expected)} required coverage markers passed.")
