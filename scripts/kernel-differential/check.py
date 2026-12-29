"""Run with FreeCAD's Python. Re-read a completed run without rebuilding the C# probes."""
import csv
import json
from pathlib import Path
import sys

import FreeCAD as App
import Part

V = App.Vector


def tool(name, case):
    if name == "Tangent":
        return Part.makeCylinder(1, 12, V(case["x"], 5, -1))
    x, z, height = {"A": (2, 2, 2), "B": (6, 6, 2), "Pocket": (6, 9, 2), "Through": (6, -1, 12)}[name]
    return Part.makeBox(2, 2, height, V(x, x, z))


def construct(case):
    if not case["cuts"]:
        a = Part.makeCylinder(5, 20, V(0, 0, -10))
        b = Part.makeCylinder(case["radius"], 20, V(-10, 0, 0), V(1, 0, 0))
        return a.common(b)
    part = Part.makeBox(10, 10, 10)
    for name in case["cuts"]:
        part = part.cut(tool(name, case))
    return part


def measure(shape, case):
    solids = shape.Solids
    shells = shape.Shells
    return dict(volume=shape.Volume, shells=len(shells), faces=len(shape.Faces), solids=len(solids),
                volumes=[s.Volume for s in shells],
                closed=all(s.isClosed() for s in shells), valid=shape.isValid(),
                material="".join("1" if shape.isInside(V(*p), 1e-7, False) else "0" for p in case["points"]),
                repeated=len(solids) > 1 and all(s.isPartner(solids[0]) and s.Placement == solids[0].Placement for s in solids))


def issues(m, case):
    # K1 comparison budget in mm³. Always retain the measured difference as well.
    tolerance = 0.003 if "radius" in case else 1e-5
    if not abs(m["volume"] - case["volume"]) <= tolerance:
        yield "volume"
    if m.get("solids", 1) != 1:
        yield "solid-count"
    if m["shells"] != case["shells"]:
        yield "shell-count"
    if m["faces"] <= 0:
        yield "no-faces"
    if "closed" in m and not m["closed"]:
        yield "open"
    if "valid" in m and not m["valid"]:
        yield "invalid"
    if "material" in m and m["material"] != case["material"]:
        yield "membership"
    if "volumes" in m:
        if sum(v > 0 for v in m["volumes"]) != 1 or any(v == 0 for v in m["volumes"]):
            yield "orientation"
        if abs(sum(m["volumes"]) - m["volume"]) > tolerance:
            yield "shell-sum"
    if "lo" in m and not m["lo"] - 1e-10 <= case["volume"] <= m["hi"] + 1e-10:
        yield "interval"


def replay(folder):
    case = json.loads((folder / "case.json").read_text())
    exits = json.loads((folder / "exit.json").read_text())
    for kernel in ("aetheris", "cadability", "shapeit", "occt"):
        step = folder / (kernel + ".step")
        for stage in ("native", "step"):
            row = dict(case=folder.name, kernel=kernel, stage=stage, expected=case["volume"])
            try:
                if stage == "step":
                    code = exits.get("build" if kernel == "aetheris" else kernel, 0)
                    if code:
                        raise ValueError(f"build/export exited {code}")
                    data = measure(Part.read(str(step)), case)
                elif kernel == "occt":
                    shape = construct(case)
                    data = measure(shape, case)
                    shape.exportStep(str(step))
                else:
                    data = json.loads((folder / (kernel + ".json")).read_text(encoding="utf-8-sig"))
                    if kernel == "aetheris":
                        if exits["measure"]:
                            raise ValueError(str(data.get("diagnostics", "measure failed"))[:250])
                        volume = data["volume"]
                        data = dict(**data["topology"], volume=volume["valueMm3"],
                                    lo=volume["lowerBoundMm3"], hi=volume["upperBoundMm3"])
                row.update(data, delta=data["volume"] - case["volume"])
                row["issues"] = ",".join(issues(data, case))
            except Exception as error:
                row["issues"] = "unavailable"
                row["error"] = str(error)[:250]
            yield row


def between_cuts(folder):
    case = json.loads((folder / "case.json").read_text())
    if len(case["cuts"]) != 2:
        return
    first, second = case["cuts"]
    previous = folder.parent / first
    before = json.loads((previous / "case.json").read_text())
    for kernel in ("aetheris", "cadability", "shapeit", "occt"):
        row = dict(case=folder.name, kernel=kernel, stage="between", expected=case["volume"])
        try:
            stock = Part.read(str(previous / (kernel + ".step")))
            errors = list(issues(measure(stock, before), before))
            if errors:
                row["issues"] = "refused input: " + ",".join(errors)
            else:
                # The second cut is explicitly an OCCT operation on the first kernel's STEP.
                data = measure(stock.cut(tool(second, case)), case)
                row.update(data, delta=data["volume"] - case["volume"])
                row["issues"] = ",".join(issues(data, case))
        except Exception as error:
            row["issues"] = "unavailable"
            row["error"] = str(error)[:250]
        yield row


def main(root):
    rows = []
    for spec in sorted(root.glob("*/case.json")):
        rows.extend(replay(spec.parent))
    for spec in sorted(root.glob("*/case.json")):
        rows.extend(between_cuts(spec.parent))
    if not rows:
        raise SystemExit("No cases")
    with (root / "results.csv").open("w", newline="") as out:
        writer = csv.DictWriter(out, fieldnames=list(dict.fromkeys(key for row in rows for key in row)))
        writer.writeheader()
        writer.writerows(rows)
    print("OCCT", Part.OCC_VERSION, "FreeCAD", App.Version()[:3], flush=True)
    for kernel in ("aetheris", "cadability", "shapeit", "occt"):
        for stage in ("native", "step", "between"):
            group = [r for r in rows if r["kernel"] == kernel and r["stage"] == stage]
            print(kernel, stage, sum(not r["issues"] for r in group), "/", len(group), flush=True)


if __name__ == "__main__":
    main(Path(sys.argv[1]))
