"""Independent fitted C3D20R solids for the native L and U fixtures. N, mm, MPa."""
import math
from collections import defaultdict
from pathlib import Path
import subprocess

# CalculiX brick ordering. Coordinates are on the doubled element grid.
CORNERS = [(0,0,0),(2,0,0),(2,2,0),(0,2,0),(0,0,2),(2,0,2),(2,2,2),(0,2,2)]
EDGES = [(0,1),(1,2),(2,3),(3,0),(4,5),(5,6),(6,7),(7,4),(0,4),(1,5),(2,6),(3,7)]
NATURAL = CORNERS + [tuple((a+b)//2 for a,b in zip(CORNERS[i], CORNERS[j])) for i,j in EDGES]


def mesh(channel, n, layers):
    nodes, elements, fixed = {}, [], set()
    force = defaultdict(float)
    width, length = (60, 100) if channel else (40, 80)
    ny = (6 if channel else 4)*n

    def patch(nx, ny, mapping, clamp=None, loaded=False):
        for i in range(nx):
            for j in range(ny):
                for k in range(layers):
                    ids = []
                    for a,b,c in NATURAL:
                        x,y,z = mapping((i+a/2)/nx, (j+b/2)/ny, 1.5*((k+c/2)/layers-.5))
                        pos = tuple(round(v, 10) for v in (x,y,z))
                        node = nodes.setdefault(pos, len(nodes)+1)
                        ids.append(node)
                        if clamp and clamp(*pos):
                            fixed.add(node)
                        if loaded and 2*i+a == 2*nx:
                            # Consistent traction on an 8-node rectangular end face.
                            force[node] += -10/(ny*layers) * (1/3 if b==1 or c==1 else -1/12)
                    elements.append(ids)

    if not channel:
        patch(8*n, ny, lambda u,v,z: (length*u,width*v,z), lambda x,y,z: x==length)
    else:
        # Each half of the base has four radial blocks around its 8 mm bore.
        for mid in (25,75):
            for ex,ey,tx,ty,count in [(25,0,0,30,ny),(0,30,-25,0,5*n),
                                       (-25,0,0,-30,ny),(0,-30,25,0,5*n)]:
                def radial(u,v,z):
                    x,y = ex+(2*v-1)*tx,ey+(2*v-1)*ty
                    scale = u+(1-u)*4/math.hypot(x,y)
                    return mid+x*scale,30+y*scale,z
                patch(3*n, count, radial, lambda x,y,z: y==0)

    for sign,height in ([(-1,25),(1,20)] if channel else [(-1,25)]):
        start = 0 if sign<0 else length

        def bend(u,v,z):
            a = math.pi*u/2
            return (start+sign*(2.75-z)*math.sin(a), width*(v if sign>0 else 1-v),
                    2.75-(2.75-z)*math.cos(a))

        def wall(u,v,z):
            return start+sign*(2.75-z),width*(v if sign>0 else 1-v),2.75+height*u

        patch(2*n, ny, bend)
        patch(3*n, ny, wall, loaded=sign<0)
    if abs(sum(force.values())+10)>1e-9 or not fixed or fixed.intersection(force):
        raise ValueError("Incorrect loaded or restrained face")
    return nodes, elements, fixed, force


def solve(ccx, folder, channel, n, layers):
    folder.mkdir(parents=True,exist_ok=True)
    nodes, elements, fixed, force = mesh(channel,n,layers)
    with (folder/"sheet.inp").open("w") as f:
        print("*NODE, NSET=ALL",file=f)
        for (x,y,z), i in nodes.items():
            print(f"{i},{x:.10f},{y:.10f},{z:.10f}",file=f)
        print("*ELEMENT, TYPE=C3D20R, ELSET=BODY",file=f)
        for i, ids in enumerate(elements,1):
            print(f"{i},"+",".join(map(str,ids[:15]))+",",file=f)
            print(",".join(map(str,ids[15:])),file=f)
        print("*NSET,NSET=ROOT",file=f)
        for node in sorted(fixed):
            print(node,file=f)
        print("""*MATERIAL,NAME=AL
*ELASTIC
70300.,0.33
*SOLID SECTION,ELSET=BODY,MATERIAL=AL
*BOUNDARY
ROOT,1,3
*STEP
*STATIC
*CLOAD""",file=f)
        for node, p in force.items():
            print(f"{node},3,{p:.12g}",file=f)
        print("""*NODE PRINT,NSET=ALL
U
*NODE PRINT,NSET=ROOT,TOTALS=ONLY
RF
*END STEP""",file=f)
    # Never consume stale results from a failed run.
    result = folder/"sheet.dat"
    result.unlink(missing_ok=True)
    with (folder/"ccx.log").open("w") as log:
        subprocess.run([ccx,"sheet"], cwd=folder, stdout=log, stderr=subprocess.STDOUT,
                       check=True,timeout=300)
    if "Job finished" not in (folder/"ccx.log").read_text():
        raise ValueError(f"CalculiX failed in {folder}")
    displacements = {}
    reaction = None
    for line in result.read_text().splitlines():
        parts = line.split()
        if len(parts)==4 and parts[0].isdigit():
            displacements[int(parts[0])] = tuple(map(float,parts[1:]))
        elif len(parts)==3:
            reaction = tuple(map(float,parts))
    if len(displacements)!=len(nodes) or reaction is None or math.dist(reaction,(0,0,10))>1e-4:
        raise ValueError(f"Check node output and reactions in {folder}: {reaction}")
    travel = sum(displacements[node][2]*value for node,value in force.items())/10
    maximum = max(math.hypot(*v) for v in displacements.values())
    if not 0<travel<=maximum*2:
        raise ValueError("Nonphysical solution")
    return dict(nodes=len(nodes),elements=len(elements),travel_mm=travel,max_mm=maximum,
                reaction_N=reaction[2])


def series(ccx, folder):
    for shape in ("L","U"):
        for n, layers in [(1,1),(2,2),(3,2),(4,3)]:
            result = solve(ccx, folder/f"{shape}{n}", shape=="U", n, layers)
            yield dict(shape=shape, level=n, layers=layers, **result)


if __name__ == "__main__":
    import csv
    import sys
    directory = Path("artifacts/local/fea-f5")
    directory.mkdir(exist_ok=True,parents=True)
    with (directory/"ccx.csv").open("w",newline="") as output:
        writer = None
        for row in series(sys.argv[1], directory):
            if writer is None:
                writer = csv.DictWriter(output,fieldnames=list(row))
                writer.writeheader()
            writer.writerow(row)
            output.flush()
            print(row,flush=True)
