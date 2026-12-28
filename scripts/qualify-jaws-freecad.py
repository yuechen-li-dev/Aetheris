"""Offline contact check with FreeCAD Python. Lengths in mm and rotations in degrees.

python scripts/qualify-jaws-freecad.py stock.step jaw-folder [--pivot X Y]
Use a fresh generation. A pivot checks one particular rotation, not general
force closure. The pin is the exposed tip only. No clamp loads are modeled.
"""
import argparse
import hashlib
import json
from pathlib import Path

import FreeCAD as App
import Part


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read(path):
    shape = Part.read(str(path))
    require(shape.isValid() and len(shape.Solids) == 1, f"Invalid single solid: {path}")
    return shape


def main(stock, folder, pivot):
    report = json.loads((folder / "jaws.json").read_bytes())
    text = stock.read_bytes().decode("utf-8-sig")
    require(hashlib.sha256(text.encode()).hexdigest() == report["stepTextSha256"], "STEP revision changed")
    part = read(stock)
    pair = report["pair"]
    installed = []
    results = {}
    z = App.Vector(0, 0, 1)
    for key, direction in (("fixed", -1), ("moving", 1)):
        jaw = pair[key]
        p = jaw["installation"]
        solid = read(folder / (key.title() + "Jaw.step"))
        solid.rotate(App.Vector(), z, p["rotationDegrees"])
        solid.translate(App.Vector(p["x"], p["y"], p["z"]))
        require(solid.distToShape(part)[0] < 1e-6, f"{key}: open gap")
        require(abs(solid.common(part).Volume) < 1e-7, f"{key}: part interference")
        seat, wall = 0., 0.
        for face in solid.Faces:
            if face.BoundBox.ZMax < part.BoundBox.ZMin - 1e-6:
                continue
            area = face.common(part).Area
            if face.BoundBox.ZLength < 1e-6:
                seat += area
            else:
                wall += area
        require(seat > 0 and wall + 1e-6 >= jaw["contactArea"], f"{key}: missing seat or contact")
        inward = solid.copy()
        inward.translate(App.Vector(0, direction * .02, 0))
        hit = inward.common(part).Volume
        require(hit > 1e-7, f"{key}: inward control missed the part")
        installed.append(solid)
        results[key] = dict(volume=solid.Volume, seatArea=seat, wallArea=wall, inwardOverlap=hit)

    separation = installed[0].distToShape(installed[1])[0]
    require(separation > 1e-6, "Jaw collision")
    results["jawGap"] = separation
    if pair["stop"]:
        pin = read(folder / "LocatorTip.step")
        require(pin.distToShape(part)[0] < 1e-6 and abs(pin.common(part).Volume) < 1e-7, "Stop fit")
        results["stopClearance"] = min(pin.distToShape(jaw)[0] for jaw in installed)
        require(results["stopClearance"] > 1e-6, "Stop collision")
        installed.append(pin)

    for height in (.01, .25, 1., pair["grip"] - .01):
        lifted = part.copy()
        lifted.translate(App.Vector(0, 0, height))
        require(all(abs(lifted.common(s).Volume) < 1e-7 for s in installed), f"Interference at lift {height}")
    if pivot:
        for angle in (-.1, .1):
            rotated = part.copy()
            rotated.rotate(App.Vector(*pivot, 0), z, angle)
            overlap = [rotated.common(s).Volume for s in installed]
            results[f"rotation{angle}"] = overlap
            if pair["constrainedXYTheta"]:
                require(max(overlap) > 1e-7, f"Free rotation at {angle}")
    print(json.dumps(results, indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stock", type=Path)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--pivot", type=float, nargs=2)
    args = parser.parse_args()
    main(args.stock, args.folder, args.pivot)
