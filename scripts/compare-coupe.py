"""Compare exchanged surfaces on the same parameter chart and rear highlight."""
import json
from pathlib import Path
import runpy
import sys
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
from matplotlib.collections import LineCollection
from matplotlib.patches import Polygon

review=runpy.run_path(str(Path(__file__).with_name("review-coupe.py")))


def compare(inputs, output):
    fig=plt.figure(figsize=(14,9),facecolor="#f4f4f1")
    ink="#132a39"
    fig.text(.045,.934,"Where the coupe needs its control points",fontsize=22,weight="bold",color=ink)
    fig.text(.045,.89,"Cubic spans on the trimmed body",fontsize=12,weight="bold",color=ink)
    fig.text(.56,.89,"Reflection bands at the rear light bar",fontsize=12,weight="bold",color=ink)
    # Look straight at the tail. Hold direction, phase and crop fixed.
    eye=review["unit"](np.array([1.,.12,.26]))
    for i,(label,path) in enumerate(zip(("Dense reference","Even spacing","Adaptive spacing"),inputs)):
        data=json.loads(path.read_text())
        net=data["nets"][0]
        x,y=np.unique(net["u"]),np.unique(net["v"])
        a,b=len(x)+2,len(y)+2
        row=.62-.27*i
        fig.text(.045,row+.208,f"{label}     {a} \u00d7 {b}     {a*b:,} poles",fontsize=11,color=ink)
        ax=fig.add_axes([.045,row,.46,.190])
        outline=Polygon(data["loops"][0],facecolor="#dce8ea",edgecolor=ink,lw=.8)
        ax.add_patch(outline)
        grid=LineCollection([[(k,0),(k,1)] for k in x]+[[(0,k),(1,k)] for k in y],
                            colors="#2c6478",linewidths=.32)
        ax.add_collection(grid)
        grid.set_clip_path(outline)
        for ring in data["loops"][1:]:
            ax.add_patch(Polygon(ring,fill=False,edgecolor=ink,lw=.72))
        u0,u1,v0,v1=1.17/4.1+.5,1.30/4.1+.5,.5-.31/1.7,.5+.31/1.7
        ax.plot([u0,u1,u1,u0,u0],[v0,v0,v1,v1,v0],color="#e65b21",lw=2)
        ax.set(xlim=(.04,.96),ylim=(.04,.96))
        ax.axis("off")
        ax=fig.add_axes([.56,row,.395,.23])
        u=np.linspace(u0,u1,480)
        v=np.linspace(v0,v1,1300)
        _,n=review["evaluate"](net,u,v)
        reflected=2*(n@eye)[...,None]*n-eye
        phase=reflected[...,2]+.15*reflected[...,1]
        stripes=np.tanh(16*np.sin(24*phase)).T
        ax.imshow(stripes,cmap=matplotlib.colors.ListedColormap([ink,"#fbfcfa"]),aspect="auto",
                  interpolation="lanczos",interpolation_stage="rgba")
        ax.axis("off")
    fig.text(.045,.031,"The orange box marks the same area in each STEP readback. The bands use the exchanged spline normals.",fontsize=11,color=ink)
    fig.savefig(output,dpi=160)
    plt.close(fig)


if __name__=="__main__":
    if len(sys.argv)!=5:
        sys.exit("Usage: compare-coupe.py dense.occt.json even.occt.json adaptive.occt.json output.png")
    compare([Path(p) for p in sys.argv[1:4]],Path(sys.argv[4]))
