"""Compare local Hermite spans with a synchronized cubic refit on discovered arcs."""

import argparse
import csv
import json
import tempfile
from collections import Counter
from pathlib import Path

import numpy as np
from challenge import challenge
from patches import EPS, Unresolved, from_corpus
from scipy.interpolate import CubicHermiteSpline, CubicSpline
from tracing import correct, discover, solve
from witness import fixtures


def trial(p, arcs, coeff, kind):
    # Keep every discovery event and every patch boundary, including seams.
    # Never interpolate a parameter across a jump.
    ends = np.array(arcs)

    def sample(ts):
        try:
            uv = correct(ends, coeff, ts, Counter())
        except Unresolved as ex:
            if str(ex) != "corrector stalled":
                raise
            uv = correct(ends, coeff, ts, Counter(), predict=True)
        uv[:, ts == 0] = ends[:, 0:1]
        uv[:, ts == 1] = ends[:, 1:2]
        return np.column_stack(p.evaluate(uv.reshape(-1, 2)))[:, :7].reshape(len(arcs), len(ts), 7)

    def check(spline, n, offsets):
        probes = ((np.arange(n)[:, None] + offsets) / n).ravel()
        ref = sample(probes)[:, :, :3]
        z = spline(probes)
        xyz = z[:, :, :3]
        a, b = p.relift(z[:, :, 3:5].reshape(-1, 2), z[:, :, 5:].reshape(-1, 2))

        def gap(other):
            return float(np.max(np.linalg.norm(xyz - other.reshape(xyz.shape), axis=2)))

        if not np.all(np.isfinite(z)):
            raise Unresolved("nonfinite fit")
        if np.any((spline(probes, 1)[:, :, :3] * np.gradient(ref, axis=1)).sum(axis=2) <= 0):
            raise Unresolved("fit direction")
        return max(gap(ref), gap(a), gap(b), float(np.max(np.linalg.norm(a - b, axis=1))))

    for n in [1, 2, 4, 8, 16, 32, 64, 128]:
        t = np.linspace(0.0, 1.0, n + 1)
        y = sample(t)
        if kind == "hermite":
            # Five-point derivatives of the corrected trace, including
            # one-sided estimates at incidence vertices and seam endpoints.
            h = 1e-4 / n
            s = np.clip(t - 2 * h, 0, 1 - 4 * h)
            x = s[:, None] + h * np.arange(5)
            nodes = sample(x.ravel()).reshape(len(arcs), n + 1, 5, 7)
            weights = np.tile([1, -8, 0, 8, -1], (n + 1, 1))
            weights[0] = [-25, 48, -36, 16, -3]
            weights[-1] = -weights[0, ::-1]
            dy = np.einsum("aijk,ij->aik", nodes, weights) / (12 * h)
            fit = CubicHermiteSpline(t, y, dy, axis=1)
        else:
            fit = CubicSpline(t, y, axis=1)
        if np.max(np.abs(fit(t) - y)) > 1e-10:
            raise Unresolved("fit incidence")
        try:
            accepted = check(fit, n, [0.25, 0.5, 0.75]) <= float(EPS)
        except Unresolved as ex:
            if str(ex) not in ("fit left chart", "fit direction"):
                raise
            continue
        if accepted:
            # These locations never participate in adaptation.
            return n * len(arcs), check(fit, n, [0.09, 0.19, 0.38, 0.61, 0.81, 0.92])
    raise Unresolved("fit budget")


def cases(corpus):
    for group, source in [("frozen", fixtures()), ("pairs", challenge())]:
        for w in source:
            yield group, w.name, w.patches
    if corpus:
        for path in sorted((corpus / "cases/data").glob("*.json")):
            sides = json.loads(path.read_bytes())["surfaces"]
            if sorted(s["type"] for s in sides) == ["nurbs", "plane"]:
                yield "external", path.stem, list(from_corpus(sides))


def run(corpus):
    root = Path(__file__).resolve().parents[2] / "artifacts/local/frictionlab/ssi"
    root.mkdir(parents=True, exist_ok=True)
    dest = Path(tempfile.mkdtemp(dir=root, prefix="fit-"))
    print(dest, flush=True)
    counts = Counter()
    with (dest / "fit.csv").open("w", newline="", encoding="utf8") as stream:
        writer = csv.writer(stream)
        writer.writerow(["group", "case", "method", "result", "spans", "max_probe_error"])
        for group, name, patches in cases(corpus):
            try:
                paths, _ = solve(patches, "dispatch", Counter())
            except Unresolved:
                paths = None
            if not paths:
                writer.writerow(
                    [group, name, "both", "discovery refused" if paths is None else "no curve", 0, ""]
                )
                continue
            parts = discover(patches, "dispatch", Counter())
            for kind in ["hermite", "refit"]:
                total, worst = 0, 0.0
                try:
                    for p, arcs, _, coeff in parts:
                        if arcs:
                            spans, error = trial(p, arcs, coeff, kind)
                            total += spans
                            worst = max(worst, error)
                    result = "pass" if worst <= float(EPS) else "probe failure"
                except Unresolved as ex:
                    result = str(ex)
                counts[group, kind, result] += 1
                writer.writerow([group, name, kind, result, total, worst])
    print(counts)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--corpus", type=Path)
    run(parser.parse_args().corpus)
