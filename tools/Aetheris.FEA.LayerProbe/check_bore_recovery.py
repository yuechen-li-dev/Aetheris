"""Check the two CLI studies described in the F4 report against the independent fitted run."""
import csv
import json
from pathlib import Path
import sys


def check(path, finer, reference):
    study = json.loads(path.read_bytes())
    decisions = {q["name"]: q for q in study["study"]["quantities"]}
    raw = decisions["hole-top"]
    recovered = decisions["recovered.hole-top"]
    value = recovered["value"] / 1e6
    error = value / reference - 1
    print(f"{path.name}  {value:.5f} MPa  {error:+.2%} vs fitted  "
          f'{recovered["sensitivity"]:.2%} grid sensitivity  {recovered["status"]}')
    if decisions["probe.tip"]["status"] != "converged" or raw["status"] != "unresolved":
        raise ValueError("The fixed tip and raw wall station must have separate decisions")
    if recovered["positionMeters"] != raw["positionMeters"] or recovered["sensitivity"] >= raw["sensitivity"]:
        raise ValueError("Recovery must reduce grid sensitivity at the same physical point")
    if finer:
        if not study["success"] or recovered["status"] != "converged" or abs(error) > .05:
            raise ValueError("Finer recovered stress failed qualification or missed the fitted check")
    elif study["unmet"] != ["recovered.hole-top"] or recovered["status"] != "unresolved":
        raise ValueError("The coarse study must withhold the requested stress")
    return abs(error)


if __name__ == "__main__":
    if len(sys.argv) != 4:
        raise SystemExit("usage: check_bore_recovery.py fitted.csv coarse.json finer.json")
    fitted, coarse, fine = map(Path, sys.argv[1:])
    with fitted.open(newline="") as file:
        refs = list(csv.DictReader(file))
    if [int(r["refinement"]) for r in refs] != [1, 2, 3]:
        raise ValueError("Run readiness_reference.py first")
    reference = float(refs[-1]["top_MPa"])
    if check(coarse, False, reference) <= check(fine, True, reference):
        raise ValueError("Refining the background grid did not reduce the discrepancy")
