"""Optional four-kernel replay. See README.md. Python 3.10+ and the .NET 10 SDK."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import math
from pathlib import Path
import subprocess
import sys
import tempfile
from xml.sax.saxutils import escape

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
FIXTURES = REPO / "fixtures/Regression/Region"


def cases():
    points = [[3, 3, 3], [7, 7, 7], [7, 7, 9.5], [7, 7, 5], [1, 1, 1], [11, 5, 5]]
    for name, volume, shells, material in [
        ("A", 992, 2, "0111"), ("B", 992, 2, "1011"), ("Pocket", 996, 1, "1101"),
        ("A-Pocket", 988, 2, "0101"), ("Pocket-A", 988, 2, "0101"),
        ("A-B", 984, 3, "0011"), ("B-A", 984, 3, "0011"),
        ("Through", 960, 1, "1000"), ("A-Through", 952, 2, "0000"),
        ("Through-A", 952, 2, "0000")
    ]:
        yield name, dict(cuts=name.split("-"), points=points, volume=volume,
                         shells=shells, material=material + "10")
    for x in [10.999, 11, 11.001]:
        d = x - 10
        cap = math.acos(d) - d * math.sqrt(1 - d*d) if d < 1 else 0
        yield f"touch-{x}", dict(cuts=["Tangent"], x=x, volume=1000 - 10*cap, shells=1,
                                points=points + [[9.9995, 5, 5]], material="111110" + str(int(x >= 11)))
    for r in [4.9975, 4.99999, 4.999999, 4.9999997, 4.9999999, 5,
              5.0000001, 5.0000003, 5.000001, 5.00001, 5.0025]:
        a, b = sorted((5, r))
        # Rectangle sections with y = a sin(t), independent of surface intersections.
        n = 32768
        h = math.pi / (2*n)

        def section(i):
            x = a * math.cos(i*h)
            weight = 1 if i in (0, n) else 2 if i % 2 == 0 else 4
            return weight * x*x * math.sqrt((b-a)*(b+a) + x*x)
        volume = 2000/3 if a == b else 8*h/3 * math.fsum(map(section, range(n+1)))
        yield f"cross-{r}", dict(cuts=[], radius=r, volume=volume, shells=1,
                                points=[[0, 0, 0], [3, 1, 2], [6, 1, 0], [0, 0, 6]], material="1100")


def source(case):
    if not case["cuts"]:
        template = (FIXTURES / "crossed-cylinders.firmament").read_text()
        return template + f'\nModel Probe = CrossedCylinders<otherRadius: {case["radius"]}mm>\n'
    template = (FIXTURES / "cut-sequence.firmament").read_text()
    expr = "Layout.Stock"
    for tool in case["cuts"]:
        expr = f"Except({expr}, Layout.{tool})"
    return template.replace("Except(Except(Layout.Stock, Layout.A), Layout.Pocket)", expr).replace(
        "origin: [11mm,", f'origin: [{case.get("x", 11)}mm,')


def adapter(directory, shapeit=None, source="Probe.cs"):
    directory.mkdir()
    dependency = '<PackageReference Include="CADability" Version="[2.1.0]" />'
    if shapeit:
        dependency = f"""<Reference Include="CADability"><HintPath>{escape(str(shapeit.resolve()))}</HintPath></Reference>
        <PackageReference Include="MathNet.Numerics.Signed" Version="5.0.0" />
        <PackageReference Include="StbImageSharp" Version="2.30.15" />"""
    project = directory / "Probe.csproj"
    project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
      <ImplicitUsings>enable</ImplicitUsings><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
      </PropertyGroup><ItemGroup><Compile Include="{escape(str(HERE / source))}"/>
      {dependency}</ItemGroup></Project>""")
    subprocess.run(["dotnet", "build", project, "-c", "Release", "-v:q",
                    "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false"], check=True)
    return directory / "bin/Release/net10.0/Probe.dll"


def run(command, log, timeout=60):
    with log.open("wb") as stream:
        try:
            return subprocess.run(command, stdout=stream, stderr=subprocess.STDOUT, timeout=timeout).returncode
        except subprocess.TimeoutExpired:
            stream.write(b"\nTimed out\n")
            return -1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cli", type=Path, required=True)
    parser.add_argument("--shapeit", type=Path, required=True, help="ShapeIt's CADability.dll")
    parser.add_argument("--freecad-python", type=Path, required=True)
    parser.add_argument("--out", type=Path, default=REPO / "artifacts/local/kernel-differential")
    args = parser.parse_args()
    for path in [args.cli, args.shapeit, args.freecad_python]:
        if not path.is_file():
            parser.error(f"Missing dependency: {path}")
    args.out.mkdir(exist_ok=True, parents=True)
    root = Path(tempfile.mkdtemp(dir=args.out.resolve(), prefix="run-"))
    print(root, flush=True)
    probes = {"cadability": adapter(root/"ca"), "shapeit": adapter(root/"si", args.shapeit)}
    def compare(item):
        name, case = item
        folder = root / name
        folder.mkdir()
        spec = folder / "case.json"
        spec.write_text(json.dumps(case))
        model = folder / "model.firmament"
        model.write_text(source(case))
        codes = {}
        codes["build"] = run([args.cli, "build", model, "--out", folder/"aetheris.step", "--json"], folder/"build.json")
        codes["measure"] = run([args.cli, "measure", model, "--json"], folder/"aetheris.json")
        for key, dll in probes.items():
            codes[key] = run(["dotnet", dll, folder/key, spec], folder/(key + ".log"))
        (folder / "exit.json").write_text(json.dumps(codes))
        print(name, codes, flush=True)
    # Bound concurrency. Each CAD kernel can use multiple threads itself.
    with ThreadPoolExecutor(max_workers=2) as pool:
        list(pool.map(compare, cases()))
    subprocess.run([args.freecad_python, HERE/"check.py", root], check=True)
    subprocess.run([sys.executable, HERE/"adaptive.py", root], check=True)


if __name__ == "__main__":
    main()
