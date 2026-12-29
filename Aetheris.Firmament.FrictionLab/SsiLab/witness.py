"""Independent exact designs and a separate graph and placement oracle."""

import json
from fractions import Fraction as Q
from pathlib import Path

import numpy as np
from patches import Patch, Unresolved, bern_eval, bernstein, split, u, v

PLAN = json.loads(Path(__file__).with_name("holdout.json").read_bytes())


def fixtures():
    for chart in PLAN["charts"]:
        for delta in PLAN["deltas"]:
            for trim in PLAN["clips"]:
                yield Witness(chart, "loop", trim, Q(delta))
        for kind in PLAN["controls"]:
            yield Witness(chart, kind, "full", Q(0))


def precision():
    for chart in PLAN["charts"]:
        for exponent in range(6, 11):
            for sign in (-1, 1):
                yield Witness(chart, "loop", "right", Q(sign, 10 ** (2 * exponent)))


class Witness:
    def __init__(self, chart, kind, trim, delta):
        self.name = f"{chart['id']}_{kind}_{trim}_{str(delta).replace('/', '_')}"
        self.kind, self.trim, self.delta = kind, trim, delta
        self.L = chart["scale"]
        self.R = np.array([[0.6, 0, 0.8], [0, 1, 0], [-0.8, 0, 0.6]]) if chart.get("rotate") else np.eye(3)
        self.t = np.array([27.0, 13.0, -8.0]) if chart.get("rotate") else np.zeros(3)
        self.pair = chart.get("pair", False)
        b, c = map(Q, chart["center"])
        self.b, self.c = float(b), float(c)
        section = {
            "loop": (u - Q(1, 4)) * ((u - b) ** 2 + (v - c) ** 2 - delta),
            "saddle": (u - Q(1, 2)) * (v - Q(1, 2)),
            "tangent": (u - Q(1, 2)) ** 2,
            "edge": v,
            "empty": 1,
        }[kind]
        h = u * v / 5 + u**2 / 7 if self.pair else 0
        # For the paired sheets the correspondence is known from the
        # construction. Align the reversed second net before subtraction.
        extra = chart.get("elevate", 0)
        from sympy import Poly

        du, dv = Poly(section + h, u, v).degree_list()

        def coefficients(poly):
            net = bernstein(poly, extra)
            from patches import bernstein_matrix, power

            z = np.zeros((du + extra + 1, dv + extra + 1), dtype=object)
            z[: len(net), : net.shape[1]] = power(net)
            return bernstein_matrix(du + extra) @ z @ bernstein_matrix(dv + extra).T

        top = coefficients(section + h) * self.L
        bottom = coefficients(h) * self.L
        flip = chart.get("reverseSecond")
        second = bottom[::-1] if flip else bottom
        net = top - (second[::-1] if flip else second)
        # Restrict the plane window exactly in the common XY chart.
        x0 = {"full": Q(0), "right": Q(1, 2), "half": b}[trim]
        if x0:
            net = split(net, 0, x0)[1]
        pieces = [(net, x0, Q(1))]
        if "split" in chart:
            knot = Q(chart["split"])
            if x0 < knot:
                a, z = split(net, 0, (knot - x0) / (1 - x0))
                pieces = [(a, x0, knot), (z, knot, Q(1))]
        self.patches = []
        for net, x1, x2 in pieces:
            if chart.get("reverse"):
                net = net[::-1]
            if chart.get("swap"):
                net = net.T

            def evaluate(uv, lo=float(x1), span=float(x2 - x1)):
                st = uv[:, ::-1] if chart.get("swap") else uv.copy()
                x = lo + span * (1 - st[:, 0] if chart.get("reverse") else st[:, 0])
                y = st[:, 1]
                first = np.column_stack([x, y])
                other = np.column_stack([1 - x if flip else x, y])

                def lift(coords, control):
                    z = bern_eval(control.astype(float)[:, :, None], coords)
                    return np.column_stack([self.L * x, self.L * y, z]) @ self.R.T + self.t

                p, q = lift(first, top), lift(other, second)
                return (p, other, first, q, p) if chart.get("swap") else (p, first, other, p, q)

            def relift(first, other, lo=float(x1), hi=float(x2)):
                if chart.get("swap"):
                    first, other = other, first

                def point(st, coeff, rev):
                    x, y = st.T
                    if rev:
                        x = 1 - x
                    if min(x) < lo - 1e-9 or max(x) > hi + 1e-9 or min(y) < -1e-9 or max(y) > 1 + 1e-9:
                        raise Unresolved("fit left chart")
                    z = bern_eval(coeff.astype(float)[:, :, None], st)
                    return np.column_stack([self.L * x, self.L * y, z]) @ self.R.T + self.t

                return point(first, top, False), point(other, second, flip)

            self.patches.append(Patch(net, Q(1), evaluate, relift))

    def error(self, xyz):
        """Distance to the nearest prescribed component, in normalized XY."""
        p = (xyz - self.t) @ self.R / self.L
        x, y, z = p.T
        height = x * y / 5 + x * x / 7 if self.pair else 0
        if self.kind == "loop":
            r = np.hypot(x - self.b, y - self.c)
            gap = abs(r - np.sqrt(float(self.delta))) if self.delta >= 0 else np.full(len(x), np.inf)
            if self.trim == "full":
                gap = np.minimum(gap, abs(x - 0.25))
        elif self.kind == "saddle":
            gap = np.minimum(abs(x - 0.5), abs(y - 0.5))
        else:
            gap = abs(x - 0.5) if self.kind == "tangent" else abs(y)
        return np.maximum(gap, abs(z - height))

    def grade(self, paths, dots):
        # Independently check ends, all four saddle arms, circumferential
        # coverage and isolated contacts. Count a partial result as wrong.
        expected, points = [], []
        if self.kind == "loop":
            if self.trim == "full":
                expected.append([(0.25, 0), (0.25, 1)])
            if self.delta > 0:
                r = np.sqrt(float(self.delta))
                expected.append([(self.b, self.c - r), (self.b, self.c + r)] if self.trim == "half" else [])
            elif not self.delta:
                points.append((self.b, self.c))
        elif self.kind == "saddle":
            expected = [[(0.5, 0.5), end] for end in [(0.5, 0), (0.5, 1), (0, 0.5), (1, 0.5)]]
        elif self.kind != "empty":
            expected = [[(0.5, 0), (0.5, 1)]] if self.kind == "tangent" else [[(0, 0), (1, 0)]]
        if len(dots) != len(points) or len(paths) != len(expected):
            return "component count"

        def xy(a):
            return ((a - self.t) @ self.R / self.L)[..., :2]

        if points and np.max(abs(xy(np.array(dots)) - points)) > 1e-8:
            return "contact position"
        for path in paths:
            a = path[:, :3]
            if not np.all(np.isfinite(a)) or np.max(self.error(a)) * self.L > 1e-6:
                return "placement"
            z = xy(a)
            if self.kind == "loop" and np.min(z[:, 0]) > 0.45 and self.delta > 0:
                theta = np.unwrap(np.arctan2(z[:, 1] - self.c, z[:, 0] - self.b))
                if abs(abs(theta[-1] - theta[0]) - (np.pi if self.trim == "half" else 2 * np.pi)) > 1e-5:
                    return "angular coverage"
                if self.trim == "half" and min(z[:, 0]) < self.b - 1e-9:
                    return "trim"
            for ends in expected:
                if not ends and np.linalg.norm(z[-1] - z[0]) < 1e-9:
                    break
                if ends and min(np.max(abs(z[[0, -1]] - ends)), np.max(abs(z[[-1, 0]] - ends))) < 1e-8:
                    break
            else:
                return "incidence"
            expected.remove(ends)
        return "pass"
