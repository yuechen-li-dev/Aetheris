"""Run from the repository root. See README.md for the pinned Python environment."""

import argparse
import csv
import json
import statistics
import sys
import tempfile
import time
import tracemalloc
from collections import Counter
from pathlib import Path

import numpy as np
from compare import checked_grade, digest, finite_json
from patches import Unresolved, from_corpus
from tracing import solve
from witness import PLAN, fixtures, precision

METHODS = (
    ["grid" + str(i) for i in PLAN["grid"]]
    + [k + str(i) for k in ("cell", "wind") for i in PLAN["depth"]]
    + ["turn", "hybrid", "dispatch", "zoom"]
)


def corpus_grade(score, case, paths, dots):
    out = {"status": 1000, "time_ms": 0.0, "curves": [], "points": np.array(dots).tolist()}
    for path in paths:
        out["curves"].append(
            {
                "type": "CROSSING",
                "xyz": path[:, :3].tolist(),
                "uv1": path[:, 3:5].tolist(),
                "uv2": path[:, 5:7].tolist(),
                "s1_at_uv": path[:, 7:10].tolist(),
                "s2_at_uv": path[:, 10:].tolist(),
            }
        )
    return finite_json(checked_grade(score, case, out))


def execute(patches, method, memory=False):
    stats = Counter()
    if memory:
        tracemalloc.start()
    start = time.perf_counter()
    try:
        paths, dots = solve(patches, method, stats)
    except Unresolved as ex:
        stats["reason"] = str(ex)
        paths, dots = [], []
    stats["ms"] = (time.perf_counter() - start) * 1000
    if memory:
        stats["peak_bytes"] = tracemalloc.get_traced_memory()[1]
        tracemalloc.stop()
    stats["paths"], stats["points"] = len(paths), len(dots)
    return stats, paths, dots


def summarize(rows):
    results = {}
    for method in sorted({r["method"] for r in rows}):
        group = [r for r in rows if r["method"] == method]
        counts = {}
        for ms in PLAN["budgets_ms"] + [float("inf")]:
            counts[str(ms)] = dict(
                Counter("over budget" if row["ms"] > ms else row["grade"] for row in group)
            )
        results[method] = {
            "counts": counts,
            "median_ms": statistics.median(r["ms"] for r in group),
            "p95_ms": float(np.percentile([r["ms"] for r in group], 95)),
            "median_discovery_ms": statistics.median(r["discovery_ms"] for r in group),
        }
        print(method, counts["inf"], "median {:.2f} ms".format(results[method]["median_ms"]), flush=True)
    return results


def run(args, dest):
    if args.corpus:
        sys.path.insert(0, str(args.corpus.resolve() / "scoring"))
        import score

        files = sorted((args.corpus / "cases/data").glob("*.json"))
        cases = {p.stem: json.loads(p.read_bytes()) for p in files}
        inputs = [
            (name, list(from_corpus(case["surfaces"])), case)
            for name, case in cases.items()
            if sorted(s["type"] for s in case["surfaces"]) == ["nurbs", "plane"]
        ]
        if len(inputs) != 31 or len(cases) != 119:
            raise ValueError("Expected the K8a corpus and its 31 plane/spline pairs")
        fingerprint = digest(files)
    elif args.precision:
        inputs = [(w.name, w.patches, w) for w in precision()]
        fingerprint = digest([Path(__file__).with_name(name) for name in ("holdout.json", "witness.py")])
    elif args.challenge:
        from challenge import challenge

        inputs = [(w.name, w.patches, w) for w in challenge()]
        fingerprint = digest([Path(__file__).with_name("challenge.py")])
    else:
        inputs = [(w.name, w.patches, w) for w in fixtures()]
        fingerprint = digest([Path(__file__).with_name("holdout.json")])
    rows = []
    methods = args.methods or METHODS
    for method in methods:
        execute(inputs[0][1], method)
    with (dest / "progress.jsonl").open("w", encoding="utf8") as log:
        for index, (key, patches, case) in enumerate(inputs):
            for method in methods[index % len(methods) :] + methods[: index % len(methods)]:
                r, paths, dots = execute(patches, method)
                if args.memory:
                    again, _, _ = execute(patches, method, True)
                    r["peak_bytes"] = again["peak_bytes"]
                    assert (r["paths"], r["points"], r["reason"]) == (
                        again["paths"],
                        again["points"],
                        again["reason"],
                    )
                if "reason" in r:
                    grade = "refused"
                elif args.corpus:
                    result = corpus_grade(score, case, paths, dots)
                    grade = result["verdict"].lower()
                    (dest / (method + "-" + key + ".json")).write_text(
                        json.dumps(result, indent=2), encoding="utf8"
                    )
                else:
                    grade = case.grade(paths, dots)
                if not args.corpus and not args.challenge and case.kind == "loop":
                    # A diagnostic for loss of the feature under perturbation.
                    # Never use the known answer to select a discovery method.
                    gap = case.L * (case.b - 0.25) * abs(float(case.delta))
                    r["centre_gap_mm"] = gap
                    r["centre_in_band"] = int(gap <= PLAN["epsilon_mm"])
                row = dict(case=key, method=method, grade=grade, **r)
                print(json.dumps(row, allow_nan=False), file=log, flush=True)
                rows.append(row)
            if index % 20 == 0:
                print(index, key, flush=True)
    with (dest / "cases.csv").open("w", newline="", encoding="utf8") as file:
        writer = csv.DictWriter(file, list(dict.fromkeys(k for row in rows for k in row)))
        writer.writeheader()
        writer.writerows(rows)
    (dest / "summary.json").write_text(
        json.dumps({"inputs": fingerprint, "results": summarize(rows)}, indent=2), encoding="utf8"
    )


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    inputs = parser.add_mutually_exclusive_group()
    inputs.add_argument("--corpus", type=Path)
    inputs.add_argument("--challenge", action="store_true")
    inputs.add_argument("--precision", action="store_true")
    parser.add_argument("--methods", choices=METHODS, nargs="+")
    parser.add_argument("--memory", action="store_true")
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[2] / "artifacts/local/frictionlab/ssi"
    root.mkdir(parents=True, exist_ok=True)
    dest = Path(tempfile.mkdtemp(dir=root, prefix="k8d-"))
    print(dest, flush=True)
    run(args, dest)
