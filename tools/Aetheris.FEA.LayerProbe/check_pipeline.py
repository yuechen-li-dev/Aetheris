"""Compare the Release CLI against all 12 --enrich --quick captures from the repo root."""
import csv
from itertools import product
import json
from pathlib import Path
import subprocess


def check(gap, depth, order, template, directory):
    capture = Path(f"artifacts/local/enrichment/quick/{gap}-0-{depth}-{order}.json")
    saved = json.loads(capture.read_text(encoding="utf-8-sig"))
    source = (template.replace("9.5mm", f"{10-gap}mm")
              .replace("Depth: 4", f"Depth: {depth}")
              .replace("Order: 5", f"Order: {order}"))
    trial = directory / f"trial-{gap}-{depth}-{order}.firmament"
    trial.write_text(source, encoding="utf-8")
    cli = "Aetheris.CLI/bin/Release/net10.0/aetheris.dll"
    result = subprocess.run(["dotnet", cli, "fea", str(trial), "--json"],
                            capture_output=True, text=True)
    if result.returncode:
        raise RuntimeError(f"{trial} failed\n{result.stdout[:1000]}\n{result.stderr[:1000]}")
    plate = json.loads(result.stdout)["layeredPlate"]

    def error(ref, field):
        return max(abs(a*1e6-b[field]) for a, b in zip(saved[ref], plate["rim"], strict=True))

    diff = error("surface", "topHoopPascal")
    base = error("y", "linearTopHoopPascal")
    delta = abs(plate["meanTipDisplacementMeters"]-saved["Tip"])
    if not (len(plate["rim"]) == 1440 and diff < 1 and base < 1 and delta < 1e-11):
        raise ValueError(f"{trial} disagrees with probe. Surface {diff} Pa, P1 {base} Pa, tip {delta} m")
    return gap, depth, order, plate["peakAbsoluteHoopPascal"]/1e6, diff, base, delta


if __name__ == "__main__":
    folder = Path("artifacts/local/layered-pipeline")
    folder.mkdir(exist_ok=True, parents=True)
    fixture = Path("fixtures/Canonical/FEA/layered-plate.firmament").read_text(encoding="utf-8-sig")
    with (folder/"comparison.csv").open("w", newline="", encoding="utf-8") as output:
        writer = csv.writer(output)
        writer.writerow(["gap_mm", "depth", "order", "peak_MPa", "maxPa", "baseMaxPa", "tipDelta_m"])
        for settings in product([0.5, 10], [3, 4], [3, 5, 7]):
            row = check(*settings, fixture, folder)
            writer.writerow(row)
            print(*row)
