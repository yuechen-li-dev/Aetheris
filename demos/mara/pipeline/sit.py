"""Hair was planted on the bust. This carries any point near the nape along with the skin that moved when the neck was seated."""
import numpy as np, pathlib
from scipy.spatial import cKDTree
_d = pathlib.Path(__file__).parent; _H = np.load(_d/'l_head.npz')['v']; _k = _H[:, 1] < 160
_D = (np.load(_d/'body/bodyA.npz')['V'] - _H)[_k]; _t = cKDTree(_H[_k]); _w = _H[_k][:, 1] > 146; _D = _D*_w[:, None]
def sit(x):
    p = np.asarray(x, float).reshape(-1, 3); d, i = _t.query(p, k=4); w = 1/(d + .05); w /= w.sum(1)[:, None]
    return (p + (_D[i]*w[..., None]).sum(1)*(p[:, 1] < 160)[:, None]).reshape(np.shape(x))
