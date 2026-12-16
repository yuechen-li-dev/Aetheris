using System.Diagnostics;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;
using Aetheris.Sparse;

namespace Aetheris.FEA.Mechanics.Layered;

internal static class LayeredPlateSolver
{
    sealed class GridBudgetException(string message) : InvalidOperationException(message);
    const int RimStations = 1440;
    const int MaxLeaves = 12000;

    internal static LinearElasticAnalysisResult Solve(LinearElasticAnalysisIr analysis,MechanicsSolveOptions? options)
    {
        var errors = AnalysisIrValidator.Validate(analysis).ToList();
        if (errors.Any(d=>d.Severity==AnalysisDiagnosticSeverity.Error))
            return LinearElasticSolver.Failure(analysis,errors);
        options ??= new(RelativeResidualTolerance:1e-8,MaximumIterations:15000);
        if (options.DomainTransform != null || options.ExperimentalPreconditioner != null ||
            options.ExperimentalSymmetricEquilibration != null || options.MaximumIterations is <= 0 ||
            !(options.RelativeResidualTolerance is > 0 and < 1))
            return Fail("layered-options","Use a positive iteration budget, a tolerance between zero and one and the native plate frame with automatic diagonal scaling.");

        var start = Stopwatch.GetTimestamp();
        try { return Run(analysis,options); }
        catch (PlateSolveException ex)
        {
            var p = ex.Result;
            return Fail("layered-convergence",$"Plate PCG stopped with {p.Status} after {p.Iterations} iterations. Reduce refinement or increase the iteration limit.",
                double.IsFinite(p.FinalResidual+p.InitialResidual) ? Convergence(p,[],Stopwatch.GetElapsedTime(start)) : null);
        }
        catch (GridBudgetException ex) { return Fail("layered-grid-budget",ex.Message); }
        catch (InvalidOperationException ex) { return Fail("layered-numerics",ex.Message); }
        catch (ArithmeticException ex) { return Fail("layered-numerics",ex.Message); }

        LinearElasticAnalysisResult Fail(string code,string message,SolverConvergence? solver=null) =>
            LinearElasticSolver.Failure(analysis,[new(code,AnalysisDiagnosticSeverity.Error,message,analysis.Provenance)],solver);
    }

    static SolverConvergence Convergence(PcgResult p,IReadOnlyList<double> history,TimeSpan time) =>
        new(p.Converged,p.Iterations,p.InitialResidual,p.FinalResidual,history,time) { RecomputedResidual=p.FinalResidual };

    static LinearElasticAnalysisResult Run(LinearElasticAnalysisIr a,MechanicsSolveOptions options)
    {
        var clock = Stopwatch.StartNew();
        var settings = a.LayeredPlate!;
        var (ex,ey,_) = LayeredPlateAdmission.Frame(a);
        var region = a.Body.ContinuumRegion;
        var min = region.Bounds.Min;
        var max = region.Bounds.Max;
        double mx=(min.X+max.X)/2, my=(min.Y+max.Y)/2, mz=(min.Z+max.Z)/2;
        double length=ex!=0 ? max.X-min.X : max.Y-min.Y;
        double width=ex!=0 ? max.Y-min.Y : max.X-min.X;
        double h=max.Z-min.Z, area=width*h;
        Point3D Position(double x,double y,double z=0) => new(mx+ex*x-ey*y,my+ey*x+ex*y,mz+z);
        Vector3D Rotate(double x,double y,double z=0) => new(ex*x-ey*y,ey*x+ex*y,z);
        bool Wants(AnalysisResultField f) => a.RequestedFields.Contains(f);
        var load = a.Loads.Single();
        double force = load.VectorSi.Z * (load.Kind==BoundaryLoadKind.Traction ? area : 1);
        var mat = a.Materials.Single();
        double e=mat.YoungsModulusPascal, nu=mat.PoissonRatio;
        double cx=0,cy=0,radius=0;
        if (region is BlockWithCylindricalHoleRegion hole)
        {
            cx=(hole.HoleCenter.X-mx)*ex+(hole.HoleCenter.Y-my)*ey;
            cy=(hole.HoleCenter.Y-my)*ex-(hole.HoleCenter.X-mx)*ey;
            radius=hole.HoleRadius;
            if (!(radius>0 && Math.Abs(cx)+radius<length/2 && Math.Abs(cy)+radius<width/2))
                throw new InvalidOperationException("Leave a positive ligament around the through hole.");
        }
        var cuts=region is Geometry.PerforatedStock?a.Body.Openings.Select(o=>
        {
            var x=(o.Center.X-mx)*ex+(o.Center.Y-my)*ey;
            var y=(o.Center.Y-my)*ex-(o.Center.X-mx)*ey;
            var vertical=Math.Abs(o.HalfSpine.Y*ex-o.HalfSpine.X*ey)>0;
            return new PlateOpening(o.Name,x,y,o.Radius,o.HalfSpine.Length,vertical);
        }).ToArray():[];
        bool Inside(double x,double y) => cuts.Length==0?(x-cx)*(x-cx)+(y-cy)*(y-cy)>=radius*radius:
            !cuts.Any(o=>o.Contains(x,y));
        var model = new PlateModel(length,width,h,radius,e,nu,force,settings.Along,settings.Across);
        var mesh = new PlateMesh(model,options.ShiftPlateGrid ? .37 : 0,options.ShiftPlateGrid ? -.29 : 0) { Openings=cuts };
        var stations = new (double X,double Y,double C,double S)[RimStations*(cuts.Length>0?cuts.Length:radius>0?1:0)];
        for (int i=0;i<stations.Length;i++)
        {
            if(cuts.Length>0)
                stations[i]=cuts[i/RimStations].Station((i%RimStations+.5)/RimStations);
            else
            {
                var (s,c)=Math.SinCos((i+.5)*(2*Math.PI/RimStations));
                stations[i]=(cx+radius*c,cy+radius*s,c,s);
            }
        }
        // A straight wall can coincide exactly with a grid line. Choose its
        // material-side tile, evaluating all stresses at the unshifted station.
        double offset=1e-10*Math.Min(length/settings.Along,width/settings.Across);
        Tile RimCell(double x,double y,double c,double s)=>mesh.At(x+c*offset,y+s*offset);
        for (int level=0;level<settings.RimSplits && stations.Length>0;level++)
        {
            mesh.Split(stations.Select(p=>RimCell(p.X,p.Y,p.C,p.S)).ToHashSet());
            if (mesh.LeafCount>MaxLeaves)
                throw new GridBudgetException($"Plate exceeds {MaxLeaves} leaves. Reduce MasterGrid or MaxSubdivisionDepth.");
        }
        bool stress=Wants(AnalysisResultField.Stress), strain=Wants(AnalysisResultField.Strain);
        var warp = stress || strain ? new PlateMesh.Warpage(model,settings.Order) : null;
        var setup = clock.Elapsed;
        var v = mesh.Solve(cx,cy,(_,points)=>PlateIntegration.Pack(points,0),warp,options);
        double momentError=Math.Abs(v.RootMoment/(force*length)-1), workError=Math.Abs(v.InternalWork/v.Work-1);
        double energyError=Math.Abs(v.ElementWork/v.InternalWork-1);
        if (!(Math.Abs(v.Reaction/force+1)<1e-5 && momentError<1e-5 && workError<1e-5 &&
              energyError<1e-5 && v.AreaError<1e-8 && Math.Abs(v.Applied/force-1)<1e-9 &&
              Math.Abs(v.LoadFirstMoment/(force*width))<1e-9))
            throw new InvalidOperationException($"Plate balance check failed. Force {v.Reaction/force+1:G4}, moment {momentError:G4}, work {workError:G4}, energy {energyError:G4}, area {v.AreaError:G4}. Refine the grid or tighten the solver tolerance.");

        var displacements = new List<NodalDisplacement>();
        var sections = new List<PlateSection>();
        var fields = new List<CellFieldResult>();
        var rim = new List<RimStressSample>();
        if (Wants(AnalysisResultField.Displacement))
            for (int i=0;i<v.Locations.Length;i++)
            {
                var (x,y)=v.Locations[i];
                if (Inside(x,y)) displacements.Add(new(i,Position(x,y),Rotate(v.U[5*i],v.U[5*i+1],v.U[5*i+2])));
            }
        // Screen base bending even when output selection skips the second solve.
        double peakVonMises=0;
        if (warp!=null || mat.YieldStrengthPascal.HasValue)
        {
            var higher = new PlaneComponents[(settings.Order-1)/2];
            foreach (var (tile,nodes) in v.Nodes)
            {
                var cell=mesh.Bounds(tile);
                double x=cell.X+cell.Dx/2,y=cell.Y+cell.Dy/2;
                if (!Inside(x,y)) continue;
                var basis=LinearTop(model,v.U,cell,nodes,x,y);
                warp?.Stress(cell,nodes,x,y,higher);
                var top=basis;
                foreach (var term in higher) top=new(top.XX+term.XX,top.YY+term.YY,top.XY+term.XY);
                PlaneComponents World(PlaneComponents p) => ex!=0 ? p : new(p.YY,p.XX,-p.XY);
                var b=World(basis);
                if (stress) sections.Add(new(tile.I,tile.J,Position(x,y),new(b.XX*h*h/6,b.YY*h*h/6,b.XY*h*h/6)));
                var (xx,yy,xy)=World(top);
                double vm=Math.Sqrt(xx*xx-xx*yy+yy*yy+3*xy*xy);
                if (!double.IsFinite(vm)) throw new ArithmeticException("Non-finite plate surface stress.");
                peakVonMises=Math.Max(peakVonMises,vm);
                if (warp==null) continue;
                for (int side=-1;side<=1;side+=2)
                {
                    double scale=side/e;
                    var eps=new SymmetricTensor(scale*(xx-nu*yy),scale*(yy-nu*xx),-scale*nu*(xx+yy),scale*(1+nu)*xy,0,0);
                    var sigma=new SymmetricTensor(side*xx,side*yy,0,side*xy,0,0);
                    fields.Add(new(tile.I,tile.J,side,Position(x,y,side*h/2),eps,sigma,vm)
                        { Section=new(a.Body.Id,side,new(0,0,1),Rotate(1,0)) });
                }
            }
            if (warp!=null && fields.Count==0) throw new InvalidOperationException("No material cell centers. Refine MasterGrid.");
            if (stress && warp!=null) foreach (var (x,y,c,s) in stations)
            {
                var tile=RimCell(x,y,c,s);
                var cell=mesh.Bounds(tile);
                if (!v.Nodes.TryGetValue(tile,out var nodes))
                    throw new InvalidOperationException("The rim station has no supported cell. Refine the plate grid.");
                double linear=LinearTop(model,v.U,cell,nodes,x,y).Along(-s,c);
                warp.Stress(cell,nodes,x,y,higher);
                var coefficients=higher.Select(t=>t.Along(-s,c)).ToArray();
                double top=linear+coefficients.Sum();
                if (!double.IsFinite(top)) throw new ArithmeticException("Non-finite hoop stress.");
                rim.Add(new(Position(x,y),Rotate(-s,c),linear,coefficients,top,-top,linear*h*h/6)
                    { Opening=cuts.Length>0?cuts[rim.Count/RimStations].Name:a.Body.Openings.FirstOrDefault()?.Name });
            }
        }

        var applied=new Vector3D(0,0,v.Applied);
        var reaction=new Vector3D(0,0,v.Reaction);
        var tip=Position(length/2,0);
        Vector3D Moment(double f) => new(tip.Y*f,-tip.X*f,0);
        var integrated=Moment(v.Applied)+Rotate(v.LoadFirstMoment,0);
        var boundary=new BoundaryLoadEvidence(load.Id,load.Region.Path,load.Region.Path,load.Region.ExactBrepFaceId,
            area,v.LoadedWidth*h,new(0,0,force),applied,Moment(force),integrated,Math.Abs(force-v.Applied),
            (integrated-Moment(force)).Length,v.EdgeCount,2*v.EdgeCount,"Consistent uniform edge load on the full plate thickness");
        var diagnostics=new List<AnalysisDiagnostic>();
        var torque=AnalysisChecks.Arm(Position(-length/2,0)).Cross(reaction)+Rotate(v.RootTorsion,v.RootMoment);
        var equilibrium=AnalysisChecks.Balance(a,reaction,torque,[boundary],[],length,diagnostics);
        double travel=0;
        for(int i=0;i<v.Locations.Length;i++)
            if(Inside(v.Locations[i].X,v.Locations[i].Y)) travel=Math.Max(travel,Math.Abs(v.U[5*i+2]));
        AnalysisChecks.CheckRange(a,travel,length,peakVonMises,diagnostics);
        var evidence=new LayeredPlateEvidence("Experimental flat plate bending with one-way stress enrichment",
            Rotate(1,0),v.Nodes.Count,v.Slaves,v.AreaError,workError,v.RootMoment,momentError,
            Wants(AnalysisResultField.Displacement)?v.Work/force:null,
            warp==null?null:new(warp.Matrix.RowCount,warp.Matrix.Nonzeros,warp.Solver.Iterations,warp.Solver.RelativeResidual,warp.Runtime),
            sections,rim);
        var matrix=v.Matrix;
        var fractions=v.Fractions;
        var recovery=clock.Elapsed-setup-v.Assembly-v.Solve;
        long Bytes(CsrMatrix m) => 12L*m.Nonzeros+4L*(m.RowCount+1);
        var stats=Measure(matrix);
        return new LinearElasticAnalysisResult(a.Id,!diagnostics.Any(d=>d.Severity==AnalysisDiagnosticSeverity.Error),Convergence(v.Solver,v.History,v.Solve),displacements,
            strain && stress ? fields : [],Wants(AnalysisResultField.ReactionForce)?[new(a.Constraints[0].Id,reaction)]:[],
            equilibrium,
            new(matrix.RowCount,matrix.Nonzeros,stats.Asymmetry,true,true,Math.Abs(v.Applied),boundary.ResultantResidual,v.Cuts,
                RawDegreesOfFreedom:v.U.Length,ConstrainedDegreesOfFreedom:v.U.Length-5*v.Slaves-matrix.RowCount,AggregatedDegreesOfFreedom:5*v.Slaves,
                MinimumDiagonal:stats.MinD,MaximumDiagonal:stats.MaxD,DiagonalRatio:stats.MaxD/stats.MinD,
                MinimumRowNorm:stats.MinR,MaximumRowNorm:stats.MaxR,RowNormRatio:stats.MaxR/stats.MinR),
            new(fractions.Min(),fractions.Count(f=>f<.01),fractions.Count(f=>f<.05),fractions.Count(f=>f<.1),fractions),
            new(setup,TimeSpan.Zero,v.Assembly,TimeSpan.Zero,v.Solve,recovery,Bytes(matrix)+(warp==null?0:Bytes(warp.Matrix)),
                52L*displacements.Count+fields.Count*(36L+(strain?48:0)+(stress?56:0))+60L*sections.Count+rim.Count*(80L+8*((settings.Order-1)/2))),
            diagnostics,[boundary],
            StrainEnergy:Wants(AnalysisResultField.StrainEnergy)?new(v.InternalWork/2,v.ElementWork/2,Math.Abs(v.InternalWork-v.ElementWork)/2,energyError):null,
            StrainFields:strain?fields.Select(f=>new CellStrainResult(f.I,f.J,f.K,f.Position,f.Strain){Section=f.Section}).ToArray():[],
            StressFields:stress?fields.Select(f=>new CellStressResult(f.I,f.J,f.K,f.Position,f.StressPascal,f.VonMisesPascal){Section=f.Section}).ToArray():[])
            { LayeredPlate=evidence, ProbeValues=options.Probes.Select(Probe).ToArray() };

        double? Probe(DisplacementProbe probe)
        {
            var p=probe.PositionMeters;
            double x=(p.X-mx)*ex+(p.Y-my)*ey, y=(p.Y-my)*ex-(p.X-mx)*ey;
            if(Math.Abs(p.Z-mz)>1e-12 || Math.Abs(x)>length/2+1e-12 || Math.Abs(y)>width/2+1e-12 ||
                !region.Contains(p,1e-12)) return null;
            x=Math.Clamp(x,-length/2,Math.BitDecrement(length/2));
            y=Math.Clamp(y,-width/2,Math.BitDecrement(width/2));
            var tile=mesh.At(x,y);
            if(!v.Nodes.TryGetValue(tile,out var nodes)) return null;
            var (x0,y0,dx,dy)=mesh.Bounds(tile);
            double r=(x-x0)/dx,s=(y-y0)/dy;
            var u=Vector3D.Zero;
            for(int i=0;i<4;i++)
            {
                int k=nodes[i];
                u+=Rotate(v.U[k],v.U[k+1],v.U[k+2])*((i%2==1?r:1-r)*(i>=2?s:1-s));
            }
            return probe.Axis switch { DisplacementComponent.X=>u.X,DisplacementComponent.Y=>u.Y,_=>u.Z };
        }
    }

    static PlaneComponents LinearTop(PlateModel model,double[] u,Cell cell,int[] nodes,double x,double y)
    {
        var (x0,y0,dx,dy)=cell;
        double r=2*(x-x0)/dx-1,s=2*(y-y0)/dy-1,xx=0,yy=0,gamma=0;
        for (int a=0;a<4;a++)
        {
            int k=nodes[a],sx=2*(a%2)-1,sy=2*(a/2)-1;
            double nx=sx*(1+sy*s)/(2*dx),ny=sy*(1+sx*r)/(2*dy);
            xx+=nx*u[k+3];
            yy+=ny*u[k+4];
            gamma+=ny*u[k+3]+nx*u[k+4];
        }
        double factor=model.E*model.H/(2*(1-model.Nu*model.Nu));
        return new(factor*(xx+model.Nu*yy),factor*(yy+model.Nu*xx),factor*(1-model.Nu)*gamma/2);
    }

    static (double Asymmetry,double MinD,double MaxD,double MinR,double MaxR) Measure(CsrMatrix m)
    {
        double maximum=0,minD=double.MaxValue,maxD=0,minR=double.MaxValue,maxR=0;
        var rows=m.RowOffsets;
        for (int i=0;i<m.RowCount;i++)
        {
            double norm=0;
            for (int k=rows[i];k<rows[i+1];k++)
            {
                int j=m.ColumnIndices[k];
                double value=m.Values[k];
                norm+=value*value;
                if (i==j)
                {
                    minD=Math.Min(minD,value);
                    maxD=Math.Max(maxD,value);
                    continue;
                }
                int offset=m.ColumnIndices[rows[j]..rows[j+1]].BinarySearch(i);
                double opposite=offset<0?0:m.Values[rows[j]+offset];
                maximum=Math.Max(maximum,Math.Abs(value-opposite));
            }
            minR=Math.Min(minR,Math.Sqrt(norm));
            maxR=Math.Max(maxR,Math.Sqrt(norm));
        }
        return (maximum,minD,maxD,minR,maxR);
    }
}
