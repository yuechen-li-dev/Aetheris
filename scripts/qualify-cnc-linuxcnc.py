#!/usr/bin/env python3
"""Cross-check trusted Aetheris controller packages using LinuxCNC 2.9 rs274.

Run on Linux. This is an offline test with synthetic tool lengths. No HAL or
machine connection. The comparison consumes canonical calls, never G-code words.
"""
import argparse
import collections
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile


# Standalone rs274 prints four decimal places in its canonical trace.
TOLERANCE = 0.000050001


def expected(setup):
    """Expand the motion stream into the actions visible in the standalone trace."""
    # The nonrandom interpreter selects a T number but CHANGE_TOOL reports
    # its one-based index in tools.tbl. The table below preserves setup order.
    index_by_tool = {tool["slot"]: i for i, tool in enumerate(setup["tools"], 1)}
    if len(index_by_tool) != len(setup["tools"]):
        raise ValueError("Duplicate tool number in setup")
    previous = (0, 0)
    for i, event in enumerate(setup["program"]["events"], 1):
        kind, point = event["kind"], event["to"]
        xy = point["xy"]["x"], point["xy"]["y"]
        z = point["z"]
        if kind == "Setup":
            continue
        if kind == "ToolChange":
            slot = event["slot"]
            yield i, "SELECT_TOOL", (slot,)
            yield i, "CHANGE_TOOL", (index_by_tool[slot],)
            yield i, "USE_TOOL_LENGTH_OFFSET", (0, 0, 20 + slot, 0, 0, 0, 0, 0, 0)
            yield i, "STRAIGHT_TRAVERSE", (*previous, z, 0, 0, 0)
            yield i, "STRAIGHT_TRAVERSE", (*xy, z, 0, 0, 0)
        elif kind == "Begin":
            data = event["cutting"]
            yield i, "SET_SPINDLE_SPEED", (0, data["rpm"])
            yield i, "START_SPINDLE_CLOCKWISE", (0,)
            yield i, "FLOOD_ON" if data["coolant"] == "Flood" else "FLOOD_OFF", ()
        elif kind == "End":
            yield i, "STOP_SPINDLE_TURNING", (0,)
            yield i, "FLOOD_OFF", ()
        elif event["mode"] == "Rapid":
            yield i, "STRAIGHT_TRAVERSE", (*xy, z, 0, 0, 0)
        else:
            yield i, "SET_FEED_RATE", (event["feedMmPerMin"],)
            if kind == "Arc":
                c = event["center"]
                direction = 1 if event["sweep"] > 0 else -1
                yield i, "ARC_FEED", (*xy, c["x"], c["y"], direction, z, 0, 0, 0)
            else:
                yield i, "STRAIGHT_FEED", (*xy, z, 0, 0, 0)
        previous = xy
    yield i, "PROGRAM_END", ()


def actions(trace):
    """Check modes and strip only interpreter housekeeping and redundant stops."""
    started = spinning = ended = False
    required = {"USE_LENGTH_UNITS": "CANON_UNITS_MM", "SELECT_PLANE": "CANON_PLANE_XY",
                "SET_MOTION_CONTROL_MODE": "CANON_EXACT_STOP"}
    seen = set()
    for line in trace.splitlines():
        match = re.fullmatch(r"\s*(\d+)\s+N\S+\s+(\w+)\((.*)\)", line)
        if not match:
            raise ValueError(f"Unrecognized rs274 trace line {line!r}")
        number, name, payload = match.groups()
        if name in ("COMMENT", "ON_RESET", "START_CHANGE", "MIST_OFF"):
            continue
        if ended:
            raise ValueError(f"Call after program end at {number}")
        if name in required:
            if payload != required[name]:
                raise ValueError(f"Unexpected mode at {number}: {line}")
            seen.add(name)
            continue
        if name == "SET_FEED_REFERENCE" and payload == "CANON_XYZ":
            continue
        args = tuple(map(float, payload.replace(",", " ").split()))
        if name == "SET_G5X_OFFSET" and args[0] == 1 and not any(args[1:]):
            seen.add(name)
            continue
        if name in ("SET_G92_OFFSET", "SET_XY_ROTATION", "SET_FEED_MODE", "SET_SPINDLE_MODE") and not any(args):
            seen.add(name)
            continue
        if name == "SELECT_TOOL":
            missing = (set(required) | {"SET_G5X_OFFSET", "SET_FEED_MODE", "SET_SPINDLE_MODE"}) - seen
            if missing:
                raise ValueError(f"Missing initialization {sorted(missing)}")
            started = True
        if not started and name in ("USE_TOOL_LENGTH_OFFSET", "SET_SPINDLE_SPEED", "FLOOD_OFF") and not any(args):
            continue
        if name == "SET_FEED_RATE" and not any(args) and not spinning:
            continue
        if name == "STOP_SPINDLE_TURNING":
            if not spinning:
                continue
            spinning = False
        if name == "START_SPINDLE_CLOCKWISE":
            spinning = True
        if name == "PROGRAM_END":
            ended = True
        yield number, name, args


def compare(setup, trace):
    actual = actions(trace)
    counts = collections.Counter()
    largest = 0
    position = None
    rate = 0
    minutes = 0.0
    for index, name, args in expected(setup):
        number, got, values = next(actual, ("EOF", "missing call", ()))
        if got != name or len(args) != len(values) or any(
                not math.isclose(a, b, abs_tol=TOLERANCE, rel_tol=0) for a, b in zip(args, values)):
            raise ValueError(f"Event {index}, canonical call {number}: expected {name}{args}, got {got}{values}")
        if name in ("STRAIGHT_TRAVERSE", "STRAIGHT_FEED", "ARC_FEED"):
            largest = max(largest, *(abs(a-b) for a, b in zip(args, values)))
        # Reconstruct time independently from rs274's rounded canonical calls.
        # A tiny feed rate or arc can disappear at trace precision.
        if name == "SET_FEED_RATE":
            rate = values[0]
        elif name == "STRAIGHT_TRAVERSE":
            position = values[:3]
        elif name in ("STRAIGHT_FEED", "ARC_FEED"):
            end = values[:3] if name == "STRAIGHT_FEED" else (*values[:2], values[5])
            if not position or rate <= 0 or (name == "ARC_FEED" and position[:2] == end[:2]):
                minutes = None
            if minutes is not None:
                if name == "STRAIGHT_FEED":
                    distance = math.dist(position, end)
                else:
                    x, y, cx, cy, direction = values[:5]
                    dx, dy = position[0] - cx, position[1] - cy
                    sweep = direction * (math.atan2(y - cy, x - cx) - math.atan2(dy, dx))
                    distance = math.hypot(dx, dy) * (sweep % math.tau)
                minutes += distance / rate
            position = end
        counts[name] += 1
    if next(actual, None) is not None:
        raise ValueError("Extra canonical calls")
    planned = setup["process"].get("timing")
    return {"actions": counts, "maxCoordinateDeltaMm": largest, "traceFeedMinutes": minutes,
            "feedDeltaSeconds": (minutes - planned["feedMinutes"]) * 60 if planned and minutes is not None else None}


def run(package, binary, output):
    receipt = json.loads((package / "replay.json").read_bytes())
    job = (package / "job.json").read_bytes()
    setups = json.loads(job)["setups"]
    names = ["program.ngc"] if len(setups) == 1 else ["op10.ngc", "op20.ngc"]
    hashes = {name: hashlib.sha256((package / name).read_bytes()).digest() for name in names}
    digest = hashes[names[0]] if len(names) == 1 else hashlib.sha256(b"".join(hashes.values())).digest()
    if digest.hex() != receipt["controller"]["sha256"] or hashlib.sha256(job).hexdigest() != receipt["jobSha256"]:
        raise ValueError("Package differs from replay.json")
    for setup, name in zip(setups, names, strict=True):
        run_setup(package, binary, output, setup, package / name, hashes[name].hex())


def run_setup(package, binary, output, setup, program, digest):
    output.mkdir(parents=True, exist_ok=True)
    work = Path(tempfile.mkdtemp(prefix=package.name + "-", dir=output))
    # G21 sets program units. Tool table values follow the machine's LINEAR_UNITS.
    (work / "metric.ini").write_text("[TRAJ]\nLINEAR_UNITS = mm\nANGULAR_UNITS = degree\n"
                                     "[RS274NGC]\nPARAMETER_FILE = state.var\n")
    (work / "tools.tbl").write_text("".join(
        f"T{s} P{s} Z{20+s} D{t['cutter']['diameter']:.8f}\n" for t in setup["tools"] for s in [t["slot"]]))
    cmd = [binary, "-g", "-n", "2", "-i", "metric.ini", "-t", "tools.tbl", "-v", "state.var"]
    # Seed a private parameter file with the interpreter's defaults.
    (work / "init.ngc").write_text("M2\n")
    for source in ("init.ngc", str(program.resolve())):
        result = subprocess.run([*cmd, source], cwd=work, capture_output=True, text=True, timeout=60,
                                env={**os.environ, "LC_ALL": "C"})
        (work / "canonical.txt").write_text(result.stdout)
        (work / "stderr.txt").write_text(result.stderr)
        if result.returncode or "PROGRAM_END()" not in result.stdout:
            raise ValueError(f"rs274 failed in {work}: {result.stderr}")
    summary = {"programSha256": digest, **compare(setup, result.stdout)}
    (work / "comparison.json").write_text(json.dumps(summary, indent=2) + "\n")
    print(program, work, json.dumps(summary))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("packages", type=Path, nargs="+")
    parser.add_argument("--rs274", default="rs274")
    parser.add_argument("--output", type=Path, default=Path(__file__).resolve().parents[1] / "artifacts/local/linuxcnc")
    args = parser.parse_args()
    rs274 = shutil.which(args.rs274)
    if not rs274:
        parser.error("Install LinuxCNC rs274 or supply --rs274 PATH")
    for folder in args.packages:
        run(folder, str(Path(rs274).resolve()), args.output)
