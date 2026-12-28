"""Replay actual Fusion translations. Only fixture creation requires ezdxf."""
import hashlib
import json
import math
import shutil
from pathlib import Path
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
DLL = Path(__file__).parent / "bin/Release/net10.0/Aetheris.Connectors.dll"


def run(*args, failure=None):
    result = subprocess.run(["dotnet", DLL, *args], capture_output=True, text=True)
    if (failure is None and result.returncode) or (
            failure is not None and (result.returncode == 0 or failure not in result.stderr)):
        raise AssertionError(result.stdout + result.stderr)
    return result.stdout.strip().splitlines()[-1] if not failure else None


def prepare(job, plate):
    from ezdxf.acis import api
    from ezdxf.render import forms
    mesh = forms.cube(center=True)
    mesh.scale(40, 26, 8)
    mesh.translate(6, 3, 0)
    lines = api.export_sat([api.body_from_mesh(mesh)], version=700)
    with tempfile.TemporaryDirectory(dir=ROOT / "artifacts/local") as tmp:
        mm, inch = Path(tmp) / "offset.sat", Path(tmp) / "inches.sat"
        for file, units in ((mm, "1"), (inch, "25.4")):
            lines[2] = units + " " + lines[2].split(maxsplit=1)[1]
            file.write_text("\n".join(lines) + "\n", encoding="ascii")
        run("prepare", job, mm, plate, inch)
    print("Run AetherisExchange in Fusion on", job / "request.json")


def verify(job):
    report = json.loads(Path(run("qualify", job)).read_bytes())
    removed = 72 * math.pi
    volume = 8320 - removed
    expected = [
        (8320, 3136, 6, 3, 0),
        (volume, 3136 + 30 * math.pi, -6 * removed / volume, -3 * removed / volume, 0),
        (8320 * 25.4**3, 3136 * 25.4**2, 152.4, 76.2, 0)
    ]
    for row, reference in zip(report["items"], expected, strict=True):
        measurements = row["evidence"]["reloaded"]
        actual = (measurements["volume"], measurements["area"], *measurements["centroid"])
        if not all(math.isclose(a, b, abs_tol=1e-7) for a, b in zip(actual, reference, strict=True)):
            raise AssertionError((actual, reference))
    print("PASS mm and inch SAT, drilled SMT, exact AP242 and FreeCAD")

    # Keep the real SMT translation. Corrupt one input at a time in disposable copies.
    with tempfile.TemporaryDirectory(dir=job) as tmp:
        root = Path(tmp)
        run("prepare", root / "bad", job / "1.step", failure="accepts .sat and .smt only")
        run("sample", root, failure="never overwritten")

        for key, failure in (
            ("requestSha256", "mismatched Fusion receipt"), ("index", "mismatched Fusion receipt"),
            ("source", "digest mismatch"), ("step", "digest mismatch"), ("mmPerUnit", "units disagree"),
            ("volume", "volume/area mismatch"), ("centroid", "centroid mismatch"),
            ("bounds", "bounds mismatch"), ("error", "translation refused")
        ):
            folder = root / key
            run("prepare", folder, job / "1.smt")
            receipt = json.loads((job / "fusion.json").read_bytes())
            receipt["requestSha256"] = hashlib.sha256((folder / "request.json").read_bytes()).hexdigest()
            item = receipt["items"][1]
            item["index"] = 0
            receipt["items"] = [item]
            (folder / "0.step").write_bytes((job / "1.step").read_bytes())
            if key == "requestSha256":
                receipt[key] = "stale"
            elif key in ("source", "step"):
                (folder / ("0.step" if key == "step" else "0.smt")).write_bytes(b"changed")
            elif key in ("mmPerUnit", "index"):
                item[key] = 1
            elif key == "error":
                item[key] = "translation refused"
            elif key == "volume":
                item["measured"][key] = 0
            else:
                item["measured"][key][0] *= -1
            (folder / "fusion.json").write_text(json.dumps(receipt), encoding="utf-8")
            run("qualify", folder, failure=failure)
            if list(folder.rglob("*.ap242.step")):
                raise AssertionError("Published failed case " + key)
            print("PASS rejected", key)

        batch = root / "partial"
        batch.mkdir()
        for name in ("request.json", "fusion.json", "0.sat", "0.step", "1.smt", "1.step", "2.sat", "2.step"):
            shutil.copyfile(job / name, batch / name)
        (batch / "1.step").write_bytes(b"changed")
        run("qualify", batch, failure="digest mismatch")
        outputs = sorted(p.name for p in batch.rglob("*.ap242.step"))
        if outputs != ["0.ap242.step", "2.ap242.step"]:
            raise AssertionError(outputs)
        print("PASS isolated a failed middle item in a three-file batch")


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "prepare":
        prepare(Path(sys.argv[2]), Path(sys.argv[3]))
    elif len(sys.argv) == 3 and sys.argv[1] == "verify":
        verify(Path(sys.argv[2]))
    else:
        raise SystemExit("prepare NEW_JOB PLATE.smt | verify TRANSLATED_JOB")
