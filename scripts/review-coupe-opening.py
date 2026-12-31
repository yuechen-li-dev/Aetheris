"""Plot the actual exchanged sector wires and specular bands after the OCCT check."""
import argparse
import json
from pathlib import Path
import runpy
import numpy as np
import matplotlib.pyplot as plt
from matplotlib.colors import LinearSegmentedColormap

review=runpy.run_path(str(Path(__file__).with_name("review-coupe-junction.py")))


def draw(paths,output):
    ink,paper,orange="#152d40","#f7f6f1","#e95222"
    stripes=LinearSegmentedColormap.from_list("light",[ink,"#fffef9"])
    fig=plt.figure(figsize=(12,9),facecolor=paper)
    def label(x,y,text,size=12,weight="normal",color=ink):
        fig.text(x,y,text,fontsize=size,fontweight=weight,color=color)
    label(.043,.942,"Street coupe   /   Closing a polygonal opening",22,"bold")
    label(.043,.899,"Nose to shoulder    •    140 × 117 mm    /    AP242 after FreeCAD exchange",12)
    label(.043,.834,"Automatic layout",13,"bold")
    label(.367,.834,"Reflected light",13,"bold")
    label(.685,.834,"Raking light",13,"bold")
    x=np.linspace(396,536,600)
    z=np.linspace(604,721,500)
    for row,path in enumerate(paths):
        data=json.loads(path.read_text())
        original=path.with_suffix("").with_suffix(".json")
        layout=json.loads(original.read_text())["review"]["opening"]
        info=json.loads(path.with_suffix(".comparison.json").read_text())["opening"]
        q=[n for n in data["nets"] if not n["frame"]]
        rays=review["reflect"](review["grid"](path,x,z)[...,3:],[0.,1.,0.])
        y=.483-.369*row
        for i,left in enumerate([.043,.367,.685]):
            ax=fig.add_axes([left,y,.274,.307])
            if i==0:
                for k,net in enumerate(q):
                    xy=np.array(net["polygon"])
                    ax.fill(*xy.T,fc=["#c9dde3","#a6c9d1","#dbe8e9"][k%3],ec=ink,lw=1.25)
                ax.set_facecolor("#e6e6de")
                ax.set_xlim(396,536)
                ax.set_ylim(604,721)
                ax.set_aspect("equal")
                ax.set_xticks([])
                ax.set_yticks([])
                for spine in ax.spines.values():
                    spine.set_visible(False)
            else:
                axis=np.array([0,1,0] if i==1 else [1,-.24,.38])
                light=rays@(axis/np.linalg.norm(axis))
                img=np.tanh(6*np.cos(2*np.pi*light*(7 if i==1 else 16)))
                ax.imshow(img,origin="lower",extent=(396,536,604,721),cmap=stripes)
                ax.axis("off")
            for v in layout["interiorVertices"]:
                if v["valence"]!=4 and i<2:
                    p=v["location"]
                    ax.plot(p["x"],p["y"],"o",ms=6,mec="white",mfc=orange)
        label(.043,y-.025,f'{len(q)} quads    /    {data["second"]["seams"]} shared edges',11,"bold")
        peak=max(a["peak"] for a in info["reflections_deg"])
        label(.367,y-.025,f'Peak height error   {info["height_mm"]["peak"]*1000:.2f} µm',11)
        label(.685,y-.025,f'Peak ray error   {peak:.4f}°',11)
    label(.043,.031,"Orange marks the six-way vertex. Errors compare the exchanged faces with the original field inside each opening.",11)
    fig.savefig(output,dpi=180)
    fig.savefig(output.with_name(output.stem+"-sm.png"),dpi=90)
    plt.close(fig)


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("parts",type=Path,nargs=2,help="Exchanged corner and concave .occt.json files")
    parser.add_argument("--plot",type=Path,required=True)
    args=parser.parse_args()
    draw(args.parts,args.plot)
