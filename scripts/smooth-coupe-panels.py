"""Print an editable side glass or door and surround using the existing coupe masters.
Requires the same scientific Python dependencies as fit-coupe-panels.py.
"""
import argparse
import json
import re
from pathlib import Path
import runpy

import numpy as np
from scipy.interpolate import CubicSpline
from scipy.ndimage import gaussian_filter1d

here = Path(__file__).resolve()
fixtures = here.parents[1]/"fixtures/Canonical/EquationSurfaces"
reference = runpy.run_path(str(here.with_name("fit-coupe-panels.py")))


def lengths(q):
    return np.r_[0, np.cumsum(np.linalg.norm(np.diff(q,axis=0),axis=1))]


def stations(glass):
    # Remove pixel noise in the historical side-view distance contour.
    # The two artificial waist corners need a wider rounding than the sampled rims.
    raw = reference["design"](glass)
    q = np.vstack((raw,raw[0]))
    s = lengths(q)
    t = np.arange(0,s[-1],.25)
    sample = np.column_stack([np.interp(t,s,column) for column in q.T])
    tight = gaussian_filter1d(sample,6,axis=0,mode="wrap")
    gentle = gaussian_filter1d(sample,16,axis=0,mode="wrap")
    # Use less smoothing around tight returns and more on long straight runs.
    weight = np.clip(np.linalg.norm(tight-gentle,axis=1)/.12,0,1)[:,None]
    fair = gentle+(tight-gentle)*weight**2*(3-2*weight)
    if not glass:
        waist = gaussian_filter1d(sample,24,axis=0,mode="wrap")
        fair[sample[:,1]>850] = waist[sample[:,1]>850]
    fair = np.vstack((fair,fair[0]))
    arc = lengths(fair)
    indices = np.linspace(0,len(t),17,dtype=int)
    # Recompute chord parameters at every insertion, just as in Firmament.
    for _ in range(200):
        knots = lengths(fair[indices])
        curve = CubicSpline(knots,fair[indices],bc_type="periodic")
        u = np.interp(arc,arc[indices],knots)
        for _ in range(3):
            d = curve(u,1)
            u -= np.sum((curve(u)-fair)*d,axis=1)/np.sum(d*d,axis=1)
        residual = np.linalg.norm(curve(u)-fair,axis=1)
        if residual.max()<.035:
            # Put the spline origin away from the split between supports.
            return np.roll(fair[indices[:-1]],-indices.size//8,axis=0)
        indices = np.sort(np.append(indices,residual.argmax()))
    raise ValueError("Station budget exhausted")


def generate(glass):
    def read(name):
        return (fixtures/f"coupe-{name}.firmament").read_text()
    text = read("glazing" if glass else "door")
    start = text.index("            vertices:")
    end = text.index("        Surface Forward")
    rows = ",\n".join(f"                [{x:.7f}mm, {z:.7f}mm]" for x,z in stations(glass))
    spec = "            interpolation: PeriodicCubic\n"
    if not glass:
        spec += "            gap: 4.2mm\n"
    text = text[:start]+spec+"            vertices: [\n"+rows+"\n            ]\n        }\n"+text[end:]
    text = text.replace("fit-coupe-panels.py","smooth-coupe-panels.py")
    if glass:
        text = text.replace("        stitch:", "        recess: 3.5mm\n        stitch:")
    else:
        frame = read("frame")
        master = frame[frame.index("        Surface Skin"):frame.index("\n    }\n    Panel")]
        text = text.replace("        Surface Forward",master+"\n        Surface Forward")
        text = text.replace("    Panel ForwardDoor", "    Panel Surround { surface: Body.Skin; projectTrim: Body.Perimeter; orientation: Back }\n    Panel ForwardDoor")
    return text


def compare(folder):
    # Independently reconstruct the master from its length stations using SciPy.
    # Project actual reopened OCCT boundary points onto this periodic curve.
    from scipy.spatial import cKDTree

    for name, gap in (("shutline",4.2), ("wide",6.), ("flush",0.)):
        design = "pane" if name=="flush" else "shutline"
        source = (fixtures/f"coupe-{design}.firmament").read_text().split("Surface ")[0]
        q = np.array(re.findall(r"\[([0-9.]+)mm, ([0-9.]+)mm\]",source),float)
        q = np.vstack((q,q[0]))
        s = lengths(q)
        curve = CubicSpline(s,q,bc_type="periodic")
        grid = np.linspace(0,s[-1],32768,endpoint=False)
        tree = cKDTree(curve(grid))
        sign = np.sign(np.sum(q[:-1,0]*q[1:,1]-q[:-1,1]*q[1:,0]))
        groups = json.loads((folder/f"{name}-rim.json").read_text())
        results = {}
        for group,lines in groups.items():
            if not lines:
                continue
            points = np.array(lines).reshape(-1,3)[:,[0,2]]
            u = grid[tree.query(points)[1]]
            for _ in range(7):
                residual = curve(u)-points
                tangent = curve(u,1)
                u -= (residual*tangent).sum(1)/((tangent*tangent+residual*curve(u,2)).sum(1))
            residual = points-curve(u)
            tangent = curve(u,1)
            n = sign*np.column_stack((-tangent[:,1],tangent[:,0]))/np.linalg.norm(tangent,axis=1)[:,None]
            offset = (residual*n).sum(1)
            target = gap/2 if group=="insert" else -gap/2
            error = np.linalg.norm(residual-target*n,axis=1)
            results[group] = dict(samples=len(points),min_mm=float(offset.min()),max_mm=float(offset.max()),
                                  peak_target_error_mm=float(error.max()))
            if not error.max()<1e-6:
                raise ValueError(f"{name} {group} lost its offset, peak {error.max()} mm")
        if gap:
            # Closest 3D distance to the opposing rim is a separate measurement.
            # Refine from the closest of the actual STEP samples on each edge.
            points = np.array(groups["insert"]).reshape(-1,3)
            best = np.full(len(points),np.inf)
            for edge in groups["opening"]:
                t = np.linspace(0,1,len(edge))
                xyz = CubicSpline(t,edge)
                u = t[cKDTree(edge).query(points)[1]]
                for _ in range(5):
                    delta = xyz(u)-points
                    tangent = xyz(u,1)
                    denom = (tangent*tangent+delta*xyz(u,2)).sum(1)
                    u = np.clip(u-(delta*tangent).sum(1)/np.maximum(denom,1e-10),0,1)
                best = np.minimum(best,np.linalg.norm(xyz(u)-points,axis=1))
            results["estimated_nearest_3d_mm"] = dict(minimum=float(best.min()),maximum=float(best.max()))
            if best.min()<gap-.001:
                raise ValueError("Physical clearance smaller than projected gap")
        (folder/f"{name}-dimensions.json").write_text(json.dumps(results,indent=2,allow_nan=False))
        print(name,results)


def door(mode):
    text = (fixtures/"coupe-shutline.firmament").read_text()
    if mode!="Projected":
        field = "gap: 4.2mm"
        if text.count(field)!=1:
            raise ValueError("Expected one 4.2 mm gap in coupe-shutline")
        text = text.replace(field,field+f"\n            gapMode: {mode}\n            gapOn: Body.Skin")
    return text


def formed(name):
    if name=="glass":
        text = (fixtures/"coupe-pane.firmament").read_text()
        return text.replace("stitch: Glazing","stitch: Glazing\n        form: Solid\n        thickness: 3mm")
    text = door("PhysicalClearance")
    start = text.index("    Panel Surround")
    stop = text.index("    Panel ForwardDoor")
    if name=="frame":
        return text[:stop]+"}\n"
    properties = "stitch: Door\n        thickness: 0.8mm\n        form: Solid"
    if name!="thin":
        depth={"deep":10,"tight":3.2}.get(name,6)
        properties += f"\n        returnDepth: {depth}mm"
    if name in ("round","hem","tight"):
        properties += "\n        bendRadius: 0.8mm"
    if name in ("hem","tight"):
        properties += "\n        hemLength: 6mm"
    return (text[:start]+text[stop:]).replace("stitch: Door",properties)


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--glass",action="store_true")
    mode.add_argument("--compare",type=Path)
    mode.add_argument("--gap-mode",choices=["Projected","PhysicalClearance","SurfaceDistance"],
                      help="Print a door variant using the checked-in centre spline and skin")
    mode.add_argument("--form",choices=["frame","thin","door","deep","glass","round","hem","tight"],
                      help="Print a solid panel or the adjacent reference surround")
    args = parser.parse_args()
    if args.compare:
        compare(args.compare)
    elif args.gap_mode:
        print(door(args.gap_mode),end="")
    elif args.form:
        text = formed(args.form)
        print(text,end="")
    else:
        print(generate(args.glass),end="")
