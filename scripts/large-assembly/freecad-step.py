"""Run inside FreeCADCmd with STEP_INPUT and a new local STEP_REFERENCE path."""
import json
import os
import time
import Part

start = time.perf_counter()
shape = Part.read(os.environ["STEP_INPUT"])
elapsed = time.perf_counter() - start
solids = [
    {"faces": len(solid.Faces), "vertices": [list(v.Point) for v in solid.Vertexes]}
    for solid in shape.Solids
]
with open(os.environ["STEP_REFERENCE"], "x", encoding="utf8") as output:
    json.dump(solids, output)
print(json.dumps({"solids": len(solids), "faces": sum(s["faces"] for s in solids), "readSeconds": elapsed}))
