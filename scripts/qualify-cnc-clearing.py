"""Check first-level island engagement against analytic prior line and arc sweeps.
Usage: python scripts/qualify-cnc-clearing.py [--fine] [--max-peak 69] <package> ...    (requires NumPy)
"""
import argparse
import json
import math
from pathlib import Path

import numpy as np


def xy(p):
    return complex(p['x'], p['y'])


def verify(folder, *, fine=False):
    job = json.loads((folder / 'job.json').read_bytes())
    setup, = job['setups']
    blank = job['removal']['blank']
    origin = complex(*setup['origin'][:2])
    if not job['canPost'] or not job['controller']['stock']['verified']:
        raise ValueError('Expected a verified post')
    island, = [p for p in setup['paths'] if p['kind'] == 'Island']
    rough = island['stages'][0]
    radius = rough['diameter'] / 2
    z = rough['depths'][0]
    rim = rough['chains'][-1][0]
    center = xy(rim['center'])
    samples = []
    # Only the first level is sampled. All supported island cuts enter from outside.
    # The leading semicircle of a line or convex turn of radius >= tool radius
    # has not already been swept by that move.
    history = []
    pitch, per_degree = (.125, 4) if fine else (.25, 2)
    rays = np.exp(1j*np.deg2rad((np.arange(180*per_degree)+.5)/per_degree-90))
    for event in setup['program']['events']:
        if event['feature'] != island['feature'] or event['stage'] != 'Rough' or event['mode'] != 'Feed':
            continue
        if event['to']['z'] != z or event['from']['z'] != z or event['length'] < 1e-8:
            continue
        a, b = (xy(event[k]['xy']) for k in ('from', 'to'))
        sweep = event['sweep']
        count = math.ceil(event['length'] / pitch)
        t = (np.arange(count)+.5)/count
        if sweep:
            c = xy(event['center'])
            if abs(a-c) < radius-1e-7 or abs(sweep) > math.pi+1e-7:
                raise ValueError('Expected arcs up to a half turn at or above tool radius')
            arm = (a-c)*np.exp(1j*sweep*t)
            pos = c+arm
            direction = np.sign(sweep)*1j*arm/abs(a-c)
        else:
            c = None
            pos = a+(b-a)*t
            direction = (b-a)/abs(b-a)
        points = pos[:, None]+radius*np.outer(np.broadcast_to(direction,pos.shape), rays)
        world = points+origin
        contact = ((abs(world.real) <= blank['width']/2) & (abs(world.imag) <= blank['depth']/2)
                   & (abs(points-center) >= rough['pathRadius']-radius-1e-7))
        # A point is fresh exactly when no prior cutter sweep covered it.
        for p, q, o, angle, lo, hi in reversed(history):
            if (pos.real.min()-radius > hi.real or pos.real.max()+radius < lo.real
                    or pos.imag.min()-radius > hi.imag or pos.imag.max()+radius < lo.imag):
                continue
            fresh = points[contact]
            if not fresh.size:
                break
            if angle:
                turn = (np.angle((fresh-o)/(p-o))*np.sign(angle)) % math.tau
                distance = np.where(turn <= abs(angle), abs(abs(fresh-o)-abs(p-o)),
                                    np.minimum(abs(fresh-p),abs(fresh-q)))
            else:
                foot = ((fresh-p)/(q-p)).real.clip(0,1)
                distance = abs(fresh-(p+(q-p)*foot))
            contact[contact] = distance > radius+1e-8
        ext = (radius+.25)*(1+1j)
        history.append((a,b,c,sweep,complex(pos.real.min(),pos.imag.min())-ext,
                        complex(pos.real.max(),pos.imag.max())+ext))
        values = contact.sum(axis=1)/per_degree
        samples.extend(zip(pos,values,np.full(count,event['length']/count)))
    places, angles, weights = zip(*samples)
    peak = max(angles)
    histogram = np.bincount((np.array(angles)*per_degree).astype(int), weights=weights)
    p95 = np.searchsorted(histogram.cumsum(), .95*histogram.sum())/per_degree
    print(folder.name, rough['engagement']['strategy'], 'peak', peak, 'at', places[angles.index(peak)],
          'p95', p95, 'air %', round(100*histogram[0]/histogram.sum(),2))
    return samples


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('packages', nargs='+', type=Path)
    parser.add_argument('--fine', action='store_true', help='0.125 mm spacing and 0.25 degree rays')
    parser.add_argument('--max-peak', type=float, help='fail above this sampled contact angle in degrees')
    args = parser.parse_args()
    if args.max_peak is not None and not 0 <= args.max_peak <= 180:
        parser.error('Expected a peak between 0 and 180 degrees')
    for package in args.packages:
        samples = verify(package, fine=args.fine)
        if args.max_peak is not None and max(a for _,a,_ in samples) > args.max_peak:
            raise SystemExit(f'{package} exceeded {args.max_peak:g} degrees')
