"""Generate a polygonal repair over the same missing centre as the rectangular benchmark."""
import argparse
from pathlib import Path
import runpy
import numpy as np

model = runpy.run_path(str(Path(__file__).with_name("fit-coupe-junction.py")))
rim = [[403,661],[423,617],[510,619],[529,660],[511,708],[420,707]]


def generate(concave, unguided, placeholder):
    # Both cuts enclose the entire omitted rectangle. Controls wholly
    # supported in that rectangle have no input measurements.
    net = model["perimeter"]()
    net[net==0] = placeholder
    polygon = rim[:5]+([[476,698],[448,712]] if concave else [])+rim[5:]
    print("""// Street coupe front corner. Regenerate with scripts/fit-coupe-opening.py.
Model CoupeOpening {
    units: mm
    Concept Struct Body {
        Surface Skin {
            on: XZ
            rangeU: [396mm,536mm]
            rangeV: [604mm,721mm]
            heightPoles: [""")
    print(model["rows"](net))
    print("""            ]
        }
        Outline2 Rim {
            on: XZ
            vertices: [""")
    print(model["rows"](polygon))
    print("""            ]
        }
        Surface Repair {
            fillG2: Body.Skin
            opening: Body.Rim""")
    if not unguided:
        x,z=np.meshgrid(np.linspace(424,508,9),np.linspace(630,695,9))
        y=model["skin"](x,z)[...,1]
        print("            maxGuideError: 0.04mm")
        print("            guideStations: [")
        print(model["rows"](np.column_stack([x.ravel(),z.ravel(),y.ravel()])))
        print("            ]")
    print("""        }
    }
    Panel Front { surface: Body.Repair; orientation: Back }
}""")


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--concave",action="store_true")
    parser.add_argument("--unguided",action="store_true")
    parser.add_argument("--placeholder",type=float,default=800)
    args=parser.parse_args()
    generate(args.concave,args.unguided,args.placeholder)
