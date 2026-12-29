"""Compare the exact plane and four neighboring planes against the design and OCCT."""

import csv
import json
import math
import subprocess
import tempfile
from pathlib import Path

import FreeCAD
import Part
from step_sections import design, length, probes

# I = inner wire, O = outer wire. Each row specifies below, at and above.
TRANSITIONS = [
    ("double", 5.49, [(-7, 0)], "IIIO", "IIIO", "IIO"),
    ("bowl", 5.64, [(8, 0)], "IIO", "IIO", "IO"),
    ("bore", 5.64, [(8, 0)], "IIO", "IIO", "IO"),
    ("bore", 6.44, [(12, 0)], "IO", "IO", "IO"),
    ("bowl", 8.24, [(0, -18), (0, 18)], "IO", "OO", "OO"),
    ("bore", 9, [(-20, 0), (20, 0)], "OO", "OOOO", "OOOO"),
]


def residual(p, model, z):
    # A finite angular stencil can miss both sides of a cusp. Evaluate the
    # defining inequalities directly, including which side of each trim survives.
    x, y = p.x, p.y
    terms = [abs(x) - 20, abs(y) - 18, math.sqrt(100 * (z - 5)) - math.hypot(x, y)]
    if model == "bore":
        terms.append(2 - math.hypot(x - 10, y))
    else:
        terms.append(min(2 - abs(x - 10), 3 - abs(y)))
    if model == "double":
        terms.append(min(3 - abs(x + 10), 4 - abs(y)))
    return abs(max(terms))


def run():
    root = Path("artifacts/local/frictionlab/ssi")
    root.mkdir(parents=True, exist_ok=True)
    out = Path(tempfile.mkdtemp(dir=root, prefix="contacts-"))
    print(out.resolve(), flush=True)
    failures = []
    with (out / "contacts.csv").open("w", newline="", encoding="utf8") as stream:
        writer = csv.writer(stream)
        writer.writerow(
            [
                "model",
                "z",
                "delta",
                "expected",
                "roles",
                "contacts",
                "design_mm",
                "aetheris_mm",
                "perimeter_error_mm",
                "max_residual_mm",
                "section_mm",
                "slice_mm",
                "slice_wires",
                "slice_closed",
                "verdict",
            ]
        )
        for model, level, touches, below, at, above in TRANSITIONS:
            path = Path("fixtures/Canonical/Surfacing") / f"section-{model}.step"
            solid = Part.read(str(path.resolve()))
            assert solid.isValid() and len(solid.Solids) == 1
            for delta in (-0.0001, -0.00001, 0, 0.00001, 0.0001):
                z = round(level + delta, 6)
                expected = below if delta < 0 else above if delta > 0 else at
                name = f"{model}-{z}"
                args = [
                    "dotnet",
                    "Aetheris.CLI/bin/Release/net10.0/aetheris.dll",
                    "analyze",
                    "section",
                    str(path),
                    "--xy",
                    "--offset",
                    str(z),
                    "--json",
                    "--out",
                    str(out / f"{name}.svg"),
                ]
                data = subprocess.run(args, capture_output=True, text=True, check=True).stdout
                (out / f"{name}.json").write_text(data, encoding="utf8")
                a = json.loads(data)
                roles = "".join(sorted(loop["role"][0] for loop in a["loops"]))
                hits = a["contacts"]
                points = touches if delta == 0 else []
                matched = len(hits) == len(points) and all(
                    any(math.hypot(h["point"]["u"] - x, h["point"]["v"] - y) < 1e-6 for h in hits)
                    for x, y in points
                )
                segments = [s for loop in a["loops"] for s in loop["segments"]]
                total = sum(map(length, segments))
                exact, _ = design(model, z)
                gap = max((residual(p, model, z) for s in segments for p in probes(s, z)), default=math.inf)
                ok = (
                    matched
                    and roles == expected
                    and abs(total - exact) < 0.001
                    and gap < 1e-5
                    and all(loop["isClosed"] for loop in a["loops"])
                    and not a["normalization"]["diagnostics"]
                    and not a["normalization"]["unaccountedFragmentCount"]
                    and not any(
                        n.startswith(("Unsupported", "OpenSection", "arrangement-rejected"))
                        for n in a["notes"]
                    )
                )
                if not ok:
                    failures.append(name)
                # Report both OCCT algorithms, even when they disagree with one another.
                cut = solid.section(Part.makePlane(80, 80, FreeCAD.Vector(-40, -40, z)))
                wires = solid.slice(FreeCAD.Vector(0, 0, 1), z)
                writer.writerow(
                    [
                        model,
                        z,
                        delta,
                        expected,
                        roles,
                        len(hits),
                        exact,
                        total,
                        abs(total - exact),
                        gap,
                        sum(e.Length for e in cut.Edges),
                        sum(w.Length for w in wires),
                        len(wires),
                        bool(wires) and all(w.isClosed() for w in wires),
                        "pass" if ok else "failed",
                    ]
                )
                stream.flush()
                print(name, roles, len(hits), round(total - exact, 8), round(gap, 8), ok, flush=True)
    if failures:
        raise SystemExit(f"Contact check failed on {failures}")


if __name__ == "__main__":
    run()
