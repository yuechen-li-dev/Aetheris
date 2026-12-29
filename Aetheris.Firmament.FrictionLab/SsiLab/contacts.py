"""Postmortem for two refused contacts. Never imported by discovery or the scorer."""

import argparse
import json
from collections import Counter
from fractions import Fraction as Q
from pathlib import Path

import numpy as np
from patches import Patch, bern_eval, bernstein, from_corpus, power, u, v
from tracing import solve


def audit(folder, name, expr, sites):
    data = json.loads((folder / (name + ".json")).read_bytes())
    (stored,) = from_corpus(data["surfaces"])
    original = power(stored.f)

    def signed(x, y):
        return sum(q * x**i * y**j for (i, j), q in np.ndenumerate(original))

    # Compare exact evaluations of the binary input with the nominal
    # polynomial in the same [-2,2]^2 design chart. Only print as floats.
    h = Q(1, 10**7)
    print(name)
    for a, b in sites:
        triple = [signed(a + dx, b) for dx in (-h, 0, h)]
        print(a, b, *(f"{float(f):+.6e}" for f in triple))
        assert triple[0] > 0 and triple[2] > 0
        assert (triple[1] > 0) == (name == "c2n_quartic_circle" and a == Q(1, 4))

    net = bernstein(expr)

    def evaluate(uv):
        z = bern_eval(net.astype(float)[:, :, None], uv)
        p = np.column_stack((4 * uv - 2, z))
        return p, uv, uv, p, np.column_stack((4 * uv - 2, z * 0))

    def relift(first, second):
        return evaluate(first)[0], evaluate(second)[-1]

    paths, points = solve([Patch(net, Q(1), evaluate, relift)], "dispatch", Counter())
    print("exact design", len(paths), "curves", len(points), "points")
    if name == "c2n_quartic_circle":
        assert not points
        (path,) = paths
        x, y = path[:, :2].T
        assert np.max(abs(np.hypot(x, y) - 1)) < 1e-8
        theta = np.unwrap(np.arctan2(y, x))
        assert abs(abs(theta[-1] - theta[0]) - 2 * np.pi) < 1e-8
    else:
        assert not paths and len(points) == 4
        for a, b in sites:
            assert min(np.linalg.norm(p - [float(4 * a - 2), float(4 * b - 2), 0]) for p in points) < 1e-8


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--corpus", type=Path, required=True)
    folder = parser.parse_args().corpus / "cases/data"
    x, y = 4 * u - 2, 4 * v - 2
    q = (Q(1, 4), Q(3, 4))
    audit(folder, "c2n_quartic_circle", (x * x + y * y - 1) ** 2, [(a, Q(1, 2)) for a in q])
    audit(folder, "c3n_four_points", (x * x - 1) ** 2 + (y * y - 1) ** 2, [(a, b) for a in q for b in q])
