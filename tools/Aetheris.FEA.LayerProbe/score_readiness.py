"""Evaluate the saved readiness replay. Screening thresholds are experiment choices.
A red check exits 1. An absent run, incomplete matrix or missing reference is an error.
"""
import csv
from html import escape
import json
from math import isclose
from readiness import OUT, cases


def score():
    table = {row["case"]: row for row in csv.DictReader((OUT/"jobs.csv").open())}
    if table.keys() != dict(cases()).keys():
        raise ValueError("Run the full readiness matrix first")
    fitted = list(csv.DictReader((OUT/"fitted.csv").open()))
    if len(fitted) != 3:
        raise ValueError("Run the independent reference through all three grids")
    reuse = json.loads((OUT/"reuse.json").read_text())
    checks = []

    def check(name, ok, detail):
        checks.append((name, "PASS" if ok else "HOLD", detail))

    def ok(name):
        return table[name]["status"] == "ok"

    def value(name, column):
        return float(table[name][column])

    def report(name):
        return json.loads((OUT/name/"fea.json").read_text(encoding="utf-8"))

    def near(a, b):
        return isclose(a, b, rel_tol=1e-6, abs_tol=1e-12)

    axial = "axial-exact"
    check("Axial patch", near(value(axial, "max_mm"), 100*120/(70000*400)) and
          near(value(axial, "max_MPa"), 100/400), "Zero Poisson ratio, exact extension and stress")
    for case in ["split-clamp", "double-clamp", "duplicate-load-id"]:
        # A split constraint is valid and must work. Redundant or ambiguous input may be refused.
        passed = case != "split-clamp" and table[case]["status"].startswith("fea-")
        message = table[case]["status"]
        if ok(case):
            residual = value(case, "residual_N")
            passed = residual < 1e-4 and near(value(case, "applied_N"), 110 if case=="duplicate-load-id" else 100)
            if case == "split-clamp":
                passed &= near(value(case, "max_mm"), value("block-2", "max_mm"))
            message = f"Residual {residual:.4g} N"
        check(case, passed, message)

    for name in ["free-axial", "free-translation", "same-face", "no-load", "overload"]:
        r = report(name)
        status = table[name]["status"]
        # A solved zero-response or extrapolation case needs an explicit explanation.
        flagged = bool(r.get("warnings") or r.get("diagnostics"))
        if name.startswith("free-"):
            passed = not ok(name) and ("rigid" in status or "constraint" in status)
        else:
            passed = flagged
        check(name, passed, "Requires a setup or validity diagnostic" if ok(name) else status)
    # Multiple openings are now supported. Require both resolved rims and occupied-area closure.
    plate = json.loads((OUT/"second-hole"/"fea.json").read_bytes()).get("layeredPlate") or {}
    names = {r.get("opening") for r in plate.get("rim", [])}
    check("second-hole", ok("second-hole") and names == {"Extra", "Opening"} and plate.get("relativeAreaError",1)<1e-8,
          "Both named openings resolved" if names == {"Extra","Opening"} else table["second-hole"]["status"])
    for case in ["blind", "misdirected-hole", "off-axis", "missing-units"]:
        check(case, table[case]["status"].startswith(("firmament-analysis-", "fea-", "layered-")),
              table[case]["status"])
    for name in ["compression", "lug-bending"]:
        kirsch = table[name]["kirsch_MPa"]
        check(name, ok(name) and (not kirsch or (name == "compression" and near(float(kirsch), -9.375))),
              f"Kirsch reference {kirsch or 'absent'} MPa")
    check("Package attribution", not reuse["previous_deck_still_present"] and reuse["third_exit"] != 0 and
          not reuse["previous_results_still_present"], "Solid → layered → rejected input in one directory")
    check("Deck approximation", bool(reuse["first_deck"]["diagnostics"]),
          "Expose the omitted cut cells in the machine-readable result")

    # For this straight strip, integrate the returned section moments over the full width.
    worst = 0
    for n in [10, 20, 40, 80]:
        sections = report(f"strip-plate-{n}")["layeredPlate"]["sections"]
        moments = {}
        for section in sections:
            x = section["midpointMeters"]["x"]
            moments[x] = moments.get(x, 0) + section["bending"]["xxNewton"]*.020/(n//5)
        if len(moments) != n or len(sections) != n*(n//5):
            raise ValueError("Incomplete section field")
        worst = max(worst, max(abs(m-10*(.1-x)) for x, m in moments.items()))
    check("Strip section moments", worst < 1e-6, f"Worst error {worst:.3g} N m over 150 sections")

    for thickness in [2, 2.25, 2.5]:
        plate = "strip-plate-" if thickness==2 else f"resize-plate-{thickness}-"
        shell = "strip-shell-16" if thickness==2 else f"resize-shell-{thickness}"
        # Uniform resultant, so 2U/F gives mean loaded end displacement for this linear case.
        u = abs(value(plate+"80", "mean_tip_mm"))
        previous = abs(value(plate+"40", "mean_tip_mm"))
        v = 200*value(shell, "energy_J")
        check(f"{thickness} mm strip", abs(previous/u-1)<.02 and abs(v/u-1)<.02 and (u<1)==(v<1),
              f"Mean tip {u:.4f} mm layered, {v:.4f} mm shell")
    for name in ["strip-solid-12", "strip-solid-96"]:
        displacement = value(name, "energy_J")*200
        check(name, abs(displacement/1.25-1)<.05, f"{displacement:.4f} mm vs 1.250 mm beam estimate")
    for name in ["lug-8", "lug-24"]:
        for metric, tol in [("energy_J", .02), ("top_MPa", .05)]:
            delta = value(name, metric)/float(fitted[-1][metric])-1
            check(f"{name} {metric}", abs(delta)<tol, f"{delta:+.2%} vs finest fitted 3D grid")
    for a, b, field, tol in [("import-2","import-3","max_MPa",.05),
                             ("native-l-bracket-2-p3","native-l-bracket-4-p3","max_mm",.02),
                             ("rim-0.1-3","rim-0.1-4","rim_MPa",.05)]:
        if ok(a) and ok(b):
            delta = value(b, field)/value(a, field)-1
            check(f"{b} {field}", abs(delta)<tol, f"{delta:+.2%} on refinement")
        else:
            check(b, False, "No refinement comparison")
    channel = [n for n in table if n.startswith("native-u-channel-")]
    check("Channel solver", all(map(ok, channel)), f"{sum(map(ok,channel))} of {len(channel)} solved")
    return checks, table


if __name__ == "__main__":
    checks, rows = score()
    held = sum(s == "HOLD" for _, s, _ in checks)
    with (OUT/"checks.csv").open("w", newline="", encoding="utf-8") as f:
        writer = csv.writer(f)
        writer.writerow(["check", "outcome", "detail"])
        writer.writerows(checks)
    with (OUT/"index.html").open("w", encoding="utf-8") as f:
        f.write("""<!doctype html><meta charset="utf-8"><title>Aetheris · FEA readiness</title>
<style>body{margin:4vw auto;padding:0 3%;max-width:1100px;background:#f9f8f4;color:#162f36;font:16px/1.5 system-ui}
h1,h2{letter-spacing:-.03em}table{border-collapse:collapse;width:100%;font-size:14px;font-variant-numeric:tabular-nums}
td,th{padding:7px 10px;text-align:left;border-bottom:1px solid #c7d3d0}th{background:#16353a;color:white;position:sticky;top:0}
tr:hover{background:white}.HOLD{color:#a13319}.PASS,a{color:#006552}summary{cursor:pointer;font-weight:bold}
p{max-width:75ch}a{text-underline-offset:3px}div{overflow:auto}b{color:#a13319}</style>
<h1>Aetheris · Static FEA</h1>""")
        f.write(f"<p><b>{held} checks on hold</b> out of {len(checks)}. The {len(rows)} jobs include deliberately invalid setups. "
                "These are screening criteria for this study. A passing row does not certify a design.</p>"
                "<p><a href='jobs.csv'>Run matrix</a> · <a href='fitted.csv'>Independent 3D reference</a> · "
                "<a href='reuse.json'>Package reuse</a> · <a href='#jobs'>All input files</a></p>"
                "<table><tr><th>Question</th><th>Result</th><th>Evidence</th></tr>")
        for name, status, detail in checks:
            f.write(f"<tr><td>{escape(name)}</td><td class='{status}'>{status}</td><td>{escape(detail)}</td></tr>")
        f.write("</table><h2 id='jobs'>CLI replay</h2><p>Select a job to read its Firmament source. "
                "Select a status to inspect the raw solver response. Values are absolute maxima except for the signed hole-top probe.</p>"
                "<div><table><tr><th>Job</th><th>CLI</th><th>DOF</th><th>mm</th><th>VM MPa</th>"
                "<th>Top MPa</th><th>Rim MPa</th><th>Residual N</th></tr>")
        for name, row in rows.items():
            label = row["status"]
            if label == "ok":
                result = json.loads((OUT/name/"fea.json").read_bytes())
                label = result.get("responseStatus", "ok")
            style = " class='HOLD'" if label == "review-required" else ""
            f.write(f"<tr><td><a href='{name}/part.firmament'>{name}</a></td>"
                    f"<td><a{style} href='{name}/fea.json'>{escape(label)}</a></td>")
            for key in ["dof", "max_mm", "max_MPa", "top_MPa", "rim_MPa", "residual_N"]:
                f.write("<td>" + (f"{float(row[key]):.5g}" if row[key] else "—") + "</td>")
            f.write("</tr>")
        f.write("</table></div>")
    print(f"{len(rows)} jobs, {held} holds across {len(checks)} checks")
    raise SystemExit(int(held>0))
