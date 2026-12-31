"""Reopen the five smooth-coupe --form exports with FreeCAD Python (AP242)."""
import argparse
import json
from pathlib import Path

import FreeCAD  # initialize the FreeCAD modules before Part
import Part


def require(condition,message):
    if not condition:
        raise ValueError(message)


def inspect(shape,count):
    require(shape.isValid() and shape.isClosed() and shape.Volume>0,"Invalid or inverted panel")
    require(len(shape.Solids)==len(shape.Shells)==1 and len(shape.Faces)==count,"Wrong solid topology")
    require(all(len(shape.ancestorsOfType(e,Part.Face))==2 for e in shape.Edges),"Open or nonmanifold edge")
    peak = 0
    for face in shape.Faces:
        for edge in face.Edges:
            uv,lo,hi = face.curveOnSurface(edge)
            for i in range(101):
                t = i/100
                point = edge.valueAt(edge.FirstParameter+t*(edge.LastParameter-edge.FirstParameter))
                s = uv.value(lo+t*(hi-lo))
                peak = max(peak,(point-face.valueAt(s.x,s.y)).Length)
    require(peak<1e-6,"A trim lost its surface")
    return dict(faces=count,edges=len(shape.Edges),volume_mm3=shape.Volume,peak_lift_mm=peak)


def thickness(shape,gauge):
    # Each master has its own X range. In the coupe the outer skin faces +Y.
    skins = [f for f in shape.Faces if f.Surface.VDegree==3]
    require(len(skins)==4,"Lost a stitched skin")
    ordered = sorted(skins,key=lambda f:(round(f.valueAt(.5,.5).x),-f.normalAt(.5,.5).y))
    widths = []
    peak = 0
    for front,back in (ordered[:2],ordered[2:]):
        for i in range(49):
            for j in range(39):
                u,v = (i+.5)/49,(j+.5)/39
                if back.isPartOfDomain(u,v):
                    require(front.isPartOfDomain(u,v),"Back extends past skin")
                    normal = front.normalAt(u,v)
                    delta = front.valueAt(u,v)-back.valueAt(u,v)
                    widths.append(delta.dot(normal))
                    peak = max(peak,(delta-normal*gauge).Length)
    require(widths and peak<.01,"Normal thickness error exceeds 0.01 mm")
    return dict(samples=len(widths),minimum_mm=min(widths),maximum_mm=max(widths),peak_vector_error_mm=peak)


def wall(shape,depth,gauge):
    # Identify outer walls and end strips by their ruling length at midspan.
    walls,ends = [],[]
    for face in shape.Faces:
        surface = face.Surface
        if surface.VDegree!=1:
            continue
        length = (surface.value(.5,1)-surface.value(.5,0)).Length
        if abs(length-depth)<.01:
            walls.append(surface)
        if abs(length-gauge)<.01:
            ends.append(surface)
    require(len(walls)==len(ends)==6,"Unexpected number of walls or end strips")
    depths,widths,normal = [],[],[]
    for s in walls:
        for j in range(1001):
            depths.append((s.value(j/1000,1)-s.value(j/1000,0)).Length)
    for s in ends:
        for j in range(1001):
            t = j/1000
            d = s.value(t,1)-s.value(t,0)
            tangent = s.value(min(t+1e-6,1),0)-s.value(max(t-1e-6,0),0)
            widths.append(d.Length)
            normal.append(d.cross(tangent).Length/tangent.Length)
    require(max(abs(v-depth) for v in depths)<1e-6,"Depth drift")
    require(max(abs(v-gauge) for v in widths)<1e-6 and min(normal)>gauge-.01,"Gauge drift")
    return dict(samples=len(widths),depth_mm=[min(depths),max(depths)],
                end_strip_mm=[min(widths),max(widths)],transverse_mm=[min(normal),max(normal)])


def check(folder,bop):
    Part.setStaticValue("write.surfacecurve.mode",1)
    frame = Part.read(str((folder/"frame.step").resolve()))
    require(frame.isValid() and len(frame.Faces)==1 and len(frame.Wires)==2,"Expected the reference surround")
    results = {}
    for name,gauge,depth in (("thin",.8,0),("door",.8,6),("deep",.8,10),("glass",3.,0)):
        original = folder/f"{name}.step"
        require("AP242" in original.read_text()[:2048],"Expected AP242")
        part = Part.read(str(original.resolve()))
        count = 22 if depth else 10
        first = inspect(part,count)
        output = folder/f"{name}-reread.step"
        part.exportStep(str(output.resolve()))
        text = output.read_text()
        require("AP242" in text[:2048] and "PCURVE(" in text,"Keep AP242 and surface curves")
        reopened = Part.read(str(output.resolve()))
        second = inspect(reopened,count)
        require(abs(first["volume_mm3"]-second["volume_mm3"])<.01,"Volume changed across exchange")
        result = dict(first=first,second=second,skin=thickness(reopened,gauge))
        if name!="glass":
            gap = reopened.distToShape(frame)[0]
            require(abs(gap-4.2)<.001,"Clearance lost against the surround")
            result["minimum_clearance_mm"] = gap
        if depth:
            result["return"] = wall(reopened,depth,gauge)
        if bop:
            reopened.check(True)
            result["bop_check"] = "passed"
        results[name] = result
        print(name,result,flush=True)
    (folder/"formed-exchange.json").write_text(json.dumps(results,indent=2,allow_nan=False))


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder",type=Path)
    parser.add_argument("--bop",action="store_true",help="Also run the slower OCCT interference checks")
    args = parser.parse_args()
    check(args.folder,args.bop)
