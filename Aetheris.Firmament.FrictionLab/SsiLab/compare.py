"""Opt-in SSI research. No downloads or product dependencies. See README.md."""
import argparse
import collections
import csv
import hashlib
import json
import math
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path
import subprocess
import sys
import tempfile
import warnings
from unittest.mock import patch

LAB = Path(__file__).resolve().parents[1]
ROOT = LAB.parent
# scx-ssi/tests/corpus/case.rs YANG_DATA, at ea04dffb
EXCLUDED = {"y23_appendix_ex2"} | {f"y23_t3_ex{i}_torus_ellipsoid" for i in range(1, 6)}
TOL = 1e-6


def digest(paths):
    h = hashlib.sha256()
    for path in sorted(paths):
        h.update(path.name.encode())
        h.update(hashlib.sha256(path.read_bytes()).digest())
    return h.hexdigest()


def scx_rows(table, ids):
    # Preserve SCX's own scoring, especially BAD CERT and the reason for a refusal.
    rows = {}
    for line in table.read_text(encoding="utf8").splitlines():
        fields = line.split()
        if not fields or fields[0] not in ids:
            continue
        key = fields[0]
        label = " ".join(fields[1:3]) if fields[1] in {"BAD", "WRONG"} else fields[1]
        if key in rows or label not in {"PASS", "INACCURATE", "INCOMPLETE", "WRONG TOPOLOGY",
                                       "BAD CERT", "REFUSED", "SETUP"}:
            raise ValueError(f"Unexpected SCX line: {line}")
        rows[key] = dict(verdict=label, reason=fields[2] if label == "REFUSED" else "")
    if rows.keys() != ids - EXCLUDED:
        raise ValueError(f"SCX case set mismatch: {set(rows) ^ (ids - EXCLUDED)}")
    rows.update({key: dict(verdict="EXCLUDED", reason="SCX YANG_DATA") for key in EXCLUDED})
    return rows


def finite_json(v):
    # An empty set has infinite distance from a nonempty one.
    if isinstance(v, dict):
        return {k: finite_json(x) for k, x in v.items()}
    if isinstance(v, (tuple, list)):
        return [finite_json(x) for x in v]
    if isinstance(v, float) and not math.isfinite(v):
        return str(v)
    return v


def checked_grade(score, case, out):
    # With only isolated points the upstream spatial hash picks a 1e-300 cell.
    # Keep its original verdict, then check it again with exact point distances.
    with warnings.catch_warnings(record=True) as notes:
        warnings.simplefilter("always", RuntimeWarning)
        result = score.score_case(case, out, 10 * TOL)
    if not notes:
        return result
    import numpy as np

    class PointCheck(score.PolySet):
        def __init__(self, polylines, points=(), cell=None):
            self.point_set = np.asarray(points) if len(points) and not len(polylines) else None
            super().__init__(polylines, points, 1 if self.point_set is not None else cell)

        def query(self, points):
            if self.point_set is None:
                return super().query(points)
            delta = np.atleast_2d(points)[:, None, :] - self.point_set
            return np.linalg.norm(delta, axis=2).min(axis=1)

    # Each worker runs a single scorer call at a time.
    with patch.object(score, "PolySet", PointCheck), warnings.catch_warnings():
        warnings.simplefilter("error", RuntimeWarning)
        check = score.score_case(case, out, 10 * TOL)
    result["warnings"] = sorted({str(note.message) for note in notes})
    result["direct_point_check"] = check["verdict"]
    if check["verdict"] != result["verdict"]:
        raise ValueError(f"Point check disagreement on {case['id']}")
    return result


def run_case(path, engine, binary, folder, scoring):
    if engine == "scx-fixed" and path.stem in EXCLUDED:
        return dict(verdict="EXCLUDED", reason="SCX YANG_DATA")
    if str(scoring) not in sys.path:
        sys.path.insert(0, str(scoring))
    import score
    raw = folder / path.name
    cmd = (["dotnet", binary, "ssi-case", path, raw] if engine == "aetheris" else
           [binary, path, raw] if engine == "scx-fixed" else
           [binary, "--ssi-case", path, "1e-6", engine, raw])
    try:
        subprocess.run(cmd, capture_output=True, check=True, timeout=300)
    except subprocess.CalledProcessError as exc:
        return dict(verdict="CRASH", reason=f"exit {exc.returncode}: {exc.stderr.decode(errors='replace')[-1200:]}")
    except subprocess.TimeoutExpired:
        return dict(verdict="TIMEOUT", reason="300 seconds")

    out = json.loads(raw.read_bytes())
    reason = " ".join([out.get("status_name") or str(out["status"]), *out.get("diagnostics", [])])
    if out.get("deferred"):
        return dict(verdict="UNSUPPORTED", reason=str(out["deferred"]))
    disposition = out.get("disposition", "answered" if out["status"] == 1000 else "refused")
    # The upstream scorer can pass an error if truth is empty. Never credit a refusal.
    if disposition != "answered":
        return dict(verdict=disposition.upper(), reason=reason)
    case = json.loads(path.read_bytes())
    result = checked_grade(score, case, out)
    result["reason"] = reason
    # Extra K7 diagnostic: the scorer checks distance to the other surface,
    # which by itself cannot catch an on-surface trace with the wrong parameter.
    errors = []
    for curve in out["curves"]:
        for side in ("s1_at_uv", "s2_at_uv"):
            if not curve.get(side):
                continue
            errors.append(max(math.dist(p, q) if p is not None and q is not None else math.inf
                              for p, q in zip(curve["xyz"], curve[side], strict=True)))
    result["max_lift"] = max(errors, default=None)
    return finite_json(result)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--corpus", required=True, type=Path, help="Trusted jyviko/ssi-corpus source tree")
    parser.add_argument("--goldens", type=Path, help="SolidCore goldens executable")
    parser.add_argument("--scx", type=Path, help="Native SCX strict SCX_SSI_OUT file")
    parser.add_argument("--sampled", type=Path, help="Optional SCX sampled fallback table")
    parser.add_argument("--scx-probe", type=Path, help="Independent fixed-tolerance SCX observer")
    parser.add_argument("--jobs", type=int, default=4)
    args = parser.parse_args()
    corpus = args.corpus.resolve()
    files = sorted((corpus / "cases/data").glob("*.json"))
    ids = {p.stem for p in files}
    if len(ids) != 119 or not EXCLUDED <= ids:
        parser.error("Expected the 119 cases at b04c8a6")

    base = ROOT / "artifacts/local/frictionlab/ssi"
    base.mkdir(parents=True, exist_ok=True)
    dest = Path(tempfile.mkdtemp(dir=base))
    print(dest, flush=True)
    families = {}
    for path in files:
        case = json.loads(path.read_bytes())
        if case["id"] != path.stem:
            raise ValueError(f"Case id mismatch: {path}")
        families[path.stem] = "/".join(sorted(s["type"] for s in case["surfaces"]))
    binary = LAB / "bin/Release/net10.0/Aetheris.Firmament.FrictionLab.dll"
    engines = {"aetheris": binary}
    if args.scx_probe:
        engines["scx-fixed"] = args.scx_probe.resolve()
    if args.goldens:
        engines.update({name: args.goldens.resolve() for name in ("solidcore-ssi", "ssi")})
    scores = {}
    for name, table in (("scx", args.scx), ("scx-sampled", args.sampled)):
        if table:
            scores[name] = scx_rows(table, ids)
            (dest / (name + ".txt")).write_bytes(table.read_bytes())
    for name, exe in engines.items():
        if not exe.is_file():
            raise FileNotFoundError(exe)
        (dest / name).mkdir()
        scores[name] = {}
    # Large, many-branch cases dominate scoring. Start them early across all engines.
    with ProcessPoolExecutor(max_workers=args.jobs) as pool:
        pending = {
            pool.submit(run_case, path, name, exe, dest / name, corpus / "scoring"): (name, path.stem)
            for path in sorted(files, key=lambda p: -p.stat().st_size)
            for name, exe in engines.items()
        }
        with (dest / "progress.jsonl").open("w", encoding="utf8") as progress:
            for future in as_completed(pending):
                name, key = pending[future]
                row = future.result()
                scores[name][key] = row
                print(json.dumps([name, key, row["verdict"]]), file=progress, flush=True)
                if len(scores[name]) == len(files):
                    print(name, collections.Counter(r["verdict"] for r in scores[name].values()), flush=True)
                    (dest / (name + ".json")).write_text(
                        json.dumps(scores[name], indent=2, sort_keys=True, allow_nan=False), encoding="utf8")

    summary = dict(tolerance=TOL, accuracy=10 * TOL, inputs=digest(files), scorer=digest((corpus / "scoring").glob("*.py")),
                   binaries={k: digest([v]) for k, v in engines.items()}, shared={}, full={})
    failures = 0
    with (dest / "cases.csv").open("w", encoding="utf8", newline="") as fp:
        writer = csv.writer(fp)
        writer.writerow(["id", "pair", *scores])
        for key in sorted(ids):
            writer.writerow([key, families[key], *(rows[key]["verdict"] for rows in scores.values())])
    for name, rows in scores.items():
        shared = collections.Counter(rows[key]["verdict"] for key in ids - EXCLUDED)
        print("shared", name, dict(shared))
        summary["shared"][name] = shared
        total = collections.Counter(r["verdict"] for r in rows.values())
        summary["full"][name] = total
        summary.setdefault("point_checks", {})[name] = sum("direct_point_check" in r for r in rows.values())
        failures += sum(total[k] for k in ("CRASH", "TIMEOUT", "SETUP"))
    (dest / "summary.json").write_text(json.dumps(summary, indent=2, sort_keys=True), encoding="utf8")
    return int(failures != 0)


if __name__ == "__main__":
    sys.exit(main())
