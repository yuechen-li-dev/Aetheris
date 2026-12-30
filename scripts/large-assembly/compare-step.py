"""Compare unordered world-space BRep vertices per solid, with multiplicity. No geometry repair."""
import argparse
from collections import defaultdict
from itertools import product
import json
import math
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument('ledger', type=Path)
parser.add_argument('reference', type=Path)
parser.add_argument('--mm', type=float, default=1e-5)
args = parser.parse_args()
if not math.isfinite(args.mm) or args.mm <= 0:
    parser.error('Expected positive finite distance in mm')
actual, expected = [json.loads(path.read_text(encoding='utf8')) for path in (args.ledger, args.reference)]

def cell(point):
    return tuple(math.floor(x / args.mm) for x in point)

def nearby(point):
    return product(*(range(i - 1, i + 2) for i in cell(point)))

def center(vertices):
    return [math.fsum(axis) / len(vertices) for axis in zip(*vertices)]

def match(left, right):
    # Every vertex must have a distinct partner, including shared seams.
    bins = defaultdict(list)
    for i, p in enumerate(right):
        bins[cell(p)].append(i)
    owners = {}
    def assign(i, visited):
        p = left[i]
        for key in nearby(p):
            for j in bins.get(key, ()):
                if j in visited or math.dist(p, right[j]) > args.mm:
                    continue
                visited.add(j)
                if j not in owners or assign(owners[j], visited):
                    owners[j] = i
                    return True
        return False
    if not all(assign(i, set()) for i in range(len(left))):
        return None
    return max(math.dist(left[i], right[j]) for j, i in owners.items())

def signature(s):
    return s['faces'], len(s['vertices'])

buckets = defaultdict(list)
for i, solid in enumerate(expected):
    if solid['vertices']:
        buckets[signature(solid), cell(center(solid['vertices']))].append(i)
pairs = {}
def assign_solid(i, seen):
    s = actual[i]
    for key in nearby(center(s['vertices'])):
        for j in buckets.get((signature(s), key), ()):
            if j in seen:
                continue
            error = match(s['vertices'], expected[j]['vertices'])
            if error is None:
                continue
            seen.add(j)
            if j not in pairs or assign_solid(pairs[j][0], seen):
                pairs[j] = i, error
                return True
    return False

missing = [s['stableId'] for i, s in enumerate(actual) if not s['vertices'] or not assign_solid(i, set())]
print(json.dumps(dict(solids=len(actual), reference=len(expected), matched=len(pairs),
    faces=sum(s['faces'] for s in actual), referenceFaces=sum(s['faces'] for s in expected),
    maxMatchedVertexDistanceMm=max((p[1] for p in pairs.values()), default=None),
    toleranceMm=args.mm, unmatched=missing[:10]), ensure_ascii=True))
raise SystemExit(0 if len(pairs) == len(expected) == len(actual) > 0 else 1)
