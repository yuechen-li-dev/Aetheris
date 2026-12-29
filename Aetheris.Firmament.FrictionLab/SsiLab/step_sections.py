"""Run with FreeCAD's Python from the repo root after building the Release CLI."""

import csv
import itertools
import json
import math
import subprocess
import tempfile
from pathlib import Path

import FreeCAD
import Part


def length(segment):
    if segment["radius"] is not None:
        return segment["radius"] * abs(segment["sweepRadians"])
    a, b = segment["start"], segment["end"]
    return math.hypot(b["u"] - a["u"], b["v"] - a["v"])


def probes(segment, z):
    a, b = segment["start"], segment["end"]
    for i in range(13):
        t = i / 12
        if segment["radius"] is None:
            yield FreeCAD.Vector(*(a[k] + t * (b[k] - a[k]) for k in ("u", "v")), z)
        else:
            center = segment["center"]
            angle = math.atan2(a["v"] - center["v"], a["u"] - center["u"])
            angle += (-1 if segment["direction"] == "cw" else 1) * t * abs(segment["sweepRadians"])
            yield FreeCAD.Vector(
                center["u"] + segment["radius"] * math.cos(angle),
                center["v"] + segment["radius"] * math.sin(angle),
                z,
            )


def design(model, z):
    """Independent planar set. The roof removes a disk, clipped against stock and apertures."""
    rectangles = [(-20, 20, -18, 18)]
    if model != "bore":
        rectangles.append((8, 12, -3, 3))
    if model == "double":
        rectangles.append((-13, -7, -4, 4))
    r = math.sqrt(100 * max(0, z - 5))

    def inside(x, y):
        return (
            abs(x) < 20
            and abs(y) < 18
            and x * x + y * y > r * r
            and not any(a < x < b and c < y < d for a, b, c, d in rectangles[1:])
            and (model != "bore" or (x - 10) ** 2 + y * y > 4)
        )

    # Each straight edge contributes its length outside the disk. Keep all
    # line-circle angles, including redundant splits on the extended lines.
    angles = [0, math.tau]

    def side(x, low, high, rotation):
        # A side tangent still splits the angular domain. Otherwise the midpoint
        # of a retained arc can land exactly at the touch and reject the arc.
        if abs(x) > r:
            return high - low
        theta = math.acos(x / r)
        angles.extend((rotation + sign * theta) % math.tau for sign in [-1, 1])
        h = math.sqrt(r * r - x * x)
        return high - low - max(0, min(h, high) - max(-h, low))

    length = 0
    for a, b, c, d in rectangles:
        length += (
            side(a, c, d, 0) + side(b, c, d, 0) + side(c, a, b, math.pi / 2) + side(d, a, b, math.pi / 2)
        )
    if model == "bore":
        length += 4 * math.acos(max(-1, min(1, (r * r - 104) / 40)))
        if 8 < r < 12:
            theta = math.acos((r * r + 96) / (20 * r))
            angles.extend([theta, math.tau - theta])
    angles.sort()
    for a, b in itertools.pairwise(angles):
        t = (a + b) / 2
        # Evaluate just outside the disk on the material side.
        if inside((r + 1e-9) * math.cos(t), (r + 1e-9) * math.sin(t)):
            length += r * (b - a)

    def straddles(p):
        # A corner may have a material wedge narrower than 45 degrees.
        return (
            len(
                {
                    inside(p.x + 1e-4 * math.cos(i * math.tau / 64), p.y + 1e-4 * math.sin(i * math.tau / 64))
                    for i in range(64)
                }
            )
            == 2
        )

    return length, straddles


def run():
    root = Path("artifacts/local/frictionlab/ssi")
    root.mkdir(parents=True, exist_ok=True)
    out = Path(tempfile.mkdtemp(dir=root, prefix="step-"))
    print(out.resolve(), flush=True)
    with (out / "sections.csv").open("w", newline="", encoding="utf8") as stream:
        writer = csv.writer(stream)
        writer.writerow(
            [
                "model",
                "z",
                "occt_mm",
                "aetheris_mm",
                "delta_mm",
                "roles",
                "occt_wires",
                "max_probe_mm",
                "slice_mm",
                "design_mm",
                "design_error_mm",
                "off_boundary",
                "verdict",
                "notes",
            ]
        )
        failures = []
        for model in ["bore", "bowl", "double", "plateau"]:
            plateau = model == "plateau"
            path = Path("fixtures/Canonical/Surfacing") / (
                "g2-planar-plateau.step" if plateau else f"section-{model}.step"
            )
            solid = Part.read(str(path.resolve()))
            assert solid.isValid() and len(solid.Solids) == 1
            for z in [5.8, 6.75, 7.8] if plateau else [4, 5, 5.1, 5.57, 5.81, 6, 6.31, 6.65, 7, 8, 9.6, 10]:
                extent = 60 if plateau else 40
                plane = Part.makePlane(2 * extent, 2 * extent, FreeCAD.Vector(-extent, -extent, z))
                reference = solid.section(plane)
                ref = sum(e.Length for e in reference.Edges)
                count = len(Part.sortEdges(reference.Edges))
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
                    *(["--out", str(out / f"{path.stem}-{z}.svg")] if z in (5.57, 6, 6.75) else []),
                ]
                result = subprocess.run(args, capture_output=True, text=True, check=True)
                (out / f"{path.stem}-{z}.json").write_text(result.stdout, encoding="utf8")
                answer = json.loads(result.stdout)
                actual = sum(length(s) for loop in answer["loops"] for s in loop["segments"])
                roles = " ".join(sorted(loop["role"] for loop in answer["loops"]))
                notes = [
                    x
                    for x in answer["notes"]
                    if x.startswith(("Unsupported", "arrangement-rejected", "OpenSection"))
                ]
                points = [p for loop in answer["loops"] for s in loop["segments"] for p in probes(s, z)]
                distance = max((Part.Vertex(p).distToShape(reference)[0] for p in points), default=None)
                wires = solid.slice(FreeCAD.Vector(0, 0, 1), z)
                sliced = sum(w.Length for w in wires)
                expected = error = off = None
                if not plateau:
                    expected, straddles = design(model, z)
                    off = sum(not straddles(p) for p in points)
                    error = abs(expected - actual)
                verdict = "failed"
                if z == 5:
                    if any("singular-projection" in note for note in notes):
                        verdict = "declined"
                elif (
                    points
                    and not notes
                    and not off
                    and (plateau or error < 0.001)
                    and all(loop["isClosed"] for loop in answer["loops"])
                    and not answer["normalization"]["diagnostics"]
                    and not answer["normalization"]["unaccountedFragmentCount"]
                    and roles.count("Outer") == (4 if z > 9 else 1)
                ):
                    section_ok = (
                        abs(ref - actual) < 0.001 and distance < 0.001 and count == len(answer["loops"])
                    )
                    slice_ok = (
                        abs(sliced - actual) < 0.001
                        and len(wires) == len(answer["loops"])
                        and all(w.isClosed() for w in wires)
                    )
                    if section_ok and slice_ok:
                        verdict = "agree"
                    elif slice_ok and not plateau:
                        verdict = "section-disagrees"
                    elif section_ok and not plateau:
                        verdict = "slice-disagrees"
                if verdict == "failed":
                    failures.append((model, z))
                writer.writerow(
                    [
                        path.stem,
                        z,
                        ref,
                        actual,
                        abs(ref - actual),
                        roles,
                        count,
                        distance,
                        sliced,
                        expected,
                        error,
                        off,
                        verdict,
                        " ".join(notes),
                    ]
                )
                stream.flush()
                print(path.stem, z, verdict, round(abs(ref - actual), 7), roles, *notes[:1], flush=True)

    if failures:
        raise SystemExit(f"Section check failed on {failures}")


if __name__ == "__main__":
    run()
