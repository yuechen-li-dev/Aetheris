"""Validate --rim captures and build a self-contained comparison. Python 3, no packages."""
import csv
import json
import math
from pathlib import Path

from rim_metrics import angle_distance, delta, peak, require, smooth

out = Path(__file__).resolve().parents[2] / 'artifacts/local/rim'
fields = ('gap_mm model dof ms tip_um peak_MPa K_gross angle_deg bending_MPa '
          'residual force_error moment_error energy_error area_error steps direct_work_difference direct_stress_difference').split()
gaps = (10, 6, 4, 2, 1, 0.5)
phases = ('0', '0.5', '0.25')
solids = ('hex12x1h', 'hex16x1h', 'hex24x1h', 'hex16x2h', 'hex24x2h')
plates = [f'plate{n}-{p}' for n in (40, 80, 160) for p in phases]
records = []
profiles = {}
ref = 'hex24x2h'


def read(g, label):
    stem = f'{g}-{label}'
    row = (out / (stem+'.summary')).read_text().strip().split(',')
    require(len(row) == len(fields) and float(row[0]) == g and row[1] == label, stem)
    rec = {k: (v if k == 'model' else float(v)) for k, v in zip(fields, row)}
    require(all(math.isfinite(v) for k, v in rec.items() if k != 'model'), stem)
    require(all(0 <= rec[k] < 1e-5 for k in fields[9:14]+fields[15:]), stem+' balance')
    if label.startswith('plate'):
        require(rec['residual'] <= 1e-8 and rec['area_error'] < 1e-9, stem+' PCG or area')
    with (out / (stem+'.csv')).open() as f:
        series = list(csv.DictReader(f))
    require(len(series) == 1440 and all(float(r['degrees']) == (i+.5)/4 for i, r in enumerate(series)), stem)
    y, b, radial, et = [[float(r[key]) for r in series]
                        for key in ('hoop_MPa', 'bending_MPa', 'radial_MPa', 'Eet_MPa')]
    require(all(map(math.isfinite, y+b+radial+et)), stem)
    require(abs(peak(y)[0]-rec['peak_MPa']) < 1e-6 and abs(peak(b)[0]-rec['bending_MPa']) < 1e-6, stem)
    rec['arc_MPa'], angle = peak(smooth(y))
    rec['arc_deg'] = angle-.125
    rec['one_degree_change_pct'] = max(abs(delta(peak(y[k::4])[0], peak(y)[0])) for k in range(4))
    rec['radial_peak_MPa'] = peak(radial)[0]
    rec['Eet_peak_MPa'] = peak(et)[0]
    profiles[g,label] = (y,b)
    return rec


cases = {}
for gap in gaps:
    labels = list(solids) + plates
    if gap == 10:
        labels.append('hex12x2f')
    if gap in (10, 1, .5):
        labels.append('hex24x2h-focus')
    if gap in (10, .5):
        labels.extend(['plate320-0','hex32x2h-focus'])
    runs = {name: read(gap, name) for name in labels}
    cases[gap] = runs
    h = runs[ref]
    if gap == 10:
        half, full = profiles[gap,'hex12x1h'][0], profiles[gap,'hex12x2f'][0]
        require(max(abs(x-y) for x,y in zip(half,full)) < 1e-4, 'through-thickness symmetry')
        y = profiles[gap,ref][0]
        require(max(abs(a-b) for a,b in zip(y,reversed(y))) < 1e-4, 'centerline symmetry')
    for name,row in runs.items():
        for k in ('tip_um','peak_MPa','bending_MPa','arc_MPa'):
            row[k+'_diff_pct'] = delta(row[k], h[k])
        for k in ('angle_deg','arc_deg'):
            row[k+'_error'] = angle_distance(row[k], h[k], gap)
        a, b = profiles[gap,name][0], profiles[gap,ref][0]
        row['profile_L2_pct'] = 100*math.sqrt(sum((v-w)**2 for v,w in zip(a,b))/sum(v*v for v in b))
        records.append(row)
    print(gap, 'tip/peak/K/angle', *(round(h[k],3) for k in ('tip_um','peak_MPa','K_gross','angle_deg')),
          'plate peak differences', *(round(runs[f'plate{n}-0']['peak_MPa_diff_pct'],2) for n in (40,80,160)))

require(len(records) == 92, 'Expected all ligament and refinement cases')
require(all(cases[g][ref]['peak_MPa'] < cases[h][ref]['peak_MPa'] for g,h in zip(gaps,gaps[1:])),
        'Check eccentric geometry and stress recovery')
for gap in (10, 0.5):
    refined = cases[gap]['hex32x2h-focus']
    baseline = cases[gap][ref]
    print(gap, 'refined solid peak', refined['peak_MPa'], 'change from common reference %',
          round(delta(refined['peak_MPa'], baseline['peak_MPa']), 3))
print('Worst normalized direct rim difference', max(r['direct_stress_difference'] for r in records))
with (out/'comparison.csv').open('w', newline='') as f:
    writer = csv.DictWriter(f, fieldnames=records[0].keys())
    writer.writeheader()
    writer.writerows(records)
print(len(records),'solves;', max(r['direct_work_difference'] for r in records),'max PCG/CSparse compliance difference')
print('Fine plate ranges over all phases')
fine = [r for r in records if r['model'].startswith('plate160')]
for k in ('tip_um_diff_pct','peak_MPa_diff_pct','bending_MPa_diff_pct','arc_MPa_diff_pct',
          'angle_deg_error','arc_deg_error','profile_L2_pct','one_degree_change_pct'):
    print(k, round(min(r[k] for r in fine),4), round(max(r[k] for r in fine),4))

# Embed only the curves shown in the viewer. Full precision remains in the CSV files.
visible = {}
for g in gaps:
    visible[str(g)] = {}
    for name, r in cases[g].items():
        if name == ref or name in plates:
            visible[str(g)][name] = dict(r, traces=[[round(v,5) for v in curve] for curve in profiles[g,name]])
template = Path(__file__).with_name('rim.html').read_text(encoding='utf8')
(out/'comparison.html').write_text(template.replace('/*DATA*/',json.dumps(visible,separators=(',',':'))),encoding='utf8')

