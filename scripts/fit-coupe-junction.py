"""Generate eight surrounding lands and a sparse design grid from the street coupe.
Requires NumPy and SciPy. The central patch is constructed only in Firmament.
"""
from pathlib import Path
import sys
import numpy as np
from scipy.interpolate import BSpline

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "demos/cars/pipeline"))
from coupe import Coupe
from surf import grad, normals

car = Coupe()
xs = [396, 424, 508, 536]
zs = [604, 630, 695, 721]
us, vs = [4, 12, 4], [4, 10, 4]


def skin(x, z):
    x, z = np.broadcast_arrays(x,z)
    p = np.stack([x, np.full_like(x, 800.), z], axis=-1)/1000
    for _ in range(16):
        r = car(p)
        if np.max(abs(r)) < 1e-12:
            break
        p[...,1] -= np.clip(r/grad(car,p)[...,1],-.06,.06)
    if np.max(abs(car(p))) > 1e-10 or np.min(normals(car,p)[...,1]) < .1:
        raise ValueError("The field no longer gives a regular XZ graph here.")
    if np.min(car.r(p,car.FA)) <= car.RF:
        raise ValueError("The wheel trim enters the benchmark.")
    return p*1000


def basis(n, u):
    return BSpline.design_matrix(u, np.r_[[0.]*3,np.linspace(0,1,n+1),[1.]*3],3).toarray()


def restrict(ns,i):
    u = np.linspace(0,1,ns[i]+3)
    return np.linalg.solve(basis(ns[i],u),basis(sum(ns),(sum(ns[:i])+ns[i]*u)/sum(ns)))


def perimeter():
    # Solve only on the ring. Omit all columns supported inside the hole.
    u,v = np.meshgrid(np.linspace(0,1,6*sum(us)+1),np.linspace(0,1,6*sum(vs)+1))
    x,z = xs[0]+u*(xs[-1]-xs[0]), zs[0]+v*(zs[-1]-zs[0])
    ring = (x<=xs[1]) | (x>=xs[2]) | (z<=zs[1]) | (z>=zs[2])
    y = skin(x[ring],z[ring])[:,1]
    a = basis(sum(us),u[ring])[:,:,None]*basis(sum(vs),v[ring])[:,None,:]
    active = a.max(axis=0)>1e-12
    net = np.zeros(active.shape)
    net[active] = np.linalg.lstsq(a[:,active],y,rcond=None)[0]
    return net


def rows(a):
    return ",\n".join("                ["+",".join(f"{v:.11f}mm" for v in row)+"]" for row in a)


def generate(tolerance, unguided, crop):
    net = perimeter()
    print("""// Coupe front corner, positive Y. Rebuild with scripts/fit-coupe-junction.py.
// The centre is absent from the perimeter fit. Guides sample the original field.
Model CoupeJunction {
    units: mm
    Concept Struct Body {""")
    if crop:
        # Oblique cut through four faces around the lower left corner.
        print("""        Outline2 Reveal {
            on: XZ
            vertices: [[405mm,612mm],[472mm,621mm],[453mm,669mm],[403mm,650mm]]
        }""")
    names = ["Chin","Nose","Brow","Flank","Hood","Wing","Shoulder","Crown"]
    for name,(i,j) in zip(names,[(i,j) for i in range(3) for j in range(3) if (i,j)!=(1,1)]):
        h = restrict(us,i) @ net @ restrict(vs,j).T
        print(f"""        Surface {name} {{
            on: XZ
            rangeU: [{xs[i]}mm, {xs[i+1]}mm]
            rangeV: [{zs[j]}mm, {zs[j+1]}mm]
            heightPoles: [
{rows(h)}
            ]
        }}""")
    guide = skin(np.linspace(xs[1],xs[2],9)[1:-1,None],np.linspace(zs[1],zs[2],9)[None,1:-1])[...,1]
    print(f"""        Surface Corner {{
            on: XZ
            junctionG2: [Body.Nose.U1, Body.Shoulder.U0, Body.Flank.V1, Body.Hood.V0]""")
    if not unguided:
        print(f"""            maxGuideError: {tolerance:g}mm
            guideHeights: [
{rows(guide)}
            ]""")
    print("        }\n    }")
    trim = " projectTrim: Body.Reveal; retain: Inside;" if crop else ""
    for name in (["Chin","Nose","Flank","Corner"] if crop else names+["Corner"]):
        print(f"    Panel {name}Skin {{ surface: Body.{name}; orientation: Back;{trim} stitch: FrontCorner }}")
    print("}")


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--coarse",action="store_true",help="Halve span counts on both axes")
    parser.add_argument("--tolerance",type=float,default=.04,help="Maximum guide height miss in mm")
    parser.add_argument("--unguided",action="store_true",help="Use only the four boundary jets")
    parser.add_argument("--crop",action="store_true",help="Project a closed outline across the lower left four-way join")
    args = parser.parse_args()
    if args.coarse:
        us,vs = [n//2 for n in us],[n//2 for n in vs]
    generate(args.tolerance,args.unguided,args.crop)
