"""Independent 3D elasticity check for loaded-plate-native. Units N, mm, MPa.
Python 3.11, scikit-fem 12.0.2, scipy 1.17.1, numpy 2.4.6.
Run from the repository root. No Aetheris mesh or results are used.
"""
from pathlib import Path
import csv
import numpy as np
from skfem import MeshHex, Basis, FacetBasis, ElementVector, ElementHex1, LinearForm, asm, solve, condense
from skfem.models.elasticity import linear_elasticity, lame_parameters


def lug(n, radius=6., *, both=False, field=None):
    # Quarter by symmetry about y=0 and z=0 only. Full length in X retains clamp effects.
    # The rectangle corners are mesh vertices. Radial grading resolves the first material layer.
    angle = np.arctan(20/60)
    theta = np.r_[np.linspace(0, angle, 3*n, endpoint=False),
                  np.linspace(angle, np.pi-angle, 18*n, endpoint=False),
                  np.linspace(np.pi-angle, np.pi, 3*n+1)]
    grid = MeshHex.init_tensor(np.linspace(0, 1, 10*n+1), theta, np.linspace(0, 4, 2*n+1))
    t, a, z = grid.p
    c, s = np.cos(a), np.sin(a)
    outer = np.minimum(60/np.maximum(abs(c), 1e-12), 20/np.maximum(s, 1e-12))
    r = radius*(outer/radius)**t
    mesh = MeshHex(np.array([r*c, r*s, z]), grid.t)
    elem = ElementVector(ElementHex1())
    basis = Basis(mesh, elem, intorder=2)
    lam, mu = lame_parameters(70000, .33)
    K = asm(linear_elasticity(lam, mu), basis)
    fixed = np.unique(np.r_[basis.get_dofs(lambda x: np.isclose(x[0], -60)).all(),
                            basis.get_dofs(lambda x: np.isclose(x[1], 0)).all("u^2"),
                            basis.get_dofs(lambda x: np.isclose(x[2], 0)).all("u^3")])
    right = mesh.facets_satisfying(lambda x: np.isclose(x[0], 60), boundaries_only=True)

    @LinearForm
    def traction(v, w):
        return v[0]*1000/(40*8)

    f = asm(traction, FacetBasis(mesh, elem, facets=right))
    u = solve(*condense(K, f, D=fixed))
    residual = K@u-f
    residual[fixed] = 0
    volume = basis.dx.sum()*4
    if not (abs(f.sum()-250)<1e-8 and np.linalg.norm(residual)<1e-6 and
            abs(volume/((120*40-np.pi*radius**2)*8)-1)<.001):
        raise ValueError("Reference failed load, residual or volume check")

    # Evaluate sigma_xx at x=0, y=R, z=0 using adjacent cell gradients at the
    # shared rim corner. Three independent physical edge differences give the
    # exact Q1 gradient there. Average the two circumferential one-sided values.
    ids = np.arange(mesh.nvertices).reshape((len(theta), 10*n+1, 2*n+1), order="F")
    i = 12*n
    b = ids[i, 0, 0]
    if not np.allclose(mesh.p[:, b], [0, radius, 0]):
        raise ValueError("Probe is off target")
    stress = []
    vectors = u[basis.nodal_dofs]
    if field is not None:
        np.savez(field, points=mesh.p[:,ids], displacement=vectors[:,ids], theta=theta)
    for k in [-1, 1]:
        near = [ids[i+k, 0, 0], ids[i, 1, 0], ids[i, 0, 1]]
        dx = mesh.p[:, near] - mesh.p[:, [b]]
        du = vectors[:, near] - vectors[:, [b]]
        grad = du @ np.linalg.inv(dx)
        stress.append(lam*np.trace(grad)+2*mu*grad[0, 0])
    result = (n, basis.N, volume, np.linalg.norm(residual), 4*(u@f)/2/1000, np.mean(stress))
    if not both:
        return result
    # At +X on the bore, reflection across the y=0 symmetry plane
    # gives the same yy component on the missing half of the mesh.
    b = ids[0, 0, 0]
    if not np.allclose(mesh.p[:, b], [radius, 0, 0]):
        raise ValueError("Right probe is off target")
    near = [ids[1, 0, 0], ids[0, 1, 0], ids[0, 0, 1]]
    grad = (vectors[:, near] - vectors[:, [b]]) @ np.linalg.inv(mesh.p[:, near] - mesh.p[:, [b]])
    return (*result, lam*np.trace(grad)+2*mu*grad[1, 1])


if __name__ == "__main__":
    out = Path("artifacts/local/fea-readiness")
    out.mkdir(parents=True, exist_ok=True)
    with (out/"fitted.csv").open("w", newline="") as f:
        writer = csv.writer(f)
        writer.writerow(["refinement", "dof", "volume_mm3", "residual_N", "energy_J", "top_MPa"])
        for n in (1, 2, 3):
            row = lug(n)
            print(*row, flush=True)
            writer.writerow(row)
            f.flush()
