"""Compact the exact native L1 runs. All times are milliseconds, memory is decimal MB."""
from pathlib import Path
from statistics import median
import argparse
import json
import shutil

ROOT = Path(__file__).resolve().parents[2] / "artifacts/local/large-assembly"


def packet(path):
    """Exclude the same two telemetry fields as the session-vs-fresh check."""
    data = json.loads(path.read_bytes())
    for definition in data["definitions"]:
        if shader := definition.get("shader"):
            shader.pop("cacheHit", None)
            shader.pop("generationMilliseconds", None)
    return data


def check_artifact(path, saved, display=False):
    if args.save:
        shutil.copyfile(path, saved)
    if args.compare:
        if display:
            if packet(saved) != packet(path):
                raise ValueError(f"Display packet changed: {path}")
        else:
            fields = ("name", "round", "i", "edit", "inputHash", "hash", "nodes", "leaves",
                      "definitions", "triangles", "edges", "storedTriangles", "uncheckedOverlaps", "rejected")
            def results(p):
                return [[row.get(k) for k in fields] for row in map(json.loads, p.read_text().splitlines())]
            if results(saved) != results(path):
                raise ValueError(f"Native result changed: {path}")


def read(scene, mode, count, threads="default"):
    rows = []
    hashes = {}
    for i in range(count):
        path = ROOT / f"{scene}-{mode}-{threads}-{i}.jsonl"
        samples = list(map(json.loads, path.read_text().splitlines()))
        if not samples:
            raise ValueError(f"No completed samples in {path}")
        if snapshot:
            check_artifact(path, snapshot / path.name)
        for r in samples:
            if "hash" in r and hashes.setdefault(r["edit"], r["hash"]) != r["hash"]:
                raise ValueError(f"Unstable hash in {path}")
        rows.extend(samples)
    return rows


def summarize(name, samples):
    def m(key):
        return median([r[key] for r in samples])

    def phase(key):
        return round(median([r["phases"]["assembly."+key] for r in samples]), 1)

    print(name, len(samples), round(m("total"), 1), phase("parse-project"), phase("m0-compile"),
          phase("place-bodies"), phase("validate-interference"), phase("overlaps"),
          round(m("mesh"), 1), round(m("allocated")/1e6, 1), round(max(r["peakBytes"] for r in samples)/1e6),
          m("rebuilt"), samples[0]["definitions"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    action = parser.add_mutually_exclusive_group()
    action.add_argument("--save", type=Path, help="Save all native samples and packets to a new directory.")
    action.add_argument("--compare", type=Path, help="Require equivalent results against a saved directory.")
    args = parser.parse_args()
    snapshot = args.save or args.compare
    if args.save:
        snapshot.mkdir()
    for scene in ["boxes-100", "line-100"]:
        for threads in ["default", "1"]:
            checks = read(scene, "check", 1, threads)
            if threads == "default":
                reference = checks
            elif [(r["edit"], r.get("hash"), r.get("rejected")) for r in checks] != [
                    (r["edit"], r.get("hash"), r.get("rejected")) for r in reference]:
                raise ValueError(f"Serial and default checks disagree for {scene}")
    print("scene n total parse m0 place interference overlap mesh allocatedMB peakMB rebuilt defs")
    for n, mode, processes in [(100, "edits", 3), (1000, "edits", 3), (3000, "repeat", 1), (10000, "base", 1)]:
        for family in ["boxes", "line"]:
            for suffix in (["", "-baked"] if n == 3000 else [""]):
                scene = f"{family}-{n}{suffix}"
                rows = read(scene, mode, processes)
                if snapshot:
                    check_artifact(ROOT / scene / "display.json", snapshot / f"{scene}.json", display=True)
                cold = [r for r in rows if r["round"] == 0 and r["i"] == 0]
                print("cold", [round(r["total"]) for r in cold])
                summarize(scene, cold)
                for i in range(1, max(r["i"] for r in rows)+1):
                    samples = [r for r in rows if r["i"] == i]
                    summarize("  "+("same" if i == 1 else samples[0]["edit"]), samples)
