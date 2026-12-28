"""Replay desktop translations. Only SAT fixture creation requires ezdxf."""
import hashlib
import json
import math
import os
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


def verify_parasolid(job):
    # No SOLIDWORKS calls here. Replay its actual output through both kernels.
    request = json.loads((job / "request.json").read_bytes())
    assert request["provider"] == "solidworks" and request["sample"]
    report = json.loads(Path(run("qualify", job)).read_bytes())
    assert report["passed"] and report["provider"] == "solidworks"
    assert [item["asset"]["format"] for item in report["items"]] == ["x_t", "x_b"]
    assert (job / "0.x_t").read_bytes() != (job / "1.x_b").read_bytes()
    for row in report["items"]:
        evidence = row["evidence"]
        assert evidence["seedCheck"]["shape"]["solids"] == 1
        for check in (evidence, evidence["seedCheck"]):
            for side in ("forward", "reverse"):
                data = check["boundaries"][side]
                assert data["maxMm"] <= 0.001 and data["faceSamples"] and data["edgeSamples"]
    print("PASS both formats against the seed and SOLIDWORKS STEP")

    with tempfile.TemporaryDirectory(dir=job) as tmp:
        copy = Path(tmp)
        for name in ("seed.step", "request.json", "solidworks.json", "0.x_t", "1.x_b", "0.step", "1.step"):
            shutil.copyfile(job / name, copy / name)
        (copy / "seed.step").write_bytes(b"changed")
        run("qualify", copy, failure="seed digest mismatch")
        shutil.copyfile(job / "seed.step", copy / "seed.step")
        receipt = json.loads((copy / "solidworks.json").read_bytes())
        receipt["items"][0]["mmPerUnit"] = 1
        receipt["items"][1]["measured"]["centroid"][0] += 1
        (copy / "solidworks.json").write_text(json.dumps(receipt), encoding="utf-8")
        run("qualify", copy, failure="measurements in metres")
        if list(copy.rglob("*.ap242.step")):
            raise AssertionError("Published a changed seed, wrong units or shifted centroid")
    print("PASS rejected changed reference, SI unit error and shifted centroid")


def query(*args, error=None, offline=False):
    cli = ROOT / "Aetheris.CLI/bin/Release/net10.0/aetheris.dll"
    env = os.environ.copy()
    if offline:
        env["AETHERIS_FREECAD_PYTHON"] = "interpreter-deliberately-unavailable"
    result = subprocess.run(["dotnet", cli, *args, "--json"], env=env, capture_output=True, text=True)
    if (result.returncode == 0) != (error is None):
        raise AssertionError(result.stdout + result.stderr)
    reply = json.loads(result.stdout)
    if error:
        assert any(d["code"] == error for d in reply["diagnostics"]), reply
    return reply


def verify_inventory(pair, fusion):
    """Use local, translated sample jobs. No CAD desktop calls or committed vendor files."""
    with tempfile.TemporaryDirectory(dir=ROOT / "artifacts/local") as tmp:
        folder = Path(tmp)
        for job, files in [(pair, ["0.x_t", "1.x_b"]), (fusion, ["0.sat", "1.smt", "2.sat"])]:
            for name in files:
                shutil.copyfile(job / name, folder / name)
        root = folder / "review.firmament"
        root.write_text(
            'Inventory Record Supplier { plate: Part = Parasolid("0.x_t") spare: Part = Parasolid("1.x_b") '
            'metric: Part = Acis("0.sat") drilled: Part = ShapeManager("1.smt") inch: Part = Acis("2.sat") }\n'
            'Model Review { units: mm InlinePart Source { from: Supplier.plate } }', encoding="utf-8")
        query("lock", root, error="firmament-cad-unlocked")
        locked = query("lock", root, "--exchange", pair, "--exchange", fusion)
        assert len(locked["parts"]) == 5
        lock = folder / "firmament.lock.toml"
        before = lock.read_bytes()
        query("lock", root, offline=True)
        assert before == lock.read_bytes()
        query("validate", root, "--locked", offline=True)
        query("build", root, "--locked", "--output", folder / "built.step", offline=True)
        volume = query("measure", root, offline=True)["volume"]["valueMm3"]
        assert abs(volume - (8320 - 72 * math.pi)) < 1e-7
        for alias in ["plate", "spare", "metric", "drilled", "inch"]:
            shape = query("interop", "inspect", f"{root}#Supplier.{alias}")["result"]
            assert shape["valid"] and shape["closed"] and shape["solids"] == 1
        gap = query("interop", "compare", f"{root}#Supplier.plate", f"{root}#Supplier.drilled")["result"]
        assert max(gap[d]["maxMm"] for d in ("forward", "reverse")) <= .001
        result = query("interop", "locate", f"{root}#Supplier.spare", "6", "5.9", "0")["result"]
        assert result["location"] == "Outside" and abs(result["distanceToBoundaryMm"] - .1) < 1e-7
        assert result["hits"][0]["surface"].endswith("Cylinder")
        (folder / "1.x_b").write_bytes(b"changed")
        query("lock", root, "--update", error="firmament-cad-stale", offline=True)
        shutil.copyfile(pair / "1.x_b", folder / "1.x_b")
        cache = next(folder.glob("cad-*.ap242.step"))
        cache.write_bytes(b"changed")
        query("validate", root, "--locked", error="firmament-cad-artifact-invalid", offline=True)
        assert before == lock.read_bytes()
        print("PASS five native bindings, offline replay, cross-host queries and stale-input rejection")


def verify_fit(pair, fusion):
    """Revise inputs in place. The assembly must check the new solids after an explicit lock refresh."""
    fixtures = ROOT / "fixtures/Regression/Assertions"
    source = (fixtures / "supplier-fit.firmasm").read_text(encoding="utf-8")
    shaft = (fixtures / "supplier-pin.firmament").read_text(encoding="utf-8")
    with tempfile.TemporaryDirectory(dir=ROOT / "artifacts/local") as tmp:
        folder = Path(tmp)
        root = folder / "supplier-fit.firmasm"
        root.write_text(source, encoding="utf-8")
        shutil.copyfile(pair / "0.x_t", folder / "plate.x_t")
        parts = folder / "revisions"
        parts.mkdir()
        for index, radius in enumerate([2.9, 2.98, 3.0, 3.1, 2.9]):
            pin = parts / "pin.firmament"
            pin.write_text(shaft.replace("2.9mm", f"{radius}mm"), encoding="utf-8")
            query("build", pin, "--output", folder / "pin.step")
            if index == 0:
                query("lock", root, "--exchange", pair)
                unresolved = query("validate", root, "--locked", offline=True, error="assembly-occt-unavailable")
                assert [r["status"] for r in unresolved["openCascadeAssertions"]] == ["Unresolved"] * 2
            else:
                query("validate", root, "--locked", error="firmament-lock-dependency-mismatch", offline=True)
                query("lock", root, "--update", offline=True)
            out = folder / f"fit-{index}.step"
            failure = "assembly-occt-interference" if radius > 3 else "assembly-occt-clearance" if radius > 2.95 else None
            reply = query("build", root, "--locked", "--output", out, error=failure)
            assert out.exists() == (failure is None)
            gap, clash = reply["openCascadeAssertions"]
            assert gap["status"] == ("Failed" if failure else "Passed")
            assert clash["status"] == ("Failed" if radius > 3 else "Passed")
            evidence = gap["measurement"]
            assert abs(evidence["distanceMm"] - max(0, 3 - radius)) < 1e-7
            assert abs(evidence["commonVolumeMm3"] - 8 * math.pi * max(0, radius ** 2 - 9)) < 1e-7
            print("PASS radius", radius, gap["status"], clash["status"], evidence["commonVolumeMm3"])

        root.write_text(source.replace("[6mm,", "[6.08mm,"), encoding="utf-8")
        moved = query("validate", root, "--locked", error="assembly-occt-clearance")
        assert abs(moved["openCascadeAssertions"][0]["measurement"]["distanceMm"] - .02) < 1e-7
        print("PASS placement-only revision")

        # The same SAT geometry with an inch instead of a millimetre as the file unit.
        native = folder / "native"
        native.mkdir()
        root = native / "fit.firmasm"
        root.write_text(source.replace('Parasolid("plate.x_t")', 'Acis("plate.sat")')
                        .replace("[6mm,", "[30mm,"), encoding="utf-8")
        shutil.copyfile(folder / "pin.step", native / "pin.step")
        shutil.copyfile(fusion / "0.sat", native / "plate.sat")
        query("lock", root, "--exchange", fusion)
        initial = query("validate", root, "--locked")
        assert abs(initial["openCascadeAssertions"][0]["measurement"]["distanceMm"] - 1.1) < 1e-7
        shutil.copyfile(fusion / "2.sat", native / "plate.sat")
        query("validate", root, "--locked", error="firmament-cad-stale", offline=True)
        query("lock", root, "--exchange", fusion, "--update")
        revised = query("validate", root, "--locked", error="assembly-occt-interference")
        assert abs(revised["openCascadeAssertions"][0]["measurement"]["commonVolumeMm3"] - 12 * math.pi * 2.9**2) < 1e-7
        print("PASS native SAT unit revision and full containment")


def verify_sweep():
    """No vendor session needed. Check a rotating roller against a replaced STEP stop."""
    def center_distance(t):
        return math.hypot(20 * math.cos(2 * math.pi * t) - 14.4, 20 * math.sin(2 * math.pi * t) - 19.2)

    # Even 60 Hz playback misses the 4.1 ms collision with the largest stop.
    assert min(center_distance(frame / 60) for frame in range(61)) > 4.01
    fixtures = ROOT / "fixtures/Regression/Assertions"
    source = (fixtures / "supplier-sweep.firmasm").read_text(encoding="utf-8")
    shaft = (fixtures / "supplier-pin.firmament").read_text(encoding="utf-8")
    work = ROOT / "artifacts/local"
    work.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=work) as tmp:
        folder = Path(tmp)
        root = folder / "sweep.firmasm"
        pin = folder / "parts/pin.firmament"
        pin.parent.mkdir()
        for index, radius in enumerate([2.9, 2.98, 3.01]):
            root.write_text(source, encoding="utf-8")
            pin.write_text(shaft.replace("2.9mm", f"{radius}mm"), encoding="utf-8")
            query("build", pin, "--output", folder / "pin.step")
            if index:
                query("validate", root, "--locked", error="firmament-lock-dependency-mismatch", offline=True)
            query("lock", root, "--update")
            out = folder / f"indexer-{index}.step"
            error = [None, "assembly-occt-clearance", "assembly-occt-interference"][index]
            result = query("build", root, "--output", out, "--locked", error=error)
            assert out.exists() == (error is None)
            fit, clash = result["openCascadeAssertions"]
            assert fit["status"] == ("Failed" if index else "Passed")
            assert clash["status"] == ("Failed" if index == 2 else "Passed")
            for check in (fit, clash):
                t = check["sweep"]["witnessSeconds"]
                d = center_distance(t)
                measurement = check["measurement"]
                assert abs(measurement["distanceMm"] - max(0, d - 1 - radius)) < 1e-6
                if check["status"] == "Passed":
                    assert (check["minimumMm"] or 0) <= check["sweep"]["clearanceLowerBoundMm"] <= 3 - radius + 1e-8
                if index == 2:
                    # Two circular segments times the 4 mm roller length.
                    x = (d*d + 1 - radius*radius) / (2*d)
                    area = math.acos(x) + radius**2 * math.acos((d-x)/radius) - d * math.sqrt(1-x*x)
                    assert abs(measurement["commonVolumeMm3"] - 4 * area) < 1e-6
            print("PASS", radius, fit["status"], clash["status"], t, measurement["commonVolumeMm3"])
        root.write_text(source.replace("during: Turn", ""), encoding="utf-8")
        rest = query("validate", root, "--locked")
        assert rest["openCascadeAssertions"][0]["measurement"]["distanceMm"] > 15
        slider = (source.replace("Revolute", "Prismatic").replace("Spin.angle", "Spin.translation")
                  .replace("14.4mm,19.2mm,-6mm", "20mm,0mm,20mm").replace("Linear", "Cosine")
                  .replace("360deg", "100mm").replace("0deg", "0mm"))
        root.write_text(slider, encoding="utf-8")
        moved = query("validate", root, "--locked", error="assembly-occt-interference")
        clash = moved["openCascadeAssertions"][1]
        t = clash["sweep"]["witnessSeconds"]
        z = 50 * (1 - math.cos(math.pi * t))
        depth = min(z + 2, 32) - max(z - 2, 20)
        assert depth > 0 and abs(clash["measurement"]["commonVolumeMm3"] - math.pi * depth) < 1e-6
        print("PASS cosine slider", t, clash["measurement"]["commonVolumeMm3"])


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "prepare":
        prepare(Path(sys.argv[2]), Path(sys.argv[3]))
    elif len(sys.argv) == 3 and sys.argv[1] == "verify":
        verify(Path(sys.argv[2]))
    elif len(sys.argv) == 3 and sys.argv[1] == "verify-parasolid":
        verify_parasolid(Path(sys.argv[2]))
    elif len(sys.argv) == 4 and sys.argv[1] == "verify-inventory":
        verify_inventory(Path(sys.argv[2]), Path(sys.argv[3]))
    elif len(sys.argv) == 4 and sys.argv[1] == "verify-fit":
        verify_fit(Path(sys.argv[2]), Path(sys.argv[3]))
    elif sys.argv[1:] == ["verify-sweep"]:
        verify_sweep()
    else:
        raise SystemExit("verify-sweep | verify-fit PAIR_JOB FUSION_JOB | verify-inventory PAIR_JOB FUSION_JOB | prepare NEW_JOB PLATE.smt | verify TRANSLATED_JOB | verify-parasolid PAIR_JOB")
