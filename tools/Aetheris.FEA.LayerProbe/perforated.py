"""Audit a complete --perforated replay and render an offline comparison. Standard library only."""
import csv
from html import escape
import math
from pathlib import Path

out = Path(__file__).resolve().parents[2] / "artifacts/local/perforated"
rows = []
for family, count in (("cut", 18), ("plate", 20), ("solid", 11)):
    with (out / (family + ".csv")).open(encoding="utf-8-sig") as f:
        data = list(csv.DictReader(f))
    if len(data) != count or any(r["status"] not in ("ok", "residual-drift") for r in data):
        raise ValueError(f"Incomplete {family} run ({len(data)}/{count})")
    rows += data


def value(row, name):
    v = float(row[name])
    if not math.isfinite(v):
        raise ValueError((row, name))
    return v


def find(method, grid, hole="True"):
    row, = [r for r in rows if (r["method"], r["grid"], r["hole"]) == (method, grid, hole)]
    return value(row, "tip_um")


def require(condition, description):
    if not condition:
        raise ValueError(description)


ref = find("hex27", "24x2")
prev = find("hex27", "16x2")
through = find("hex27", "16x3")
require(abs(prev/ref-1) < .005 and abs(prev/through-1) < .005, "Refine solid reference")
for r in rows:
    require(value(r,"total_ms")>0 and value(r,"tip_um")>0, "Empty measurement")
    require(abs(value(r,"tip_um") / value(r,"cs_um")-1) < 1e-5, "Independent solve mismatch")
    for k in ("cs_residual", "residual", "force_error", "moment_error", "energy_error"):
        if r[k]:
            require(0 <= value(r,k) < 1e-5, (r["grid"], k))
    if r["method"].startswith("plate"):
        require(value(r, "area_error") < 1e-9, "Mask area")
for grid in ("20x8", "40x16"):
    tips = [find("plate1", grid+"@"+phase) for phase in ("0+0","0.5+0.5","0.25+0.375")]
    require((max(tips)-min(tips))/ref < .002, "Grid phase sensitivity")
    require(max(abs(x/ref-1) for x in tips) < .01, "Plate compliance")
require(abs(find("plate1","20x8@0+0")/find("plate8","20x8@0+0")-1)<1e-6,"Split invariance")
require(find("plate1","40x16@0+0") > find("plate1","40x16@0+0","False"), "Hole response")
require(abs(find("plate1","40x16@0+0")/ref-1)<abs(find("raw","20x8@0+0")/ref-1),"Shear projection")
print("reference", ref, "in-plane change %", 100*(ref/prev-1), "through change %", 100*(through/prev-1))
print("PCG vs direct max fractional difference", max(abs(value(r,"tip_um")/value(r,"cs_um")-1) for r in rows))
print("Drift",sum(r["status"]=="residual-drift" for r in rows),
      "worst residual",max(value(r,"residual") for r in rows if r["residual"]))
colors = {"plate1":"#006a67","plate8":"#006a67","hex27":"#3443a3","raw":"#96631c",
          "lattice":"#b33d24","shell":"#944990"}
names = {"plate1":"Projected plate","plate8":"Eight plies","hex27":"Fitted Hex27",
         "raw":"Raw shear","lattice":"Cut lattice","shell":"High-order cut"}
parts = ["""<!doctype html><html lang=en><meta charset=utf-8>
<meta name=viewport content="width=device-width,initial-scale=1">
<title>Perforated cantilever · Aetheris</title><style>
body{background:#fafaf7;color:#172e36;max-width:1080px;margin:auto;padding:4vw;font:16px/1.5 system-ui}
h1,h2{letter-spacing:-.04em;line-height:1.06}h1{font-size:clamp(32px,4vw,54px);margin:30px 0 20px}
p{max-width:84ch}header{font:600 14px monospace;border-bottom:2px solid;padding-bottom:14px}
svg{display:block;width:100%}svg text{font:14px system-ui;fill:#40565e}
table{font-size:14px;width:100%;font-variant-numeric:tabular-nums;white-space:nowrap;border-collapse:collapse}
th,td{padding:7px;text-align:right;border-bottom:1px solid #dbe3e1}
td:first-child,th:first-child{text-align:left}tr:hover{background:#ebf1ed}
div{overflow:auto}b{margin-right:16px}small{color:#4d646b}circle:hover{stroke:#142c39;stroke-width:3}
</style><header>AETHERIS &nbsp; / &nbsp; LINEAR ELASTICITY &nbsp; / &nbsp; PLATE STUDY</header>
<h1>How much does the opening soften the sheet?</h1>
<p>100 × 40 × 2 mm steel cantilever with a centered Ø20 mm hole. The left end is fixed.
A uniform upward load of 1.6 N acts on the right end. Compare the mean deflection of that end.</p>"""]
gain = 100 * (find("plate1","40x16@0+0") / find("plate1","40x16@0+0","False") - 1)
solid_gain = 100 * (find("hex27","12x2") / find("hex27","12x2","False") - 1)
parts.append(f"""<p><strong>The hole increases deflection by {gain:.1f}%</strong> on the 40 × 16 plate.
The fitted 12 × 2 solid gives {solid_gain:.1f}% on its matching pair.</p>
<h2>Accuracy versus elapsed time</h2><p>The finest fitted solid gives {ref:.3f} µm.
The previous refinement gave {prev:.3f} µm. Differences below that spacing need more evidence.
Lower and further left is better. Hover over points for grid details.</p>""")
for k in ("plate1","hex27","lattice","shell","raw"):
    parts.append(f'<b style="color:{colors[k]}">● {names[k]}</b>')
parts.append('<svg viewBox="0 0 980 375" role="img" aria-label="Time versus absolute deviation from fitted solid">')
for j, label in enumerate(("100%", "10%", "1%", "0.1%", "0.01%")):
    y = 32+j*68
    parts.append(f'<path d="M80 {y}H950" stroke="#ccd6d4"/><text x="65" y="{y+5}" text-anchor="end">{label}</text>')
for j in range(5):
    x=80+175*j
    parts.append(f'<text x="{x}" y="338" text-anchor="middle">{10**j:,}</text>')
parts.append('<text x="500" y="369" text-anchor="middle">Median time in ms · log scale on both axes</text>')
for r in rows:
    k=r["method"]
    if r["hole"]=="False" or r["grid"]=="24x2" or k=="plate8":
        continue
    x=80+175*math.log10(value(r,"total_ms"))
    err=abs(value(r,"tip_um")/ref-1)
    y=32-68*math.log10(max(err,.0001))
    title=f'{names[k]} {r["grid"]} · {value(r,"total_ms"):.1f} ms · {100*err:.3f}%'
    parts.append(f'<circle cx="{x}" cy="{y}" r="6.5" fill="{colors[k]}" opacity=".88"><title>{escape(title)}</title></circle>')
parts.append("""</svg><small>Finest reference and eight-ply repeat omitted from the plot. Products and solves
run on the CPU. Timings include recovery in the existing solvers and a smaller set of checks in the probes.
CSparse verification is timed separately except for Hex27, where it is the primary solver.</small>""")
for hole in ("True","False"):
    parts.append("<h2>"+("With opening" if hole=="True" else "Unperforated control")+"</h2>")
    parts.append("""<div><table><tr><th>Model</th><th>Grid</th><th>System size</th><th>µm</th>
    <th>Δ ref</th><th>ms</th><th>CSparse µm</th><th>Residual</th><th>σx MPa</th></tr>""")
    for r in sorted((r for r in rows if r["hole"]==hole),key=lambda r:value(r,"total_ms")):
        k=r["method"]
        tip=value(r,"tip_um")
        pct=f"{100*(tip/ref-1):+.3f}%" if hole=="True" else "—"
        note="*" if r["status"]=="residual-drift" else ""
        residual=float(r["residual"] or r["cs_residual"])
        parts.append(f"""<tr><td style="color:{colors[k]}">{names[k]}</td><td>{escape(r["grid"])}</td>
        <td>{int(r["dof"]):,}</td><td>{tip:.4f}</td><td>{pct}</td><td>{value(r,"total_ms"):,.2f}</td>
        <td>{value(r,"cs_um"):.4f}</td><td>{residual:.1e}{note}</td><td>{r["stress_MPa"] or "—"}</td></tr>""")
    parts.append("</table></div>")
parts.append("""<p>* The PCG estimate met 10⁻⁸, while the recomputed residual exceeded it.
Stress is sampled at the upper surface 20 mm from the clamp on the centerline, well away from the rim.
Plate grid suffixes show interior shifts in cell units. Hex27 grids count subdivisions across the width
and through thickness. The plate eliminates clamp and unsupported DOFs before solving.</p></html>""")
(out/"comparison.html").write_text("\n".join(parts),encoding="utf8")

