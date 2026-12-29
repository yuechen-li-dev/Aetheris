"""Competing discovery procedures on a single scalar Bernstein patch."""

import itertools
from fractions import Fraction as Q
from math import pi

import numpy as np
import sympy as sp
from numpy.polynomial.polynomial import polyder, polyval, polyval2d
from patches import EPS, Unresolved, centered, power, split, u, v
from scipy.optimize import brentq


class ProjectionFailure(Unresolved):
    """The other projection may separate these events."""


def edge_crossing(row):
    # Sign variations bound the number of interior roots. Corners belong
    # to the vertex, a full zero side needs its own disposition.
    signs = [x > 0 for x in row if x]
    if not signs or sum(a != b for a, b in itertools.pairwise(signs)) > 1:
        raise Unresolved("multiple or coincident edge roots")
    if signs[0] == signs[-1]:
        return None
    if not row[0] or not row[-1]:
        raise Unresolved("corner and edge root")
    a = np.array(row, float)

    def value(t):
        p = a
        while len(p) > 1:
            p = p[:-1] * (1 - t) + p[1:] * t
        return p[0]

    return brentq(value, 0.0, 1.0, xtol=1e-15)


def regular(net):
    # One nonvanishing partial excludes closed curves and critical points.
    # A zero vertex with equal adjacent signs only touches this box.
    def monotone(d):
        return d.size and (d.min() > 0 or d.max() < 0)

    if not any(monotone(np.diff(net, axis=i)) for i in (0, 1)):
        raise Unresolved("critical box")
    ends = []
    for i in (0, -1):
        for j in (0, -1):
            if not net[i, j]:
                product = net[1 if not i else -2, j] * net[i, 1 if not j else -2]
                if not product:
                    raise Unresolved("tangent corner")
                if product < 0:
                    ends.append((-i, -j))
        for axis, row in enumerate((net[i, :], net[:, i])):
            x = edge_crossing(row)
            if x is not None:
                ends.append((x, -i) if axis else (-i, x))
    if len(ends) not in (0, 2):
        raise Unresolved("boundary incidence")
    return [ends] if ends else []


def definite_contact(net, stats):
    # Winding is a diagnostic and a hint, never an exclusion. Recognize
    # rational stationary points only after exact verification and a
    # positive/negative definite Hessian enclosure on the entire cell.
    if min(net.shape) < 3:
        return None
    f = power(net)
    a = np.array(f, float)
    du, dv = polyder(a, axis=0), polyder(a, axis=1)
    r = np.linspace(0.0, 1.0, 9)[:-1]
    x, y = np.r_[r, r * 0 + 1, 1 - r, r * 0], np.r_[r * 0, r, r * 0 + 1, 1 - r]
    vec = polyval2d(x, y, du) + 1j * polyval2d(x, y, dv)
    stats["samples"] += len(x)
    if not np.all(np.abs(vec) > 0):
        return None
    winding = round(np.angle(np.roll(vec, -1) * np.conj(vec)).sum() / (2 * pi))
    stats["winding_checks"] += 1
    if winding != 1:
        return None
    m, n = (d - 1 for d in net.shape)
    xx = m * (m - 1) * np.diff(net, 2, axis=0)
    yy = n * (n - 1) * np.diff(net, 2, axis=1)
    xy = n * m * np.diff(np.diff(net, axis=0), axis=1)
    sign = 1 if xx.min() > 0 else -1
    if (sign * xx).min() <= 0 or (sign * xx).min() * (sign * yy).min() <= abs(xy).max() ** 2:
        return None
    point = np.full(2, 0.5)
    for _ in range(12):
        grad = np.array([polyval2d(*point, g) for g in (du, dv)])
        hessian = [[polyval2d(*point, polyder(g, axis=i)) for i in (0, 1)] for g in (du, dv)]
        point -= np.linalg.solve(hessian, grad)
        stats["samples"] += 1
        if np.any(point < 0) or np.any(point > 1):
            return None
        if np.linalg.norm(grad) < 1e-14:
            break
    x, y = [Q(float(t)).limit_denominator(10**7) for t in point]

    def value(i, j):
        return sum(
            f[k, l] * (k if i else 1) * (l if j else 1) * x ** (k - i) * y ** (l - j)
            for k in range(i, m + 1)
            for l in range(j, n + 1)
        )

    if not (value(1, 0) or value(0, 1) or value(0, 0)):
        stats["verified_contacts"] += 1
        return [float(x), float(y)]


def cells(patch, depth, stats, aid=False, limit=16384):
    arcs, dots = [], []
    stack = [(patch.f, 0, np.zeros(2), np.ones(2))]
    # Off-centre cuts keep dyadic tangencies away from most artificial edges.
    ratio = Q(3, 7)
    t = float(ratio)
    while stack:
        net, level, origin, extent = stack.pop()
        stats["cells"] += 1
        if stats["cells"] > limit:
            stats["outstanding"] += len(stack) + 1
            raise Unresolved("cell budget")
        low, high = net.min(), net.max()
        band = EPS * patch.weight
        if low > band or high < -band:
            stats["excluded"] += 1
            continue
        if not low and not high:
            raise Unresolved("coincident patch")
        if low >= 0 or high <= 0:
            # Nonnegative Bernstein basis functions are strictly positive
            # in the interior. Only a complete side or vertex can vanish.
            if low > 0 or high < 0:
                stats["in_band"] += 1
                continue
            for i in (0, -1):
                for j in (0, -1):
                    if not net[i, j]:
                        dots.append(origin + extent * (-i, -j))
                for axis, row in enumerate((net[i, :], net[:, i])):
                    if not any(row):
                        side = np.array([[-i, 0], [-i, 1]])
                        arcs.append(origin + extent * (side if not axis else side[:, ::-1]))
            continue
        try:
            segments = regular(net)
        except Unresolved as ex:
            if aid:
                pt = definite_contact(net, stats)
                if pt is not None:
                    dots.append(origin + extent * pt)
                    continue
            if level >= depth:
                stats["outstanding"] += len(stack) + 1
                raise Unresolved(str(ex)) from None
            for i, half in enumerate(split(net, 0, ratio)):
                for j, child in enumerate(split(half, 1, ratio)):
                    stack.append(
                        (
                            child,
                            level + 1,
                            origin + extent * [i * t, j * t],
                            extent * [1 - t if i else t, 1 - t if j else t],
                        )
                    )
        else:
            for segment in segments:
                arcs.append(origin + extent * segment)
    return arcs, dots


def grid(patch, resolution, stats):
    # An intentionally sampled control. Even a complete-looking graph here
    # has no proof that it found all branches.
    ticks = np.linspace(0.0, 1.0, resolution + 1)
    X, Y = np.meshgrid(ticks, ticks, indexing="ij")
    z = polyval2d(X, Y, patch.coeff)
    stats["samples"] += z.size
    stats["cells"] += resolution**2
    signs = z >= 0
    if np.all(z == 0):
        raise Unresolved("coincident or below precision")
    hits = {}
    for axis in (0, 1):
        for i, j in zip(*np.nonzero(np.diff(signs, axis=axis))):
            a = np.array([ticks[i], ticks[j]])
            direction = np.eye(2)[axis] / resolution

            def value(t, a=a, direction=direction):
                stats["samples"] += 1
                return polyval2d(*(a + t * direction), patch.coeff)

            try:
                root = a + brentq(value, 0.0, 1.0) * direction
            except ValueError:
                raise Unresolved("unstable corner") from None
            for x, y in ((i, j), (i - axis, j - 1 + axis)):
                if 0 <= x < resolution and 0 <= y < resolution:
                    hits.setdefault((x, y), []).append(root)
    if any(len(row) != 2 for row in hits.values()):
        raise Unresolved("grid saddle")
    return [np.array(row) for row in hits.values() if np.linalg.norm(row[0] - row[1]) > 1e-12], []


def isolations(p):
    """Isolate real event coordinates over Q. Don't cluster nearby roots."""
    if p.is_zero:
        raise ProjectionFailure("shared projection factor")
    roots = []
    for (a, b), _ in p.intervals(eps=sp.Rational(1, 10**19), inf=0, sup=1, fast=True):
        roots.append(float((a + b) / 2))
    return roots


def turns(patch, stats):
    # Choose the cheaper projection using the degree after cancellations.
    coeff = power(patch.f)
    transpose = max(np.nonzero(coeff)[1], default=0) > max(np.nonzero(coeff)[0], default=0)
    try:
        return project(patch, stats, transpose)
    except ProjectionFailure:
        stats["retry"] += 1
        return project(patch, stats, not transpose)


def project(patch, stats, transpose):
    # Projection of F=F_v=0 plus every crossing of the v-window.
    net = patch.f.T if transpose else patch.f
    if net.min() >= 0 or net.max() <= 0:
        return (*cells(patch, 0, stats), centered(power(patch.f)))
    a = power(net)
    terms = {ij: val for ij, val in np.ndenumerate(a) if val}
    degrees = [max(index[i] for index in terms) for i in (0, 1)]
    # Decimal noise in nominally quartic inputs can create a very
    # expensive near-multiple resultant. Never round the net to force a factor.
    bits = max(max(abs(x.numerator).bit_length(), x.denominator.bit_length()) for x in terms.values())
    if max(degrees) > 4 or (min(degrees) >= 4 and bits > 36):
        raise Unresolved("elimination budget")
    poly = sp.Poly.from_dict(terms, u, v, domain=sp.QQ)
    reduced = poly.sqf_part()
    stats["multiplicities"] += int(poly.total_degree() != reduced.total_degree())
    content, primitive = sp.Poly(reduced.as_expr(), v, domain=sp.QQ[u]).primitive()
    vertical = isolations(sp.Poly(content, u))
    f = sp.Poly(primitive.as_expr(), u, v)
    arcs, dots = [], []
    if f.degree(v) == 0:
        events = []
    else:
        # Remove rows lying on window edges before taking boundary resultants.
        edges = []
        for y in (0, 1):
            if f.eval(v, y).is_zero:
                edges.append(y)
                f = f.exquo(sp.Poly(v - y, u, v, domain=f.domain))
        polys = [sp.Poly(content, u)]
        if f.degree(v) > 0:
            polys.extend(
                [f.eval(v, 0), f.eval(v, 1), sp.Poly(sp.resultant(f.as_expr(), f.diff(v).as_expr(), v), u)]
            )
        event = sp.Poly(u * (u - 1), u, domain=sp.QQ)
        for p in polys:
            event *= p
        events = isolations(event.sqf_part())
        if any(b - a < 1e-11 for a, b in itertools.pairwise(events)):
            raise ProjectionFailure("crowded events")
        stats["events"] += len(events)
        for y in edges:
            arcs.extend([[[a, y], [b, y]] for a, b in itertools.pairwise(events)])
    if events and f.degree(v) > 0:
        coeff = np.full((f.degree(u) + 1, f.degree(v) + 1), Q(0), dtype=object)
        for ij, x in f.terms():
            coeff[ij] = Q(x)
        coeff = centered(coeff)
        coeff /= np.max(abs(coeff))

        def section(x, at_event):
            stats["samples"] += 1
            c = polyval(x - 0.5, coeff)
            if not np.any(c):
                raise ProjectionFailure("degenerate fiber")
            # Evaluate roots of the square-free equation. At a projection
            # event roundoff can split a repeated root into a conjugate pair.
            roots = np.polynomial.polynomial.polyroots(c) + 0.5
            tol = 2e-8 if at_event else 1e-12
            ys = sorted(
                float(np.clip(r.real, 0.0, 1.0))
                for r in roots
                if abs(r.imag) <= tol and -tol <= r.real <= 1 + tol
            )
            if at_event:
                return [
                    float(np.mean(g))
                    for g in np.split(ys, np.flatnonzero(np.diff(ys) > 2 * tol) + 1)
                    if len(g)
                ]
            if any(b - a < 1e-12 for a, b in itertools.pairwise(ys)):
                raise Unresolved("crowded roots")
            return ys

        fibers = {x: section(x, True) for x in events}
        for x, ys in fibers.items():
            for y in ys:
                grad = [polyval2d(x - 0.5, y - 0.5, polyder(coeff, axis=i)) for i in (0, 1)]
                if np.linalg.norm(grad) < np.sqrt(np.finfo(float).eps):
                    # Projection events near the precision floor can hide
                    # singularities. Accept an exact isolated extremum only.
                    q = {
                        u: sp.Rational(Q(x).limit_denominator(10**7)),
                        v: sp.Rational(Q(y).limit_denominator(10**7)),
                    }
                    if (
                        any(abs(float(q[t]) - value) > 1e-12 for t, value in zip((u, v), (x, y)))
                        or any(g.as_expr().subs(q) for g in (f, f.diff(u), f.diff(v)))
                        or sp.det(sp.hessian(f.as_expr(), (u, v))).subs(q) <= 0
                    ):
                        raise Unresolved("singular or ill-conditioned projection")
                dots.append([x, y])
        for left, right in itertools.pairwise(events):
            # Branch ordering cannot change strictly between projection events.
            # A transverse fiber at the exact rational midpoint checks the count.
            mid = Q((left + right) * 0.5)
            k = f.eval(u, sp.Rational(mid)).count_roots(0, 1)
            stats["cells"] += 1
            if k == 0:
                continue
            # Include samples near each end to assign the limiting event.
            coords = left + (right - left) * np.array([1e-6, 0.067, 0.25, 0.5, 0.75, 0.933, 1 - 1e-6])
            samples = [section(x, False) for x in coords]
            if any(len(row) != k for row in samples):
                raise Unresolved("fiber root count")

            def end(x, near):
                ys = fibers[x]
                if not ys:
                    raise ProjectionFailure("missing event")
                if len(ys) == 1:
                    return ys[0]
                order = sorted(ys, key=lambda y: abs(y - near))
                if abs(order[0] - near) * 4 > abs(order[1] - near):
                    raise Unresolved("ambiguous event")
                return order[0]

            for row in zip(*samples):
                pts = [(left, end(left, row[0])), *zip(coords[1:-1], row[1:-1]), (right, end(right, row[-1]))]
                arcs.extend(itertools.pairwise(pts))
    for x in vertical:
        ys = sorted({0.0, 1.0, *(y for xx, y in dots if xx == x)})
        arcs.extend([[(x, a), (x, b)] for a, b in itertools.pairwise(ys)])

    def restore(q):
        a = np.array(q, float)
        return a[..., ::-1] if transpose else a

    # Use the same square-free equation for trace correction at tangent curves.
    reduced_a = np.full(a.shape, Q(0), dtype=object)
    for ij, val in reduced.terms():
        reduced_a[ij] = Q(val)
    reduced_a = centered(reduced_a)
    return [restore(x) for x in arcs], [restore(x) for x in dots], reduced_a.T if transpose else reduced_a
