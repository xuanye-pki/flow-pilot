"""Summarize .trx test reports by class cumulative duration and slowest individual tests."""

import argparse
import json
import sys
import xml.etree.ElementTree as ET
from collections import defaultdict
from pathlib import Path


def parse_duration_seconds(raw):
    if not raw:
        return 0.0
    days = 0
    time_part = raw.strip()
    if "." in time_part:
        before_dot, after_dot = time_part.split(".", 1)
        if ":" not in before_dot:
            days = int(before_dot)
            time_part = after_dot
    hours_s, minutes_s, seconds_s = time_part.split(":")
    return days * 86400 + int(hours_s) * 3600 + int(minutes_s) * 60 + float(seconds_s)


def find_trx_files(targets):
    files = []
    seen = set()
    for target in targets:
        path = Path(target)
        if path.is_file() and path.suffix.lower() == ".trx":
            resolved = path.resolve()
            if resolved not in seen:
                seen.add(resolved)
                files.append(path)
        elif path.is_dir():
            for report in sorted(path.rglob("*.trx")):
                resolved = report.resolve()
                if resolved not in seen:
                    seen.add(resolved)
                    files.append(report)
        elif not path.exists():
            raise FileNotFoundError(f"TRX path does not exist: {path}")
    return files


def summarize(targets, top_n=30):
    files = find_trx_files(targets)
    class_stats = defaultdict(
        lambda: {"total": 0, "passed": 0, "failed": 0, "skipped": 0, "other": 0, "durationSeconds": 0.0}
    )
    entries = []
    totals = {"files": len(files), "total": 0, "passed": 0, "failed": 0, "skipped": 0, "other": 0, "durationSeconds": 0.0}

    for report in files:
        root = ET.parse(report).getroot()
        definitions = {}
        for test in root.findall("./{*}TestDefinitions/{*}UnitTest"):
            method = test.find("./{*}TestMethod")
            if method is None:
                continue
            full_class = method.get("className", "").split(",", 1)[0].strip()
            short_class = full_class.rsplit(".", 1)[-1]
            test_name = test.get("name") or method.get("name", "")
            definitions[test.get("id")] = (short_class, full_class, test_name)

        for result in root.findall("./{*}Results/{*}UnitTestResult"):
            test_id = result.get("testId")
            short_class, full_class, def_name = definitions.get(test_id, ("<unknown>", "<unknown>", result.get("testName", "")))
            display_name = result.get("testName") or def_name
            outcome = result.get("outcome", "Unknown")
            duration = parse_duration_seconds(result.get("duration"))

            bucket = class_stats[short_class]
            bucket["total"] += 1
            bucket["durationSeconds"] += duration
            totals["total"] += 1
            totals["durationSeconds"] += duration

            if outcome == "Passed":
                bucket["passed"] += 1
                totals["passed"] += 1
            elif outcome in ("Failed", "Error", "Timeout", "Aborted"):
                bucket["failed"] += 1
                totals["failed"] += 1
            elif outcome == "NotExecuted":
                bucket["skipped"] += 1
                totals["skipped"] += 1
            else:
                bucket["other"] += 1
                totals["other"] += 1

            entries.append(
                {
                    "className": short_class,
                    "fullClassName": full_class,
                    "testName": display_name,
                    "outcome": outcome,
                    "durationSeconds": round(duration, 6),
                    "file": report.name,
                }
            )

    classes = [
        {
            "className": name,
            "total": stats["total"],
            "passed": stats["passed"],
            "failed": stats["failed"],
            "skipped": stats["skipped"],
            "other": stats["other"],
            "durationSeconds": round(stats["durationSeconds"], 6),
        }
        for name, stats in sorted(
            class_stats.items(),
            key=lambda item: (-item[1]["durationSeconds"], item[0]),
        )
    ]
    slowest = sorted(entries, key=lambda item: (-item["durationSeconds"], item["testName"]))[:top_n]
    totals["durationSeconds"] = round(totals["durationSeconds"], 6)
    return {"totals": totals, "classes": classes, "slowest": slowest}


def format_text(summary, top_n):
    t = summary["totals"]
    lines = [
        f"TRX files: {t['files']} | Total: {t['total']} | Passed: {t['passed']} | "
        f"Failed: {t['failed']} | Skipped: {t['skipped']} | Other: {t['other']} | "
        f"Cumulative: {t['durationSeconds']:.3f}s",
        "",
        "Per-class cumulative duration (descending):",
        f"{'Class':<48} {'Total':>5} {'Pass':>5} {'Fail':>5} {'Skip':>5} {'Seconds':>9}",
        "-" * 83,
    ]
    for row in summary["classes"]:
        lines.append(
            f"{row['className']:<48} {row['total']:>5} {row['passed']:>5} {row['failed']:>5} "
            f"{row['skipped']:>5} {row['durationSeconds']:>9.3f}"
        )
    lines.extend([
        "",
        f"Slowest {min(top_n, len(summary['slowest']))} individual tests:",
        f"{'Seconds':>9}  {'Outcome':<12} Test",
        "-" * 83,
    ])
    for item in summary["slowest"]:
        lines.append(f"{item['durationSeconds']:>9.3f}  {item['outcome']:<12} {item['testName']}")
    return "\n".join(lines)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", nargs="+", help="TRX files or directories to scan recursively.")
    parser.add_argument("--top", type=int, default=30, help="Number of slowest tests to report (default: 30).")
    parser.add_argument("--json", action="store_true", help="Emit JSON instead of formatted text.")
    args = parser.parse_args(argv)
    try:
        summary = summarize(args.paths, top_n=args.top)
    except (OSError, ValueError, ET.ParseError) as error:
        sys.exit(f"summarize_trx: {error}")
    if args.json:
        print(json.dumps(summary, indent=2, ensure_ascii=False))
    else:
        print(format_text(summary, args.top))


if __name__ == "__main__":
    main()
