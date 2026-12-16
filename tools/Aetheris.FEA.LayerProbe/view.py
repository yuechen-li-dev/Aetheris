"""Render the --full benchmark capture as a standalone offline comparison."""
import csv
import json
from pathlib import Path

folder = Path(__file__).resolve().parents[2] / "artifacts/local/layer-probe"
with (folder / "full.csv").open(encoding="utf8") as stream:
    trials = list(csv.DictReader(stream))
strip = {}
for line in (folder / "full.log").read_text(encoding="utf-8-sig").splitlines():
    if line.startswith("Strip L/t="):
        ratio = line.split("=")[1].split(":")[0]
        strip[ratio] = []
    if "   errors: " in line:
        strip[ratio].append(list(map(float, line.split("   errors: ")[0].split(","))))
if len(trials) != 40 or any("FAILED" in row.values() for row in trials) or sum(map(len,strip.values())) != 8:
    raise ValueError("Expected a complete --full run in full.log and full.csv")
page = """<!doctype html><html lang="en"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1"><title>Thin walls · Aetheris</title>
<style>
body{font:16px/1.45 system-ui;background:#f8f8f4;color:#162e37;margin:4vw auto;padding:0 4vw;max-width:1040px}
header{font:600 14px monospace;letter-spacing:1px;border-bottom:2px solid;padding-bottom:14px}
h1{letter-spacing:-.04em;font-size:clamp(30px,4vw,48px);line-height:1.05;margin:24px 0 18px}
h2{font-size:23px;letter-spacing:-.03em;margin:34px 0 6px}p{max-width:78ch;margin:7px 0 16px}
table{width:100%;border-collapse:collapse;white-space:nowrap;font-variant-numeric:tabular-nums}
td,th{text-align:right;padding:8px;border-bottom:1px solid #d1d7d4}
td:first-child,th:first-child{text-align:left}th{font-size:14px;background:#e7ece9}
select{font:inherit;font-weight:600;color:inherit;background:white;padding:3px 12px;border:1px solid #9ba9a3}
figure{margin:14px 0;overflow:auto}i{display:block;height:11px;background:#b46a36} .bar{min-width:135px}
.good{color:#00695e} .good i{background:#008675}footer{font-size:14px;border-top:1px solid;padding-top:10px;margin-top:28px}
</style>
<header>AETHERIS &nbsp; / &nbsp; MECHANICS RESEARCH &nbsp; / &nbsp; 16 DEC 2026</header>
<h1>When does a wall need layers?</h1>
<p>In a uniform metal strip, extra subdivisions leave the main bending error intact. In a sandwich, the ability to change slope at a material interface makes a large difference.</p>
<h2>01 &nbsp; A steel cantilever</h2>
<label>Length / thickness <select id="aspect"><option>10</option><option>50</option><option>100</option><option selected>200</option></select></label>
<span id="beam"></span><figure id="grid"></figure>
<p>Bars show deflection as a fraction of the Euler–Bernoulli estimate. This estimate omits clamp and plate effects. Times include assembly and solve. The 3D runs also recover fields and diagnostics.</p>
<h2>02 &nbsp; Stiff skins over a soft core</h2>
<label>Half wavelength / thickness <select id="span"><option>20</option><option>4</option></select></label>
<figure id="sandwich"></figure>
<p>Top displacement error against a continuum solution for sinusoidal pressure. Negative values mean too stiff. All layers remain bonded. The last column lets the thickness change inside each layer.</p>
<footer>Linear elastic research cases only. Flat, aligned panels. These results do not qualify strength, local stress, damage or general shell geometry.</footer>
<script>
const data=DATA_HERE, strips=STRIPS_HERE;
const el=id=>document.getElementById(id);
const names={'solid12x3x1':'Solid · 1 layer','solid12x3x2':'Solid · 2 layers','solid12x3x4':'Solid · 4 layers','X1-4x1-p3':'Native 3D sheet · p3','X1-depth0':'3D sheet · depth 0','raw12x3':'Plate · unprojected','projected4x1':'Plate · 4 × 1','projected12x3':'Plate · 12 × 3','projected24x6':'Plate · 24 × 6','projected12x3-8ply':'Plate · 12 × 3, 8 equal plies'};
function table(headers,rows){return '<table><thead><tr>'+headers.map(x=>'<th>'+x+'</th>').join('')+'</tr></thead><tbody>'+rows.join('')+'</tbody></table>'}
function draw(){
 const a=el('aspect').value;
 el('beam').textContent=' · '+100/a+' mm thick · beam estimate '+5000/a+' µm';
 el('grid').innerHTML=table(['Model','DOF','PCG steps','µm','Relative to beam','ms'],data.filter(t=>t.ratio===a).map(t=>
 '<tr class="'+(t.method.startsWith('projected')?'good':'')+'"><td>'+names[t.method]+'</td><td>'+t.dof+'</td><td>'+t.iterations+'</td><td>'+Number(t.tip_um).toFixed(3)+'</td><td class="bar"><i style="width:'+(100+Number(t.error_vs_EB_pct))+'%"></i></td><td>'+Number(t.median_ms).toFixed(2)+'</td></tr>'));
 el('sandwich').innerHTML=table(['Skin / core E','One rotation','Layer slopes','Layer slopes + stretch'],strips[el('span').value].map(r=>'<tr><td>'+r[0]+' ×</td>'+r.slice(1,4).map(y=>'<td>'+((y/r[6]-1)*100).toFixed(3)+'%</td>').join('')+'</tr>'));
}
el('span').onchange=el('aspect').onchange=draw;draw();
</script></html>"""
(folder / "comparison.html").write_text(page.replace("DATA_HERE", json.dumps(trials))
    .replace("STRIPS_HERE", json.dumps(strip)),encoding="utf8")

