"""Metrics shared by the fitted, uniform and locally refined rim probes."""

def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def peak(y):
    i = max(range(len(y)), key=lambda j: abs(y[j]))
    return abs(y[i]), (i+.5)/4


def smooth(y):
    # A 10-degree moving window on the signed signal, wrapping around +X.
    z = y[-20:] + y + y[:20]
    return [sum(z[i:i+40])/40 for i in range(len(y))]


def delta(a, b):
    return 100*(a/b-1)


def angle_distance(x, target, g):
    def dist(a, b):
        return abs((a-b+180) % 360 - 180)
    # A centered hole has two symmetry-related hotspots.
    return min(dist(x, target), dist(x, -target)) if g == 10 else dist(x, target)
