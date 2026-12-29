"""Shared normal corrector, fit experiment and branch assembly."""

import time
from collections import defaultdict
from fractions import Fraction as Q

import numpy as np
from discover import cells, grid, turns
from numpy.polynomial.polynomial import polyder, polyval2d
from patches import EPS, Patch, Unresolved, centered, power, split


def correct(ends, coeff, t, stats, predict=False):
    start, end = ends[:, 0, None, :], ends[:, 1, None, :]
    x = start + (end - start) * t[None, :, None]
    normal = (end - start)[:, :, ::-1] * [-1, 1]
    normal = normal / np.linalg.norm(normal, axis=2, keepdims=True)
    du, dv = polyder(coeff, axis=0), polyder(coeff, axis=1)
    if predict:
        # Hermite prediction in the chord frame. The normal offset has
        # derivative -F_chord / F_normal at either end.
        a, b = ends[:, :, 0] - 0.5, ends[:, :, 1] - 0.5
        grad = np.stack([polyval2d(a, b, g) for g in (du, dv)], axis=2)
        denom = (grad * normal).sum(axis=2)
        if np.any(denom == 0):
            raise Unresolved("singular predictor")
        slopes = -(grad * (end - start)).sum(axis=2) / denom
        x += normal * (t * (1 - t) * ((1 - t) * slopes[:, 0, None] - t * slopes[:, 1, None]))[:, :, None]
    for _ in range(16):
        X, Y = x[:, :, 0] - 0.5, x[:, :, 1] - 0.5
        stats["samples"] += X.size
        g = polyval2d(X, Y, du) * normal[:, :, 0] + polyval2d(X, Y, dv) * normal[:, :, 1]
        f = polyval2d(X, Y, coeff)
        if np.any((g == 0) & (f != 0)):
            raise Unresolved("stationary corrector")
        step = np.divide(f, g, out=np.zeros_like(f), where=g != 0)
        x -= normal * step[:, :, None]
        if abs(step).max() < 2e-12:
            break
    else:
        raise Unresolved("corrector stalled")
    if not np.all(np.isfinite(x)) or np.any(x < -1e-9) or np.any(x > 1 + 1e-9):
        raise Unresolved("corrector left window")
    # Nearby components can both pass the lift check. On a regular
    # chord chart, the signed normal derivative cannot reverse.
    path = np.concatenate([start, x, end], axis=1)
    X, Y = path[:, :, 0] - 0.5, path[:, :, 1] - 0.5
    g = polyval2d(X, Y, du) * normal[:, :, 0] + polyval2d(X, Y, dv) * normal[:, :, 1]
    bad = (g.min(axis=1) < 0) & (g.max(axis=1) > 0)
    if np.any(bad):
        if predict:
            raise Unresolved("branch direction reversed")
        stats["repredicted"] += int(bad.sum())
        x[bad] = correct(ends[bad], coeff, t, stats, True)
    return np.clip(x, 0.0, 1.0)


def trace(patch, raw, coeff, stats):
    if not raw:
        return []
    ends = np.array(raw, float)
    if np.any(np.linalg.norm(ends[:, 0] - ends[:, 1], axis=1) < 1e-12):
        raise Unresolved("collapsed arc")
    # Produce dense independent samples for the scorer. Subdivision and
    # projection share this corrector and the same length-based spacing.
    lengths = np.linalg.norm(ends[:, 0] - ends[:, 1], axis=1)
    count = max(4, int(np.ceil(lengths.max() * 320)))
    inner = correct(ends, coeff, np.arange(1, count) / count, stats)
    uv = np.concatenate([ends[:, :1], inner, ends[:, 1:]], axis=1)
    result = np.column_stack(patch.evaluate(uv.reshape(-1, 2))).reshape(len(ends), count + 1, -1)
    if not np.isfinite(result).all():
        raise Unresolved("nonfinite lift")
    gap = np.linalg.norm(result[:, :, 7:10] - result[:, :, 10:], axis=-1).max()
    stats["max_gap"] = max(stats["max_gap"], float(gap))
    if gap > 1e-6:
        raise Unresolved("different lifts")
    return list(result)


def join(edges, dots, stats):
    # Common endpoints only. Do not fill gaps or join to the closest track.
    # This lab assumes injective charts except paired periodic seams.
    inc = defaultdict(list)

    def key(p):
        return tuple(np.round(p[:3], 9))

    seen = set()
    for i, e in enumerate(edges):
        mark = (frozenset((key(e[0]), key(e[-1]))), key(e[len(e) // 2]))
        if mark in seen:
            continue
        seen.add(mark)
        inc[key(e[0])].append((i, 1))
        inc[key(e[-1])].append((i, -1))
    visited, paths = set(), []
    for node in sorted(inc, key=lambda p: len(inc[p]) == 2):
        for i, sign in inc[node]:
            if i in visited:
                continue
            chunks = []
            while i not in visited:
                visited.add(i)
                piece = edges[i][::sign]
                if chunks and np.max(abs(chunks[-1][-1, 3:7] - piece[0, 3:7])) > 1e-7:
                    stats["seams"] += 1
                chunks.append(piece)
                at = inc[key(piece[-1])]
                if len(at) != 2:
                    break
                i, sign = next((j, s) for j, s in at if j != i) if at[0][0] != at[1][0] else (i, sign)
            paths.append(np.concatenate(chunks))
    return paths, list({key(x): x for x in dots if key(x) not in inc}.values())


def zoom(patch, stats):
    """Discard outer strips with strictly one-signed controls. Keep all zeros."""
    net = patch.f
    lo, size = np.zeros(2), np.ones(2)
    for _ in range(42):
        changed = False
        for axis in (0, 1):
            for side in (0, 1):
                if size[axis] < 1e-6:
                    break
                pair = split(net, axis, Q(1 + 2 * side, 4))
                strip = pair[side]
                stats["strips"] += 1
                low, high = strip.min(), strip.max()
                if low <= 0 <= high:
                    # A strip spanning the other axis has loose controls.
                    # Bound all sub-strips together before discarding it.
                    children = [strip]
                    for _ in range(2):
                        children = [half for child in children for half in split(child, 1 - axis)]
                    low, high = min(x.min() for x in children), max(x.max() for x in children)
                    if low <= 0 <= high:
                        continue
                if min(abs(low), abs(high)) <= patch.weight * EPS:
                    stats["in_band"] += 1
                net = pair[1 - side]
                if side == 0:
                    lo[axis] += size[axis] / 4
                size[axis] *= 0.75
                changed = True
        if not changed:
            break
    return Patch(net, patch.weight, lambda uv: patch.evaluate(lo + size * uv), patch.relift)


def discover(patches, method, stats):
    parts = []
    for patch in patches:
        p = zoom(patch, stats) if method == "zoom" else patch
        coeff = centered(power(p.f))
        if method.startswith("grid"):
            arcs, dots = grid(p, int(method[4:]), stats)
        elif method.startswith(("cell", "wind")):
            arcs, dots = cells(p, int(method[4:]), stats, method.startswith("wind"))
        else:
            if method in ("dispatch", "hybrid", "zoom"):
                try:
                    # Dispatch tries only the root box before elimination.
                    arcs, dots = cells(p, 4 if method == "hybrid" else 0, stats, method == "hybrid")
                    parts.append((p, arcs, dots, coeff))
                    continue
                except Unresolved:
                    stats["retried_boxes"] += stats.pop("outstanding", 0)
                    stats["fallback"] += 1
            try:
                arcs, dots, coeff = turns(p, stats)
            except Unresolved as ex:
                if method not in ("dispatch", "zoom"):
                    raise
                stats["projection_refusal"] = str(ex)
                arcs, dots = cells(p, 8, stats, True)
        parts.append((p, arcs, dots, coeff))
    return parts


def solve(patches, method, stats):
    stats["phase"] = "discovery"
    start = time.perf_counter()
    try:
        parts = discover(patches, method, stats)
    finally:
        stats["discovery_ms"] = 1000 * (time.perf_counter() - start)
    stats["phase"] = "trace"
    edges, points = [], []
    for p, arcs, dots, coeff in parts:
        edges.extend(trace(p, arcs, coeff, stats))
        if dots:
            points.extend(p.evaluate(np.array(dots))[0])
    if method == "zoom" and any(np.linalg.norm(e[0, :3] - e[-1, :3]) < 2e-9 for e in edges):
        raise Unresolved("below join resolution")
    paths, dots = join(edges, points, stats)
    if not paths and not dots and stats["in_band"]:
        stats["near_empty"] = 1
    stats["phase"] = "assembled"
    return paths, dots
