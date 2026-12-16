"""Compare sampled plate quadrature and bounded angular recovery. Python 3."""
import csv
import json
import math
from pathlib import Path
from statistics import median

from rim_metrics import angle_distance, delta, peak, require

root = Path(__file__).resolve().parents[2] / 'artifacts/local'
out = root/'section'
gaps = (10, 6, 4, 2, 1, .5)
phases = (0, .5, .25)


def load(name):
    return json.loads((out/f'{name}.json').read_text())


def reference(g, model='hex24x2h'):
    with (root/'rim'/f'{g}-{model}.csv').open() as f:
        return [float(row['hoop_MPa']) for row in csv.DictReader(f)]


def accepted(g, phase=0):
    records = json.loads((root/'adaptive'/f'{g}-{phase}.json').read_text())['records']
    require(records[-2]['decision'] == 'Accept' and records[-1]['decision'] == 'Audit', 'adaptive capture')
    return records[-2]


def errors(y, ref, g):
    require(len(y) == len(ref) == 1440 and all(map(math.isfinite, y)), 'rim profile')
    p, a = peak(y)
    q, b = peak(ref)
    return dict(peak=p, peak_pct=delta(p, q), shift=angle_distance(a, b, g),
                profile_pct=100*math.sqrt(sum((x-v)**2 for x, v in zip(y, ref))/sum(v*v for v in ref)))


def recover(y, depth):
    # A diagnostic on already sampled signed stresses. Fixed two nominal cell
    # widths on either side. Fit a quadratic along arc length and use its
    # intercept. The symmetric odd term cancels. No solid data enters the fit.
    k = round(2*(2.5/2**depth)/(10*math.tau/len(y)))
    offsets = range(-k, k+1)
    s2 = sum(j*j for j in offsets)
    s4 = sum(j**4 for j in offsets)
    weights = [(s4-s2*j*j)/(len(offsets)*s4-s2*s2) for j in offsets]
    require(abs(sum(weights)-1) < 1e-12 and abs(sum(w*j*j for w, j in zip(weights, offsets))) < 1e-9,
            'constant or curvature regression')
    z = y[-k:] + y + y[:k]
    return [sum(w*x for w, x in zip(weights, z[i:i+len(weights)])) for i in range(len(y))]


def write(name, rows):
    with (out/f'{name}.csv').open('w', newline='') as f:
        writer = csv.DictWriter(f, fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)


def study():
    quadrature, recovery, withheld = [], [], []
    for g in gaps:
        ref = reference(g)
        for phase in phases:
            sample = load(f'samples-{g}-{phase}')
            require((sample['gap'], sample['px'], sample['py']) == (g, phase, .375 if phase == .25 else phase), 'phase')
            runs = sample['runs']
            require(len(runs) == 14, 'missing sampling passes')
            cumulative = 0
            estimates = []
            for r in runs:
                level = r['depth']
                control = next(x for x in runs if x['mode'] == 'Exact' and x['depth'] == level)
                require(r['dof'] == control['dof'] and r['Residual'] <= 1e-8 and r['discrepancy'] < 1e-5, 'support or solve')
                if r['mode'] == 'Packed':
                    require(r['Points'] == 4*r['Cuts'] and r['drift'] < 1e-4, 'moment packing')
                y = r['Hoop']
                meta = {k: v for k, v in r.items() if k != 'Hoop'}
                quadrature.append(dict(gap=g, phase=phase, **meta, **errors(y, ref, g)))
                if r['mode'] == 'Exact':
                    cumulative += r['ms']
                    fit = recover(y, level)
                    estimates.append(fit)
                    for kind, values in [('raw', y), ('quadratic', fit)]:
                        recovery.append(dict(gap=g, phase=phase, depth=level, method=kind, dof=r['dof'],
                                             solve_ms=cumulative, **errors(values, ref, g)))
            change = errors(estimates[2], estimates[3], g)
            withheld.append(dict(gap=g, phase=phase, **change))
            a = accepted(g, phase)
            recovery.append(dict(gap=g, phase=phase, depth=-1, method='adaptive', dof=a['dof'],
                                 solve_ms=a['ms'], **errors(a['signal']['Hoop'], ref, g)))
    write('withheld', withheld)
    print('Two vs three splits, max fit changes', *(max(abs(a[k]) for a in withheld)
          for k in ('peak_pct', 'profile_pct', 'shift')))
    write('quadrature', quadrature)
    write('recovery', recovery)
    print('level rule | missed, full, fallback, cuts, points | max area ppm | median/max L2 drift vs exact (%)')
    for level in (0, 2):
        for mode in ('Exact', 'Packed', 'Coverage', 'Sub4', 'Sub16'):
            rs = [r for r in quadrature if r['mode'] == mode and r['depth'] == level]
            require(len(rs) == 18, 'sampling sweep')
            print(level, mode, *(sum(r[k] for r in rs) for k in ('Missed','Overfilled','Fallbacks','Cuts','Points')),
                  round(max(r['Area'] for r in rs)*1e6, 3), *(round(f(r['drift'] for r in rs), 7) for f in (median,max)))
    print('level method | median DOF | abs peak %, profile %, shift degrees (median, max)')
    for level, method in dict.fromkeys((r['depth'], r['method']) for r in recovery):
        rs = [r for r in recovery if r['method'] == method and r['depth'] == level]
        print(level, method, median(r['dof'] for r in rs),
              *(round(f(abs(r[k]) for r in rs), 3) for k in ('peak_pct','profile_pct','shift') for f in (median,max)))


if __name__ == '__main__':
    study()

