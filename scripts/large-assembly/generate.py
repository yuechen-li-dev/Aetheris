"""Generate the local large-assembly workloads. No kernel dependencies."""
import argparse
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2] / "artifacts/local/large-assembly"
BLOCK = """Template<W: Length, D: Length, H: Length> Struct Block {
 Box Stock { size: [W,D,H] }
}
"""
PARTS = BLOCK + """Template<R: Length, I: Length, H: Length> Struct Sleeve {
 Circle2 Outside { center: [0mm,0mm] radius: R }
 Circle2 Inside { center: [0mm,0mm] radius: I }
 Profile Section { Loop Outer { Outside |> TraceLoop } Loop Inner { Inside as InnerBoundary |> TraceLoop } }
 Extrude Body { profile: Section from: 0mm to: H }
}
Template<R: Length, H: Length> Struct RoundBar {
 Circle2 Outside { center: [0mm,0mm] radius: R }
 Profile Section { Loop Outer { Outside |> TraceLoop } }
 Extrude Body { profile: Section from: 0mm to: H }
}
Template<H: Length> Struct Support {
 Box Stock { size: [60mm,84mm,H] }
 Modify Stock { Hole<Shaft> Bore { on: +Z; center: Point2(0mm,0mm); diameter: 30.4mm; end: ThroughAll } }
}
"""


def conveyor(edit, first):
    for side, sign in (("N", 1), ("S", -1)):
        yield "Rail"+side, "Block<W:640mm,D:40mm,H:20mm>", 0, sign*220, 0, False
        yield "Tie"+side, "Block<W:20mm,D:400mm,H:20mm>", sign*310, 0, 0, False
    for i in range(8):
        x, key = 80*i-280, f"R{i}"
        yield key+"Tube", "Sleeve<R:25mm,I:20mm,H:390mm>", x, -195, 62, True
        yield key+"Shaft", "RoundBar<R:6mm,H:520mm>", x, -260, 62, True
        for side, sign in (("N", 1), ("S", -1)):
            y = sign*220
            yield key+side+"Block", "Support<H:32mm>", x, y-16, 62, True
            yield key+side+"Bearing", "Sleeve<R:15mm,I:6.2mm,H:30mm>", x, y-15, 62, True
            yield key+side+"Collar", "Sleeve<R:12mm,I:6.2mm,H:12mm>", x, sign*244-6, 62, True
            for end, dx in (("A", -21), ("B", 21)):
                independent = first and i == 0 and side == "N" and end == "A"
                h = 10 if edit == "shared" or edit == "single" and independent else 8
                yield key+side+"Bolt"+end, f"RoundBar<R:6mm,H:{h}mm>", x+dx, y, 104, False


def boxes(edit, module, variants):
    for i in range(100):
        x = 60*(i%10)-270
        if module == 0 and i == 1 and edit in ("touch", "overlap"):
            x = -250 if edit == "touch" else -251
        h = 20 + (100*module+i) % variants / 100
        yield f"B{i:02}", f"Block<W:20mm,D:20mm,H:{h:g}mm>", x, 48*(i//10)-216, 0, False


def placement(x, y, z, horizontal=False, baked=False):
    if baked:
        basis = "1,0,0,0,0,0,-1,0,0,1,0,0" if horizontal else "1,0,0,0,0,1,0,0,0,0,1,0"
        return f"Placement ImportedOccurrence = [{basis},{x},{y},{z},1];"
    turn = " rotateLocal: { axis: X; angle: -90deg; };" if horizontal else ""
    return f"Placement {{ from: Origin; to: Parent; translateLocal: [{x}mm,{y}mm,{z}mm];{turn} }}"


def generate(kind, count, edit, variants, flat, baked):
    name = f"{kind}-{count*100}" + (f"-v{variants}" if variants > 1 else "") + ("-expanded" if flat else "") + ("-baked" if baked else "")
    folder = ROOT / name
    folder.mkdir(parents=True, exist_ok=True)
    definitions, manifest, tree = {}, {}, []
    for m in range(count):
        ox = 680*(m%10) + (10 if m == 0 and edit == "move" else 0)
        oy = 600*(m//10)
        parts = conveyor(edit, m == 0) if kind == "line" else boxes(edit, m, variants)
        group = f"M{m:04}"
        children = []
        for key, spec, x, y, z, horizontal in parts:
            # Keep both definitions identical. Only the final collar moves off its shaft.
            if edit == "eccentric" and m == count - 1 and key == "R7NCollar":
                x += 1
            manifest[f"Plant.{group}.{key}"] = [spec, ox+x, oy+y, z, horizontal]
            children.append(f"  <Part {key} = {spec}> {placement(x,y,z,horizontal,baked)} </Part>")
        body = "\n".join(children)
        if flat:
            tree.append(f" <Assembly {group}> {placement(ox,oy,0)}\n{body}\n </Assembly>")
        else:
            ref = definitions.setdefault(body, f"Cell{len(definitions)}")
            tree.append(f" <Assembly {group} = {ref}> {placement(ox,oy,0)} </Assembly>")
    source = "Units: mm\n" + (PARTS if kind == "line" else BLOCK)
    for body, ref in definitions.items():
        source += f"Subassembly {ref} {{\n <Assembly {ref}>\n{body}\n </Assembly>\n anchor: {ref};\n}}\n"
    source += "Assembly Plant {\n<Assembly Plant>\n"+"\n".join(tree)+"\n</Assembly>\n anchor: Plant;\n}\n"
    assert len(manifest) == 100*count
    (folder / f"{edit}.firmament").write_bytes(source.encode())
    (folder / f"{edit}.json").write_text(json.dumps(dict(
        recipe=1, sha256=hashlib.sha256(source.encode()).hexdigest(), leaves=manifest
    ), separators=(",", ":")), encoding="utf8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("modules", nargs="+", type=int)
    parser.add_argument("--baked", action="store_true", help="Use rigid imported matrices inside each cell instead of authored frame constraints")
    parser.add_argument("--expanded", action="store_true")
    parser.add_argument("--variants", type=int, default=1)
    args = parser.parse_args()
    for count in args.modules:
        if not 1 <= count <= 1000 or not 1 <= args.variants <= min(512, count*100):
            parser.error("Expected 1–1000 modules and 1–512 variants within the body count.")
        for kind in (["boxes"] if args.variants > 1 else ["line", "boxes"]):
            edits = ["base", "move"]
            if args.variants == 1:
                edits += ["single", "shared", "eccentric"] if kind == "line" else ["touch", "overlap"]
            for edit in edits:
                generate(kind, count, edit, args.variants, args.expanded, args.baked)
