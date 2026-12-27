using Aetheris.Continuum.Lattice;
using Aetheris.Continuum.Regions.Analytic;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

public static partial class LinearElasticSolver
{
    // One-way 3D submodel. Only the outer cylindrical trace is prescribed.
    // The two exposed caps and the bore must be traction-free.
    internal static IReadOnlyList<Measurement> RecoverBore(LinearElasticAnalysisIr a, LinearElasticAnalysisResult solved)
    {
        if(a.Mode!=AnalysisMode.ProductionSolid || a.Body.ContinuumRegion is not BlockWithCylindricalHoleRegion hole ||
            solved.Displacements.Count==0 || solved.StressProbes is not { Count:>0 } ||
            a.Loads.Any(l=>!Side(l.Region)) || a.Constraints.Any(c=>!Side(c.Region))) return [];
        bool Side(SemanticRegionBinding region)=>new[]{"+X","-X","+Y","-Y"}.Any(x=>region.Path==$"{a.Body.Id}.face({x})");
        var center=hole.HoleCenter;
        var bounds=hole.Bounds;
        var radius=hole.HoleRadius;
        double clearance=Math.Min(Math.Min(center.X-bounds.Min.X,bounds.Max.X-center.X),
                                  Math.Min(center.Y-bounds.Min.Y,bounds.Max.Y-center.Y));
        double outer=Math.Min(3*radius,.9*clearance);
        var size=a.Lattice.CellSize;
        // The transfer surface reads the corner nodes; a quadratic cell has more.
        bool Corner(Point3D p)=>On(p.X-bounds.Min.X,size.X)&&On(p.Y-bounds.Min.Y,size.Y)&&On(p.Z-bounds.Min.Z,size.Z);
        static bool On(double at,double step)=>Math.Abs(at/step-Math.Round(at/step))<1e-6;
        var lookup=solved.Displacements.Where(n=>Corner(n.Position)).ToDictionary(n=>(
            (int)Math.Round((n.Position.X-bounds.Min.X)/size.X),
            (int)Math.Round((n.Position.Y-bounds.Min.Y)/size.Y),
            (int)Math.Round((n.Position.Z-bounds.Min.Z)/size.Z)),n=>n.DisplacementMeters);
        Vector3D Sample(Point3D p)
        {
            var index=new CellIndex(Math.Clamp((int)((p.X-bounds.Min.X)/size.X),0,a.Lattice.CountX-1),
                Math.Clamp((int)((p.Y-bounds.Min.Y)/size.Y),0,a.Lattice.CountY-1),
                Math.Clamp((int)((p.Z-bounds.Min.Z)/size.Z),0,a.Lattice.CountZ-1));
            var (x,y,z)=Natural(a.Lattice.CellBounds(index),p);
            var u=Vector3D.Zero;
            int n=0;
            foreach(var key in CellNodeKeys(index))
            {
                if(!lookup.TryGetValue(key,out var value)) throw new InvalidOperationException("Outer trace intersects an inactive cell.");
                var (sx,sy,sz)=NaturalSigns[n++];
                u+=value*((1+sx*x)*(1+sy*y)*(1+sz*z)/8);
            }
            return u;
        }
        var mat=a.Materials.Single();
        double[] Ring(int nr,int nt,int nz) =>
            SolveAnnulus(hole,mat,outer,nr,nt,nz,Sample);
        double[]? coarse=null,fine=null,transfer=null;
        string? issue=null;
        if(outer-radius<1.5*Math.Max(size.X,size.Y)) issue="Insufficient material between the rim and the transfer surface. Refine the solid grid.";
        else try
        {
            coarse=Ring(12,72,4);
            fine=Ring(18,108,6);
            double primary=outer;
            outer=radius+.65*(primary-radius);
            transfer=Ring(18,108,6);
            outer=primary;
        }
        catch(InvalidOperationException ex) { issue=ex.Message; }
        return solved.StressProbes.Select(probe=>
        {
            int i=probe.Label=="hole-top"?0:1;

            double? Change(double[]? check)=>fine==null || check==null ? null :
                Math.Abs(fine[i]-check[i])/Math.Max(1e-3,Math.Abs(fine[i]));
            return new Measurement("recovered."+probe.Label,"Pa",fine?[i],
                $"Signed hoop from a free-bore 3D annulus. Outer trace radius {outer:G8} m. Radial × angular × axial grids 12 × 72 × 4 and 18 × 108 × 6. Coarse {coarse?[i]:G8} Pa. Inner transfer {transfer?[i]:G8} Pa.",
                probe.Position,issue,true,Change(coarse),Change(transfer));
        }).ToArray();
    }

    internal static double[] SolveAnnulus(BlockWithCylindricalHoleRegion hole,LinearElasticMaterialIr mat,
        double outer,int nr,int nt,int nz,Func<Point3D,Vector3D> sample)
    {
        var radius=hole.HoleRadius;
        var center=hole.HoleCenter;
        var bounds=hole.Bounds;
        var d=Constitutive(mat.YoungsModulusPascal,mat.PoissonRatio);
        int count=3*nr*nt*(nz+1);
        var matrix=new SparseSymmetricMatrix(count);
        var rhs=new double[count];
        double step=2*Math.PI/nt,h=hole.Height/nz;
        double R(int i)=>radius*Math.Pow(outer/radius,(double)i/nr);
        int Index(int i,int j,int k)=>3*((i*nt+(j+nt)%nt)*(nz+1)+k);
        int[] Indices(int i,int j,int k)=>NodeOffsets.Select(n=>Index(i+n.X,j+n.Y,k+n.Z)).ToArray();
        var boundary=new double[3*nt*(nz+1)];
        for(int j=0;j<nt;j++)
        for(int k=0;k<=nz;k++)
        {
            var (s,c)=Math.SinCos(j*step);
            var v=sample(new(center.X+outer*c,center.Y+outer*s,bounds.Min.Z+k*h));
            int off=Index(nr,j,k)-count;
            boundary[off]=v.X; boundary[off+1]=v.Y; boundary[off+2]=v.Z;
        }
        double[,] Gradient(int i,int j,double xi,double eta,double zeta)
        {
            double r=R(i)+(R(i+1)-R(i))*(xi+1)/2;
            var (s,c)=Math.SinCos((j+(eta+1)/2)*step);
            return BMatrix(new(new(0,0,0),new(R(i+1)-R(i),r*step,h)),xi,eta,zeta,c,s);
        }
        double g=1/Math.Sqrt(3);
        for(int i=0;i<nr;i++)
        for(int j=0;j<nt;j++)
        {
            var ke=new double[24,24];
            foreach(var (x,y,z) in NaturalSigns)
            {
                var b=Gradient(i,j,x*g,y*g,z*g);
                double dr=R(i+1)-R(i),weight=dr*(R(i)+dr*(1+x*g)/2)*step*h/8;
                AccumulateElasticity(ke,b,d,weight);
            }
            for(int k=0;k<nz;k++)
            {
                var ids=Indices(i,j,k);
                for(int row=0;row<24;row++)
                {
                    int u=ids[row/3]+row%3;
                    if(u>=count) continue;
                    for(int col=0;col<24;col++)
                    {
                        int v=ids[col/3]+col%3;
                        if(v<count) matrix.Add(u,v,ke[row,col]);
                        else rhs[u]-=ke[row,col]*boundary[v-count];
                    }
                }
            }
        }
        var (solution,info)=PreconditionedConjugateGradient.Solve(matrix,rhs,1e-9,3000);
        if(!info.Converged) throw new InvalidOperationException("Local stress solve did not converge.");
        // Average adjacent angular and thickness elements at the same station.
        // At the free wall eliminate radial strain using sigma_rr = 0.
        // The remaining two strains are tangential and axial.
        double Hoop(int station,int component)
        {
            const int i=0;
            double stress=0;
            for(int side=0;side<2;side++)
            for(int half=0;half<2;half++)
            {
                int j=station-side,k=nz/2-half;
                var ids=Indices(i,j,k);
                var b=Gradient(i,j,-1,2*side-1,2*half-1);
                double nu=mat.PoissonRatio,scale=mat.YoungsModulusPascal/(1-nu*nu);
                for(int col=0;col<24;col++)
                    stress+=scale*(b[component,col]+nu*b[2,col])*solution[ids[col/3]+col%3]/4;
            }
            return stress;
        }
        return [Hoop(nt/4,0),Hoop(0,1)];
    }
}
