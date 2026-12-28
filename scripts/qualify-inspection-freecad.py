"""Check nominal fixture evidence against the two exported solids with FreeCAD's Python.

Usage: python qualify-inspection-freecad.py part.step inspection-folder
Reports the tightest approach, terminal stroke and inflated stem margins (mm).
No tolerance acceptance or machine-motion qualification is implied.
"""
import argparse
import json
from pathlib import Path

import FreeCAD
import Part


def require(ok, message):
    if not ok:
        raise ValueError(message)


def vector(point):
    return FreeCAD.Vector(point["x"], point["y"], point["z"])


def distance(probe, body):
    return probe.distToShape(body)[0]


def check(part_path, folder):
    evidence = json.loads((folder / "inspection.json").read_text(encoding="utf-8"))
    require(evidence["schema"] == "aetheris/inspection-fixture/1", "Unsupported report")
    require(evidence["located"] and not evidence["needsReview"], "Resolve outstanding issues first")
    part = Part.read(str(part_path))
    nest = Part.read(str(folder / "fixture.step"))
    for solid in (part, nest):
        require(solid.isValid() and len(solid.Solids) == 1, "Expected one valid solid per STEP")
    overlap = part.common(nest).Volume
    require(abs(overlap) < 1e-7, f"Fixture intersects part by {overlap} mm³")
    contacts = evidence["locators"]
    require(len(contacts) == 6, "Expected six contact locations")
    for locator in contacts:
        point = Part.Vertex(vector(locator["contact"]))
        for solid in (part, nest):
            require(distance(point, solid) < 1e-6, f"Missing contact at {locator['post']['name']}")

    probe = evidence["probe"]
    radius, stem = probe["ballDiameter"] / 2, probe["stemDiameter"] / 2
    visited, margins = set(), {}
    for row in evidence["checks"]:
        require(row["touches"], f"No touches on {row['item']['name']}")
        for hit in row["touches"]:
            key = tuple(tuple(hit[k][i] for i in "xyz")
                        for k in ("contact", "entry", "approach", "center", "stemEnd"))
            if key in visited:
                continue
            visited.add(key)
            point, entry, approach, center, end = (FreeCAD.Vector(*v) for v in key)
            where = f"{hit['site']} at {point}"
            require(distance(Part.Vertex(point), part) < 1e-6 and
                    abs((center - point).Length - radius) < 1e-6 and
                    abs(distance(Part.Vertex(center), part) - radius) < 1e-6, f"Off target, {where}")
            require(abs((end - center).Length - probe["reach"]) < 1e-6, f"Stem mismatch, {where}")
            # Test segments against the independent B-reps, including their trimmed boundaries.
            for name, solid in (("part", part), ("nest", nest)):
                for path, a, b, envelope in (
                    ("entry", entry, approach, radius),
                    ("touch", approach, center, radius),
                    ("stem", center, end, stem + (approach - center).Length),
                ):
                    margin = distance(Part.makeLine(a, b), solid) - envelope
                    label = f"{name}.{path}"
                    allow_contact = label == "part.touch"
                    require(margin >= -1e-6 if allow_contact else margin > 0, f"{label} {margin} mm, {where}")
                    if label not in margins or margin < margins[label]["mm"]:
                        margins[label] = dict(mm=margin, site=hit["site"], contact=hit["contact"])

    return dict(freecad=FreeCAD.Version()[:3], overlapMm3=overlap, contacts=len(contacts),
                distinctPaths=len(visited), minimumMargins=margins)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("part", type=Path)
    parser.add_argument("folder", type=Path)
    args = parser.parse_args()
    print(json.dumps(check(args.part, args.folder), indent=2))
