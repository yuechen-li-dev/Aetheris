"""Independent diagnostic on saved display packets, outside all timings.

For the recipe's signed axis permutations, transform the local mesh bounds
and count positive box intersections with an X sweep. Compare repeated
translated pairs. This does not instrument or replace kernel collision tests.
"""
import json
from itertools import product
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[2] / "artifacts/local/large-assembly"


def bounds(definition):
    p = definition["positions"]
    return list(product(*[(min(p[i::3]), max(p[i::3])) for i in range(3)]))


def placed(o, corners):
    m = o["transform"]
    xyz = [[sum(m[4*j+i]*p[j] for j in range(3)) + m[12+i] for p in corners] for i in range(3)]
    return tuple(map(min, xyz)), tuple(map(max, xyz)), o["definitionId"], tuple(m[:12]), tuple(m[12:15])


def count(scene):
    data = json.loads((ROOT / scene / "display.json").read_bytes())
    local = {d["id"]: bounds(d) for d in data["definitions"]}
    bodies = sorted(placed(o, local[o["definitionId"]]) for o in data["occurrences"] if o["definitionId"])
    active, keys, hits = [], set(), 0
    for b in bodies:
        active = [a for a in active if a[1][0] > b[0][0] + 1e-5]
        for a in active:
            if all(min(a[1][k], b[1][k]) > max(a[0][k], b[0][k]) + 1e-5 for k in (1, 2)):
                hits += 1
                keys.add((a[2:4], b[2:4], tuple(x-y for x, y in zip(a[4], b[4]))))
        active.append(b)
    n = len(bodies)
    print(scene, n*(n-1)//2, hits, len(keys))


if __name__ == "__main__":
    print("scene pairs boxCandidates distinctTranslatedPairs")
    for name in sys.argv[1:]:
        count(name)
