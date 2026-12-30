"""Run the Release measurement process under a managed heap and time limit."""
from pathlib import Path
import argparse
import json
import os
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2] / "artifacts/local/large-assembly"
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("scenes", nargs="+")
parser.add_argument("--mode", choices=["check", "base", "edits", "repeat", "collision"], default="repeat")
parser.add_argument("--processes", type=int, default=1)
parser.add_argument("--sessions", type=int, default=1)
parser.add_argument("--threads", type=int)
parser.add_argument("--timeout", type=int, default=180)
args = parser.parse_args()
if min(args.processes, args.sessions, args.timeout, args.threads if args.threads is not None else 1) < 1:
    parser.error("Expected positive process, session, timeout and thread counts.")
exe = ROOT / "bin/measure.dll"
for scene in args.scenes:
    if not re.fullmatch(r"(boxes|line)-\d+(-v\d+)?(-expanded)?(-baked)?", scene):
        parser.error(f"Invalid generated scene name: {scene}")
    cmd = ["dotnet", str(exe), str(ROOT / scene), args.mode, str(args.sessions)]
    if args.threads:
        cmd.append(str(args.threads))
    for i in range(args.processes):
        tag = f"{scene}-{args.mode}-{args.threads or 'default'}-{i}"
        print(tag, flush=True)
        with (ROOT / (tag+".jsonl")).open("w") as out, (ROOT / (tag+".log")).open("w") as log:
            try:
                subprocess.run(cmd, stdout=out, stderr=log, check=True, timeout=args.timeout,
                               env=dict(os.environ, DOTNET_GCHeapHardLimit="80000000"))
            except (subprocess.TimeoutExpired, subprocess.CalledProcessError) as error:
                print(error, file=log)
                sys.exit(f"Stopped at {tag}. See {log.name}")
        rows = [json.loads(line) for line in (ROOT / (tag+".jsonl")).read_text().splitlines()]
        count = {"base": 1, "repeat": 3, "collision": 3, "check": 4 if scene.startswith("boxes") else 5,
                 "edits": 4 if scene.startswith("boxes") else 6}[args.mode]
        if len(rows) != count * args.sessions or any(r.get("uncheckedOverlaps") for r in rows):
            sys.exit(f"Missing rows or unverified overlaps in {tag}")
        print("total ms", [round(r.get("total", r["compile"])) for r in rows], flush=True)
