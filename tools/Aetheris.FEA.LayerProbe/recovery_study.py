"""Replay the formed-sheet and free-bore comparisons. See fea-recovery.md."""
import argparse
import csv
import math
from pathlib import Path

import validation as v

OUT = Path("artifacts/local/fea-recovery")


def projected_wall(diameter, station):
    """Eliminate radial strain via zero wall traction on the same Q1 field."""
    import numpy as np
    with np.load(OUT/f"field-{diameter}-4.npz") as data:
        p, u = data["points"], data["displacement"]
    i, tangent = (p.shape[1]//2, 0) if station == "top" else (0, 1)
    values = []
    for j in ([i-1, i+1] if i else [1]):
        def edges(a):
            return np.column_stack([a[:, j, 0, 0], a[:, i, 1, 0], a[:, i, 0, 1]]) - a[:, i, 0, 0, None]
        g = edges(u) @ np.linalg.inv(edges(p))
        values.append(70000*(g[tangent, tangent]+.33*g[2, 2])/(1-.33**2))
    return float(np.mean(values))


def comparison():
    traces = {}
    with (OUT/"transfer.csv").open(encoding="utf-8-sig") as file:
        for row in csv.DictReader(file):
            key = (int(row["diameter"]), row["trace"], *(int(row[k]) for k in ("nr","nt","nz")))
            if key in traces:
                raise ValueError(f"Duplicate transfer {key}")
            traces[key] = row
    for q in v.bores():
        if q["method"] != "recovered":
            continue
        d, station = q["diameter"], q["station"]
        axis = station + "_MPa"
        prev, last = v.references("quadratic.csv","diameter",d,[2,3,4])
        ref = float(last[axis])
        old = float(traces[d,"native",12,72,4][axis])
        native = float(traces[d,"native",18,108,6][axis])
        fitted = float(traces[d,"fitted",18,108,6][axis])
        resampled = float(traces[d,"resampled",18,108,6][axis])
        projected = projected_wall(d, station)
        if not all(map(math.isfinite, (old,native,fitted,resampled,ref,projected,q["reference_MPa"]))):
            raise ValueError(f"Nonfinite result at {d} {station}")
        if not math.isclose(q["native_MPa"], native, rel_tol=1e-7):
            raise ValueError(f"Replayed ring disagrees with CLI at {d} {station}")
        change = 100*abs(float(prev[axis])/ref-1)
        error = 100*(native-ref)/abs(ref)
        if change > 1 or (q["decision"] == "converged" and max(abs(error),abs(q["error_percent"])) > 5):
            raise ValueError(f"Unstable comparator or false qualification at {d} {station}")
        yield dict(diameter=d, station=station, decision=q["decision"], previous_MPa=old,
                   current_MPa=native, resampled_MPa=resampled, independent_trace_MPa=fitted,
                   linear_MPa=q["reference_MPa"],
                   projected_linear_MPa=projected, quadratic_MPa=ref, quadratic_change_pct=change,
                   error_linear_pct=q["error_percent"], error_quadratic_pct=error,
                   trace_gap_closed_pct=100*(1-abs((fitted-ref)/(native-ref))) if native!=ref else None)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--native", type=Path, help="Release CLI DLL")
    parser.add_argument("--ccx", type=Path, help="CalculiX executable for sheets and bores")
    parser.add_argument("--fitted", action="store_true")
    parser.add_argument("--compare", action="store_true", help="Requires the standalone transfer replay")
    args = parser.parse_args()
    if not any(vars(args).values()):
        parser.error("Choose at least one study")
    v.OUT = OUT
    OUT.mkdir(parents=True, exist_ok=True)
    if args.native:
        v.native(args.native)
    if args.ccx:
        from formed_reference import series
        from bore_quadratic import run
        v.save("ccx.csv", series(str(args.ccx.resolve()), OUT))
        run(args.ccx.resolve(), OUT)
    if args.fitted:
        v.save("fitted.csv", v.fitted(OUT))
    if args.compare:
        v.save("sheet-comparison.csv", v.sheets())
        v.save("bore-comparison.csv", v.bores())
        rows = list(comparison())
        if len(rows)!=6 or sum(abs(r["current_MPa"]-r["quadratic_MPa"]) for r in rows) >= sum(
                abs(r["previous_MPa"]-r["quadratic_MPa"]) for r in rows):
            raise ValueError("Missing stations or aggregate absolute stress error did not improve")
        v.save("recovery.csv", rows)

