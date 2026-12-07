#!/usr/bin/env python3
"""Unit tests for the maintainer testbench Python tooling (sentinel, perf_gate, bisect, sync_report)."""
from __future__ import annotations

import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))

import auto_bisect as bench_bisect  # noqa: E402
import perf_gate  # noqa: E402
import sentinel  # noqa: E402


class SentinelTests(unittest.TestCase):
    def test_clean_logs_pass(self):
        with tempfile.TemporaryDirectory() as tmp:
            t = Path(tmp)
            gw = t / "live-gateway.log"
            gw.write_text("[gateway] listening on 127.0.0.1:6112\n[latency-totals] stat-builds=120/s=4.5%cpu\n", encoding="utf-8")
            cl = t / "Client.txt"
            cl.write_text("[SCENE] Set Source [Lioneye's Watch]\n", encoding="utf-8")
            err = t / "live-gateway.err"
            err.write_text("", encoding="utf-8")
            res = sentinel.run_sentinel(gateway_logs=[gw], client_logs=[cl], stderr_logs=[err])
            self.assertTrue(res["ok"])
            self.assertEqual(0, res["finding_count"])

    def test_detects_gateway_client_stderr_and_latency_faults(self):
        with tempfile.TemporaryDirectory() as tmp:
            t = Path(tmp)
            gw = t / "live-gateway.log"
            gw.write_text(
                "[gateway] error handling 0x0028: boom\n"
                "[slow-lock] monsters 92.4 ms\n"
                "[latency-totals] stat-builds=900/s=48.2%cpu\n",
                encoding="utf-8",
            )
            cl = t / "Client.txt"
            cl.write_text("Buffer Underflow while reading 0x2bb\n", encoding="utf-8")
            err = t / "live-gateway.err"
            err.write_text("Unhandled exception. System.NullReferenceException\n", encoding="utf-8")
            res = sentinel.run_sentinel(gateway_logs=[gw], client_logs=[cl], stderr_logs=[err], max_stat_build_cpu=25.0)
            self.assertFalse(res["ok"])
            kinds = {f["kind"] for f in res["findings"]}
            self.assertIn("handler_error", kinds)
            self.assertIn("slow_lock_or_send", kinds)
            self.assertIn("stat_builds_cpu_exceeded", kinds)
            self.assertIn("buffer_underflow", kinds)
            self.assertIn("non_empty_stderr", kinds)


class PerfGateTests(unittest.TestCase):
    def test_allocation_and_zero_write_gating(self):
        baseline = {
            "equip-churn::allocated KB per cycle": {"scenario": "equip-churn", "metric": "allocated KB per cycle", "unit": "KB", "value": 2000.0},
            "equip-churn::cycle us": {"scenario": "equip-churn", "metric": "cycle us", "unit": "us", "value": 4500.0},
            "save-flush::idle dirty flushes": {"scenario": "save-flush", "metric": "idle dirty flushes", "unit": "", "value": 0.0},
        }
        good = {
            "equip-churn::allocated KB per cycle": {"scenario": "equip-churn", "metric": "allocated KB per cycle", "unit": "KB", "value": 2050.0},
            "equip-churn::cycle us": {"scenario": "equip-churn", "metric": "cycle us", "unit": "us", "value": 5000.0},
            "save-flush::idle dirty flushes": {"scenario": "save-flush", "metric": "idle dirty flushes", "unit": "", "value": 0.0},
        }
        res_ok = perf_gate.compare_metrics(good, baseline, alloc_fail_pct=8.0, time_fail_pct=40.0)
        self.assertTrue(res_ok["ok"])

        bad = {
            "equip-churn::allocated KB per cycle": {"scenario": "equip-churn", "metric": "allocated KB per cycle", "unit": "KB", "value": 2300.0},
            "equip-churn::cycle us": {"scenario": "equip-churn", "metric": "cycle us", "unit": "us", "value": 8000.0},
            "save-flush::idle dirty flushes": {"scenario": "save-flush", "metric": "idle dirty flushes", "unit": "", "value": 2.0},
        }
        res_fail = perf_gate.compare_metrics(bad, baseline, alloc_fail_pct=8.0, time_fail_pct=40.0)
        self.assertFalse(res_fail["ok"])
        self.assertEqual(3, len(res_fail["regressions"]))

        # --alloc-only ignores timing regression but still catches allocation + zero-write regressions.
        res_alloc = perf_gate.compare_metrics(bad, baseline, alloc_fail_pct=8.0, alloc_only=True)
        self.assertFalse(res_alloc["ok"])
        self.assertEqual(2, len(res_alloc["regressions"]))


class BisectTriageTests(unittest.TestCase):
    def test_pr_number_and_sql_rollback_classification(self):
        self.assertEqual(1956, bench_bisect.parse_pr_number("Merge pull request #1956 from LocalExile/chore/trim"))
        self.assertEqual(1925, bench_bisect.parse_pr_number("feat: hardening (#1925)"))
        self.assertIsNone(bench_bisect.parse_pr_number("chore: cleanup"))

        safe = bench_bisect.classify_rollback_safety(["Modules/Core/Game/Combat/Combat.cs"], "abcdef123", is_merge=True)
        self.assertEqual("safe-revert", safe["policy"])
        self.assertEqual("git revert -m 1 abcdef123", safe["suggested_command"])

        sql_pr = bench_bisect.classify_rollback_safety(
            ["Modules/Core/Game/Combat/Combat.cs", "sql/updates/world/2026_12_07_120000_fix.sql"],
            "abcdef123",
            is_merge=True,
        )
        self.assertEqual("fix-forward-only", sql_pr["policy"])
        self.assertIsNone(sql_pr["suggested_command"])
        self.assertEqual(["sql/updates/world/2026_12_07_120000_fix.sql"], sql_pr["sql_files"])


class SyncReportThresholdTests(unittest.TestCase):
    def test_threshold_gating_pass_and_fail(self):
        script = ROOT / "scripts" / "re" / "sync_report.py"
        with tempfile.TemporaryDirectory() as tmp:
            t = Path(tmp)
            cl = t / "client.jsonl"
            gw = t / "gateway.log"
            cl.write_text(
                json.dumps({"qpf": 1000}) + "\n"
                + json.dumps({"q": 1000, "s": [[0x1000, 100, 100, 1]]}) + "\n"
                + json.dumps({"q": 1050, "s": [[0x1000, 106, 100, 1]]}) + "\n"
                + json.dumps({"q": 1060, "echo": 1, "d": 2.0}) + "\n",
                encoding="utf-8",
            )
            gw.write_text(
                "[sync] qpc=1000 peer=127.0.0.1:1 speed=38 moving=1 p=100,100 m=\n"
                "[sync] qpc=1050 peer=127.0.0.1:1 speed=38 moving=1 p=100,100 m=\n",
                encoding="utf-8",
            )
            p_ok = subprocess.run(
                [sys.executable, str(script), str(cl), str(gw), "--json", "--max-player-p95", "8.0", "--max-echoes-over-92", "0"],
                capture_output=True, text=True,
            )
            self.assertEqual(0, p_ok.returncode, p_ok.stderr)
            p_fail = subprocess.run(
                [sys.executable, str(script), str(cl), str(gw), "--json", "--max-player-p95", "3.0"],
                capture_output=True, text=True,
            )
            self.assertEqual(1, p_fail.returncode)
            payload = json.loads(p_fail.stdout)
            self.assertTrue(any("player.p95" in v for v in payload.get("violations", [])))


if __name__ == "__main__":
    unittest.main()
