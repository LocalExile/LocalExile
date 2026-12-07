#!/usr/bin/env python3
"""Unified crash, error-log, and Gateway lag-probe sentinel for the LocalExile maintainer testbench.

Scans Gateway/Auth/Patch logs (.log/.err), real client logs (Client.txt, nullifier-*.log), and optional
crash-dump folders, exiting 0 when clean and 1 when any fatal error, crash, or latency violation is found.
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

GATEWAY_FATAL_PATTERNS = [
    ("unhandled_exception", re.compile(r"Unhandled exception", re.IGNORECASE)),
    ("handler_error", re.compile(r"error handling 0x[0-9a-fA-F]+", re.IGNORECASE)),
    ("stream_desync", re.compile(r"stream no longer decodes", re.IGNORECASE)),
    ("clr_exception", re.compile(r"\b(?:NullReferenceException|IndexOutOfRangeException|InvalidOperationException|StackOverflowException|AccessViolationException)\b")),
]

CLIENT_FATAL_PATTERNS = [
    ("client_exception", re.compile(r"\[EXCEPTION\]|Fatal error|Unhandled exception", re.IGNORECASE)),
    ("buffer_underflow", re.compile(r"Buffer Underflow", re.IGNORECASE)),
    ("hnc_violation", re.compile(r"HNC Protocol Violated", re.IGNORECASE)),
    ("terrain_gen_failed", re.compile(r"Terrain generation failed", re.IGNORECASE)),
    ("missing_passive_node", re.compile(r"Failed to find node|Nothingness", re.IGNORECASE)),
    ("area_not_found", re.compile(r"Area reported by instance does not exist", re.IGNORECASE)),
]

SLOW_LOCK_RE = re.compile(r"\[slow-(?:lock|send)\].*?(\d+(?:\.\d+)?)\s*ms", re.IGNORECASE)
STAT_BUILDS_RE = re.compile(r"stat-builds=(\d+)/s=(\d+(?:\.\d+)?)%cpu")


def scan_text_file(path: Path, patterns: list[tuple[str, re.Pattern[str]]], max_hits: int = 20) -> list[dict]:
    findings: list[dict] = []
    if not path.is_file():
        return findings
    with path.open("r", encoding="utf-8", errors="replace") as fh:
        for line_no, raw in enumerate(fh, 1):
            line = raw.rstrip("\r\n")
            for kind, rx in patterns:
                if rx.search(line):
                    findings.append({"file": str(path), "line": line_no, "kind": kind, "excerpt": line[:240]})
                    if len(findings) >= max_hits:
                        return findings
                    break
    return findings


def scan_gateway_latency(path: Path, max_stat_build_cpu: float = 25.0, max_slow_locks: int = 0) -> tuple[dict, list[dict]]:
    stats = {"slow_locks": 0, "max_slow_lock_ms": 0.0, "max_stat_builds_cpu_pct": 0.0, "samples": 0}
    findings: list[dict] = []
    if not path.is_file():
        return stats, findings
    with path.open("r", encoding="utf-8", errors="replace") as fh:
        for line_no, raw in enumerate(fh, 1):
            m_slow = SLOW_LOCK_RE.search(raw)
            if m_slow:
                ms = float(m_slow.group(1))
                stats["slow_locks"] += 1
                stats["max_slow_lock_ms"] = max(stats["max_slow_lock_ms"], ms)
                if stats["slow_locks"] > max_slow_locks and len(findings) < 10:
                    findings.append({
                        "file": str(path),
                        "line": line_no,
                        "kind": "slow_lock_or_send",
                        "excerpt": raw.strip()[:240],
                    })
            m_stat = STAT_BUILDS_RE.search(raw)
            if m_stat:
                cpu = float(m_stat.group(2))
                stats["samples"] += 1
                stats["max_stat_builds_cpu_pct"] = max(stats["max_stat_builds_cpu_pct"], cpu)
                if cpu > max_stat_build_cpu and len(findings) < 10:
                    findings.append({
                        "file": str(path),
                        "line": line_no,
                        "kind": "stat_builds_cpu_exceeded",
                        "excerpt": f"stat-builds CPU {cpu:.1f}% > {max_stat_build_cpu:.1f}%",
                    })
    return stats, findings


def scan_stderr_files(paths: list[Path]) -> list[dict]:
    findings: list[dict] = []
    for p in paths:
        if not p.is_file():
            continue
        text = p.read_text(encoding="utf-8", errors="replace").strip()
        if text:
            first_line = text.splitlines()[0][:240]
            findings.append({"file": str(p), "line": 1, "kind": "non_empty_stderr", "excerpt": first_line})
    return findings


def scan_crash_dumps(crash_dir: Path | None, since_epoch: float | None = None) -> list[dict]:
    findings: list[dict] = []
    if crash_dir is None or not crash_dir.is_dir():
        return findings
    for item in sorted(crash_dir.glob("*.dmp")):
        if since_epoch is not None and item.stat().st_mtime < since_epoch:
            continue
        findings.append({"file": str(item), "line": 0, "kind": "client_minidump", "excerpt": item.name})
    return findings


def run_sentinel(
    gateway_logs: list[Path] = (),
    client_logs: list[Path] = (),
    stderr_logs: list[Path] = (),
    crash_dir: Path | None = None,
    since_epoch: float | None = None,
    max_stat_build_cpu: float = 25.0,
    max_slow_locks: int = 0,
) -> dict:
    findings: list[dict] = []
    latency_summary: dict[str, dict] = {}
    for g in gateway_logs:
        findings.extend(scan_text_file(g, GATEWAY_FATAL_PATTERNS))
        lat, lat_findings = scan_gateway_latency(g, max_stat_build_cpu=max_stat_build_cpu, max_slow_locks=max_slow_locks)
        latency_summary[str(g)] = lat
        findings.extend(lat_findings)
    for c in client_logs:
        findings.extend(scan_text_file(c, CLIENT_FATAL_PATTERNS))
    findings.extend(scan_stderr_files(list(stderr_logs)))
    findings.extend(scan_crash_dumps(crash_dir, since_epoch=since_epoch))
    return {"ok": len(findings) == 0, "finding_count": len(findings), "findings": findings, "latency": latency_summary}


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--gateway-log", type=Path, action="append", default=[])
    parser.add_argument("--client-log", type=Path, action="append", default=[])
    parser.add_argument("--stderr-log", type=Path, action="append", default=[])
    parser.add_argument("--crash-dir", type=Path, default=None)
    parser.add_argument("--since-epoch", type=float, default=None)
    parser.add_argument("--max-stat-build-cpu", type=float, default=25.0)
    parser.add_argument("--max-slow-locks", type=int, default=0)
    parser.add_argument("--json", action="store_true")
    args = parser.parse_args(argv)

    result = run_sentinel(
        gateway_logs=args.gateway_log,
        client_logs=args.client_log,
        stderr_logs=args.stderr_log,
        crash_dir=args.crash_dir,
        since_epoch=args.since_epoch,
        max_stat_build_cpu=args.max_stat_build_cpu,
        max_slow_locks=args.max_slow_locks,
    )
    if args.json:
        print(json.dumps(result, indent=2))
    else:
        status = "PASS" if result["ok"] else "FAIL"
        print(f"[sentinel] {status}: {result['finding_count']} finding(s)")
        for f in result["findings"]:
            print(f"  - [{f['kind']}] {f['file']}:{f['line']}: {f['excerpt']}")
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
