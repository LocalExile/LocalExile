#!/usr/bin/env python3
"""LocalExile maintainer testbench orchestrator (once-/twice-daily scheduled audit + bisect entrypoint).

Tiers:
  Tier 1 (headless, Linux & Windows, twice daily):
    - core-suites: Solution build (-p:Precompile=false), Data/Core/Gateway suites, mod-compat, check-sql
    - TestBench TCP pillars: lockstep-predictive, movement-drift, equips, interactions, saves, combat, crashes-fuzz
    - perf: PerfBench scenarios gated against baseline JSON
    - oracles: verify_delivery + (when data/game-files.zip present) exits, fidelity_audit, polish_audit,
               monster_coverage, and (when data/walkability present) levelgen gate

  Tier 2 (Windows real-client live bench, once daily overnight):
    - Isolated live.ps1 stack with Game_TRACE=sync,lag,latency
    - Dual Predictive & Lockstep sync_drive + threshold-gated sync_report
    - nullifier-tour + jewel_selftest + optional rotating campaign Act slice
    - Unified sentinel on Gateway/Auth/Patch logs, Client.txt, and crash dumps

Exit codes (compatible with `git bisect run`):
  0   All requested pillars passed
  1   One or more pillars regressed / failed
  125 Build or environment setup error (git bisect skip)
"""
from __future__ import annotations

import argparse
import datetime
import json
import os
import platform
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))

import auto_bisect as bench_bisect  # noqa: E402
import perf_gate  # noqa: E402
import sentinel  # noqa: E402

TESTBENCH_PILLARS = [
    "lockstep-predictive",
    "movement-drift",
    "equips",
    "interactions",
    "saves",
    "combat",
    "crashes-fuzz",
]

TIER1_PILLARS = ["core-suites", *TESTBENCH_PILLARS, "perf", "oracles"]


def git_head_sha(repo: Path) -> str:
    proc = subprocess.run(["git", "rev-parse", "HEAD"], cwd=repo, capture_output=True, text=True)
    return proc.stdout.strip() if proc.returncode == 0 else "unknown"


def run_cmd(cmd: list[str], cwd: Path, env: dict[str, str] | None = None, timeout: int = 900) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        cmd,
        cwd=cwd,
        env=env,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
    )


def ensure_built(repo: Path, need_solution: bool, need_testbench: bool, need_perfbench: bool) -> tuple[bool, str]:
    targets: list[list[str]] = []
    if need_solution:
        targets.append(["dotnet", "build", "GameServer.slnx", "-c", "Release", "-p:Precompile=false", "--nologo", "-v:m"])
    if need_testbench:
        targets.append(["dotnet", "build", "scripts/bench/TestBench/TestBench.csproj", "-c", "Release", "-p:Precompile=false", "--nologo", "-v:m"])
    if need_perfbench:
        targets.append(["dotnet", "build", "scripts/perf/PerfBench/PerfBench.csproj", "-c", "Release", "-p:Precompile=false", "--nologo", "-v:m"])
    for cmd in targets:
        proc = run_cmd(cmd, cwd=repo, timeout=600)
        if proc.returncode != 0:
            return False, f"Build failed ({' '.join(cmd)}):\n{proc.stdout[-1500:]}\n{proc.stderr[-1500:]}"
    return True, ""


def run_core_suites(repo: Path) -> dict:
    started = time.monotonic()
    checks = [
        ("mod-compat", ["dotnet", "run", "--project", "scripts/dev/mod-compat", "-c", "Release"]),
        ("data-tests", ["dotnet", "test", "tests/GameServer.Data.Tests", "-c", "Release", "--no-build"]),
        ("core-tests", ["dotnet", "test", "tests/GameServer.Core.Tests", "-c", "Release", "--no-build"]),
        ("gateway-tests", ["dotnet", "test", "tests/GameServer.Gateway.Tests", "-c", "Release", "--no-build"]),
    ]
    errors: list[str] = []
    sub: dict[str, str] = {}
    for name, cmd in checks:
        proc = run_cmd(cmd, cwd=repo, timeout=300)
        sub[name] = "pass" if proc.returncode == 0 else f"fail({proc.returncode})"
        if proc.returncode != 0:
            errors.append(f"{name} exited {proc.returncode}: {(proc.stderr or proc.stdout).strip()[-400:]}")
    return {
        "pillar": "core-suites",
        "ok": len(errors) == 0,
        "duration_s": round(time.monotonic() - started, 2),
        "metrics": sub,
        "errors": errors,
    }


def run_testbench_pillars(repo: Path, pillars: list[str], seed: int, out_dir: Path) -> list[dict]:
    json_path = out_dir / f"testbench-{'-'.join(pillars[:2])}-{int(time.time())}.json"
    cmd = [
        "dotnet", "run", "-c", "Release", "--no-build",
        "--project", "scripts/bench/TestBench/TestBench.csproj", "--",
        "--pillar", ",".join(pillars),
        "--seed", str(seed),
        "--json", str(json_path),
    ]
    proc = run_cmd(cmd, cwd=repo, timeout=600)
    if json_path.is_file():
        data = json.loads(json_path.read_text(encoding="utf-8"))
        results = []
        for p in data.get("pillars", []):
            results.append({
                "pillar": p["Pillar"],
                "ok": bool(p["Passed"]),
                "duration_s": float(p["DurationSeconds"]),
                "metrics": p.get("Metrics", {}),
                "errors": p.get("Errors", []),
            })
        if results:
            return results
    return [{
        "pillar": ",".join(pillars),
        "ok": False,
        "duration_s": 0.0,
        "metrics": {},
        "errors": [f"TestBench exited {proc.returncode}: {(proc.stderr or proc.stdout).strip()[-600:]}"],
    }]


def run_perf_pillar(repo: Path, baseline: Path, scenarios: str, repeats: int, alloc_only: bool, out_dir: Path) -> dict:
    started = time.monotonic()
    json_path = out_dir / f"perf-{int(time.time())}.json"
    cmd = [
        sys.executable, str(HERE / "perf_gate.py"),
        "--scenarios", scenarios,
        "--repeats", str(repeats),
        "--baseline", str(baseline),
        "--json-out", str(json_path),
    ]
    if alloc_only:
        cmd.append("--alloc-only")
    proc = run_cmd(cmd, cwd=repo, timeout=600)
    errors: list[str] = []
    metrics: dict = {}
    if json_path.is_file():
        data = json.loads(json_path.read_text(encoding="utf-8"))
        metrics = {
            "metrics_count": len(data.get("metrics", {})),
            "regressions": len(data.get("regressions", [])),
            "warnings": len(data.get("warnings", [])),
            "has_baseline": data.get("has_baseline", False),
        }
        for reg in data.get("regressions", []):
            errors.append(f"{reg['key']}: {reg.get('baseline')} -> {reg.get('current')} ({reg.get('delta_pct')}%)")
    elif proc.returncode != 0:
        errors.append(f"perf_gate exited {proc.returncode}: {(proc.stderr or proc.stdout).strip()[-400:]}")
    return {
        "pillar": "perf",
        "ok": proc.returncode == 0,
        "infra_error": proc.returncode == 125,
        "duration_s": round(time.monotonic() - started, 2),
        "metrics": metrics,
        "errors": errors,
    }


def run_oracles_pillar(repo: Path, calibrate_ref: str | None) -> dict:
    started = time.monotonic()
    has_game_files = (repo / "data" / "game-files.zip").is_file()
    has_client_db = (repo / "data" / "client.db").is_file()
    has_walkability = (repo / "data" / "walkability").is_dir() and any((repo / "data" / "walkability").iterdir())
    errors: list[str] = []
    sub: dict[str, str] = {}

    def check(name: str, cmd: list[str], acceptable_codes: set[int] = {0}):
        proc = run_cmd(cmd, cwd=repo, timeout=600)
        if proc.returncode in acceptable_codes:
            sub[name] = "pass"
        else:
            sub[name] = f"fail({proc.returncode})"
            errors.append(f"{name} exited {proc.returncode}: {(proc.stderr or proc.stdout).strip()[-400:]}")

    # Offline projectile delivery verifier needs zero game files.
    proj_script = repo / "scripts" / "re" / "projectiles" / "verify_delivery.py"
    if proj_script.is_file():
        check("projectile-delivery", [sys.executable, str(proj_script)])

    if has_client_db and has_game_files:
        exits_proj = repo / "scripts" / "re" / "exits" / "Exits.csproj"
        if exits_proj.is_file():
            exits_json = repo / "artifacts" / "bench" / "exits.json"
            proc = run_cmd(
                ["dotnet", "run", "-c", "Release", "-p:Precompile=false", "--project", str(exits_proj), "--",
                 "--quests", "--seeds", "1", "--quiet", "--json", str(exits_json)],
                cwd=repo, timeout=600,
            )
            if proc.returncode == 0:
                sub["exits-campaign"] = "pass"
            else:
                detail = ""
                if exits_json.is_file():
                    try:
                        ex_data = json.loads(exits_json.read_text(encoding="utf-8"))
                        rows = ex_data.get("results", []) if isinstance(ex_data, dict) else ex_data
                        bad = [r for r in rows if r.get("Problems")]
                        sample = "; ".join(f"{r['Area']}: {', '.join(r['Problems'][:2])}" for r in bad[:3])
                        detail = f"{len(bad)} load(s) with problems ({sample})"
                    except (json.JSONDecodeError, KeyError, TypeError):
                        pass
                sub["exits-campaign"] = f"fail({proc.returncode})"
                errors.append(f"exits-campaign: {detail or (proc.stderr or proc.stdout).strip()[-400:]}")
        fidelity = repo / "scripts" / "re" / "fidelity_audit.py"
        if fidelity.is_file() and calibrate_ref:
            check("fidelity-audit", [sys.executable, str(fidelity), "--calibrate", calibrate_ref, "--fail-on-regression"])
        polish = repo / "scripts" / "re" / "polish_audit.py"
        if polish.is_file():
            check("polish-audit", [sys.executable, str(polish), "--fail-on-unclassified"])
    else:
        sub["game-files-oracles"] = "skipped(no data/game-files.zip)"

    if has_game_files and has_walkability:
        gate = repo / "scripts" / "re" / "levelgen" / "gate.ps1"
        if gate.is_file():
            pwsh = "pwsh" if platform.system() != "Windows" else "powershell"
            check("levelgen-gate", [pwsh, "-NoProfile", "-File", str(gate), "-NoTests"])
    else:
        sub["levelgen-gate"] = "skipped(no data/walkability)"

    return {
        "pillar": "oracles",
        "ok": len(errors) == 0,
        "duration_s": round(time.monotonic() - started, 2),
        "metrics": sub,
        "errors": errors,
    }


def run_tier2_real_client(repo: Path, out_dir: Path, port_base: int = 24100, campaign_act: str | None = None) -> list[dict]:
    """Windows-only overnight real-client bench: dual Predictive & Lockstep sync drift, nullifier-tour, jewel_selftest, sentinel."""
    if platform.system() != "Windows":
        return [{
            "pillar": "tier2-real-client",
            "ok": True,
            "duration_s": 0.0,
            "metrics": {"status": "skipped(Tier 2 Nullifier/Frida real-client automation requires Windows)"},
            "errors": [],
        }]
    if not (repo / "Client" / "Game.patched.exe").is_file():
        return [{
            "pillar": "tier2-real-client",
            "ok": False,
            "duration_s": 0.0,
            "metrics": {},
            "errors": ["Client/Game.patched.exe missing; Tier 2 requires patched client"],
        }]

    started_epoch = time.time()
    results: list[dict] = []
    pwsh = "pwsh"
    env = os.environ.copy()
    env["Game_TRACE"] = "sync,lag,latency"

    live = repo / "scripts" / "dev" / "live.ps1"
    start_proc = run_cmd([pwsh, "-NoProfile", "-File", str(live), "-Release", "-PortBase", str(port_base), "-NoClient"], cwd=repo, env=env, timeout=300)
    if start_proc.returncode != 0:
        return [{
            "pillar": "tier2-real-client",
            "ok": False,
            "duration_s": round(time.time() - started_epoch, 2),
            "metrics": {},
            "errors": [f"live.ps1 failed: {start_proc.stderr[-500:]}"],
        }]

    try:
        # 1. Dual Predictive vs Lockstep real-client sync drift check via -SeedConfig
        base_ini = (repo / "scripts" / "dev" / "nullifier_Config.ini").read_text(encoding="utf-8")
        for mode, p95_limit in (("predictive", 8.0), ("lockstep", 4.0)):
            t0 = time.monotonic()
            session = f"bench_{mode}"
            ini_path = out_dir / f"{session}.ini"
            mode_ini = base_ini.replace("networking_type=predictive", f"networking_type={mode}")
            if "networking_type=" not in mode_ini:
                mode_ini += f"\nnetworking_type={mode}\n"
            ini_path.write_text(mode_ini, encoding="utf-8")

            errs: list[str] = []
            metrics: dict = {"mode": mode}
            open_client = run_cmd([pwsh, "-NoProfile", "-File", str(live), "-ClientOnly", "-Session", session, "-SeedConfig", str(ini_path)], cwd=repo, env=env, timeout=180)
            if open_client.returncode != 0:
                errs.append(f"launch {session} failed: {open_client.stderr[-300:]}")
            else:
                sync_out = out_dir / f"sync-{mode}.jsonl"
                drive = run_cmd([sys.executable, "scripts/dev/sync_drive.py", "--session", session, "--out", str(sync_out), "walk-clicks", "--seconds", "20"], cwd=repo, env=env, timeout=120)
                if drive.returncode != 0:
                    errs.append(f"sync_drive {mode} failed: {drive.stderr[-300:]}")
                else:
                    rep = run_cmd([
                        sys.executable, "scripts/re/sync_report.py", str(sync_out), "logs/live-gateway.log", "--json",
                        "--max-player-p95", str(p95_limit),
                        "--max-echoes-over-92", "0",
                        "--max-teleports", "0",
                    ], cwd=repo, timeout=60)
                    if rep.stdout.strip():
                        try:
                            metrics.update(json.loads(rep.stdout))
                        except json.JSONDecodeError:
                            pass
                    if rep.returncode != 0:
                        errs.append(f"sync_report {mode} threshold violation: {rep.stdout.strip()[:300]}")
                run_cmd([pwsh, "-NoProfile", "-File", str(live), "-Stop", "-ClientOnly", "-Session", session], cwd=repo, timeout=60)
            results.append({
                "pillar": f"live-sync-{mode}",
                "ok": len(errs) == 0,
                "duration_s": round(time.monotonic() - t0, 2),
                "metrics": metrics,
                "errors": errs,
            })

        # 2. Nullifier coverage tour (24 areas across Acts 1-10, Map, Hideout)
        t0 = time.monotonic()
        tour_errs: list[str] = []
        run_cmd([pwsh, "-NoProfile", "-File", str(live), "-ClientOnly", "-Session", "bench_tour", "-Nullifier"], cwd=repo, env=env, timeout=180)
        tour = run_cmd([sys.executable, "scripts/dev/nullifier-tour.py", "--session", "bench_tour"], cwd=repo, env=env, timeout=900)
        if tour.returncode != 0:
            tour_errs.append(f"nullifier-tour exited {tour.returncode}: {(tour.stderr or tour.stdout)[-400:]}")
        run_cmd([pwsh, "-NoProfile", "-File", str(live), "-Stop", "-ClientOnly", "-Session", "bench_tour"], cwd=repo, timeout=60)
        results.append({
            "pillar": "live-nullifier-tour",
            "ok": len(tour_errs) == 0,
            "duration_s": round(time.monotonic() - t0, 2),
            "metrics": {"areas": 24},
            "errors": tour_errs,
        })

        # 3. Optional rotating campaign Act slice
        if campaign_act:
            t0 = time.monotonic()
            act_num = (datetime.datetime.now(datetime.timezone.utc).timetuple().tm_yday % 10) + 1 if campaign_act == "auto" else int(campaign_act)
            camp = run_cmd([pwsh, "-NoProfile", "-File", "scripts/dev/campaign.ps1", "-From", f"a{act_num}q1", "-To", f"a{act_num}q9"], cwd=repo, env=env, timeout=1200)
            results.append({
                "pillar": f"live-campaign-act{act_num}",
                "ok": camp.returncode == 0,
                "duration_s": round(time.monotonic() - t0, 2),
                "metrics": {"act": act_num},
                "errors": [] if camp.returncode == 0 else [f"campaign act {act_num} failed: {(camp.stderr or camp.stdout)[-400:]}"],
            })

        # 4. Unified log, latency, and crash-dump sentinel
        t0 = time.monotonic()
        sent = sentinel.run_sentinel(
            gateway_logs=[repo / "logs" / "live-gateway.log"],
            stderr_logs=[repo / "logs" / "live-gateway.err", repo / "logs" / "live-auth.err", repo / "logs" / "live-patch.err"],
            since_epoch=started_epoch,
        )
        results.append({
            "pillar": "live-sentinel",
            "ok": sent["ok"],
            "duration_s": round(time.monotonic() - t0, 2),
            "metrics": {"findings": sent["finding_count"], "latency": sent["latency"]},
            "errors": [f"[{f['kind']}] {f['file']}:{f['line']} {f['excerpt']}" for f in sent["findings"]],
        })
    finally:
        run_cmd([pwsh, "-NoProfile", "-File", str(live), "-Stop"], cwd=repo, timeout=90)

    return results


def load_state(path: Path) -> dict:
    if path.is_file():
        try:
            return json.loads(path.read_text(encoding="utf-8"))
        except json.JSONDecodeError:
            pass
    return {"last_green_sha": {}, "history": []}


def update_state(path: Path, sha: str, results: list[dict]) -> dict:
    state = load_state(path)
    last_green = state.setdefault("last_green_sha", {})
    for r in results:
        if r["ok"]:
            last_green[r["pillar"]] = sha
    state.setdefault("history", []).append({
        "at": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "sha": sha,
        "ok": all(r["ok"] for r in results),
        "failed": [r["pillar"] for r in results if not r["ok"]],
    })
    state["history"] = state["history"][-50:]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(state, indent=2) + "\n", encoding="utf-8")
    return state


def render_markdown(sha: str, tier: str, results: list[dict], bisect_reports: list[dict]) -> str:
    passed = sum(1 for r in results if r["ok"])
    overall = "PASS" if passed == len(results) else "FAIL"
    lines = [
        f"## LocalExile Maintainer Testbench — {overall} (`{sha[:9]}`, tier `{tier}`)",
        "",
        "| Pillar | Status | Duration | Summary |",
        "|---|---|---:|---|",
    ]
    for r in results:
        badge = "PASS" if r["ok"] else "FAIL"
        summary = ", ".join(f"{k}={v}" for k, v in list(r.get("metrics", {}).items())[:5])
        lines.append(f"| `{r['pillar']}` | **{badge}** | {r['duration_s']:.2f}s | {summary} |")
    failed = [r for r in results if not r["ok"]]
    if failed:
        lines.extend(["", "### Failures"])
        for r in failed:
            lines.append(f"- **`{r['pillar']}`**:")
            for err in r.get("errors", [])[:5]:
                lines.append(f"  - {err}")
    for b in bisect_reports:
        if b.get("markdown"):
            lines.extend(["", b["markdown"].rstrip()])
    return "\n".join(lines) + "\n"


def post_discord(webhook_url: str, markdown: str) -> None:
    payload = json.dumps({"content": markdown[:1950]}).encode("utf-8")
    req = urllib.request.Request(webhook_url, data=payload, headers={"Content-Type": "application/json"}, method="POST")
    with urllib.request.urlopen(req, timeout=15) as resp:
        resp.read()


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--repo", type=Path, default=HERE.parents[1], help="repository root (default auto)")
    parser.add_argument("--tier", choices=["1", "2", "all"], default="1")
    parser.add_argument("--pillar", default=None, help="run only specific comma-separated pillar(s) (fast bisect path)")
    parser.add_argument("--seed", type=int, default=32901)
    parser.add_argument("--perf-scenarios", default=",".join(perf_gate.DEFAULT_SCENARIOS))
    parser.add_argument("--perf-repeats", type=int, default=1)
    parser.add_argument("--perf-baseline", type=Path, default=None)
    parser.add_argument("--alloc-only", action="store_true", help="gate only deterministic allocation metrics in perf pillar")
    parser.add_argument("--no-build", action="store_true", help="skip dotnet build (assumes Release already built)")
    parser.add_argument("--bisect", action="store_true", help="bisect mode: strict 0/1/125 exit codes, no state write")
    parser.add_argument("--auto-bisect", action="store_true", help="automatically bisect failed Tier 1 pillars against last_green_sha")
    parser.add_argument("--campaign-act", default=None, help="Tier 2 optional campaign act slice: 'auto' or 1..10")
    parser.add_argument("--state-file", type=Path, default=None)
    parser.add_argument("--json-out", type=Path, default=None)
    parser.add_argument("--markdown-out", type=Path, default=None)
    parser.add_argument("--discord-webhook-env", default=None, help="env var name holding Discord webhook URL")
    args = parser.parse_args(argv)

    repo = args.repo.resolve()
    out_dir = repo / "artifacts" / "bench"
    out_dir.mkdir(parents=True, exist_ok=True)
    state_file = args.state_file or (out_dir / "state.json")
    baseline = args.perf_baseline or (repo / "scripts" / "bench" / "perf-baseline.json")

    if args.pillar:
        selected = [p.strip().lower() for p in args.pillar.split(",") if p.strip()]
    elif args.tier in ("1", "all"):
        selected = list(TIER1_PILLARS)
    else:
        selected = []

    need_solution = "core-suites" in selected
    tb_selected = [p for p in selected if p in TESTBENCH_PILLARS]
    need_perf = "perf" in selected

    if not args.no_build and (need_solution or tb_selected or need_perf):
        ok, err = ensure_built(repo, need_solution=need_solution, need_testbench=bool(tb_selected), need_perfbench=need_perf)
        if not ok:
            print(err, file=sys.stderr)
            return 125 if args.bisect else 1

    prev_state = load_state(state_file)
    sha = git_head_sha(repo)
    results: list[dict] = []

    if "core-suites" in selected:
        results.append(run_core_suites(repo))
    if tb_selected:
        results.extend(run_testbench_pillars(repo, tb_selected, seed=args.seed, out_dir=out_dir))
    if need_perf:
        pr = run_perf_pillar(repo, baseline=baseline, scenarios=args.perf_scenarios, repeats=args.perf_repeats, alloc_only=args.alloc_only, out_dir=out_dir)
        if pr.get("infra_error") and args.bisect:
            return 125
        results.append(pr)
    if "oracles" in selected:
        cal_ref = prev_state.get("last_green_sha", {}).get("oracles")
        results.append(run_oracles_pillar(repo, calibrate_ref=cal_ref))
    if args.tier in ("2", "all") and not args.pillar:
        results.extend(run_tier2_real_client(repo, out_dir=out_dir, campaign_act=args.campaign_act))

    bisect_reports: list[dict] = []
    if args.auto_bisect and not args.bisect:
        for r in results:
            if r["ok"] or r["pillar"].startswith("live-"):
                continue
            good = prev_state.get("last_green_sha", {}).get(r["pillar"])
            if not good or good == sha:
                continue
            print(f"[bench] Auto-bisecting regressed pillar '{r['pillar']}' in {good[:9]}..{sha[:9]}...")
            bisect_reports.append(bench_bisect.run_bisect(
                pillar=r["pillar"], good_ref=good, bad_ref=sha, baseline_path=baseline, alloc_only=args.alloc_only, seed=args.seed
            ))

    if not args.bisect:
        update_state(state_file, sha, results)

    md = render_markdown(sha, args.pillar or args.tier, results, bisect_reports)
    print(md)

    report = {
        "at": datetime.datetime.now(datetime.timezone.utc).isoformat(),
        "sha": sha,
        "tier": args.pillar or args.tier,
        "ok": all(r["ok"] for r in results),
        "results": results,
        "bisect": bisect_reports,
    }
    if args.json_out:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    if args.markdown_out:
        args.markdown_out.parent.mkdir(parents=True, exist_ok=True)
        args.markdown_out.write_text(md, encoding="utf-8")
    if args.discord_webhook_env:
        url = os.environ.get(args.discord_webhook_env, "").strip()
        if url:
            post_discord(url, md)

    return 0 if report["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
