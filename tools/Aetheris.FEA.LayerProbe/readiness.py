"""Replay user-facing analysis jobs against a Release CLI, from the repo root."""
import csv
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import subprocess
import time
import sys

FEA = Path("fixtures/Canonical/FEA")
OUT = Path("artifacts/local/fea-readiness")
CLI = ["dotnet", "Aetheris.CLI/bin/Release/net10.0/aetheris.dll"]


def cases():
    def fixture(name):
        return (FEA / (name + ".firmament")).read_text(encoding="utf-8-sig")

    def solid(source, grid):
        return source.replace("Mode: LayeredPlate", "").replace("MasterGrid: [40, 16]", f"Lattice: {grid}").replace(
            "Order: 5", "").replace("MaxSubdivisionDepth: 4", "")

    def refine(source, nx, ny, order):
        return source.replace("MasterGrid: [2, 2]", f"MasterGrid: [{nx}, {ny}]").replace("Order: 2", f"Order: {order}")

    shell = fixture("ExperimentalShell/flat-cantilever")
    strip = fixture("layered-plate")
    strip = (strip[:strip.index("    Modify")] + strip[strip.index("    Analysis"):]).replace(
        "40mm", "20mm").replace("1.6N", "-10N").replace("PerforatedCantilever", "Strip")
    for nx, ny, nz in [(12, 3, 1), (24, 5, 2), (48, 10, 3), (96, 12, 4)]:
        yield f"strip-solid-{nx}", solid(strip, [nx, ny, nz])
    for n in [4, 8, 16]:
        yield f"strip-shell-{n}", shell.replace("[4, 1]", f"[{n}, {n//4}]")
    for n in [10, 20, 40, 80]:
        yield f"strip-plate-{n}", strip.replace("[40, 16]", f"[{n}, {n//5}]")
    # Held-out stiffness decision. Change the thickness with all other inputs fixed.
    for h in [2.25, 2.5]:
        for n in [20, 40, 80]:
            yield f"resize-plate-{h}-{n}", strip.replace("[40, 16]", f"[{n}, {n//5}]").replace("2mm", f"{h}mm")
        yield f"resize-shell-{h}", shell.replace("[4, 1]", "[8, 2]").replace("2mm", f"{h}mm")
    yield "strip-native-shell", fixture("ExperimentalShell/native-flat-cantilever")
    beam = fixture("cantilever")
    for n in [2, 4, 8]:
        yield f"block-{n}", beam.replace("[12, 2, 2]", f"[{6*n}, {n}, {n}]")

    pull = Path("fixtures/InvestorPitch/loaded-plate-native.firmament").read_text(encoding="utf-8-sig")
    for n in [4, 8, 12, 16, 24]:
        yield f"lug-{n}", pull.replace("[24, 8, 4]", f"[{3*n}, {n}, 4]")
    yield "compression", pull.replace("1000N", "-1000N")
    yield "lug-bending", pull.replace("1000N, 0N, 0N", "0N, 0N, 100N")
    step = fixture("inline-step-cantilever").replace("../../../testdata/", "../../../../testdata/")
    for n in [1, 2, 3]:
        yield f"import-{n}", step.replace("[6, 4, 3]", f"[{6*n}, {4*n}, {3*n}]")

    for shape in ["native-l-bracket", "native-u-channel"]:
        part = fixture("ExperimentalShell/" + shape)
        for cells, order in [(2, 2), (4, 2), (2, 3), (4, 3)]:
            yield f"{shape}-{cells}-p{order}", refine(part, cells, cells, order)
    yield "gravity", fixture("ExperimentalShell/curved-body-force-shell")
    for gap in [5, 1.75, .35, .1]:
        for depth in [2, 3, 4]:
            yield f"rim-{gap}-{depth}", fixture("layered-plate").replace("9.5mm", f"{10-gap}mm").replace(
                "Depth: 4", f"Depth: {depth}")

    # Misuse and binding checks. Distinguish a mathematical solution from a meaningful setup.
    yield "misdirected-hole", fixture("layered-plate").replace("on: +Z", "on: +X")
    yield "blind", fixture("layered-plate").replace("ThroughAll", "Blind(1mm)")
    yield "second-hole", fixture("layered-plate").replace("Hole<Shaft> Opening", """Hole<Shaft> Extra {
            on: +Z
            center: Point2(30mm, 0mm)
            diameter: 4mm
            end: ThroughAll
        }
        Hole<Shaft> Opening""")
    yield "overload", strip.replace("-10N", "-500N")
    yield "thick-plate", strip.replace("20mm, 2mm", "20mm, 45mm")
    yield "off-axis", strip.replace("0N, 0N, -10N", "1N, 0N, -10N")
    yield "same-face", beam.replace("Beam.face(+X)", "Beam.face(-X)")
    yield "no-load", beam[:beam.index("        Force Tip")] + beam[beam.index("        Results"):]
    yield "free-translation", beam.replace("[X, Y, Z]", "[Y, Z]")
    yield "free-axial", beam.replace("[X, Y, Z]", "[X]").replace("0N, -100N, 0N", "100N, 0N, 0N")
    yield "split-clamp", beam.replace("[X, Y, Z]", "[X]").replace("Force Tip", """Fixed Guide {
            Region: Beam.face(-X)
            Components: [Y, Z]
        }
        Force Tip""")
    yield "double-clamp", beam.replace("Force Tip", """Fixed Second {
            Region: Beam.face(-X)
            Components: [X, Y, Z]
        }
        Force Tip""")
    yield "duplicate-load-id", beam.replace("Results:", """Force Tip {
            Region: Beam.face(+X)
            Vector: [0N, -10N, 0N]
        }
        Results:""")
    yield "missing-units", beam.replace("-100N", "-100")
    yield "axial", beam.replace("0N, -100N, 0N", "100N, 0N, 0N")
    yield "axial-exact", beam.replace("0N, -100N, 0N", "100N, 0N, 0N").replace(
        "Material: Standard.Materials.Aluminum.6061_T6", "Material Control { YoungsModulus: 70GPa\n PoissonRatio: 0 }")


def run(name, source):
    job = OUT / name
    job.mkdir(exist_ok=True)
    path = job / "part.firmament"
    path.write_text(source, encoding="utf-8")
    for old in ["fea.json", "stderr.txt"]:
        (job/old).unlink(missing_ok=True)
    start = time.perf_counter()
    try:
        p = subprocess.run([*CLI, "fea", str(path), "--json"], capture_output=True, encoding="utf-8", timeout=90)
    except subprocess.TimeoutExpired:
        return dict(case=name, status="timeout", seconds=90)
    elapsed = time.perf_counter() - start
    (job/"fea.json").write_text(p.stdout, encoding="utf-8")
    (job/"stderr.txt").write_text(p.stderr, encoding="utf-8")
    if not p.stdout.strip():
        return dict(case=name, status=f"no-json-{p.returncode}", seconds=elapsed)
    report = json.loads(p.stdout)
    if p.returncode:
        return dict(case=name, status=str(report.get("diagnostics", [{}])[0].get("code", "failed")), seconds=elapsed)
    plate = report.get("layeredPlate") or {}
    probes = report.get("stressProbes") or [{}]
    eq = report["equilibrium"]

    def units(value, factor):
        return None if value is None else value*factor

    return dict(case=name, status="ok", seconds=round(elapsed, 3), dof=report["system"]["degreesOfFreedom"],
                iterations=report["solver"]["iterations"], max_mm=units(report["maximumDisplacementMeters"], 1000),
                max_MPa=units(report["maximumVonMisesPascal"], 1e-6),
                applied_N=eq["appliedForceNewton"]["length"], residual_N=eq["residualNewton"]["length"],
                energy_J=(report.get("strainEnergy") or {}).get("algebraicJoule"),
                top_MPa=units(probes[0].get("hoopStressPascal"), 1e-6),
                kirsch_MPa=units(probes[0].get("kirschReferencePascal"), 1e-6),
                rim_MPa=units(plate.get("peakAbsoluteHoopPascal"), 1e-6),
                mean_tip_mm=units(plate.get("meanTipDisplacementMeters"), 1000))


def reuse_directory():
    """Use a private scratch directory to test attribution across successive jobs."""
    with TemporaryDirectory(dir=OUT) as scratch:
        folder = Path(scratch)

        def invoke(job):
            proc = subprocess.run([*CLI, "fea", str(OUT/job/"part.firmament"), "--out-dir", scratch, "--json"],
                                  capture_output=True, encoding="utf-8", timeout=90)
            return proc.returncode, json.loads(proc.stdout)

        code, first = invoke("lug-8")
        if code:
            raise RuntimeError(first.get("diagnostics"))
        deck = folder/"verification.inp"
        original = deck.read_bytes()
        code, second = invoke("strip-plate-40")
        if code:
            raise RuntimeError(second.get("diagnostics"))
        results = folder/"native-results.json"
        before = results.read_bytes()
        deck_retained = deck.exists() and original == deck.read_bytes()
        code, _ = invoke("blind")
        return {"first_deck": first["abaqus"], "second_mode": second["analysis"]["mode"],
                "previous_deck_still_present": deck_retained, "third_exit": code,
                "previous_results_still_present": results.exists() and results.read_bytes() == before}


if __name__ == "__main__":
    OUT.mkdir(exist_ok=True, parents=True)
    # Optional case prefixes run just one group and keep the full replay intact.
    filters = tuple(sys.argv[1:])
    target = "subset.csv" if filters else "jobs.csv"
    with (OUT/target).open("w", newline="", encoding="utf-8") as file:
        out = csv.DictWriter(file, fieldnames="case status seconds dof iterations max_mm max_MPa applied_N residual_N energy_J top_MPa kirsch_MPa rim_MPa mean_tip_mm".split())
        out.writeheader()
        for name, source in cases():
            if filters and not name.startswith(filters):
                continue
            row = run(name, source)
            out.writerow(row)
            file.flush()
            print(name, row["status"], flush=True)
    if not filters:
        (OUT/"reuse.json").write_text(json.dumps(reuse_directory(), indent=2), encoding="utf-8")
