"""How far the server's position estimates are from where the client really has each object.

Reads the client's samples (scripts/re/frida/trace-sync.js, JSON lines from run.py or sync_drive.py) and the Gateway's
[sync] lines (Game_TRACE=sync, logs/live-gateway.log), both on the machine's QPC clock, and prints the error per object
class, in grid cells, plus the events that move the player on the client:

    python scripts/re/sync_report.py logs/sync-client.jsonl logs/live-gateway.log [--from Q] [--to Q] [--json]
"""
import json
import math
import re
import sys
from pathlib import Path

# scripts/re/dis.py shadows stdlib `dis` on Python 3.14 (argparse -> _colorize -> dataclasses -> inspect -> dis).
_SCRIPT_DIR = str(Path(__file__).resolve().parent)
sys.path = [p for p in sys.path if p != _SCRIPT_DIR]

import argparse  # noqa: E402

PLAYER = 0x1000
SYNC = re.compile(r"\[sync\] qpc=(\d+) peer=(\S+) speed=(\S+) moving=(\d) p=(-?\d+),(-?\d+) m=(\S*)")


def percentile(values, share):
    if not values:
        return None
    ordered = sorted(values)
    return ordered[min(len(ordered) - 1, int(share * len(ordered)))]


def summary(values):
    return {
        "n": len(values),
        "p50": percentile(values, .5),
        "p90": percentile(values, .9),
        "p95": percentile(values, .95),
        "p99": percentile(values, .99),
        "max": max(values) if values else None,
    }


def read_server(path, start, end):
    samples = {}   # peer_id: [(qpc, {id: (x, y)}, moving)]
    with open(path, encoding="utf-8", errors="replace") as lines:
        for line in lines:
            match = SYNC.search(line)
            if not match:
                continue
            q = int(match[1])
            if start and q < start or end and q > end:
                continue
            peer_id = int(match[2], 16)
            cells = {PLAYER: (int(match[5]), int(match[6]))}
            for item in match[7].split(";"):
                if item:
                    key, pair = item.split(":")
                    x, y = pair.split(",")
                    cells[int(key, 16)] = (int(x), int(y))
            samples.setdefault(peer_id, []).append((q, cells, int(match[4])))
    # An area change is a new connection: the one with the most samples in the window is the run's.
    if not samples:
        return PLAYER, []
    peer_id = max(samples, key=lambda k: len(samples[k]))
    return peer_id, samples[peer_id]


def read_client(path, start, end):
    frequency, samples, events = None, [], []
    with open(path, encoding="utf-8", errors="replace") as lines:
        for line in lines:
            line = line.strip()
            if not line.startswith("{"):
                continue
            record = json.loads(line)
            if "qpf" in record:
                frequency = int(record["qpf"])
            if "q" not in record:
                continue
            q = int(record["q"])
            if start and q < start or end and q > end:
                continue
            (samples if "s" in record else events).append((q, record))
    return frequency, samples, events


def nearest(samples, q, hint):
    while hint + 1 < len(samples) and abs(samples[hint + 1][0] - q) <= abs(samples[hint][0] - q):
        hint += 1
    return hint


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("client")
    parser.add_argument("gateway")
    parser.add_argument("--from", dest="start", type=int, default=0)
    parser.add_argument("--to", dest="end", type=int, default=0)
    parser.add_argument("--json", action="store_true")
    parser.add_argument("--max-player-p95", type=float, default=None, help="fail if player p95 cell error exceeds this")
    parser.add_argument("--max-player-max", type=float, default=None, help="fail if player max cell error exceeds this")
    parser.add_argument("--max-monster-p95", type=float, default=None, help="fail if moving monster p95 error exceeds this")
    parser.add_argument("--max-echoes-over-92", type=int, default=None, help="fail if echoes >= 92 cells exceed this count")
    parser.add_argument("--max-teleports", type=int, default=None, help="fail if unexpected player teleports exceed this count")
    options = parser.parse_args()

    frequency, client, events = read_client(options.client, options.start, options.end)
    if client:
        peer_id, server = read_server(options.gateway, client[0][0], client[-1][0])
    else:
        peer_id, server = PLAYER, []
    if not server or not client or not frequency:
        sys.exit(f"nothing to compare: {len(server)} server samples, {len(client)} client samples, qpf {frequency}")

    player, monsters, moving_monsters, standing_monsters = [], [], [], []
    worst = {}
    hint = 0
    limit = frequency * 0.06
    for q, record in client:
        hint = nearest(server, q, hint)
        at, cells, _ = server[hint]
        if abs(at - q) > limit:
            continue
        here = None
        player_sampled = False
        for object_id, x, y, moving in record["s"]:
            is_player = object_id == PLAYER or object_id == peer_id
            if is_player:
                if player_sampled:
                    continue
                here = (x, y)
                sx, sy = cells[PLAYER]
            elif object_id not in cells:
                continue
            else:
                sx, sy = cells[object_id]
            error = math.hypot(x - sx, y - sy)
            if error > 500:   # a stale pointer in the client's samples, not a position
                continue
            if is_player:
                player.append(error)
                player_sampled = True
            else:
                monsters.append(error)
                (moving_monsters if moving else standing_monsters).append(error)
                worst[object_id] = max(worst.get(object_id, 0), error)

    echoes = [record for _, record in events if "echo" in record]
    teleports = [record for _, record in events if "tp" in record]
    snaps = [record for record in echoes if record["d"] >= 92]
    result = {
        "seconds": (client[-1][0] - client[0][0]) / frequency,
        "player": summary(player),
        "monsters": summary(monsters),
        "monsters_moving": summary(moving_monsters),
        "monsters_standing": summary(standing_monsters),
        "monsters_seen": len(worst),
        "uses": sum(1 for _, record in events if "use" in record),
        "echoes": len(echoes),
        "echo_error": summary([record["d"] for record in echoes]),
        "echoes_over_92_cells": len(snaps),
        "player_teleports": len(teleports),
        "teleport_jump": summary([math.hypot(r["tp"][0] - r["client"][0], r["tp"][1] - r["client"][1]) for r in teleports]),
    }
    violations = []
    if options.max_player_p95 is not None and result["player"]["p95"] is not None and result["player"]["p95"] > options.max_player_p95:
        violations.append(f"player.p95 {result['player']['p95']:.2f} > {options.max_player_p95:.2f}")
    if options.max_player_max is not None and result["player"]["max"] is not None and result["player"]["max"] > options.max_player_max:
        violations.append(f"player.max {result['player']['max']:.2f} > {options.max_player_max:.2f}")
    if options.max_monster_p95 is not None and result["monsters_moving"]["p95"] is not None and result["monsters_moving"]["p95"] > options.max_monster_p95:
        violations.append(f"monsters_moving.p95 {result['monsters_moving']['p95']:.2f} > {options.max_monster_p95:.2f}")
    if options.max_echoes_over_92 is not None and result["echoes_over_92_cells"] > options.max_echoes_over_92:
        violations.append(f"echoes_over_92_cells {result['echoes_over_92_cells']} > {options.max_echoes_over_92}")
    if options.max_teleports is not None and result["player_teleports"] > options.max_teleports:
        violations.append(f"player_teleports {result['player_teleports']} > {options.max_teleports}")
    if violations:
        result["violations"] = violations

    if options.json:
        print(json.dumps(result))
        if violations:
            sys.exit(1)
        return
    for key, value in result.items():
        if isinstance(value, dict):
            cells = "  ".join(f"{k} {v:.2f}" if isinstance(v, float) else f"{k} {v}" for k, v in value.items())
            print(f"{key:22} {cells}")
        elif isinstance(value, list):
            print(f"{key:22} {'; '.join(str(v) for v in value)}")
        else:
            print(f"{key:22} {value:.1f}" if isinstance(value, float) else f"{key:22} {value}")
    if violations:
        sys.exit(1)


if __name__ == "__main__":
    main()
