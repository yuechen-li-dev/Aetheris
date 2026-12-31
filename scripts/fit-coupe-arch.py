"""Fit the positive-Y side of the original coupe. Print Firmament or check STEP samples.
Run with NumPy and SciPy. The original car uses metres. Model coordinates here are mm.
"""
import argparse
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "demos/cars/pipeline"))
import numpy as np
from scipy.interpolate import BSpline
from coupe import Coupe
car=Coupe()


def skin(x,z):
    x,z=np.broadcast_arrays(x,z)
    p=np.stack([x,np.full_like(x,890.),z],axis=-1)/1000
    for _ in range(9):
        value=car(p)
        if abs(value).max() < 1e-11:break
        p[...,1]-=value/((car(p+[0,.00001,0])-value)/.00001)
    if not np.all(abs(car(p))<1e-9):
        raise ValueError('Coupe field failed to converge.')
    return p[...,1]*1000


def basis(x,n):
    knots=np.r_[[0.]*3,np.linspace(0,1,n-2),[1.]*3]
    return BSpline.design_matrix(x,knots,3).toarray()


def model(i,j):
    return skin(530+910*i,165+565*j)

def generate():
    u,v=np.linspace(0,1,141),np.linspace(0,1,117)
    heights=model(u[:,None],v[None,:])
    net=np.linalg.pinv(basis(u,48)) @ heights @ np.linalg.pinv(basis(v,36)).T
    rows=",\n".join("                ["+", ".join(f"{h:.6f}mm" for h in row)+"]" for row in net)
    x,z=car.FA
    print(f"""// Coupe front wheel opening. Refit with scripts/fit-coupe-arch.py.
// The opening remains independent of the fitted skin.
Function Rim(t: Float, radius: Length) -> Point2 =
    Point2({1000*x:g}mm + radius * Cos(t * 360deg), {1000*z:g}mm + radius * Sin(t * 360deg));

Model FrontWheelArch {{
    units: mm
    Concept Struct Body {{
        Curve2 Opening {{
            parameter: t
            domain: [0, 1]
            from: Rim(t, {1000*car.RF:g}mm)
            on: XZ
            representation: Exact
            periodic: true
        }}
        Surface Flank {{
            on: XZ
            rangeU: [530mm, 1440mm]
            rangeV: [165mm, 730mm]
            heightPoles: [
{rows}
            ]
        }}
    }}
    Panel Fender {{
        surface: Body.Flank
        projectTrim: Body.Opening
        orientation: Back
    }}
}}""")


def compare(path):
    data=json.loads(path.read_text())
    results={}
    for name in ("edge","skin"):
        xyz=np.array(data[name])
        if xyz.ndim!=2 or xyz.shape[1]!=3 or len(xyz)<1000 or not np.isfinite(xyz).all():
            raise ValueError(f"Invalid {name} samples.")
        delta=xyz[:,1]-skin(xyz[:,0],xyz[:,2])
        worst=np.argmax(abs(delta))
        results[name]=dict(samples=len(xyz),maximum_y_error_mm=float(abs(delta[worst])),
                           rms_y_error_mm=float(np.sqrt(np.mean(delta**2))),
                           peak_point_mm=xyz[worst].tolist())
    print(json.dumps(results,indent=2,allow_nan=False))
    if results["skin"]["maximum_y_error_mm"]>.1 or results["edge"]["maximum_y_error_mm"]>.05:
        raise ValueError("Review the fitted net against the coupe field.")


if __name__ == "__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--compare",type=Path,help="Samples saved by check-coupe-arch.py")
    args=parser.parse_args()
    if args.compare:
        compare(args.compare)
    else:
        generate()
