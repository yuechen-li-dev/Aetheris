"""Independent comparison with fitted solid sections. Run from the LayerProbe folder or repository root."""
import csv
import json
import math
from pathlib import Path
from statistics import median

from rim_metrics import peak, require
from sampling import gaps, phases, errors, load, recover
from section import check, polynomial, render

out = Path(__file__).resolve().parents[2]/'artifacts/local/enrichment'


def legendre(t):
    return [t, t*(5*t*t-3)/2, t*(63*t**4-70*t*t+15)/8,
            t*(429*t**6-693*t**4+315*t*t-35)/16]


def reference_modes(solid):
    # Project each one-sided solid polynomial separately. Five points integrate
    # P7 times a quadratic exactly. Our model is odd, so integrate [0,1].
    nz = solid['nz']
    basis = []
    for k in range(nz):
        for a, w in ((0, .568888888888889), (.538469310105683, .478628670499366),
                     (.906179845938664, .236926885056189)):
            for t in ((-a, a) if a else (0,)):
                u = (1+t)/2
                basis.append((k,u,w/(2*nz),legendre((k+u)/nz)))
    coeffs, norm = [], 0
    for i, row in enumerate(solid['Sections']):
        c = [0.0]*4
        for k,u,w,P in basis:
            sigma = polynomial(row,k,u)
            norm += w*sigma*sigma
            for j in range(4):
                c[j] += w*sigma*(4*j+3)*P[j]
        require(abs(c[0]-solid['Bending'][i]) < 1e-8, 'moment projection')
        coeffs.append(c)
    return list(zip(*coeffs)), norm


def energy(y):
    return sum(x*x for x in y)


def compare(solid, modes, norm, run):
    g = solid['gap']
    y, corrections, z = run['y'], run['Hoop'], run['surface']
    target = [row[-1] for row in solid['Sections']]
    i = min(range(720),key=lambda j: target[j])
    require(abs(abs(target[i])-peak(target)[0]) < .0001, 'hotspot convention')
    require(len(corrections)*2+1 == run['order'] and len(z)==len(y)==1440 and
            all(len(c)==1440 for c in corrections), 'mode dimensions')
    require(max(abs(v-a-sum(c[j] for c in corrections)) for j,(a,v) in enumerate(zip(y,z))) < 1e-10,
            'surface reconstruction')
    require(run['sectionError'] < 1e-10 and max(run['Residual'],run['plateResidual'])<=1e-8 and
            max(run[k] for k in ('difference','DirectError','Moment','Balance','Energy')) < 1e-5, 'solve checks')
    raw, enriched = errors(y,target,g), errors(z,target,g)
    # Squared L2 of the entire physical section, including unresolved higher
    # solid modes. Orthogonality separates plate moment and shape error.
    remainder = norm-energy(modes[0])/3
    linear = energy([v-b for v,b in zip(y,modes[0])])/3
    after = remainder
    for j,c in enumerate(corrections,1):
        after += sum(v*(v-2*r) for v,r in zip(c,modes[j]))/(4*j+3)
    require(0 < after and 0 < remainder, 'through-thickness norm')
    def relative(a):
        return 100*math.sqrt(a/norm)
    fit = recover(z,run['depth'])
    return dict(gap=g, phase=run['px'], depth=run['depth'], order=run['order'], ms=run['ms'],
                additional_ms=run['extraMs'], solid_ms=solid['ms'], ratio=solid['ms']/run['ms'],
                plate_dof=run['plateDof'], modal_dof=run['Dof'], solid_dof=solid['Count'],
                theta=(i+.5)/4, at_base=y[i], at_enriched=z[i], at_solid=target[i], at_bending=modes[0][i],
                base_peak=raw['peak'], peak=enriched['peak'], solid_peak=peak(target)[0],
                base_peak_pct=raw['peak_pct'], peak_pct=enriched['peak_pct'],
                base_profile_pct=raw['profile_pct'], profile_pct=enriched['profile_pct'],
                base_shift=raw['shift'], shift=enriched['shift'], fitted_peak_pct=errors(fit,target,g)['peak_pct'],
                section_before=relative(linear+remainder), section_after=relative(linear+after),
                shape_before=relative(remainder), shape_after=relative(after),
                moment_error=run['sectionError'], residual=run['Residual'], direct=run['DirectError'])


def main():
    rows, viewer = [], {}
    for gap in gaps:
        solid = load(f'{gap}-32x3h')
        require((solid['gap'],solid['n'],solid['nz'],solid['half'])==(gap,32,3,True),'reference')
        check(solid)
        modes, norm = reference_modes(solid)
        for phase in phases:
            for depth in (3,4):
                base = None
                for order in (3,5,7):
                    run = json.loads((out/f'{gap}-{phase}-{depth}-{order}.json').read_text())
                    require((run['gap'],run['px'],run['py'],run['depth'],run['order']) ==
                            (gap,phase,.375 if phase==.25 else phase,depth,order), 'case ID')
                    if base is None:
                        base = run['y']
                    require(base == run['y'], 'plate changed with enrichment order')
                    row = compare(solid,modes,norm,run)
                    rows.append(row)
                    if depth == 4:
                        i = round(row['theta']*4-.5)
                        viewer[f'{gap}-{phase}-{order}'] = dict(row=row,coeff=[p[i] for p in run['Hoop']],
                            trace=solid['Sections'][i], base=base, enriched=run['surface'],
                            ref=[a[-1] for a in solid['Sections']])
    require(len(rows)==108, 'incomplete sweep')
    with (out/'comparison.csv').open('w',newline='') as f:
        writer=csv.DictWriter(f,fieldnames=list(rows[0]))
        writer.writeheader()
        writer.writerows(rows)
    for depth in (3,4):
        for order in (3,5,7):
            group=[r for r in rows if r['depth']==depth and r['order']==order]
            print(depth,order,len(group),'median ms',round(median(r['ms'] for r in group)))
            for a,b in [('base_peak_pct','peak_pct'),('base_profile_pct','profile_pct'),
                        ('section_before','section_after'),('shape_before','shape_after')]:
                print(b,*(round(f(abs(r[k]) for r in group),4) for k in (a,b) for f in (median,max)),
                      'improved',sum(abs(r[b])<abs(r[a]) for r in group))
    selected=[r for r in rows if r['depth']==4 and r['order']==5]
    # Fixture regressions only. These bounds are not solver acceptance criteria.
    for r in selected:
        require(abs(r['peak_pct']) < min(1, abs(r['base_peak_pct'])) and
                r['section_after'] < min(2, r['section_before']) and r['shape_after'] < r['shape_before'] and
                r['profile_pct'] < 3, f"Enrichment regression at {r['gap']} mm, phase {r['phase']}")
    for k in ['ms','additional_ms','solid_ms','ratio','plate_dof','modal_dof','shift','moment_error','residual','direct']:
        print(k,*(f'{f(r[k] for r in selected):.5g}' for f in (min,median,max)))
    for r in selected:
        if r['phase']==0:
            print(*(round(r[k],4) for k in ['gap','base_peak','peak','solid_peak','at_base','at_enriched','at_solid']))
    render(Path(__file__),out,viewer)


if __name__ == '__main__':
    main()
