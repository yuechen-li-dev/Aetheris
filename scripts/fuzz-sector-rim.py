"""Grade typed Firmament specializations using a BREPBench checkout (Python 3.11+)."""

import argparse
from collections import Counter
import json
from pathlib import Path
import subprocess
import sys
from tempfile import mkdtemp


ROOT = Path(__file__).resolve().parents[1]
CASES = {
    "sector-rim-distance-angle": ("chamfer", "SectorRimChamfer", "sector-rim"),
    "blind-bored-block-grown": ("offset", "BlindBoredBlockGrown", "blind-bored-block"),
}
RUNNER = ROOT / "tools/BrepBench.TemplateRunner/bin/Release/net10.0/BrepBench.TemplateRunner.dll"


def main():
    sys.stdout.reconfigure(errors="backslashreplace")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("brepbench", type=Path)
    parser.add_argument("--case", choices=CASES, default="sector-rim-distance-angle")
    parser.add_argument("--runner", type=Path, default=RUNNER, help="build the Release runner before replaying")
    parser.add_argument("--seed-prefix")
    parser.add_argument("--seeds", type=int, default=8)
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    if args.seeds < 0:
        parser.error("--seeds must be nonnegative")

    bench = args.brepbench.resolve()
    sys.path.insert(0, str(bench / "harness"))
    import run
    import step
    import suite

    category, template_name, local_name = CASES[args.case]
    template = ROOT / f"fixtures/Regression/{category.title()}/BrepBench/{args.case}.firmament"
    case = suite.read_case(bench / f"cases/{category}/{args.case}.md")
    family = case["family"]
    rows = [("nominal", "public", family.public)]
    rows.extend(("public probe", name, values) for name, values in family.probes())
    for seed in range(args.seeds):
        key = f"{args.seed_prefix or 'aetheris-' + local_name}-{seed}"
        rows.extend(("local seed", f"{key}/{index}", values) for index, values in family.secret(key))
    public = family.public
    invalid = (
        ("radius", 0), ("half_angle", 90), ("distance", public["radius"]),
        ("angle", 100),
    ) if category == "chamfer" else (
        ("growth", 0), ("depth", public["height"]), ("diameter", public["width"]),
        ("fillet", public["height"] / 2),
    )
    rows.extend(("invalid", field, dict(public, **{field: value})) for field, value in invalid)

    artifacts = args.out or ROOT / f"artifacts/local/{local_name}-fuzz"
    artifacts.mkdir(parents=True, exist_ok=True)
    output = Path(mkdtemp(prefix="run-", dir=artifacts)).resolve()
    print(f"Replay artifacts in {output}", flush=True)
    payloads = (
        {("halfAngle" if key == "half_angle" else key): value for key, value in numbers.items()}
        for _, _, numbers in rows
    )
    replies = subprocess.run(
        ["dotnet", str(args.runner.resolve()), str(template), template_name, str(output)],
        input="".join(json.dumps(p) + "\n" for p in payloads), text=True,
        stdout=subprocess.PIPE, timeout=max(120, len(rows)), check=True,
    )
    receipts = [json.loads(line) for line in replies.stdout.splitlines()]
    if len(receipts) != len(rows):
        raise RuntimeError(f"Expected {len(rows)} runner replies, received {len(receipts)}")

    counts = Counter()
    with (output / "results.jsonl").open("w", encoding="utf-8") as log:
        for index, ((tier, name, numbers), receipt) in enumerate(zip(rows, receipts)):
            path = output / f"{index:04}.step"
            if receipt["index"] != index:
                raise RuntimeError(f"Unexpected runner receipt {receipt['index']} at row {index}")
            expected = None if tier == "invalid" else run.at(case, numbers, name)
            outcome, why, measured = grade(run, step, path, receipt, expected)
            counts[tier, outcome] += 1
            log.write(json.dumps(dict(tier=tier, name=name, numbers=numbers, outcome=outcome,
                                      reason=why, measured=measured, receipt=receipt)) + "\n")
            if outcome not in ("pass", "rejected"):
                print(f"{tier} {name}: {outcome}: {why}", flush=True)
    for (tier, outcome), count in counts.items():
        print(f"{tier}: {count} {outcome}")
    return int(any(outcome not in ("pass", "rejected") for _, outcome in counts))


def grade(run, step, path, receipt, case):
    if case is None:
        diagnostics = receipt["diagnostics"]
        if not path.exists() and any("require-failed" in item["Code"] for item in diagnostics):
            return "rejected", "", None
        return "wrong", "Invalid geometry was not rejected by Require", None
    if receipt["status"] != "ok":
        return "refused", "; ".join(item["Message"] for item in receipt["diagnostics"]), None
    if not path.exists():
        return "wrong", "No STEP output", None
    verdict = step.verdict(step.read(path))
    if verdict in run.NOT_A_SOLID:
        return "wrong", run.NOT_A_SOLID[verdict], None
    measured = run.mass_of(str(path), 30)
    if measured.get("solids") != 1 or "volume" not in measured:
        return "wrong", measured.get("invalid", measured.get("error", "Expected one measured solid")), measured
    outcome, why = run.grade_step(case, measured)
    if outcome == "pass" and receipt["reimportedShells"] != 1:
        detail = "; ".join(receipt["reimportDiagnostics"] or [])
        return "wrong", f"Aetheris STEP reimport expected one shell. {detail}", measured
    return outcome, why, measured


if __name__ == "__main__":
    sys.exit(main())
