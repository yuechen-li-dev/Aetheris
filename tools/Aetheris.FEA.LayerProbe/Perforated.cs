using System.Diagnostics;
using Aetheris.Continuum.Lattice;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Sparse;
using CSparse.Double.Factorization;

internal static partial class Perforated
{
    const double L=.100, W=.040, H=.002, Radius=.010, Force=1.6, E=200e9, Nu=.3;
    const string Folder="artifacts/local/perforated";
    internal static void Run(string[] args)
    {
        Directory.CreateDirectory(Folder);
        var cases = new[] { "cut", "plate", "solid" };
        foreach (string kind in cases)
        {
            if (cases.Any(args.Contains) && !args.Contains(kind)) continue;
            using var csv = File.CreateText($"{Folder}/{kind}.csv");
            csv.AutoFlush=true;
            void Emit(string line) { Console.WriteLine(line); csv.WriteLine(line); }
            Emit("method,grid,hole,dof,total_ms,iterations,tip_um,cs_um,cs_ms,residual,cs_residual,force_error,energy_error,cuts,leaves,area_error,moment_error,stress_MPa,status");
            foreach (bool hole in new[] {false,true})
            {
                var shell=Compile(hole,true);
                if (kind=="cut")
                {
                    var lattice=Compile(hole,false);
                    foreach (var (nx,ny,nz) in new[]{(10,4,1),(20,8,2),(21,9,2),(40,16,2)})
                    {
                        var ir=lattice with { Lattice=new LatticeSpec(lattice.Body.ContinuumRegion.Bounds,nx,ny,nz) };
                        Existing(Emit,ir,hole,"lattice",$"{nx}x{ny}x{nz}");
                    }
                    foreach (var (nx,ny,p,depth) in new[]{(4,2,2,2),(5,3,2,2),(8,4,2,2),(4,2,3,1),(4,2,3,2),(8,4,3,2),(10,4,3,2)})
                    {
                        if (!hole && (nx==5 || depth==1 || (nx>=8 && p==3))) continue;
                        var ir=shell with { ExperimentalShell=shell.ExperimentalShell! with {
                            MasterCellsR=nx, MasterCellsS=ny, PolynomialOrder=p, MaxSubdivisionDepth=depth } };
                        Existing(Emit,ir,hole,"shell",$"{nx}x{ny}p{p}d{depth}");
                    }
                }
                else if (kind=="plate") Plates(Emit,hole);
                else Solids(Emit,hole);
            }
        }
    }

    static partial void Plates(Action<string> emit,bool hole);
    static partial void Solids(Action<string> emit,bool hole);

    static LinearElasticAnalysisIr Compile(bool hole,bool shell,double centerY=0)
    {
        var path=Path.GetFullPath("fixtures/Canonical/FEA/ExperimentalShell/perforated-cantilever.firmament");
        string source=File.ReadAllText(path);
        if (centerY!=0)
            source=source.Replace("center: Point2(0mm, 0mm)",$"center: Point2(0mm, {centerY*1000:0.########}mm)");
        if (!hole) source=source[..source.IndexOf("    Modify",StringComparison.Ordinal)]
            +source[source.IndexOf("    Analysis",StringComparison.Ordinal)..];
        if (!shell)
        {
            string[] settings=["Mode:","Thickness:","MasterGrid:","Order:","AlphaFictitious:","MaxSubdivisionDepth:"];
            source=string.Join("\n",source.Split('\n').Where(s=>!settings.Any(k=>s.TrimStart().StartsWith(k))));
        }
        var result=FirmamentAnalysisCompiler.Compile(source,path,Path.GetDirectoryName(path));
        if (!result.IsSuccess) throw new Exception(string.Join(" / ",result.Diagnostics.Select(d=>d.Message)));
        var ir=result.Analysis!;
        var region=ir.Body.ContinuumRegion;
        var box=region.Bounds;
        if (Math.Abs(box.Max.X-box.Min.X-L)+Math.Abs(box.Max.Y-box.Min.Y-W)+Math.Abs(box.Max.Z-box.Min.Z-H)>1e-12 ||
            ir.Materials.Single().YoungsModulusPascal!=E || ir.Materials.Single().PoissonRatio!=Nu ||
            ir.Loads.Single().VectorSi.Z!=Force || ir.Constraints.Single().Region.Path!="Plate.face(-X)" ||
            hole!=(region is BlockWithCylindricalHoleRegion) ||
            region is BlockWithCylindricalHoleRegion b && Math.Abs(b.HoleRadius-Radius)+
                Math.Abs(b.HoleCenter.X-box.Min.X-L/2)+Math.Abs(b.HoleCenter.Y-box.Min.Y-W/2-centerY)>1e-12)
            throw new Exception($"Benchmark input mismatch {region.GetType()} {ir.Constraints.Single().Region.Path}");
        return ir;
    }

    static double Dot(double[] a,double[] b)
    {
        double s=0;
        for(int i=0;i<a.Length;i++) s+=a[i]*b[i];
        return s;
    }

    static double Residual(CsrMatrix a,double[] x,double[] rhs)
    {
        var r=new double[x.Length];
        a.Multiply(x,r);
        for(int i=0;i<r.Length;i++) r[i]-=rhs[i];
        return Math.Sqrt(Dot(r,r)/Dot(rhs,rhs));
    }

    static (double[] X,double Ms,double Residual) Direct(CsrMatrix a,double[] rhs,int[]? permutation=null)
    {
        long t=Stopwatch.GetTimestamp();
        // Full symmetric storage. Reading rows as columns transposes A.
        var cs=new CSparse.Double.SparseMatrix(a.RowCount,a.ColumnCount,a.Values.ToArray(),
            a.ColumnIndices.ToArray(),a.RowOffsets.ToArray());
        var factor=permutation==null?CSparse.Double.Factorization.SparseCholesky.Create(cs,CSparse.ColumnOrdering.MinimumDegreeAtPlusA)
            :CSparse.Double.Factorization.SparseCholesky.Create(cs,permutation);
        var x=new double[rhs.Length];
        factor.Solve(rhs,x);
        return (x,Stopwatch.GetElapsedTime(t).TotalMilliseconds,Residual(a,x,rhs));
    }

    static void Existing(Action<string> emit,LinearElasticAnalysisIr ir,bool hole,string method,string grid)
    {
        CsrMatrix? a=null;
        double[] rhs=[], x=[];
        var options=new MechanicsSolveOptions(RelativeResidualTolerance:1e-8,MaximumIterations:10000)
        {
            ObserveSolve=(matrix,b,u)=>{ a=matrix; rhs=b.ToArray(); x=u.ToArray(); }
        };
        var runs=new List<(double Time,LinearElasticAnalysisResult Result)>();
        for (int i=0;i<4;i++)
        {
            long t=Stopwatch.GetTimestamp();
            var r=LinearElasticSolver.Solve(ir,options);
            if (i!=0) runs.Add((Stopwatch.GetElapsedTime(t).TotalMilliseconds,r));
            if (!r.IsSuccess)
                throw new Exception($"{method} {grid} failed: "+string.Join(" / ",r.Diagnostics.Select(d=>d.Message)));
        }
        if (a==null || runs.Count==0)
            throw new Exception($"No successful replay for {method} {grid}");
        var (ms,v)=runs.OrderBy(r=>r.Time).ElementAt(1);
        if (runs.Any(run=>run.Result.StrainEnergy!.AlgebraicJoule!=v.StrainEnergy!.AlgebraicJoule))
            throw new Exception("Nonrepeatable solver response");
        var direct=Direct(a,rhs);
        var residual=Residual(a,x,rhs);
        double tip=Dot(x,rhs)/Force,cs=Dot(direct.X,rhs)/Force;
        double energy=Math.Abs(2*v.StrainEnergy!.AlgebraicJoule/(Force*tip)-1);
        double balance=v.Equilibrium.ResidualNewton.Length/Force;
        if (Math.Abs(v.Equilibrium.AppliedForceNewton.Z/Force-1)>1e-8 || !(v.StrainEnergy.RelativeResidual<1e-5))
            throw new Exception($"Force or energy mismatch {v.Equilibrium} {v.StrainEnergy}");
        var status=Check(tip,cs,residual,direct.Residual,balance,energy);
        emit($"{method},{grid},{hole},{a.RowCount},{ms:F4},{v.Solver.Iterations},{tip*1e6:F7},{cs*1e6:F7},{direct.Ms:F4},{residual:E4},{direct.Residual:E4},{balance:E4},{energy:E4},{v.ExperimentalShell?.CutCells??v.System.CutCells},{v.ExperimentalShell?.CutSubcellCount},,,,{status}");
    }

    static string Check(double tip,double cs,double r,double dr,double balance,double energy)
    {
        if (!(tip>0 && dr<1e-5 && Math.Abs(tip/cs-1)<1e-5 && r<1e-5 && balance<1e-5 && energy<1e-5))
            throw new Exception($"Verification failed {tip} {cs} {r} {dr} {balance} {energy}");
        return r>1e-8 ? "residual-drift" : "ok";
    }
}
