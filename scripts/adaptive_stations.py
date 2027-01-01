"""Choose simple cubic knot spans over a measured rectangular survey.

Keep a single C2 support across the product. Each extra cut is a full
row or column, so refine only once per failing span, then strip out
redundant cuts. Tolerance applies to axis trials on the input samples.
The full tensor product needs its own independent off-grid check.
"""
import numpy as np
from scipy.interpolate import make_interp_spline


def stations(points, active, tolerance, mirror=False):
    """Return retained station indices along the first axis, including both ends."""
    n = len(points)
    if n < 3 or not np.isfinite(tolerance) or tolerance <= 0 or mirror and n % 2 == 0:
        raise ValueError("Use positive tolerance and an odd axis length for reflection")
    x = np.linspace(0, 1, n)
    middle = n//2
    indices = np.array([0, middle, n-1])

    def trial(ids):
        law = make_interp_spline(x[ids], points[ids], bc_type="natural")
        residual = law(x)-points
        sq = np.einsum("ijk,ijk->ij", residual, residual)
        score = np.where(active, sq, 0.).max(axis=1)
        score[ids] = 0.
        if mirror:
            score = np.maximum(score, score[::-1])
        return score, law

    while True:
        errors, law = trial(indices)
        cuts = [a+np.argmax(errors[a:b]) for a,b in zip(indices, indices[1:])
                if errors[a:b].max() > tolerance**2]
        if not cuts:
            break
        indices = np.union1d(indices, cuts)
        if mirror:
            indices = np.union1d(indices, n-1-indices)

    # At a redundant knot the third derivative does not jump. Try the
    # least disruptive deletions first, measuring the entire refit each time.
    jumps = np.diff(law(x[indices[:-1]],3), axis=0)
    widths = np.diff(x[indices])
    score = np.max(np.abs(jumps), axis=(1,2))*np.minimum(widths[:-1], widths[1:])**3
    for k in indices[1:-1][np.argsort(score,kind="stable")]:
        if k == middle or mirror and k > middle:
            continue
        removal = [k, n-1-k] if mirror else [k]
        smaller = np.setdiff1d(indices, removal)
        if trial(smaller)[0].max() <= tolerance**2:
            indices = smaller
    return indices
