"""Second STEP read via OCCT. Preserve default volume and compare adaptive integration."""
import csv
import json
import math
from pathlib import Path
import sys

from OCP.BRepGProp import BRepGProp
from OCP.GProp import GProp_GProps
from OCP.IFSelect import IFSelect_RetDone
from OCP.STEPControl import STEPControl_Reader


def integrate(path):
    reader = STEPControl_Reader()
    if reader.ReadFile(str(path)) != IFSelect_RetDone or not reader.TransferRoots():
        raise ValueError("STEP transfer failed")
    shape = reader.OneShape()
    fixed = GProp_GProps()
    BRepGProp.VolumeProperties_s(shape, fixed)
    adaptive = GProp_GProps()
    # Integrate every closed shell with orientation. Never discard a shared instance.
    estimate = BRepGProp.VolumeProperties_s(shape, adaptive, 1e-9, True, False)
    return fixed.Mass(), adaptive.Mass(), estimate


def main(root):
    with (root / "results.csv").open(newline="") as stream:
        rows = list(csv.DictReader(stream))
    failures = []
    for row in rows:
        kernel, name = row["kernel"], row["case"]
        folder = root / name
        if row["stage"] != "step":
            if row["issues"] and kernel == "aetheris":
                failures.append((name, row["stage"], row["issues"]))
            continue
        problems = set(filter(None, row["issues"].split(",")))
        try:
            fixed, adaptive, estimate = integrate(folder / (kernel + ".step"))
            if not math.isclose(fixed, float(row["volume"]), rel_tol=1e-9, abs_tol=1e-7):
                problems.add("reader-disagreement")
            delta = adaptive - float(row["expected"])
            if abs(delta) <= (0.003 if name.startswith("cross-") else 1e-5):
                problems.discard("volume")
            else:
                problems.add("volume")
            if kernel == "aetheris" and name.startswith("cross-"):
                measured = json.loads((folder / "aetheris.json").read_text())["volume"]
                if not measured["lowerBoundMm3"] <= adaptive <= measured["upperBoundMm3"]:
                    problems.add("interval")
            if not 0 <= estimate <= 1e-9:
                problems.add("quadrature")
            row.update(adaptive=adaptive, adaptiveDelta=delta, estimatedRelativeError=estimate)
        except Exception as error:
            problems.add("adaptive-unavailable")
            row["adaptiveError"] = str(error)[:250]
        row["adaptiveIssues"] = ",".join(sorted(problems))
        if problems and kernel == "aetheris":
            failures.append((name, "step", row["adaptiveIssues"]))
    with (root / "adaptive.csv").open("w", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=list(dict.fromkeys(key for row in rows for key in row)))
        writer.writeheader()
        writer.writerows(rows)
    for kernel in ("aetheris", "cadability", "shapeit", "occt"):
        group = [r for r in rows if r["kernel"] == kernel and r["stage"] == "step"]
        print(kernel, "adaptive STEP", sum(not r["adaptiveIssues"] for r in group), "/", len(group))
    if failures:
        raise SystemExit(f"Aetheris disagreements: {failures}")


if __name__ == "__main__":
    main(Path(sys.argv[1]))
