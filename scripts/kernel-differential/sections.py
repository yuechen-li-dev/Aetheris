"""Bounded cylinder sections. External observations are evidence, never an acceptance oracle."""
import argparse
import itertools
import json
import math
import subprocess
import tempfile
from xml.sax.saxutils import escape
from pathlib import Path
from run import adapter, REPO, HERE

from OCP.BRep import BRep_Tool
from OCP.BRepAlgoAPI import BRepAlgoAPI_Section
from OCP.BRepBuilderAPI import BRepBuilderAPI_MakeFace
from OCP.BRepAdaptor import BRepAdaptor_Curve
from OCP.gp import gp_Ax3, gp_Cylinder, gp_Pln, gp_Pnt, gp_Dir
from OCP.TopAbs import TopAbs_EDGE
from OCP.TopExp import TopExp_Explorer
from OCP.TopoDS import TopoDS

# Unit plane normal (x,0,z), signed plane offset, half height. Expected
# endpoints come from the analytic equation, independently of each kernel.
def pair(x, z):
    y = math.sqrt(25 - x*x)
    return [[x, s*y, t*z] for s in [-1,1] for t in [-1,1]]


def cases():
    yield 'cap', (0,1,2,8), 'closed', []
    yield 'reverse', (0,-1,-2,8), 'closed', []
    yield 'oblique', (.6,.8,1,8), 'closed', []
    yield 'clipped', (.8,.6,0,2), 'cross', [[-1.5*t,s*math.sqrt(22.75),2*t] for t in [-1,1] for s in [-1,1]]
    for d in (2, 4.99999, 5, 5.00001):
        yield f'axial-{d}', (1,0,d,8), 'cross' if d < 5 else 'touch' if d == 5 else 'none', pair(d,8) if d < 5 else []


def occt(x, z, d, height):
    tube = BRepBuilderAPI_MakeFace(gp_Cylinder(gp_Ax3(),5),0,math.tau,-height,height).Face()
    plane = BRepBuilderAPI_MakeFace(gp_Pln(gp_Ax3(gp_Pnt(x*d,0,z*d),gp_Dir(x,0,z),gp_Dir(0,1,0))),-20,20,-20,20).Face()
    op = BRepAlgoAPI_Section(tube,plane,False)
    op.ComputePCurveOn1(True)
    op.ComputePCurveOn2(True)
    op.Build()
    if not op.IsDone():
        raise ValueError('section failed')
    curves = []
    explorer = TopExp_Explorer(op.Shape(), TopAbs_EDGE)
    while explorer.More():
        edge = TopoDS.Edge_s(explorer.Current())
        curve = BRepAdaptor_Curve(edge)
        uv = [(BRep_Tool.Surface_s(face), BRep_Tool.CurveOnSurface_s(edge,face,0.,0.)) for face in (tube,plane)]
        samples = []
        for i in range(129):
            t = curve.FirstParameter() + (curve.LastParameter()-curve.FirstParameter())*i/128
            p = curve.Value(t)
            samples.append([*p.Coord(), *(p.Distance(face.Value(*trace.Value(t).Coord())) for face,trace in uv)])
        curves.append(samples)
        explorer.Next()
    return dict(classification='section edges', curves=curves)


def measure(data, params, expected, endpoints):
    x,z,d,h = params
    curves = data['curves']
    points = list(itertools.chain.from_iterable(curves))
    if any(not math.isfinite(n) for p in points for n in p):
        raise ValueError('nonfinite observation')
    lift = [max((p[j] for p in points),default=None) for j in (3,4)]
    residual = max((max(abs(math.hypot(a,b)-5), abs(x*a+z*c-d),abs(c)-h) for a,b,c,*_ in points),default=None)
    ends = [p[:3] for branch in curves for p in (branch[0],branch[-1])]
    error = None
    if expected == 'closed' and len(curves) == 1:
        error = math.dist(*ends)
        # A closed point or the wrong arc is not a full turn.
        winding = sum(math.atan2(a[0]*b[1]-a[1]*b[0],a[0]*b[0]+a[1]*b[1]) for a,b in zip(points,points[1:]))
        if abs(abs(winding)-math.tau) > 1e-6:
            raise ValueError('incomplete winding')
    if endpoints and len(ends) == len(endpoints):
        error = min(max(map(math.dist, ends, order)) for order in itertools.permutations(endpoints))
    if expected in ('touch','none'):
        if data['classification'] in ('dual-curves','section edges'):
            passed = None if expected == 'touch' else not curves
        else:
            passed = not curves and data['classification'] == ('TangentContact' if expected == 'touch' else 'NoIntersection')
    else:
        passed = error is not None and max(error,residual,*lift) <= 1e-7
    return dict(classification=data['classification'],branches=len(curves),ends=ends,endpointError=error,
                maximumLift=lift,maximumSupportOrTrimError=residual,accepted=passed)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--shapeit', type=Path, required=True)
    args = parser.parse_args()
    out = REPO / 'artifacts/local/k7'
    out.mkdir(exist_ok=True, parents=True)
    root = Path(tempfile.mkdtemp(dir=out))
    project = root/'Native.csproj'
    project.write_text(f"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
        <OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework>
        <EnableDefaultCompileItems>false</EnableDefaultCompileItems><DefineConstants>AETHERIS</DefineConstants>
        <ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup>
        <Compile Include="{escape(str(HERE/'Sections.cs'))}"/>
        <ProjectReference Include="{escape(str(REPO/'Aetheris.Surfacing/Aetheris.Surfacing.csproj'))}"/>
        </ItemGroup></Project>""")
    subprocess.run(['dotnet','build',project,'-c','Release','-v:q','-m:1','-nr:false'],check=True)
    probes = {'Aetheris':root/'bin/Release/net10.0/Native.dll',
              'CADability':adapter(root/'ca',source='Sections.cs'),
              'ShapeIt':adapter(root/'si',args.shapeit,'Sections.cs'), 'OCCT':None}
    rows = []
    for name, params, expected, ends in cases():
        for kernel, dll in probes.items():
            try:
                if dll:
                    raw = subprocess.check_output(['dotnet',dll,*map(str,params)],timeout=30,text=True,stderr=subprocess.STDOUT)
                    data = json.loads(raw.splitlines()[-1])
                else:
                    data = occt(*params)
                result = measure(data,params,expected,ends)
            except Exception as e:
                result = {'error':str(getattr(e,'output',None) or e)[:500], 'accepted':False}
            rows.append(dict(case=name,kernel=kernel,expected=expected,**result))
            print(name,kernel,result.get('branches'),result.get('maximumLift'),result.get('error','')[:60])
    (out/'sections.json').write_text(json.dumps(rows,indent=2,allow_nan=False))
    if any('error' in r for r in rows) or not all(r['accepted'] for r in rows if r['kernel']=='Aetheris'):
        raise SystemExit(1)


if __name__ == '__main__':
    main()
