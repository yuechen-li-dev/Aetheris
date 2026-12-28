#!/usr/bin/env python3
"""Random regions against an estimate that shares nothing with the kernel.

Writes Firmament sources that nest AnyOf, AllOf and Except over boxes, cylinders, cones, balls and rings, in whole
millimetres so that faces often lie flush, touch or coincide. Each is built, and checked for
  - its exact volume, against counting random points with the shapes' own inequalities,
  - an STL that is closed and holds the same volume,
  - a refusal that is true: "nothing is left" and "separate solids" are looked up in the same points.

  scripts/region-fuzz.py --cli <aetheris> --seeds 0 200 [--coaxial] [--out DIR] [--jobs 2]

A seed always gives the same source. Exit code 1 when a result is wrong; refusals are listed, and are for reading.
Dimension sweeps through a fixed shape are Templates, not this: see fixtures/Regression/Regions.
"""
import argparse, collections, concurrent.futures, os, random, re, subprocess, sys
import numpy as np

AXES = {'X': (1, 0, 0), 'Y': (0, 1, 0), 'Z': (0, 0, 1)}


def revolved(origin, direction, low, high, r0, r1):
    def inside(p):
        v = p - origin; h = v @ direction; rho = np.sqrt(np.maximum(0, (v * v).sum(1) - h * h))
        return (h > low) & (h < high) & (rho < r0 + (r1 - r0) * (h - low) / (high - low))
    return inside


def ring(origin, direction, major, minor):
    def inside(p):
        v = p - origin; h = v @ direction; rho = np.sqrt(np.maximum(0, (v * v).sum(1) - h * h))
        return (rho - major) ** 2 + h * h < minor * minor
    return inside


def region(seed, coaxial):
    """The source, and a function that tells which points are inside."""
    r = random.Random(seed); lines, axes, shapes = [], {}, []
    pick = lambda *c: r.choice(c)
    for letter, d in AXES.items():
        for k in range(1 if coaxial else 2):
            o = [0, 0, 0] if k == 0 else [pick(-4, -2, 0, 3, 5) for _ in range(3)]
            axes[f'{letter}{k}'] = (np.array(o, float), np.array(d, float))
            lines.append(f'Axis {letter}{k} {{ origin: [{o[0]}mm, {o[1]}mm, {o[2]}mm]; direction: [{d[0]}, {d[1]}, {d[2]}] }}')
    for i in range(r.randint(2, 5)):
        kind = pick('Box', 'Cylinder', 'Cylinder', 'Sphere', 'Frustum', 'Cone', 'Torus', 'Cylinder'); name = f'G{i}'
        if coaxial and kind == 'Box': kind = 'Sphere'
        axis = 'Z0' if coaxial else pick(*axes); o, d = axes[axis]
        if kind == 'Box':
            low = np.array([pick(-8, -6, -5, -3, 0) for _ in range(3)], float); high = low + np.array([pick(4, 6, 8, 10, 12) for _ in range(3)])
            body = f'min: [{low[0]}mm, {low[1]}mm, {low[2]}mm]; max: [{high[0]}mm, {high[1]}mm, {high[2]}mm]'
            inside = lambda p, low=low, high=high: ((p > low) & (p < high)).all(1)
        elif kind == 'Sphere':
            c = np.array([0, 0, pick(-5, 0, 2, 4)] if coaxial else [pick(-4, -2, 0, 3, 5) for _ in range(3)], float); radius = pick(3, 4, 5, 6)
            body = f'center: [{c[0]}mm, {c[1]}mm, {c[2]}mm]; radius: {radius}mm'
            inside = lambda p, c=c, radius=radius: ((p - c) ** 2).sum(1) < radius * radius
        elif kind == 'Torus':
            major, minor = pick(5, 6), pick(1, 2, 3); body = f'axis: {axis}; majorRadius: {major}mm; minorRadius: {minor}mm'; inside = ring(o, d, major, minor)
        else:
            low = pick(-8, -6, -4, 0); high = low + pick(4, 6, 8, 12); radius = pick(1, 2, 3, 4, 5); span = f'axis: {axis}; from: {low}mm; to: {high}mm'
            if kind == 'Frustum':
                top = pick(1, 2, 3, 6); top = top if top != radius else radius + 1
                body = f'{span}; bottomRadius: {radius}mm; topRadius: {top}mm'; inside = revolved(o, d, low, high, radius, top)
            else: body = f'{span}; radius: {radius}mm'; inside = revolved(o, d, low, high, 0 if kind == 'Cone' else radius, radius)
        lines.append(f'{kind} {name} {{ {body} }}'); shapes.append((f'Layout.{name}', inside))
    r.shuffle(shapes); text, inside = shapes[0]
    for name, other in shapes[1:]:
        op = pick('AnyOf', 'AnyOf', 'AnyOf', 'Except', 'Except', 'AllOf'); text = f'{op}({text}, {name})'
        inside = {'AnyOf': lambda p, a=inside, b=other: a(p) | b(p), 'AllOf': lambda p, a=inside, b=other: a(p) & b(p), 'Except': lambda p, a=inside, b=other: a(p) & ~b(p)}[op]
    return 'Model Fuzz {\n    units: mm\n    Concept Struct Layout {\n        ' + '\n        '.join(lines) + '\n    }\n    Compose Body { region: ' + text + ' }\n}\n', inside


def estimate(inside, points=6_000_000, half=23.0):
    rng = np.random.default_rng(1); hits = sum(int(inside(rng.random((points // 6, 3)) * 2 * half - half).sum()) for _ in range(6))
    share = hits / points; cube = (2 * half) ** 3; return share * cube, cube * np.sqrt(share * (1 - share) / points)


def lumps(inside):
    from scipy import ndimage
    g = np.arange(-20, 20, 0.21) + 0.0137; n = len(g); p = np.stack(np.meshgrid(g, g, g, indexing='ij'), -1).reshape(-1, 3)
    labels, _ = ndimage.label(inside(p).reshape(n, n, n), np.ones((3, 3, 3))); return int((np.bincount(labels.ravel())[1:] > 3).sum())


def stl(path):
    data = open(path, 'rb').read(); n = int.from_bytes(data[80:84], 'little')
    v = np.frombuffer(data[84:], dtype=np.dtype([('n', '<f4', 3), ('v', '<f4', (3, 3)), ('a', '<u2')]), count=n)['v'].astype(float)
    volume = np.einsum('ij,ij->i', v[:, 0], np.cross(v[:, 1], v[:, 2])).sum() / 6; edges = collections.Counter()
    for t in np.round(v, 4):
        c = [tuple(x) for x in t]
        for i in range(3): edges[c[i], c[(i + 1) % 3]] += 1
    return volume, sum(edges.get((b, a), 0) != k for (a, b), k in edges.items())


def check(args, seed):
    source, inside = region(seed, args.coaxial); base = os.path.join(args.out, f'{"coaxial" if args.coaxial else "free"}-{seed}')
    with open(base + '.firmament', 'w') as f: f.write(source)
    def cli(*a):
        try: r = subprocess.run([args.cli, *a], capture_output=True, text=True, timeout=args.timeout)
        except subprocess.TimeoutExpired: return 1, f'fatal took longer than {args.timeout} s'
        return r.returncode, r.stdout + r.stderr
    def why(text): return re.sub(r'^.*?fatal ', '', next((l for l in text.split('\n') if 'fatal' in l or 'rror' in l or 'ailed:' in l and len(l) > 14), text.strip()[-200:]))[:300]
    volume, spread = estimate(inside); code, text = cli('build', base + '.firmament', '--out', base + '.step')
    if code:
        reason = why(text)
        if 'region-empty' in reason: return ('empty', '') if volume < 1 else ('WRONG', f'said to be empty, but holds {volume:.1f} mm3')
        if 'separate solids' in reason and lumps(inside) > 1: return 'apart', ''
        return 'refused', reason
    bad = []; _, text = cli('analyze', 'volume', base + '.step'); found = re.search(r'Volume: ([0-9.eE+-]+)', text)
    if not found: bad.append('no volume: ' + why(text))
    elif abs(float(found[1]) - volume) > 5 * spread + 1e-3 * volume + 0.05: bad.append(f'volume {found[1]} against {volume:.2f} +- {spread:.2f}')
    code, text = cli('mesh', base + '.firmament', '--format', 'stl', '--output', base + '.stl')
    if code: bad.append('mesh: ' + why(text))
    else:
        solid, open_edges = stl(base + '.stl')
        if open_edges: bad.append(f'STL has {open_edges} open edges')
        if found and abs(solid - float(found[1])) > 0.07 * float(found[1]) + 0.5: bad.append(f'STL holds {solid:.2f}, the solid {found[1]}')
    return ('WRONG', '; '.join(bad)) if bad else ('ok', '')


def main():
    a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    a.add_argument('--cli', required=True); a.add_argument('--seeds', nargs=2, type=int, default=[0, 100]); a.add_argument('--coaxial', action='store_true')
    a.add_argument('--out', default='/tmp/region-fuzz'); a.add_argument('--jobs', type=int, default=2); a.add_argument('--timeout', type=int, default=60)
    args = a.parse_args(); os.makedirs(args.out, exist_ok=True); tally = collections.Counter()
    with concurrent.futures.ThreadPoolExecutor(args.jobs) as pool:
        for seed, (kind, note) in zip(range(*args.seeds), pool.map(lambda s: check(args, s), range(*args.seeds))):
            tally[kind] += 1
            if note: print(seed, kind, note, flush=True)
    print(dict(tally)); return 1 if tally['WRONG'] else 0


if __name__ == '__main__': sys.exit(main())
