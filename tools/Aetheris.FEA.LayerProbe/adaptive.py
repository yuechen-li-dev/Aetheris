"""Check the local study against the independent --rim records. No third-party dependencies."""
import csv
import json
import math
from pathlib import Path
from statistics import median

from rim_metrics import angle_distance, delta, peak, require, smooth

root = Path(__file__).resolve().parents[2] / "artifacts/local"
out, rim = root/"adaptive", root/"rim"
with (rim/"comparison.csv").open() as f:
    references = {(float(r["gap_mm"]), r["model"]): r for r in csv.DictReader(f)}


def profile(gap, name):
    with (rim/f"{gap}-{name}.csv").open() as f:
        y = [float(row["hoop_MPa"]) for row in csv.DictReader(f)]
    require(len(y) == 1440 and all(map(math.isfinite, y)), name)
    return y


def relative(y, ref):
    return 100*math.sqrt(sum((a-b)**2 for a, b in zip(y, ref))/sum(v*v for v in ref))


def measure(y, ref, gap):
    pk, angle = peak(y)
    arc, location = peak(smooth(y))
    target, position = peak(ref)
    mean, center = peak(smooth(ref))
    return dict(peak_MPa=pk, peak_pct=delta(pk, target), profile_pct=relative(y, ref),
                angle_error=angle_distance(angle, position, gap), arc_pct=delta(arc, mean),
                arc_error=angle_distance(location-.125, center-.125, gap))


rows, history, plot = [], [], {}
for g in (10, 6, 4, 2, 1, 0.5):
    solid = profile(g, "hex24x2h")
    h = references[g, "hex24x2h"]
    require(abs(peak(solid)[0]-float(h["peak_MPa"])) < 1e-6, "solid reference")
    for phase in (0, 0.5, 0.25):
        key = f"{g}-{phase}"
        run = json.loads((out/f"{key}.json").read_text())
        require((run["gap"], run["px"], run["py"]) == (g, phase, .375 if phase == .25 else phase), key)
        steps = run["records"]
        require([r["decision"] for r in steps[-3:]] == ["Confirm", "Accept", "Audit"], key)
        uniform = run["uniformSignal"]["Hoop"]
        require(relative(uniform, profile(g, f"plate160-{phase}")) < .001, "uniform drift "+key)
        require(relative(steps[0]["signal"]["Hoop"], profile(g, f"plate40-{phase}")) < .001, "initial drift "+key)
        frames = []
        for i, r in enumerate(steps):
            y = r["signal"]["Hoop"]
            require(len(y) == 1440 and all(map(math.isfinite, y)) and r["pass"] == i, key)
            require(r["Area"] < 1e-9 and r["Residual"] <= 1e-8 and
                    max(r[k] for k in ("Balance", "Moment", "Energy", "difference", "workError", "directResidual")) < 1e-5, key)
            require(abs(peak(y)[0]-r["signal"]["Peak"]) < 1e-9 and
                    abs(peak(smooth(y))[0]-r["signal"]["Arc"]) < 1e-9, key)
            if i:
                prev = steps[i-1]
                require(r["dof"] > prev["dof"] and r["ms"] > prev["ms"] and r["slaves"] > 0, key)
                check = measure(prev["signal"]["Hoop"], y, g)
                c = r["change"]
                for field, value in zip(("PeakPct", "ArcPct", "ProfilePct", "Shift"),
                                        ("peak_pct", "arc_pct", "profile_pct", "arc_error")):
                    require(abs(c[field]-abs(check[value])) < 1e-7, key+" "+field)
                stable = c["PeakPct"] <= 2 and c["ArcPct"] <= 2 and c["ProfilePct"] <= 3 and c["Shift"] <= 3
                require(stable == (r["decision"] != "Refine"), key+" gate")
            metrics = measure(y, solid, g)
            history.append(dict(case=key, **{k: v for k, v in r.items() if k not in ("signal", "cells", "change")},
                                **metrics, **(r["change"] or {})))
            frames.append(dict(i=i, dof=r["dof"], ms=round(r["ms"]), label=r["decision"],
                               change=r["change"], cells=r["cells"], y=[round(v, 6) for v in y], **metrics))
        a, audit = steps[-2:]
        u = measure(uniform, solid, g)
        m = measure(a["signal"]["Hoop"], solid, g)
        rows.append(dict(gap=g, phase=phase, solves=len(steps)-1, dof=a["dof"], ms=a["ms"],
                         uniform_dof=run["uniformDof"], uniform_ms=run["uniformMs"], speedup=run["uniformMs"]/a["ms"],
                         reduction_pct=100*(1-a["dof"]/run["uniformDof"]), tip_pct=delta(a["Tip"]*1e6,float(h["tip_um"])),
                         **m, uniform_peak_pct=u["peak_pct"], uniform_profile_pct=u["profile_pct"],
                         audit_ms=audit["ms"]-a["ms"], audit_peak_pct=audit["change"]["PeakPct"],
                         audit_profile_pct=audit["change"]["ProfilePct"], audit_shift=audit["change"]["Shift"]))
        plot[key] = dict(gap=g, px=phase, py=run["py"], frames=frames, uniform=uniform, solid=solid,
                         uniformMs=round(run["uniformMs"]), uniformDof=run["uniformDof"], reference=peak(solid)[0])
        require(m["profile_pct"] < u["profile_pct"] and a["dof"] < run["uniformDof"], key+" local comparison")
        if g in (10, .5) and phase == 0:
            print(g, "vs focused solid", measure(a["signal"]["Hoop"], profile(g, "hex32x2h-focus"), g))

for label, data in (("comparison", rows), ("history", history)):
    with (out/f"{label}.csv").open("w", newline="") as f:
        writer = csv.DictWriter(f, fieldnames=list(data[-1]))
        writer.writeheader()
        writer.writerows(data)
print(len(history), "meshes,", len(rows), "sequences")
for field in list(rows[0])[2:]+["Residual", "difference", "workError", "Area", "Balance", "Moment", "Energy"]:
    values = [r[field] for r in (rows if field in rows[0] else history)]
    print(field, *(f"{x:.5g}" for x in (min(values), median(values), max(values))))
print("Peak closer", sum(abs(r["peak_pct"]) < abs(r["uniform_peak_pct"]) for r in rows))
template = Path(__file__).with_suffix(".html").read_text(encoding="utf8")
(out/"comparison.html").write_text(template.replace("__CASES__", json.dumps(plot, separators=(",", ":"))), encoding="utf8")
