"""Recover signed through-thickness hoop stress and compare at matched angles."""
import json
import math
from pathlib import Path

from sampling import accepted, errors, load, out, phases, recover, reference, write
from rim_metrics import peak, require


def check(run):
    n, nz = run['n'], run['nz']
    require(len(run['Sections']) == len(run['Bending']) == 1440 and
            all(len(row) == 3*nz and all(map(math.isfinite, row)) for row in run['Sections']), 'section size')
    require(0 < run['Tip'] and run['error'] < 1e-9 and
            max(run[x] for x in ('Residual','Balance','Moment','Area','Energy')) < 1e-5, 'section equilibrium')
    if nz == 2 and n >= 24:
        original = reference(run['gap'], f'hex{n}x2h-focus')
        require(max(abs(a[-1]-b) for a,b in zip(run['Sections'],original)) < .0001, 'ordering control')


def polynomial(row, k, u):
    # Lagrange interpolation in one brick with u in [0,1].
    a, b, c = row[3*k:3*k+3]
    return a*(1-u)*(1-2*u)+4*b*u*(1-u)+c*u*(2*u-1)


def shape(row, bend):
    # Split the solid into its linear bending component and the orthogonal
    # remainder. This diagnostic has no role in the plate's stress estimate.
    nz = len(row)//3
    norm = err = moment = 0
    g = math.sqrt(.6)
    for k in range(nz):
        for t, w in ((-g, 5/18), (0, 4/9), (g, 5/18)):
            u = (1+t)/2
            z = (k+u)/nz
            sigma = polynomial(row,k,u)
            norm += w*sigma**2/nz
            err += w*(sigma-bend*z)**2/nz
            moment += w*z*sigma/nz
    require(abs(3*moment-bend) < 1e-8, 'first moment')
    return norm, err


def main():
    half, full = load('0.5-12x2h'), load('0.5-12x4f')
    check(half)
    check(full)
    diff = max(abs(a-b) for row, other in zip(half['Sections'], full['Sections'])
               for a,b in zip(row,other[6:]))
    odd = max(abs(a+b) for row in full['Sections'] for a,b in zip(row,reversed(row)))
    require(max(diff,odd) < .0001, 'half/full stress mismatch')
    print('Symmetry control MPa',diff,odd)
    summary, traces, curves, comparison = [], [], {}, []
    for gap in (.5,10):
        runs = [load(f'{gap}-{n}x{nz}h') for n,nz in ((24,1),(24,2),(24,3),(24,4),(32,2),(32,3))]
        for r in runs:
            check(r)
            require(r['half'] and r['gap'] == gap, 'setup')
        top = [row[-1] for row in runs[-1]['Sections']]
        bend = runs[-1]['Bending']
        index = max(range(720),key=lambda i: abs(top[i]))
        theta = (index+.5)/4
        require(abs(abs(top[index])-peak(top)[0]) < .0001, 'upper hotspot')
        print('Ligament',gap,'at',theta,'deg')
        frames = []
        for run in runs:
            n,nz = run['n'],run['nz']
            sigma = [row[-1] for row in run['Sections']]
            moment = run['Bending']
            integrals = [shape(row,b) for row,b in zip(run['Sections'],moment)]
            total, remainder = map(sum,zip(*integrals))
            row = run['Sections'][index]
            label = f'{n}x{nz}'
            summary.append(dict(gap=gap, mesh=label, dof=run['Count'], ms=run['ms'], peak=peak(sigma)[0],
                                equiv_peak=peak(moment)[0], theta=theta, surface=sigma[index], equivalent=moment[index],
                                moment_N=moment[index]*2**2/6, departure=sigma[index]-moment[index],
                                non_linear_pct=100*math.sqrt(remainder/total),
                                surface_L2_pct=errors(sigma,top,gap)['profile_pct'],
                                bending_L2_pct=errors(moment,bend,gap)['profile_pct'],
                                max_interface_jump=max((abs(a[k]-a[k-1]) for a in run['Sections']
                                                        for k in range(3,len(a),3)),default=0)))
            frames.append(dict(label=label,nz=nz,row=row,surface=sigma[index],equivalent=moment[index]))
            print(label,*(round(summary[-1][k],5) for k in ('peak','equiv_peak','surface','equivalent',
                                                          'non_linear_pct','surface_L2_pct','bending_L2_pct')))
            for k in range(nz):
                for j in range(17):
                    u=j/16
                    z=(k+u)/nz
                    traces.append(dict(gap=gap,mesh=label,theta=theta,layer=k,z_mm=z,hoop_MPa=polynomial(row,k,u),
                                       equivalent_MPa=z*moment[index]))
        for phase in phases:
            plate=accepted(gap,phase)['signal']['Hoop']
            samples=load(f'samples-{gap}-{phase}')['runs']
            raw=next(r['Hoop'] for r in samples if r['depth']==2 and r['mode']=='Exact')
            fit=recover(raw,2)
            for name,y in [('adaptive',plate),('two levels',raw),('quadratic',fit)]:
                e = errors(y,top,gap)
                b = errors(y,bend,gap)
                comparison.append(dict(gap=gap,phase=phase,method=name,theta=theta,plate=y[index],
                                       solid=top[index],equivalent=bend[index],**e,
                                       bending_peak_pct=b['peak_pct'],bending_profile_pct=b['profile_pct']))
                if phase==0:
                    print(name,*(round(v,4) for v in [y[index],e['peak_pct'],e['profile_pct'],b['peak_pct'],b['profile_pct']]))
            if phase==0:
                curves[str(gap)] = dict(theta=theta,frames=frames,plate=plate[index],raw=raw,fit=fit,
                                        adaptive=plate,solid=top,moment=bend)
    write('through',summary)
    write('traces',traces)
    write('matched',comparison)
    render(Path(__file__),out,curves)


def render(script, folder, data):
    text = script.with_suffix('.html').read_text(encoding='utf8')
    for key, name in [('__STYLES__','section.css'),('__CHART__','section-chart.js')]:
        text = text.replace(key,script.with_name(name).read_text(encoding='utf8'))
    (folder/'comparison.html').write_text(text.replace('__DATA__',json.dumps(data)),encoding='utf8')


if __name__ == '__main__':
    main()
