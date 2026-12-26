import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

from summarize_trx import format_text, parse_duration_seconds, summarize


def write_sample_trx(path, rows):
    root = ET.Element("TestRun", xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
    definitions = ET.SubElement(root, "TestDefinitions")
    results = ET.SubElement(root, "Results")
    for i, (class_name, test_name, outcome, duration) in enumerate(rows):
        qualified = f"FlowPilot.Tests.Host.{class_name}"
        test = ET.SubElement(definitions, "UnitTest", id=str(i), name=test_name)
        ET.SubElement(test, "TestMethod", className=f"{qualified}, Host.FunctionalTests", name=f"{qualified}.{test_name}")
        ET.SubElement(results, "UnitTestResult", testId=str(i), testName=f"{qualified}.{test_name}", outcome=outcome, duration=duration)
    ET.ElementTree(root).write(path, encoding="utf-8")


class SummarizeTrxTests(unittest.TestCase):
    def test_parse_duration_seconds(self):
        self.assertAlmostEqual(parse_duration_seconds("00:01:02.5000000"), 62.5)
        self.assertAlmostEqual(parse_duration_seconds("1.00:00:03.2500000"), 86403.25)
        self.assertEqual(parse_duration_seconds(""), 0.0)

    def test_aggregates_classes_counts_outcomes_and_limits_top_n(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "sub").mkdir()
            write_sample_trx(
                root / "a.trx",
                [
                    ("ClassSlow", "TestA", "Passed", "00:00:05.5000000"),
                    ("ClassSlow", "TestB", "Failed", "00:00:04.5000000"),
                    ("ClassFast", "TestC", "NotExecuted", "00:00:00.0000000"),
                ],
            )
            write_sample_trx(
                root / "sub" / "b.trx",
                [
                    ("ClassFast", "TestD", "Passed", "00:00:02.0000000"),
                ],
            )

            summary = summarize([root], top_n=2)
            self.assertEqual(summary["totals"]["files"], 2)
            self.assertEqual(summary["totals"]["total"], 4)
            self.assertEqual(summary["totals"]["passed"], 2)
            self.assertEqual(summary["totals"]["failed"], 1)
            self.assertEqual(summary["totals"]["skipped"], 1)
            self.assertAlmostEqual(summary["totals"]["durationSeconds"], 12.0)

            self.assertEqual([c["className"] for c in summary["classes"]], ["ClassSlow", "ClassFast"])
            self.assertAlmostEqual(summary["classes"][0]["durationSeconds"], 10.0)
            self.assertEqual(summary["classes"][0]["failed"], 1)
            self.assertEqual(summary["classes"][1]["skipped"], 1)

            self.assertEqual(len(summary["slowest"]), 2)
            self.assertTrue(summary["slowest"][0]["testName"].endswith("ClassSlow.TestA"))
            self.assertTrue(summary["slowest"][1]["testName"].endswith("ClassSlow.TestB"))

            rendered = format_text(summary, top_n=2)
            self.assertIn("ClassSlow", rendered)
            self.assertIn("Slowest 2 individual tests:", rendered)

    def test_empty_directory_returns_zero_totals(self):
        with tempfile.TemporaryDirectory() as directory:
            summary = summarize([directory])
            self.assertEqual(summary["totals"]["files"], 0)
            self.assertEqual(summary["totals"]["total"], 0)
            self.assertEqual(summary["classes"], [])
            self.assertEqual(summary["slowest"], [])


if __name__ == "__main__":
    unittest.main()
