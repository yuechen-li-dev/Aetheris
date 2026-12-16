using System.Diagnostics;

internal static partial class Perforated
{
    // Angles run counterclockwise from +X. Angles halfway between quarter degrees
    // avoid taking a one-sided derivative at the axial grid lines.
    const int Samples=1440;
    const double Nominal=6*(Force*L/2)/(W*H*H)/1e6;
    static double Angle(int i)=>(i+.5)*(2*Math.PI/Samples);

    readonly record struct Stress(double Hoop,double Radial,double TangentialStrainTimesE);

    sealed class RimRun(double gapMm,bool half=true,bool focus=false)
    {
        internal readonly double CenterY=W/2-Radius-gapMm/1000;
        internal readonly bool Half=half;
        internal readonly bool Focused=focus;
        internal Action<double[],RimRun>? CheckPlate;
        internal readonly Stress[] Top=new Stress[Samples];
        internal double[][]? Sections;
        internal readonly double[] Bending=new double[Samples];

        // Redistribute angular nodes only on free-edge sectors. Outer vertical
        // interfaces keep the same uniform sampling as the rectangular extensions.
        internal double Parameter(int side,double v)
        {
            if(!Focused || side%2==0) return v;
            double t=2*v-1;
            return .5+.5*t*(.35+.65*t*t);
        }

        private int SectorIndex(int n,double angle)
        {
            double position=(angle+Math.PI/4)*2/Math.PI;
            int side=(int)position%4;
            double fraction=position-Math.Floor(position);
            int j=0;
            while(j+1<n && Parameter(side,(j+1d)/n)<fraction) j++;
            return side*n+j;
        }

        // Resolve small strains onto the true circle tangent. Use the full constitutive
        // stress, even if the discrete free boundary has nonzero radial traction.
        static Stress Resolve(double ex,double ey,double ez,double gxy,double c,double s,bool plane)
        {
            double trace=plane?E*Nu/(1-Nu*Nu)*(ex+ey):Lambda*(ex+ey+ez);
            double et=s*s*ex+c*c*ey-c*s*gxy;
            return new((trace+2*Mu*et)/1e6,(trace+2*Mu*(ex+ey-et))/1e6,E*et/1e6);
        }

        internal void RecoverSolid(int n,int nz,List<Point> points,List<Brick> bricks,double[] u)
        {
            var sectors=bricks.Where(b=>b.RimIndex>=0).GroupBy(b=>b.RimIndex)
                .ToDictionary(g=>g.Key,g=>g.OrderBy(b=>points[b.Nodes[0]].Z).ToArray());
            if(sectors.Count!=4*n || sectors.Any(s=>s.Value.Length!=nz))
                throw new Exception("Incomplete fitted rim");
            var grad=new double[81];
            for(int i=0;i<Samples;i++)
            {
                double angle=Angle(i), c=Math.Cos(angle),s=Math.Sin(angle);
                var stack=sectors[SectorIndex(n,angle)];
                // Invert the quadratic boundary map on the ray at this physical angle.
                var ids=stack[0].Nodes;
                double lo=-1,hi=1;
                for(int it=0;it<45;it++)
                {
                    double mid=(lo+hi)/2,cross=0;
                    for(int j=0;j<3;j++)
                    {
                        var pt=points[ids[3*j]];
                        cross+=N(j,mid)*(c*(pt.Y-CenterY)-s*pt.X);
                    }
                    if(cross>0) hi=mid; else lo=mid;
                }
                double v=(lo+hi)/2;
                double px=0,py=0;
                for(int j=0;j<3;j++)
                {
                    var pt=points[ids[3*j]];
                    px+=N(j,v)*pt.X;
                    py+=N(j,v)*(pt.Y-CenterY);
                }
                if(Math.Abs(c*py-s*px)>1e-12 || Math.Abs(px*c+py*s-Radius)>1e-7)
                    throw new Exception($"Misregistered rim at {angle:R} rad, cross {c*py-s*px:R}, radius error {px*c+py*s-Radius:R}");
                Stress At(int[] nodes,double t)
                {
                    Gradients(points,nodes,-1,v,t,grad);
                    double ex=0,ey=0,ez=0,gxy=0;
                    for(int a=0;a<27;a++)
                    {
                        int k=3*nodes[a];
                        ex+=u[k]*grad[3*a];
                        ey+=u[k+1]*grad[3*a+1];
                        ez+=u[k+2]*grad[3*a+2];
                        gxy+=u[k]*grad[3*a+1]+u[k+1]*grad[3*a];
                    }
                    return Resolve(ex,ey,ez,gxy,c,s,false);
                }
                Top[i]=At(stack[^1].Nodes,1);
                // Equivalent surface stress from the section moment. Two Gauss
                // points integrate z times the quadratic stress exactly on each extrusion.
                double moment=0;
                for(int layer=0;layer<stack.Length;layer++)
                {
                    var b=stack[layer];
                    // Hoop stress is quadratic through each extruded brick.
                    // Retain both one-sided interface values, without averaging.
                    if(Sections!=null)
                        for(int j=0;j<3;j++) Sections[i][3*layer+j]=At(b.Nodes,j-1).Hoop;
                    double z0=points[b.Nodes[0]].Z,z1=points[b.Nodes[18]].Z;
                    for(int sign=-1;sign<=1;sign+=2)
                    {
                        double t=sign/Math.Sqrt(3),z=(z1+z0+t*(z1-z0))/2;
                        moment+=At(b.Nodes,t).Hoop*z*(z1-z0)/2;
                    }
                }
                Bending[i]=6*(Half?2:1)*moment/(H*H);
            }
        }

        internal void RecoverPlate(double[] xs,double[] ys,double[] u,int[] index)
        {
            int Node(int x,int y)=>5*(x*ys.Length+y);
            RecoverPlate(u,(_,x,y)=>{
                int ix=Array.FindLastIndex(xs,a=>a<=x),iy=Array.FindLastIndex(ys,a=>a<=y);
                var nodes=Enumerable.Range(0,4).Select(a=>Node(ix+a%2,iy+a/2)).ToArray();
                if(nodes.Any(k=>index[k]<0)) throw new Exception("Rim lacks active support");
                return (new Cell(xs[ix],ys[iy],xs[ix+1]-xs[ix],ys[iy+1]-ys[iy]),nodes);
            });
        }

        internal void RecoverPlate(double[] u,Func<int,double,double,(Cell Cell,int[] Nodes)> locate)
        {
            for(int i=0;i<Samples;i++)
            {
                double angle=Angle(i),c=Math.Cos(angle),s=Math.Sin(angle);
                double x=Radius*c,y=CenterY+Radius*s;
                var ((x0,y0,dx,dy),nodes)=locate(i,x,y);
                double r=2*(x-x0)/dx-1,v=2*(y-y0)/dy-1;
                Stress At(double z)
                {
                    double ex=0,ey=0,gxy=0;
                    for(int a=0;a<4;a++)
                    {
                        int k=nodes[a],sx=2*(a%2)-1,sy=2*(a/2)-1;
                        double nx=sx*(1+sy*v)/(2*dx),ny=sy*(1+sx*r)/(2*dy);
                        double ux=u[k]+z*u[k+3],uy=u[k+1]+z*u[k+4];
                        ex+=ux*nx;
                        ey+=uy*ny;
                        gxy+=ux*ny+uy*nx;
                    }
                    return Resolve(ex,ey,0,gxy,c,s,true);
                }
                Top[i]=At(H/2);
                Bending[i]=(Top[i].Hoop-At(-H/2).Hoop)/2;
            }
        }
    }

    internal static void RimStudy(string[] args)
    {
        const string folder="artifacts/local/rim";
        Directory.CreateDirectory(folder);
        bool refine=args.Contains("--refine-only");
        bool plates=args.Contains("plate"),solids=args.Contains("solid") || refine;
        bool center=args.Contains("center"),offset=args.Contains("offset");
        foreach(double gap in new double[]{10,6,4,2,1,.5})
        {
            if (center && gap!=10 || offset && gap==10) continue;
            var cy=W/2-Radius-gap/1000;
            if (cy<0 || cy+Radius>=W/2) throw new Exception("Invalid ligament");
            Compile(true,true,cy);
            void Save(string label,RimRun run,int dofs,double tip,double ms,double residual,double balance,
                double moment,double energy,double area,int steps=0,double directError=0,double stressError=0)
            {
                if(!(residual<1e-5 && balance<1e-5 && moment<1e-5 && energy<1e-5 && area<1e-5 &&
                    tip>0 && directError<1e-5 && stressError<1e-5 && run.Top.All(t=>double.IsFinite(t.Hoop+t.Radial+t.TangentialStrainTimesE))
                    && run.Bending.All(double.IsFinite)))
                    throw new Exception($"Rejected {gap} {label}: {tip} {residual} {balance} {moment} {energy} {area} {directError} {stressError}");
                using var csv=File.CreateText($"{folder}/{gap}-{label}.csv");
                csv.WriteLine("degrees,hoop_MPa,bending_MPa,radial_MPa,Eet_MPa");
                for (int i=0;i<Samples;i++)
                {
                    var t=run.Top[i];
                    csv.WriteLine($"{(i+.5)*360/Samples},{t.Hoop:G12},{run.Bending[i]:G12},{t.Radial:G12},{t.TangentialStrainTimesE:G12}");
                }
                var peak=Enumerable.Range(0,Samples).MaxBy(i=>Math.Abs(run.Top[i].Hoop));
                double max=Math.Abs(run.Top[peak].Hoop);
                string row=$"{gap},{label},{dofs},{ms:F3},{tip*1e6:F7},{max:F6},{max/Nominal:F6},{(peak+.5)*360/Samples},{run.Bending.Max(Math.Abs):F6},{residual:E4},{balance:E4},{moment:E4},{energy:E4},{area:E4},{steps},{directError:E4},{stressError:E4}";
                File.WriteAllText($"{folder}/{gap}-{label}.summary",row);
                Console.WriteLine(row);
            }
            if(!plates || solids)
            {
                foreach(var (n,nz,half,focus) in new[]{(12,1,true,false),(16,1,true,false),
                    (24,1,true,false),(16,2,true,false),(12,2,false,false),(24,2,true,false),(24,2,true,true),(32,2,true,true)})
                {
                    if (!half && gap!=10) continue;
                    if (focus && gap is not (10 or 1 or .5)) continue;
                    if (n==32 && gap==1) continue;
                    if (refine && n!=32) continue;
                    var run=new RimRun(gap,half,focus);
                    long start=Stopwatch.GetTimestamp();
                    var v=Solid(n,nz,true,run);
                    Save($"hex{n}x{nz}{(half?"h":"f")}{(focus?"-focus":"")}",run,v.Count,v.Tip,Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                        v.Residual,v.Balance,v.Moment,v.Energy,v.Area);
                }
            }
            if(!solids || plates)
            {
                foreach(int nx in new[]{40,80,160,320})
                foreach(var (px,py) in new[]{(0d,0d),(.5,.5),(.25,.375)})
                {
                    if(nx==320 && (gap is not (10 or .5) || px!=0)) continue;
                    var run=new RimRun(gap);
                    long start=Stopwatch.GetTimestamp();
                    var v=Sheet(nx,nx*2/5,px,py,true,1,true,run);
                    double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    var check=Direct(v.A,v.Rhs);
                    if (!(check.Residual<1e-5)) throw new Exception("CSparse residual");
                    var reference=new RimRun(gap);
                    run.CheckPlate!(check.X,reference);
                    double stressError=run.Top.Zip(reference.Top,(a,b)=>Math.Abs(a.Hoop-b.Hoop)).Max()
                        / reference.Top.Max(t=>Math.Abs(t.Hoop));
                    Save($"plate{nx}-{px}",run,v.A.RowCount,v.Tip,ms,v.Residual,v.Balance,v.Moment,
                        v.Energy,v.Area,v.Steps,Math.Abs(Dot(v.Rhs,check.X)/(v.Tip*Force)-1),stressError);
                }
            }
        }
    }
}
