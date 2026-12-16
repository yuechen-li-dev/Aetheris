"""Independent replay of Oct M34 (6x6 grid, scalar smoothing). No elasticity solve."""
from math import hypot, sqrt


def sdf(i, j):
    return hypot(i - 2.5, j - 2.5) - sqrt(5)


cells = [(i, j) for j in range(6) for i in range(6) if sdf(i, j) <= 0]
neighbors = {(i, j): [q for q in cells if abs(i-q[0]) + abs(j-q[1]) == 1] for i, j in cells}


def initial(i, j, x, y):
    dx = sdf(i+1, j) - sdf(i-1, j)
    dy = sdf(i, j+1) - sdf(i, j-1)
    scale = hypot(dx, dy) * hypot(x, y)
    t, n = (dx*y-dy*x)/scale, (dx*x+dy*y)/scale
    weight = .2 + .05*i + .02*j
    return 1.8*abs(t) + .2*abs(n) + weight*abs(t*n)*(.12 if t*n >= 0 else .05)


def replay(x, y, published):
    u = {p: initial(*p, x, y) for p in cells}
    # Self-inclusive neighborhood averages conserve degree-weighted mass.
    mass = lambda v: sum((1+len(neighbors[p]))*v[p] for p in cells)
    total = mass(u)
    history = []
    for k in range(2001):
        history.append(sum(abs(u[p]-u[q]) for p in cells for q in neighbors[p] if p < q))
        if history[-1] <= 1e-8*history[0]:
            break
        u = {p: .8*u[p] + .2*(u[p]+sum(u[q] for q in ns))/(1+len(ns))
             for p, ns in neighbors.items()}
    assert abs(history[8] - published) < 1e-6
    assert abs(mass(u)-total) < 1e-9 and history[-1] <= 1e-8*history[0]
    print(x, y, 'R0, R8, R64, Rfinal', *(f'{history[i]:.9g}' for i in (0, 8, 64, -1)),
          'steps', k, 'final range', f'{max(u.values())-min(u.values()):.4g}')


if __name__ == '__main__':
    for case in [(1, 0, 3.767721), (0, 1, 3.767721), (1, 1, 5.779636), (1, -1, 5.779636)]:
        replay(*case)

