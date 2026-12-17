"""Run matched static experiments and compare native, independent and physical results.
From the repository root with the Release CLI. See the F5 report for dependencies.
"""
import argparse
from collections import defaultdict
import csv
import json
import math
from pathlib import Path
import subprocess

OUT = Path("artifacts/local/fea-f5")
PARTS = Path("fixtures/Canonical/FEA")


def read(path):
    return json.loads(path.read_bytes())


def save(name, rows):
    with (OUT/name).open("w", newline="") as stream:
        writer = None
        for row in rows:
            if writer is None:
                writer = csv.DictWriter(stream, fieldnames=list(row))
                writer.writeheader()
            writer.writerow(row)
            stream.flush()
            print(row, flush=True)


def native(cli):
    def run(name, source, *flags):
        part = OUT/f"{name}.firmament"
        part.write_text(source, encoding="utf8")
        result = subprocess.run(["dotnet", cli, "fea", str(part), *flags, "--json"],
                                capture_output=True, timeout=900)
        (OUT/f"{name}.json").write_bytes(result.stdout)
        if result.returncode and not (result.returncode==1 and read(OUT/f"{name}.json").get("unmet")==["recovered.hole-top"]):
            raise ValueError(f"Inspect {name}: {result.stderr[:250]}")
        print(name, flush=True)

    for shape in ("u-channel","l-bracket"):
        src = (PARTS/"ExperimentalShell"/f"native-{shape}.firmament").read_text(encoding="utf-8-sig")
        for grid, order in [(2,2),(4,2),(2,3),(4,3)] + ([(6,3)] if shape=="u-channel" else []):
            run(f"native-{shape}-{grid}-p{order}",src.replace("[2, 2]",f"[{grid}, {grid}]")
                .replace("Order: 2", f"Order: {order}"))
    strip_src = (PARTS/"instrumented-strip.firmament").read_text(encoding="utf-8-sig")
    for grid in (32,64,128,256):
        run(f"bar{grid}",strip_src.replace("[64, 8]",f"[{grid}, {min(grid//8,16)}]"),
            "--out-dir",str(OUT/f"bar{grid}"))
    src = Path("fixtures/InvestorPitch/loaded-plate-native.firmament").read_text(encoding="utf-8-sig")
    for diameter in (8,12,16):
        run(f"bore-{diameter}",src.replace("Diameter: 12mm",f"Diameter: {diameter}mm"),
            "--lattice","32,11,3","--probe-mm","tip,120,20,4,X","--require","recovered.hole-top")


def fitted(field_dir=None):
    from readiness_reference import lug
    keys = ("level","dof","volume_mm3","residual_N","energy_J","top_MPa","right_MPa")
    for diameter in (8,12,16):
        for n in (2,3,4):
            field = field_dir/f'field-{diameter}-{n}.npz' if field_dir else None
            values = lug(n, diameter/2, both=True, field=field)
            yield dict(diameter=diameter, **dict(zip(keys, values, strict=True)))


def references(filename, key, group, levels):
    with (OUT/filename).open() as f:
        rows = [row for row in csv.DictReader(f) if row[key]==str(group)]
    if [int(row["level"]) for row in rows] != levels:
        raise ValueError(f"Incomplete reference in {filename} for {group}")
    return rows[-2:]


def sheets():
    for shape, code in [("l-bracket","L"),("u-channel","U")]:
        prev, last = references("ccx.csv","shape",code,[1,2,3,4])
        for grid, order in [(2,2),(4,2),(2,3),(4,3)] + ([(6,3)] if code=="U" else []):
            result = read(OUT/f"native-{shape}-{grid}-p{order}.json")
            if not result["success"]:
                raise ValueError(f"{shape} solve failed")
            a = result["analysis"]["material"][0]
            b = result["boundaryLoads"][0]
            expected = (.00009 if code=="U" else .00006, -.3 if code=="U" else -.2, -.0275, -10.)
            observed = (b["integratedArea"], b["expectedMoment"]["x"], b["expectedMoment"]["y"],
                        b["integratedResultant"]["z"])
            if (a["youngsModulusPascal"]!=70300000000 or a["poissonRatio"]!=.33 or
                    math.dist(observed,expected)>1e-10 or len(result["boundaryLoads"])!=1):
                raise ValueError("Check sheet properties, force, application point and loaded area")
            # Single uniform resultant, stationary clamp. Compare mean travel
            # along the load by virtual work instead of an arbitrary mesh node.
            for quantity, value in [("travel_mm",200*result["strainEnergy"]["algebraicJoule"]),
                                    ("max_mm",1000*result["maximumDisplacementMeters"])]:
                ref = float(last[quantity])
                yield dict(shape=code,grid=grid,order=order,status=result["responseStatus"],
                           measurement=quantity,native=value,reference=ref,
                           reference_change_percent=100*abs(1-float(prev[quantity])/ref),
                           error_percent=100*(value/ref-1))


def bores():
    for diameter in (8,12,16):
        prev,last = references("fitted.csv","diameter",diameter,[2,3,4])
        result = read(OUT/f"bore-{diameter}.json")
        mat = result["analysis"]["material"][0]
        load = result["boundaryLoads"][0]
        if (mat["youngsModulusPascal"]!=70e9 or mat["poissonRatio"]!=.33 or
                len(result["boundaryLoads"])!=1 or abs(load["integratedResultant"]["x"]-1000)>1e-6 or
                abs(load["integratedArea"]-.00032)>1e-10):
            raise ValueError("Check bore material, load and cross section")
        quantities = {q["name"]:q for q in result["study"]["quantities"]}
        for station in ("top","right"):
            axis = station+"_MPa"
            ref = float(last[axis])
            for kind in ("","recovered."):
                q = quantities[kind+"hole-"+station]
                pos = q["positionMeters"]
                expected = (.06,.02+diameter/2000,.004) if station=="top" else (.06+diameter/2000,.02,.004)
                if math.dist([pos[k] for k in "xyz"],expected)>1e-10:
                    raise ValueError("Bore station mismatch")
                value = q["value"]/1e6
                yield dict(diameter=diameter,station=station,method=kind.rstrip(".") or "raw",
                           decision=q["status"],native_MPa=value,reference_MPa=ref,
                           reference_change_percent=100*abs(1-float(prev[axis])/ref),
                           error_percent=100*(value-ref)/abs(ref))


def strip(folder, n):
    # Jung, Na, Mok (ICSMGE 2013), p.2769, Fig.4 and Tables 2 and 3.
    # The paper infers M=2 E I epsilon/h from surface strain. Compare that
    # observable, without using a beam formula to invent a measured load.
    report = read(folder/f"bar{n}.json")
    fields = read(folder/f"bar{n}/section-fields.json")
    travel = -report["layeredPlate"]["meanTipDisplacementMeters"]*1000
    if not report["success"] or not travel>0:
        raise ValueError("Invalid reference strip solve")
    by_x = defaultdict(list)
    for row in fields["strainFields"]:
        if row["k"] == 1:
            pos = row["position"]
            by_x[pos["x"]*1000].append((abs(pos["y"]-.0125),row["strain"]["xx"]))
    # Two closest rows bracket the centerline, then interpolate along X.
    strains = {x: sum(v for _,v in sorted(rows)[:2])/2 for x,rows in by_x.items()}
    if len(strains)!=n or any(len(rows)!=min(n//8,16) for rows in by_x.values()):
        raise ValueError("Strip grid or coordinate convention changed")
    def moment(x):
        a,b = max(t for t in strains if t<x),min(t for t in strains if t>=x)
        strain = strains[a]+(strains[b]-strains[a])*(x-a)/(b-a)
        return 2*70560*450/6*strain/travel
    for x,measured in [(53.887,[1153.6,2290.4,3435.6]),(201.112,[295.3,612.8,914.458])]:
        for tip,observed in enumerate(measured,1):
            predicted = moment(x)*tip
            yield dict(grid=n,mm_per_N=travel,x_mm=x,tip_mm=tip,observed_Nmm=observed,
                       predicted_Nmm=predicted,error_percent=100*(predicted/observed-1))


def bench(path, compliance):
    """Paired measurements on the same 255 mm free span. Positive downward."""
    seen = set()
    with path.open(encoding="utf-8-sig") as f:
        for row in csv.DictReader(f):
            label = row["trial"].strip()
            force = float(row["delta_force_N"])
            delta = float(row["loaded_mm"])-float(row["baseline_mm"])
            returned = float(row["returned_mm"])-float(row["baseline_mm"])
            if (not label or label in seen or not all(map(math.isfinite,(force,delta,returned)))
                    or force<=0 or delta<=0):
                raise ValueError(f"Invalid trial {label}")
            seen.add(label)
            yield dict(trial=label,delta_force_N=force,predicted_mm=force*compliance,observed_mm=delta,
                       return_offset_mm=returned,error_percent=100*(force*compliance/delta-1))
    if not seen:
        raise ValueError("No measured trials supplied")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--native",type=Path,help="Path to aetheris.dll")
    parser.add_argument("--ccx",type=Path,help="Path to CalculiX executable")
    parser.add_argument("--fitted",action="store_true")
    parser.add_argument("--compare",action="store_true")
    parser.add_argument("--bench",type=Path)
    args = parser.parse_args()
    OUT.mkdir(exist_ok=True,parents=True)
    if args.native:
        native(args.native)
    if args.ccx:
        from formed_reference import series
        save("ccx.csv",series(args.ccx.resolve(), OUT))
    if args.fitted:
        save("fitted.csv",fitted())
    if args.compare:
        sheet_rows = list(sheets())
        bore_rows = list(bores())
        strain_rows = [row for n in (32,64,128,256) for row in strip(OUT,n)]
        save("sheet-comparison.csv",sheet_rows)
        save("bore-comparison.csv",bore_rows)
        save("strain-comparison.csv",strain_rows)
        # A stable result can still disagree with the independent solid.
        # Flag these explicitly. Keep unresolved estimates visible in the CSV.
        for row in bore_rows:
            if row["decision"]=="converged" and abs(row["error_percent"])>5:
                raise ValueError(f"Converged bore result outside the 5% comparison band: {row}")
    if args.bench:
        results = list(bench(args.bench,next(strip(OUT,256))["mm_per_N"]))
        if args.bench.resolve()==(OUT/"bench-comparison.csv").resolve():
            raise ValueError("Use a separate file for measurements")
        save("bench-comparison.csv",results)

