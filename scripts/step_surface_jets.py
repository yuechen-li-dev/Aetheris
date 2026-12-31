"""Differential checks shared by the FreeCAD sheet readback scripts."""
import math
import FreeCAD as App


def derivatives(spline, u, v):
    return tuple(spline.getDN(u, v, i, j) for i, j in [(1,0), (0,1), (2,0), (1,1), (0,2)])


def form(jet, n, x, y):
    du, dv, duu, duv, dvv = jet
    area = du.cross(dv).Length
    def uv(direction):
        return (direction.cross(dv).dot(n)/area, du.cross(direction).dot(n)/area)
    a, b = uv(x), uv(y)
    def curvature(p, q):
        return (duu.dot(n)*p[0]*q[0] + duv.dot(n)*(p[0]*q[1]+p[1]*q[0]) + dvv.dot(n)*p[1]*q[1])
    return (curvature(a, a), math.sqrt(2)*curvature(a, b), curvature(b, b))


def curvature_residual(a, b):
    n = a[0].cross(a[1]).normalize()
    m = b[0].cross(b[1]).normalize()
    x = App.Vector(a[0]).normalize()
    y = x-(n+m)*(m.dot(x)/(1+n.dot(m)))
    return math.dist(form(a, n, x, n.cross(x)), form(b, m, y, m.cross(y)))
