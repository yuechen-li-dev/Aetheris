"""Independent quadratic brick holdout. Uses no Aetheris meshes or fields."""
import csv
import math
import subprocess
import numpy as np
from formed_reference import NATURAL


def solve(ccx,folder,diameter,n):
    folder.mkdir(exist_ok=True,parents=True)
    nr,nt,nz = 6*n,16*n,n
    radius = diameter/2
    angle = math.atan(1/3)
    theta = np.r_[np.linspace(0,angle,4*n,endpoint=False),
                  np.linspace(angle,math.pi-angle,24*n,endpoint=False),
                  np.linspace(math.pi-angle,math.pi,4*n+1)]
    nodes, xyz, load, elements = {}, {}, {}, []
    for i in range(nr):
        for j in range(nt):
            for k in range(nz):
                ids = []
                for a,b,c in NATURAL:
                    key = (2*i+a,2*j+b,2*k+c)
                    node = nodes.setdefault(key,len(nodes)+1)
                    ids.append(node)
                    if node not in xyz:
                        r,t,z = key
                        co,si = math.cos(theta[t]),math.sin(theta[t])
                        outer = min(60/max(abs(co),1e-12),20/max(si,1e-12))
                        rho = radius*(outer/radius)**(r/(2*nr))
                        xyz[node] = np.round([rho*co,rho*si,2*z/nz],10)
                    if i==nr-1 and a==2 and j<2*n:
                        # Consistent end traction. Account for nonuniform y spacing
                        # by using the projected coordinate at each midside node.
                        y0,ym,y1 = 60*np.tan(theta[2*j:2*j+3])
                        g = math.sqrt(3/5)
                        def weight(v):
                            dy = (v-.5)*y0-2*v*ym+(v+.5)*y1
                            if b==1:
                                return dy*(1-v*v)/2
                            if c==1:
                                return dy*(1+v*(b-1))/3
                            return dy*(1+v*(b-1))*(v*(b-1)-2/3)/4
                        w = (5*weight(-g)+8*weight(0)+5*weight(g))/9
                        load[node] = load.get(node,0)+w*(4/nz)*1000/320
                elements.append(ids)
    if abs(sum(load.values())-250)>1e-7:
        raise ValueError("Incorrect quarter load")
    with (folder/"lug.inp").open("w") as f:
        print("*NODE,NSET=ALL",file=f)
        for node,(x,y,z) in xyz.items():
            print(f"{node},{x:.10f},{y:.10f},{z:.10f}",file=f)
        print("*ELEMENT,TYPE=C3D20R,ELSET=LUG",file=f)
        for idx,ids in enumerate(elements,1):
            print(str(idx)+","+",".join(map(str,ids[:15]))+",",file=f)
            print(",".join(map(str,ids[15:])),file=f)
        print("*NSET,NSET=ROOT",file=f)
        for node,(x,y,z) in xyz.items():
            if x==-60:
                print(node,file=f)
        print("*MATERIAL,NAME=AL\n*ELASTIC\n70000.,0.33\n*SOLID SECTION,ELSET=LUG,MATERIAL=AL\n*BOUNDARY\nROOT,1,3",file=f)
        for node,(x,y,z) in xyz.items():
            if x!=-60:
                if y==0:
                    print(node,2,2,sep=",",file=f)
                if z==0:
                    print(node,3,3,sep=",",file=f)
        print("*STEP\n*STATIC\n*CLOAD",file=f)
        for node,p in load.items():
            print(f"{node},1,{p:.12g}",file=f)
        print("*NODE PRINT,NSET=ALL\nU\n*NODE PRINT,NSET=ROOT,TOTALS=ONLY\nRF\n*END STEP",file=f)
    result = folder/"lug.dat"
    result.unlink(missing_ok=True)
    with (folder/"log").open("w") as log:
        subprocess.run([ccx,"lug"],cwd=folder,stdout=log,stderr=subprocess.STDOUT,check=True,timeout=300)
    u = {}
    reaction = None
    for line in result.read_text().splitlines():
        parts = line.split()
        if len(parts)==4 and parts[0].isdigit():
            u[int(parts[0])] = np.array(list(map(float,parts[1:])))
        elif len(parts)==3:
            reaction = float(parts[0])
    if len(u)!=len(nodes) or reaction is None or abs(reaction+250)>1e-3 or "Job finished" not in (folder/"log").read_text():
        raise ValueError("Incomplete quadratic reference")

    # Exact isoparametric corner derivatives from the three quadratic edges.
    def hoop(j,component):
        def derivative(values,axis):
            key = np.array([0,j,0])
            v = [values[nodes[tuple(key+off*np.eye(3,dtype=int)[axis])]] for off in range(3)]
            return -3*v[0]+4*v[1]-v[2]
        def jacobian(field):
            return np.column_stack([derivative(field,a) for a in range(3)])
        grad = jacobian(u) @ np.linalg.inv(jacobian(xyz))
        nu = .33
        return 70000/(1+nu)*(grad[component,component]+nu*np.trace(grad)/(1-2*nu))
    return [diameter,n,len(nodes)*3,hoop(nt,0),hoop(0,1)]


def run(ccx, out):
    out.mkdir(exist_ok=True,parents=True)
    with (out/"quadratic.csv").open("w",newline="") as f:
        rows = csv.writer(f)
        rows.writerow(["diameter","level","dof","top_MPa","right_MPa"])
        for n in (2,3,4):
            for diameter in (12,8,16):
                rows.writerow(solve(ccx,out/f"d{diameter}-n{n}",diameter,n))
                f.flush()
