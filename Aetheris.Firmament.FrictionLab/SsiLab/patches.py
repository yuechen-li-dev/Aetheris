"""Opt-in SSI lab. Exact rational Bernstein data, with doubles only for tracing."""

import itertools
from dataclasses import dataclass
from fractions import Fraction as Q
from functools import lru_cache
from math import comb

import numpy as np
import sympy as sp

u, v = sp.symbols("u v")
EPS = Q(1, 10**6)


class Unresolved(Exception):
    pass


@lru_cache(None)
def power_matrix(n):
    return np.array(
        [
            [comb(n, i) * comb(n - i, j - i) * (-1) ** (j - i) if j >= i else 0 for i in range(n + 1)]
            for j in range(n + 1)
        ],
        dtype=object,
    )


@lru_cache(None)
def bernstein_matrix(n):
    return np.array([[Q(comb(i, j), comb(n, j)) for j in range(n + 1)] for i in range(n + 1)], dtype=object)


def power(net):
    m, n = net.shape
    return power_matrix(m - 1) @ net @ power_matrix(n - 1).T


def centered(a):
    # Translate before rounding to avoid cancellation near the chart centre.
    def translate(n):
        return np.array(
            [[Q(comb(i, j), 2 ** (i - j)) if i >= j else Q(0) for i in range(n)] for j in range(n)],
            dtype=object,
        )

    return np.array(translate(len(a)) @ a @ translate(a.shape[1]).T, float)


def bernstein(expr, extra=0):
    p = sp.Poly(expr, u, v)
    m, n = [max(0, d) + extra for d in p.degree_list()]
    c = np.full((m + 1, n + 1), Q(0), dtype=object)
    for ij, a in p.terms():
        c[ij] = Q(a)
    return bernstein_matrix(m) @ c @ bernstein_matrix(n).T


@lru_cache(None)
def split_matrix(n, t):
    left = np.array(
        [
            [comb(i, j) * t**j * (1 - t) ** (i - j) if j <= i else Q(0) for j in range(n + 1)]
            for i in range(n + 1)
        ],
        dtype=object,
    )
    if t == Q(1, 2):
        return left, left[::-1, ::-1]
    right = np.array(
        [
            [comb(n - i, j - i) * t ** (j - i) * (1 - t) ** (n - j) if j >= i else Q(0) for j in range(n + 1)]
            for i in range(n + 1)
        ],
        dtype=object,
    )
    return left, right


def split(net, axis, t=Q(1, 2)):
    mats = split_matrix(net.shape[axis] - 1, t)
    return tuple(mat @ net if axis == 0 else net @ mat.T for mat in mats)


def spans(net, knots, degree, axis):
    # Insert each interior knot to Bezier multiplicity in homogeneous space.
    a = np.swapaxes(net, 0, axis)
    k = list(map(Q, knots))
    p = degree
    breaks = sorted(set(k))
    if k.count(k[0]) != p + 1 or k.count(k[-1]) != p + 1:
        raise Unresolved("non-clamped knots")
    for t in breaks[1:-1]:
        if k.count(t) > p:
            raise Unresolved("discontinuous knot")
        while k.count(t) < p:
            j = k.index(t) + k.count(t) - 1
            new = np.insert(a, j, a[j], axis=0)
            for i in range(j - p + 1, j + 1):
                alpha = (t - k[i]) / (k[i + p] - k[i])
                new[i] = (1 - alpha) * a[i - 1] + alpha * a[i]
            k.insert(j + 1, t)
            a = new
    for i, ends in enumerate(itertools.pairwise(breaks)):
        yield np.swapaxes(a[i * p : i * p + p + 1], 0, axis), ends


def bern_eval(net, uv):
    def basis(t, n):
        return np.array([float(comb(n, i)) * t**i * (1 - t) ** (n - i) for i in range(n + 1)]).T

    return np.einsum("ki,kj,ijc->kc", basis(uv[:, 0], len(net) - 1), basis(uv[:, 1], net.shape[1] - 1), net)


@dataclass
class Patch:
    f: np.ndarray  # exact numerator of the section equation
    weight: Q  # upper bound for its positive denominator
    evaluate: object  # local UV -> xyz, uv1, uv2, lift1, lift2
    relift: object  # independently lift the two fitted UV paths

    def __post_init__(self):
        if self.weight <= 0:
            raise Unresolved("invalid denominator")
        self.coeff = np.array(power(self.f), float)


def from_corpus(sides):
    s, plane = sorted(sides, key=lambda x: x["type"])
    if (s["type"], plane["type"]) != ("nurbs", "plane"):
        raise Unresolved("outside plane-spline scope")
    if "domain" in s or "domain" in plane:
        raise Unresolved("additional trim")
    w = np.array(list(map(Q, s["weights"])), dtype=object)
    if min(w) <= 0:
        raise Unresolved("nonpositive weight")
    h = np.array([[Q(x) * a for x in pt] + [a] for a, pt in zip(w, s["points"])], dtype=object).reshape(
        s["nu"], s["nv"], 4
    )
    origin = np.array(list(map(Q, plane["origin"])), dtype=object)
    axes = np.array([list(map(Q, plane[name])) for name in ("xaxis", "yaxis")], dtype=object)
    normal = np.cross(*axes)
    norm2 = normal @ normal
    if not Q(1, 2) < norm2 < Q(2):
        raise Unresolved("ill-conditioned frame")
    dual = np.linalg.pinv(axes.astype(float))
    o = origin.astype(float)
    bounds = np.array([plane["u"], plane["v"]])
    for strip, (a, b) in spans(h, s["knots_u"], s["degree"][0], 0):
        for part, (c, d) in spans(strip, s["knots_v"], s["degree"][1], 1):
            weights = part[:, :, 3]
            f = (part[:, :, :3] - weights[:, :, None] * origin) @ normal

            block = part.astype(float)
            origin_uv = np.array([a, c], float)
            span = np.array([b - a, d - c], float)

            def evaluate(uv, net=block, lo=origin_uv, size=span):
                xyzw = bern_eval(net, uv)
                p = xyzw[:, :3] / xyzw[:, 3:]
                st = (p - o) @ dual
                q = o + st @ axes.astype(float)
                if np.any(st < bounds[:, 0] - 1e-9) or np.any(st > bounds[:, 1] + 1e-9):
                    raise Unresolved("plane window needs clipping")
                uv1 = lo + size * uv
                return (p, uv1, st, p, q) if sides[0] is s else (p, st, uv1, q, p)

            def relift(first, second, net=block, lo=origin_uv, size=span):
                uv, st = (first, second) if sides[0] is s else (second, first)
                local = (uv - lo) / size
                if (
                    np.any(local < -1e-9)
                    or np.any(local > 1 + 1e-9)
                    or np.any(st < bounds[:, 0] - 1e-9)
                    or np.any(st > bounds[:, 1] + 1e-9)
                ):
                    raise Unresolved("fit left chart")
                h = bern_eval(net, local)
                return h[:, :3] / h[:, 3:], o + st @ axes.astype(float)

            yield Patch(f, max(weights.flat) * max(Q(1), norm2), evaluate, relift)
