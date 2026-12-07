#!/usr/bin/env python3
"""Runs scripts/perf/PerfBench scenarios and gates deterministic allocations & rolling timings against a baseline JSON.

Exit codes (bisect-friendly):
  0   All metrics within budget (or baseline saved)
  1   Regression detected above configured fail threshold
  125 Build or environment failure (git bisect skip)
"""
from __future__ import annotations

import argparse
import json
import os
import statistics
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PERF_PROJECT = ROOT / "scripts" / "perf" / "PerfBench" / "PerfBench.csproj"
BENCH_JSONL = ROOT / "artifacts" / "perf" / "bench.jsonl"
DEFAULT_BASELINE = ROOT / "scripts" / "bench" / "perf-baseline.json"

DEFAULT_SCENARIOS = ["charges", "equip-churn", "save-flush", "coop-4p", "stats"]
FULL_SCENARIOS = ["charges", "equip-churn", "save-flush", "coop-4p", "stats", "sweep", "planner"]

ALLOC_UNITS = {"B", "KB", "MB"}
TIME_UNITS = {"ns", "us", "µs", "ms", "ms/s"}
EXACT_ZERO_METRICS = {("save-flush", "idle dirty flushes")}


def metric_key(scenario: str, metric: str) -> str:
    return f"{scenario}::{metric}"


def classify_unit(unit: str) -> str:
    u = unit.strip()
    if u in ALLOC_UNITS or "B" in u:
        return "alloc"
    if u in TIME_UNITS or "s" in u:
        return "time"
    return "other"


def run_perfbench_scenario(scenario: str, label: str, no_build: bool = True) -> list[dict]:
    env = os.environ.copy()
    env["Game_PERF_LABEL"] = label
    env.setdefault("Game_PERF_SECONDS", "2")
    cmd = ["dotnet", "run", "-c", "Release"]
    if no_build:
        cmd.append("--no-build")
    cmd.extend(["--project", str(PERF_PROJECT), "--", scenario])
    proc = subprocess.run(cmd, cwd=ROOT, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace")
    if proc.returncode != 0:
        raise RuntimeError(f"PerfBench {scenario} exited {proc.returncode}:\n{proc.stderr}\n{proc.stdout}")

    rows: list[dict] = []
    if BENCH_JSONL.is_file():
        with BENCH_JSONL.open("r", encoding="utf-8", errors="replace") as fh:
            for line in fh:
                line = line.strip()
                if not line:
                    continue
                try:
                    rec = json.loads(line)
                except json.JSONDecodeError:
                    continue
                if rec.get("label") == label and rec.get("scenario") == scenario:
                    rows.append(rec)
    return rows


def collect_metrics(scenarios: list[str], repeats: int, no_build: bool) -> dict[str, dict]:
    by_key_values: dict[str, list[float]] = {}
    by_key_meta: dict[str, dict] = {}
    stamp = int(time.time() * 1000)
    for rep in range(repeats):
        label = f"bench-{stamp}-r{rep}"
        for scenario in scenarios:
            rows = run_perfbench_scenario(scenario, label=label, no_build=no_build)
            if not rows:
                raise RuntimeError(f"PerfBench {scenario} produced no JSONL records for label {label}")
            for row in rows:
                key = metric_key(row["scenario"], row["metric"])
                by_key_values.setdefault(key, []).append(float(row["value"]))
                by_key_meta[key] = {"scenario": row["scenario"], "metric": row["metric"], "unit": row.get("unit", "")}

    aggregated: dict[str, dict] = {}
    for key, vals in sorted(by_key_values.items()):
        meta = by_key_meta[key]
        aggregated[key] = {
            "scenario": meta["scenario"],
            "metric": meta["metric"],
            "unit": meta["unit"],
            "value": round(statistics.median(vals), 3),
            "samples": vals,
        }
    return aggregated


def compare_metrics(
    current: dict[str, dict],
    baseline: dict[str, dict],
    alloc_fail_pct: float = 8.0,
    alloc_warn_pct: float = 3.0,
    time_fail_pct: float = 40.0,
    time_warn_pct: float = 20.0,
    alloc_only: bool = False,
) -> dict:
    regressions: list[dict] = []
    warnings: list[dict] = []
    comparisons: list[dict] = []

    for key, cur in sorted(current.items()):
        sc, metric, unit, val = cur["scenario"], cur["metric"], cur["unit"], float(cur["value"])
        if (sc, metric) in EXACT_ZERO_METRICS and val != 0:
            regressions.append({"key": key, "reason": f"must be 0, got {val}", "current": val, "baseline": 0.0, "delta_pct": None})
            continue
        if key not in baseline:
            comparisons.append({"key": key, "current": val, "baseline": None, "delta_pct": None, "unit": unit, "status": "new"})
            continue

        base_val = float(baseline[key]["value"])
        kind = classify_unit(unit)
        # Ignore tiny absolute noise on sub-1-unit metrics (e.g. 0.01 KB vs 0.02 KB).
        if base_val <= 0:
            delta_pct = 0.0 if val <= 0 else 100.0
        else:
            delta_pct = ((val - base_val) / base_val) * 100.0

        status = "ok"
        if kind == "alloc":
            abs_delta = val - base_val
            tiny_noise = (unit == "B" and abs_delta < 64) or (unit == "KB" and abs_delta < 1.0) or (unit == "MB" and abs_delta < 0.05)
            if not tiny_noise and delta_pct > alloc_fail_pct:
                status = "fail"
                regressions.append({"key": key, "kind": kind, "unit": unit, "baseline": base_val, "current": val, "delta_pct": round(delta_pct, 2)})
            elif not tiny_noise and delta_pct > alloc_warn_pct:
                status = "warn"
                warnings.append({"key": key, "kind": kind, "unit": unit, "baseline": base_val, "current": val, "delta_pct": round(delta_pct, 2)})
        elif kind == "time" and not alloc_only:
            if delta_pct > time_fail_pct:
                status = "fail"
                regressions.append({"key": key, "kind": kind, "unit": unit, "baseline": base_val, "current": val, "delta_pct": round(delta_pct, 2)})
            elif delta_pct > time_warn_pct:
                status = "warn"
                warnings.append({"key": key, "kind": kind, "unit": unit, "baseline": base_val, "current": val, "delta_pct": round(delta_pct, 2)})

        comparisons.append({
            "key": key,
            "unit": unit,
            "baseline": base_val,
            "current": val,
            "delta_pct": round(delta_pct, 2),
            "status": status,
        })

    return {
        "ok": len(regressions) == 0,
        "regressions": regressions,
        "warnings": warnings,
        "comparisons": comparisons,
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--scenarios", default=",".join(DEFAULT_SCENARIOS), help="comma-separated PerfBench scenarios (or 'full')")
    parser.add_argument("--repeats", type=int, default=1, help="runs per scenario to take median of (default 1)")
    parser.add_argument("--baseline", type=Path, default=DEFAULT_BASELINE)
    parser.add_argument("--save-baseline", action="store_true", help="write measured metrics to --baseline and exit 0")
    parser.add_argument("--build", action="store_true", help="build PerfBench before running (default assumes already built or builds if missing)")
    parser.add_argument("--alloc-only", action="store_true", help="gate only deterministic allocation metrics + zero-write invariants")
    parser.add_argument("--alloc-fail-pct", type=float, default=8.0)
    parser.add_argument("--alloc-warn-pct", type=float, default=3.0)
    parser.add_argument("--time-fail-pct", type=float, default=40.0)
    parser.add_argument("--time-warn-pct", type=float, default=20.0)
    parser.add_argument("--json-out", type=Path, default=None)
    args = parser.parse_args(argv)

    scenarios = FULL_SCENARIOS if args.scenarios.strip().lower() == "full" else [
        s.strip() for s in args.scenarios.split(",") if s.strip()
    ]

    dll = ROOT / "scripts" / "perf" / "PerfBench" / "bin" / "Release" / "net10.0" / "perfbench.dll"
    if args.build or not dll.is_file():
        build = subprocess.run(
            ["dotnet", "build", str(PERF_PROJECT), "-c", "Release", "-p:Precompile=false", "--nologo", "-v:m"],
            cwd=ROOT, capture_output=True, text=True, encoding="utf-8", errors="replace",
        )
        if build.returncode != 0:
            print(build.stdout, file=sys.stderr)
            print(build.stderr, file=sys.stderr)
            return 125

    try:
        current = collect_metrics(scenarios, repeats=max(1, args.repeats), no_build=True)
    except Exception as exc:
        print(f"[perf_gate] ERROR: {exc}", file=sys.stderr)
        return 125

    if args.save_baseline:
        args.baseline.parent.mkdir(parents=True, exist_ok=True)
        payload = {"version": 1, "scenarios": scenarios, "metrics": current}
        args.baseline.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
        print(f"[perf_gate] Saved baseline ({len(current)} metrics) -> {args.baseline}")
        return 0

    baseline_metrics: dict[str, dict] = {}
    if args.baseline.is_file():
        baseline_metrics = json.loads(args.baseline.read_text(encoding="utf-8")).get("metrics", {})

    report = compare_metrics(
        current,
        baseline_metrics,
        alloc_fail_pct=args.alloc_fail_pct,
        alloc_warn_pct=args.alloc_warn_pct,
        time_fail_pct=args.time_fail_pct,
        time_warn_pct=args.time_warn_pct,
        alloc_only=args.alloc_only,
    )
    report["has_baseline"] = bool(baseline_metrics)
    report["metrics"] = current

    if args.json_out:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    badge = "PASS" if report["ok"] else "FAIL"
    print(f"[perf_gate] {badge}: {len(current)} metrics, {len(report['regressions'])} regression(s), {len(report['warnings'])} warning(s)")
    for reg in report["regressions"]:
        print(f"  REGRESSION {reg['key']}: {reg.get('baseline')} -> {reg.get('current')} {reg.get('unit', '')} ({reg.get('delta_pct')}%)", file=sys.stderr)
    for warn in report["warnings"]:
        print(f"  WARN       {warn['key']}: {warn.get('baseline')} -> {warn.get('current')} {warn.get('unit', '')} ({warn.get('delta_pct')}%)")
    return 0 if report["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
