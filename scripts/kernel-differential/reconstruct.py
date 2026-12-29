"""Generate analytic cylinder skins and check their radial evidence through the real CLI."""
from pathlib import Path
import argparse
import json
import math
import subprocess


def skin(path, n, dent):
    lines = ['ply', 'format ascii 1.0', f'element vertex {2*n}', 'property double x', 'property double y',
             'property double z', f'element face {2*n}', 'property list uchar int vertex_indices', 'end_header']
    for z in (-8, 8):
        for i in range(n):
            a = math.tau*i/n
            r = 5 - (dent if i == 0 else 0)
            lines.append(f'{12+r*math.cos(a)} {-7+r*math.sin(a)} {z}')
    for i in range(n):
        j = (i+1) % n
        lines += [f'3 {i} {j} {j+n}', f'3 {i} {j+n} {i+n}']
    path.write_text('\n'.join(lines)+'\n', encoding='ascii')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--cli', type=Path, required=True)
    cli = parser.parse_args().cli.resolve()
    out = Path(__file__).resolve().parents[2]/'artifacts/local/k7'
    out.mkdir(exist_ok=True,parents=True)
    for n, dent in [(12,0), (48,0), (64,0), (128,0), (128,.1)]:
        base = out / f'tube-{n}-{int(dent*1000)}'
        skin(base.with_suffix('.ply'),n,dent)
        cmd = [cli, 'reconstruct','mesh',base.with_suffix('.ply'),'--out',base.with_suffix('.obj'),
               '--report',base.with_suffix('.json'),'--probe-cylinder','Z','--fit-tolerance','0.01']
        rc = subprocess.run(cmd,capture_output=True,text=True,timeout=60)
        if rc.returncode not in (0,2):
            raise RuntimeError(rc.stderr or rc.stdout)
        report = json.loads(base.with_suffix('.json').read_text(encoding='utf-8-sig'))
        fit = report['cylinderFit']
        bad = fit['unresolvedTriangles']
        print(base.name, report['status'], fit['status'], fit['radius'], fit['vertexRms'],fit['maximumFacetResidual'],len(bad))
        assert report['status'] == 'Success' and base.with_suffix('.obj').stat().st_size > 0
        assert fit['status'] == ('Unresolved' if bad else 'WithinRadialTolerance')
        assert not fit['promoted'] and rc.returncode == (2 if bad else 0)
        if not dent:
            expected = 5*(1-math.cos(math.pi/n))
            assert abs(fit['radius']-5) < 1e-10 and abs(fit['maximumFacetResidual']-expected) < 1e-10
            assert len(bad) == (2*n if expected > .01 else 0)
        else:
            assert fit['vertexRms'] < .01 < fit['maximumFacetResidual']
            assert set(bad) == {0,1,2*n-2,2*n-1}


if __name__ == '__main__':
    main()
