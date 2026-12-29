"""Extra blind spots, separate from the frozen controls. Exact compact quartics."""

from fractions import Fraction as Q

import numpy as np
from patches import Patch, bern_eval, bernstein, u, v


class Circles:
    def __init__(self, name, disks):
        self.name = name
        self.disks = disks
        f = 1
        for a, b, r in disks:
            f *= (u - a) ** 2 + (v - b) ** 2 - r**2
        net = bernstein(f)

        def evaluate(xy):
            z = bern_eval(net.astype(float)[:, :, None], xy)
            p = np.column_stack((xy, z))
            q = np.column_stack((xy, z * 0))
            return p, xy, xy, p, q

        def relift(first, second):
            return evaluate(first)[0], evaluate(second)[-1]

        self.patches = [Patch(net, Q(1), evaluate, relift)]

    def grade(self, paths, dots):
        if dots or len(paths) != len(self.disks):
            return "component count"
        disks = list(self.disks)
        for path in paths:
            if np.linalg.norm(path[0, :3] - path[-1, :3]) > 1e-9:
                return "closure"
            for disk in disks:
                a, b, r = map(float, disk)
                xy = path[:, :2] - [a, b]
                theta = np.unwrap(np.arctan2(xy[:, 1], xy[:, 0]))
                if (
                    np.max(abs(np.linalg.norm(xy, axis=1) - r)) < 1e-8
                    and abs(abs(theta[-1] - theta[0]) - 2 * np.pi) < 1e-6
                ):
                    break
            else:
                return "branch jump"
            disks.remove(disk)
        return "pass"


def challenge():
    for a, b in [(Q(1, 2), Q(1, 2)), (Q(31, 64), Q(27, 64))]:
        for k in [4, 6, 8, 10, 12]:
            gap = Q(1, 2**k)
            r = Q(1, 8)
            # Disjoint, concentric and common extrema in one projection.
            for kind, disks in [
                ("adjacent", [(a - r - gap, b, r), (a + r, b, r)]),
                ("stacked", [(a, b - r - gap, r), (a, b + r, r)]),
                ("nested", [(a, b, r), (a, b, r - gap)]),
                ("mixed", [(a - Q(1, 4), b, r), (a + Q(1, 4), b, gap)]),
            ]:
                yield Circles(f"{kind}_{a.numerator}_{k}", disks)
