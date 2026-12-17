"""Drive the production annulus with either background field, in mm."""
import csv
import json
from pathlib import Path
import sys

import numpy as np
from scipy.interpolate import RegularGridInterpolator

OUT = Path("artifacts/local/fea-recovery")


def fitted(file):
    with np.load(file) as data:
        p, u, theta = data["points"], data["displacement"], data["theta"]
    nz = p.shape[-1]-1

    def sample(x, y, z):
        # Locate the point in the fitted quarter mesh. Invert the actual
        # bilinear section, so the trace doesn't inherit a circular approximation.
        i = np.clip(theta.searchsorted(np.arctan2(abs(y),x))-1,0,len(theta)-2)
        zeta = abs(z)*nz/4
        k = min(int(zeta),nz-1)
        target = np.array([x,abs(y)])
        edge = p[:2,i:i+2,:,0]
        radial = np.linalg.norm(edge.mean(axis=1),axis=0)
        j = np.clip(radial.searchsorted(np.linalg.norm(target))-1,0,len(radial)-2)
        for _ in range(3):
            a,b,c,d = edge[:,:,j:j+2].reshape(2,4).T
            v = d-b-c+a
            r = s = .5
            for _ in range(6):
                shift = target-(a+r*(b-a)+s*(c-a)+r*s*v)
                dr,ds = np.linalg.solve(np.column_stack([b-a+s*v,c-a+r*v]), shift)
                r,s = r+dr,s+ds
            if -1e-9<=r<=1+1e-9:
                break
            j += 1 if r>1 else -1
        if min(r,s,1-r,1-s)<-1e-9 or np.linalg.norm(shift)>1e-9:
            raise ValueError("Trace outside fitted cell")
        value = np.einsum('lijk,i,j,k->l',u[:,i:i+2,j:j+2,k:k+2],
                          [1-s,s],[1-r,r],[1-zeta+k,zeta-k])
        return value*[1,np.sign(y),np.sign(z)]
    return sample


def native(file, reference):
    nodes = json.loads(file.read_bytes())["displacements"]
    axes = [np.linspace(-v,v,n) for v,n in zip((60,20,4),(73,27,9))]
    values = np.full((73,27,9,3), np.nan)
    for node in nodes:
        index = tuple(round(node["position"][a]*scale) for a,scale in zip("xyz",(600,650,1000)))
        values[index] = [1000*node["displacementMeters"][a] for a in "xyz"]
    grid = RegularGridInterpolator(axes,values)
    # Resample the independent solution only at grid vertices used by the trace.
    # Holding the interpolation fixed isolates background solve error.
    from functools import lru_cache

    @lru_cache(None)
    def node(i,j,k):
        if not np.isfinite(values[i,j,k]).all():
            raise ValueError("Inactive transfer stencil")
        return reference(axes[0][i],axes[1][j],axes[2][k])

    def resampled(x,y,z):
        cell = [min(max(int(a.searchsorted(t))-1,0),len(a)-2)
                for a,t in zip(axes, (x,y,z))]
        weights = []
        for a,t,i in zip(axes, (x,y,z), cell):
            f = (t-a[i])/(a[i+1]-a[i])
            weights.append([1-f,f])
        i,j,k = cell
        return sum(node(i+a,j+b,k+c)*weights[0][a]*weights[1][b]*weights[2][c]
                   for a,b,c in np.ndindex(2,2,2))

    return (lambda x,y,z: grid((x,y,z))), resampled


def trace(diameter, label, sample, nr, nt, nz):
    radius = min(1.5*diameter,18)
    data = [diameter,label,nr,nt,nz,radius]
    for a in np.arange(nt)*(2*np.pi/nt):
        x,y = radius*np.cos(a),radius*np.sin(a)
        for z in np.linspace(-4,4,nz+1):
            v = sample(x,y,z)
            if not np.isfinite(v).all():
                raise ValueError("Inactive trace")
            data.extend([x+60,y+20,z+4,*v])
    return data


if __name__ == "__main__":
    level = int(sys.argv[1])
    with (OUT/"traces.csv").open("w",newline="") as stream:
        writer = csv.writer(stream)
        for diameter in map(int,sys.argv[2:]):
            reference = fitted(OUT/f"field-{diameter}-{level}.npz")
            background, resampled = native(OUT/f"nodes-{diameter}.json", reference)
            writer.writerow(trace(diameter,"resampled",resampled,18,108,6))
            for name,field in [("fitted",reference), ("native",background)]:
                writer.writerow(trace(diameter,name,field,12,72,4))
                writer.writerow(trace(diameter,name,field,18,108,6))
                if diameter==12:
                    for nr,nt,nz in [(20,72,4),(12,144,4),(12,72,8)]:
                        writer.writerow(trace(diameter,name,field,nr,nt,nz))

