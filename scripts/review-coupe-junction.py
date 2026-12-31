"""Compare the rewritten OCCT control nets to the original Python field."""
import argparse
import json
from pathlib import Path
import runpy
import numpy as np
from scipy.interpolate import BSpline

here=Path(__file__).resolve().parent
source=runpy.run_path(str(here/"fit-coupe-junction.py"))
from surf import normals, smax


def grid(file,x,z,with_mask=False):
    data=json.loads(file.read_text())
    result=np.full((len(z),len(x),6),np.nan)
    filled=np.zeros(result.shape[:2],dtype=bool)
    for patch in sorted(data["nets"],key=lambda p:not p.get("frame",False)):
        p=np.array(patch["poles"])
        x0,_,z0=p[0,0]
        x1,_,z1=p[-1,-1]
        i,j=np.where((x>=x0)&(x<=x1))[0],np.where((z>=z0)&(z<=z1))[0]
        u,v=(x[i]-x0)/(x1-x0),(z[j]-z0)/(z1-z0)
        a=BSpline(patch["u"],np.eye(len(p)),3)
        b=BSpline(patch["v"],np.eye(len(p[0])),3)
        def sample(m,n):
            return np.stack([b(v,n)@c.T@a(u,m).T for c in p.transpose(2,0,1)],axis=-1)
        normal=np.cross(sample(0,1),sample(1,0))
        normal/=np.linalg.norm(normal,axis=-1,keepdims=True)
        values=np.concatenate([sample(0,0),normal],axis=-1)
        if "polygon" in patch and not patch["frame"]:
            # Only use the portion inside the actual sector wire. The
            # rectangular support also extends under neighboring faces.
            from matplotlib.path import Path as Polygon
            xx,zz=np.meshgrid(x[i],z[j])
            inside=Polygon(patch["polygon"]).contains_points(
                np.column_stack([xx.ravel(),zz.ravel()])).reshape(xx.shape)
            rows,cols=np.where(inside)
            result[j[rows],i[cols]]=values[rows,cols]
            filled[j[rows],i[cols]]=True
        else:
            result[np.ix_(j,i)]=values
    if not np.isfinite(result).all():
        raise ValueError("Missing patch")
    return (result,filled) if with_mask else result


def reflect(n,eye):
    eye=np.asarray(eye)/np.linalg.norm(eye)
    return 2*n*np.sum(n*eye,axis=-1,keepdims=True)-eye


def plot(path, maps, final):
    """Reflect two light fields directly from the exchanged nets, without mesh normals."""
    import matplotlib.pyplot as plt
    from matplotlib.colors import LinearSegmentedColormap

    ink, paper, marker = "#13283d", "#f6f5f0", "#f45f27"
    fig = plt.figure(figsize=(12,10.2), facecolor=paper)
    def label(x, y, text, size=11, weight="normal", color=ink):
        fig.text(x, y, text, color=color, fontsize=size, weight=weight)
    label(.043,.953,"Front corner   /   Reflection review",23,"bold")
    label(.043,.917,"Street coupe     •     Nose, shoulder and hood     /     AP242 after FreeCAD exchange",12)
    label(.043,.866,"Zebra   /   side light",13,"bold")
    label(.524,.866,"Zebra   /   raking light",13,"bold")
    x,z = np.linspace(396,536,980),np.linspace(604,721,819)
    rays = reflect(grid(final,x,z)[...,3:], [0.,1.,0.])
    bands = LinearSegmentedColormap.from_list("stripes",[ink,"#fffef7"])
    for i,axis in enumerate([[0,1,0],[1,-.24,.38]]):
        ax=fig.add_axes([.043+.481*i,.427,.434,.427])
        light = rays @ (axis/np.linalg.norm(axis))
        intensity = np.tanh(5*np.cos(light*2*np.pi*(8 if i==0 else 18)))
        ax.imshow(intensity, origin="lower", extent=(396,536,604,721), cmap=bands)
        for u in (424,508):
            for v in (630,695):
                ax.plot(u,v,"o",ms=6,mec="white",mfc=marker)
        ax.axis("off")
    label(.043,.393,"Orange dots mark the four corners of the 84 × 65 mm fill. Both views use the last fit below.",11)
    label(.043,.339,"Reflected ray error inside the fill",15,"bold")
    label(.043,.309,"Angular difference from the original field at the same X and Z, using the fixed review eye.",11)
    vmax = max(np.nanmax(a) for a in maps)
    for i,a in enumerate(maps):
        left=.043+.303*i
        label(left,.262,["Coarse grid","Full grid","Full grid"][i]+"   /   "+["49 guides","rails only","49 guides"][i],11,"bold")
        ax=fig.add_axes([left,.055,.262,.191])
        chart=ax.imshow(a,origin="lower",extent=(424,508,630,695),cmap="magma",vmin=0,vmax=vmax)
        ax.axis("off")
        label(left,.028,f"Peak {a.max():.4f}°     RMS {np.sqrt(np.mean(a*a)):.4f}°",10)
    cbar=fig.colorbar(chart,cax=fig.add_axes([.924,.055,.013,.191]))
    cbar.ax.set_title("°")
    fig.savefig(path,dpi=180)
    fig.savefig(path.with_name(path.stem+"-sm.png"),dpi=90)
    plt.close(fig)


def compare(paths, output):
    # Offset sampling lattice, separate from the fit stations and the 49 guides.
    x=np.linspace(396.13,535.87,177)
    z=np.linspace(604.23,720.77,153)
    ref=source["skin"](x[None,:],z[:,None])/1000
    car=source["car"]
    n=normals(car,ref,eps=1e-5)
    top,side,nose=car.top(ref),car.side(ref),car.front(ref)
    overlap=(abs(top-side)<.2)&(abs(smax(top,side,.2)-nose)<.17)
    centre=(x[None,:]>424)&(x[None,:]<508)&(z[:,None]>630)&(z[:,None]<695)
    if not np.any(overlap&centre):
        raise ValueError("No three-way overlap")
    eyes=[[-.36,-.8,.48],[-.8,.55,.2],[.2,.9,.38]]
    def stats(a,mask):
        j,i=np.unravel_index(np.where(mask,a,-1).argmax(),mask.shape)
        return dict(peak=float(a[j,i]),peak_xz_mm=[float(x[i]),float(z[j])],
                    rms=float(np.sqrt(np.mean(a[mask]**2))))
    def angle(a,b):
        return np.degrees(np.arctan2(np.linalg.norm(np.cross(a,b),axis=-1),np.sum(a*b,axis=-1)))
    print("Three-field stations",int(np.sum(overlap&centre)),int(centre.sum()))
    maps=[]
    for path in paths:
        pts,filled=grid(path,x,z,with_mask=True)
        normals_fit=pts[...,3:]
        if output:
            diff=angle(reflect(n,eyes[0]),reflect(normals_fit,eyes[0]))
            maps.append(diff[np.ix_(centre.any(axis=1),centre.any(axis=0))])
        delta=pts[...,:3]-ref*1000
        report={}
        masks={"fill":centre,"ring":~centre,"all":np.ones_like(centre)}
        if filled.any():
            if not filled[centre].all():
                raise ValueError("A sector is missing in the benchmark area")
            masks["opening"]=filled
        for label,mask in masks.items():
            report[label]=dict(samples=int(mask.sum()),height_mm=stats(abs(delta[...,1]),mask),
                normal_deg=stats(angle(n,normals_fit),mask),
                reflections_deg=[stats(angle(reflect(n,eye),reflect(normals_fit,eye)),mask) for eye in eyes])
        report["eyes"]=eyes
        report["three_field_samples_in_fill"]=int(np.sum(overlap&centre))
        path.with_suffix(".comparison.json").write_text(json.dumps(report,indent=2,allow_nan=False))
        print(path.stem,"peak fill errors",report["fill"]["height_mm"]["peak"],"mm,",
              max(r["peak"] for r in report["fill"]["reflections_deg"]),"deg (three eyes)")
    if output:
        plot(output,maps,paths[-1])


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("files",nargs="+",type=Path)
    parser.add_argument("--plot",type=Path,help="PNG comparison. Supply coarse, unguided and guided OCCT files in that order.")
    args=parser.parse_args()
    if args.plot and len(args.files)!=3:
        parser.error("--plot expects coarse, unguided and guided files")
    compare(args.files,args.plot)
