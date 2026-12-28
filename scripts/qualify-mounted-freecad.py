"""Independent OCCT fit and changeover checks for a mounted jaw package.

Run with FreeCAD Python. Optional assembly exports omit the supplier solid.
Mechanical loads, thread strength and press fits remain separate checks.
"""
import argparse
import hashlib
import itertools
import json
from pathlib import Path

import FreeCAD as App
import Part


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def shifted(solid, y=0., z=0.):
    result = solid.copy()
    result.translate(App.Vector(0, y, z))
    return result


def contact(a, b, name, minimum=0.):
    area = sum(face.common(b).Area for face in a.Faces if face.BoundBox.intersect(b.BoundBox))
    require(area > minimum, f"{name} lost contact, area {area}")
    return area


def clear(group):
    for (a, sa), (b, sb) in itertools.combinations(group.items(), 2):
        if sa.BoundBox.intersect(sb.BoundBox):
            overlap = sa.common(sb).Volume
            require(abs(overlap) < 1e-6, f"{a} and {b} overlap by {overlap} mm3")


def check_turn(path, mounted, located, opened, reference, results):
    """Re-seat the intermediate STEP independently and clip only the OP20 facing layer."""
    job = json.loads((path / "job.json").read_bytes())
    require(digest((mounted / "job.json").read_bytes()) == job["mountedJobSha256"], "Changed mount")
    fixture = json.loads((mounted / "job.json").read_bytes())["fixture"]
    p = fixture["workOrigin"]
    after = path / "AfterFront.step"
    require(digest(after.read_bytes()) == job["inputs"][after.name], "Changed transfer solid")
    solid = Part.read(str(after))
    require(solid.isValid() and len(solid.Solids) == 1, "Invalid transfer solid")
    solid.rotate(App.Vector(), App.Vector(1, 0, 0), 180)
    solid.translate(App.Vector(-p["x"], -p["y"], -p["z"]))
    clear({**located, "Transfer": solid})
    for dz in (0, .25, 1, 4, 8):
        clear({**opened, "Transfer": shifted(solid, z=dz)})
    for side in ("Fixed", "Moving"):
        jaw = located[side + "Jaw"]
        faces = [f for f in jaw.Faces if f.BoundBox.ZLength < 1e-6
                 and abs(f.BoundBox.ZMin - solid.BoundBox.ZMin) < 1e-6]
        area = sum(f.common(solid).Area for f in faces)
        require(area > 0, side + " lost the seat")
        results[side + "SeatedArea"] = area
    if "StopPin" in located:
        require(located["StopPin"].distToShape(solid)[0] < 1e-6, "Transferred stock misses pin")
        require(located["StopRail"].distToShape(solid)[0] >= fixture["clearance"] - 1e-6, "Rail collision")
    lower = solid.BoundBox.ZMin
    cap = job["top"] - p["z"]
    require(abs(lower - job["bottom"] + p["z"]) < 1e-6, "Wrong seating height")
    bounds = solid.BoundBox
    keep = Part.makeBox(bounds.XLength+2, bounds.YLength+2, cap-lower+1,
                        App.Vector(bounds.XMin-1, bounds.YMin-1, lower-1))
    result = solid.common(keep)
    require(result.isValid() and len(result.Solids) == 1, "Failed back facing")
    missing = reference.cut(result).Volume
    extra = result.cut(reference).Volume
    require(abs(missing) < 1e-5, "Facing removed supplier material")
    require(job["outstanding"] or abs(extra) < 1e-5, "Unreported residual stock")
    results.update(transferVolume=solid.Volume, backRemoved=solid.Volume-result.Volume,
                   missing=missing, residual=extra)
    return solid, result


def compare_jaws(previous, folder):
    """Compare actual counterbored STEP solids in the common jaw-local frame."""
    receipt = json.loads((folder.parent / "reuse.json").read_bytes())
    review = receipt["review"]
    result = {}
    for jaw in review["jaws"]:
        name = jaw["jaw"]
        old, new = [Part.read(str(d / (name + ".step"))) for d in (previous, folder)]
        require(all(s.isValid() and len(s.Solids) == 1 for s in (old, new)), f"Invalid {name}")
        removed, missing = old.cut(new), new.cut(old)
        require(removed.isValid() and missing.isValid(), f"{name} difference failed")
        require(abs(old.Volume - new.Volume - removed.Volume + missing.Volume) < 1e-5, f"{name} mass balance")
        if review["decision"] != "Replace":
            require(missing.Volume < 1e-5, f"{name} needs material added")
            require(abs(removed.Volume - jaw["recutVolumeMm3"]) < 1e-5, f"Wrong {name} recut volume")
        if jaw["missingMm"] > 1e-7:
            require(missing.Volume > 0, f"No missing stock on {name}")
        result[name] = {"removedMm3": removed.Volume, "missingMm3": missing.Volume}
    return result


def check(stock, folder, export, turn, previous=None):
    job = json.loads((folder / "job.json").read_bytes())
    require(digest(stock.read_bytes().decode("utf-8-sig").encode()) == job["stepTextSha256"], "STEP revision changed")
    fixture = job["fixture"]
    pieces = {}
    for item in fixture["items"]:
        name = item["name"]
        path = folder / (name + ".step")
        require(digest(path.read_bytes()) == job["inputs"][path.name], f"Rebuild {name}")
        solid = Part.read(str(path))
        require(solid.isValid() and len(solid.Solids) == 1, f"Invalid {name}")
        p = item["placement"]
        solid.rotate(App.Vector(), App.Vector(0, 0, 1), p["rotationDegrees"])
        solid.translate(App.Vector(p["x"], p["y"], p["z"]))
        pieces[name] = solid

    def assembly(*states, travel=0.):
        return {i["name"]: shifted(pieces[i["name"]], -travel if i["name"].startswith("Moving") else 0)
                for i in fixture["items"] if i["phase"] in ("both", *states)}

    release = fixture["releaseTravel"]
    take_up = fixture["freeGap"] - fixture["loadedGap"]
    free = assembly("blank", "free", travel=release)
    clear(free)
    require(free["FreeSpacer"].distToShape(free["MovingStock"])[0] >= fixture["clearance"] - 1e-6,
            "Insufficient loading gap")
    touching = assembly("blank", "free", travel=take_up)
    clear(touching)
    cut = assembly("blank", "cut")
    clear(cut)
    machined = assembly("finished", "cut")
    clear(machined)
    results = {}
    for side in ("Fixed", "Moving"):
        carrier = cut[side + "Carrier"]
        contact(carrier, cut["Bed"], side + " carrier base")
        contact(touching["FreeSpacer"], touching[side + "Stock"], side + " free")
        contact(cut["PreloadSpacer"], cut[side + "Stock"], side + " loaded")
        results[side + "BearingArea"] = contact(machined["PreloadSpacer"], machined[side + "Jaw"], side + " cut")
        for hand in ("Left", "Right"):
            name = side + hand + "Screw"
            contact(cut[name], carrier, name + " receiver")
            contact(cut[name], machined[side + "Jaw"], name + " shoulder")

    released = assembly("finished", travel=release)
    for dz in (0, 1, 8, 18, 32):
        clear({**released, "FreeSpacer": shifted(free["FreeSpacer"], -fixture["clearance"]/2, dz)})
    located = assembly("finished", "locate")
    clear(located)
    if "StopRail" in located:
        rail = located["StopRail"]
        contact(rail, located["Bed"], "rail base")
        contact(rail, located["StopPin"], "stop socket")
        for key in ("RegisterLeft", "RegisterRight", "RailLeftScrew", "RailRightScrew"):
            contact(located[key], rail, key + " rail")
            contact(located[key], located["Bed"], key + " bed")
        for dz in (1, 4, 12, 32):
            clear({**released, "Rail": shifted(rail, z=dz),
                   "Left": shifted(located["RegisterLeft"], z=dz),
                   "Right": shifted(located["RegisterRight"], z=dz)})
    p = fixture["workOrigin"]
    part = Part.read(str(stock))
    part.translate(App.Vector(-p["x"], -p["y"], -p["z"]))
    require(part.isValid() and len(part.Solids) == 1, "Invalid input part")
    clear({**located, "Part": part})
    for side in ("Fixed", "Moving"):
        contact(located[side + "Jaw"], part, side + " workpiece")
    if "StopPin" in located:
        pin = located["StopPin"]
        require(pin.distToShape(part)[0] < 1e-6, "Stop does not touch workpiece")
        results["railToPart"] = located["StopRail"].distToShape(part)[0]
        require(results["railToPart"] >= fixture["clearance"] - 1e-6, "Rail touches part")
    for dz in (0, .25, 1, 4):
        clear({**assembly("finished", "locate", travel=release), "Part": shifted(part, z=dz)})
    extra = []
    if turn:
        front, back = check_turn(turn, folder, located, assembly("finished", "locate", travel=release), part, results)
        extra = [("op20-loaded", {**located, "Work": front}), ("op20-faced", {**located, "Work": back})]
    if export:
        export.mkdir(parents=True, exist_ok=False)
        for name, group in (("loaded", cut), ("cut", machined), ("located", located), *extra):
            target = export / (name + ".step")
            Part.makeCompound(list(group.values())).exportStep(str(target))
            reread = Part.read(str(target))
            require(reread.isValid() and len(reread.Solids) == len(group), f"Bad {name} assembly export")
    if previous:
        results["reuse"] = compare_jaws(previous, folder)
    print(json.dumps(results))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("part", type=Path)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--assemblies", type=Path)
    parser.add_argument("--turn", type=Path, help="Contour transfer folder. Extra assembly exports include derived workpieces.")
    parser.add_argument("--previous", type=Path, help="Previous mounted/ folder for a reuse.json comparison.")
    args = parser.parse_args()
    check(args.part, args.folder, args.assemblies, args.turn, args.previous)
