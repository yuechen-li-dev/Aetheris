internal static class Checks
{
    static void Require(bool ok,string name)
    {
        if (!ok) throw new Exception($"Plate check failed: {name}");
    }

    public static void Run()
    {
        double h=.002, e=200e9, length=.1, width=.02;
        var steel=Ply.Iso(h,e,0);
        var one=new[]{steel};
        var divided=Enumerable.Repeat(steel with { H=h/8 },8).ToArray();
        var p=Plate.Solve(length,width,12,3,one,1);
        var q=Plate.Solve(length,width,12,3,divided,1);
        Require(p.Sample.Success && q.Sample.Success && Math.Abs(p.Sample.W/q.Sample.W-1)<1e-7,"split invariant");
        Console.WriteLine($"8-way split difference {Math.Abs(p.Sample.W/q.Sample.W-1):G5}");
        // With nu=0 this uniform strip has exactly the Timoshenko solution.
        // Midpoint curvature integration gives a known 1/(4 n^2) relative bending shortfall.
        double bending=4*Math.Pow(length,3)/(e*width*Math.Pow(h,3));
        double shear=length/(width*h*(5.0/6)*steel.Gxz);
        Require(Math.Abs(p.Sample.W/(bending*(1-1.0/(4*12*12))+shear)-1)<1e-6,"strip compliance");

        var locked=Plate.Solve(length,width,12,3,one,1,false);
        Require(locked.Sample.Success && locked.Sample.W < p.Sample.W*.3,"locking control");
        // Apply the same axial resultant at the two faces and at the midplane.
        double axial=20;
        double momentTip = axial*h/2*length*length/(2*(e*width*Math.Pow(h,3)/12));
        foreach(double side in new[]{-1.0,0,1})
        {
            var r=Plate.Solve(length,width,12,3,one,0,axial:axial,offset:side*h/2);
            Console.WriteLine($"Offset {side*h*500:F1} mm: w={r.Sample.W*1e6:F6} um, u={r.Axial*1e6:F6} um");
            Require(r.Sample.Success && Math.Abs(r.Sample.W/momentTip+side)<1e-6 &&
                Math.Abs(r.Axial/(length*axial/(e*width*h))-1)<1e-6,"edge load first moment");
        }

        // A 3:1 two-ply section with zero Poisson coupling has neutral axis at +h/8.
        var pair=new[]{Ply.Iso(h/2,e/3,0),Ply.Iso(h/2,e,0)};
        var a=Plate.Solve(length,width,12,3,pair,0,axial:axial);
        var b=Plate.Solve(length,width,12,3,pair.Reverse().ToArray(),0,axial:axial);
        var neutral=Plate.Solve(length,width,12,3,pair,0,axial:axial,offset:h/8);
        double ei=width*e*Math.Pow(h,3)*(1.0/18-1.0/96);
        double expected=axial*(h/8)*length*length/(2*ei);
        Require(a.Sample.Success && b.Sample.Success && neutral.Sample.Success &&
            Math.Abs(a.Sample.W/expected-1)<1e-6 && Math.Abs(b.Sample.W/expected+1)<1e-6 &&
            Math.Abs(neutral.Sample.W/expected)<1e-6,"asymmetric stack and neutral axis");
        Console.WriteLine($"3:1 stack, reversed, load at neutral axis (um): {1e6*a.Sample.W:F6}, {1e6*b.Sample.W:F6}, {1e6*neutral.Sample.W:F6}");

        foreach (int ratio in new[]{10,100,200})
        {
            double t=length/ratio;
            var isotropic=Ply.Iso(t,e,.3);
            var ortho=new Ply(t,140e9,10e9,.28,5e9,4e9,3e9);
            foreach (var ply in new[]{isotropic,ortho,ortho with {
                Ex=ortho.Ey,Ey=ortho.Ex,NuXY=ortho.NuXY*ortho.Ey/ortho.Ex,Gxz=ortho.Gyz,Gyz=ortho.Gxz }})
            {
                // Simply supported sinusoidal pressure, single-mode continuum solution.
                const double ly=.06;
                double pressure=1e4*Math.Pow(t/.002,4);
                double reference=Navier(ply,length,ly,pressure);
                double last=double.PositiveInfinity;
                foreach (var n in new[]{4,8,16})
                {
                    var r=Plate.Solve(length,ly,n,n,[ply],0,sinePressure:pressure);
                    double err=r.Center/reference-1;
                    Console.WriteLine($"Navier L/t={ratio} Ex={ply.Ex/1e9} n={n} center={r.Center*1e6:F7} um ref={reference*1e6:F7} um error={err:P4} it={r.Sample.Iterations} R={r.Sample.Residual:G4}");
                    Require(r.Sample.Success && Math.Abs(err)<last,"Navier refinement");
                    last=Math.Abs(err);
                }
                Require(last<.025,"Navier refined accuracy");
            }
        }
    }

    // Exact 3x3 Fourier system for w=sin(kx)sin(ly) and compatible cosine rotations.
    // Independent of the element's section assembly. Evaluate bending energy + shear
    // after minimizing the two rotations at unit transverse amplitude.
    static double Navier(Ply p,double width,double height,double pressure)
    {
        double k=Math.PI/width, l=Math.PI/height;
        double i=Math.Pow(p.H,3)/12, f=i/(1-p.NuXY*p.NuXY*p.Ey/p.Ex);
        double xx=f*p.Ex*k*k+i*p.Gxy*l*l, yy=f*p.Ey*l*l+i*p.Gxy*k*k;
        double xy=(f*p.NuXY*p.Ey+i*p.Gxy)*k*l;
        double sx=p.Gxz*p.H*5/6, sy=p.Gyz*p.H*5/6;
        double det=(sx+xx)*(sy+yy)-xy*xy;
        double rx=((sy+yy)*sx*k-xy*sy*l)/det, ry=((sx+xx)*sy*l-xy*sx*k)/det;
        return pressure/(xx*rx*rx+yy*ry*ry+2*xy*rx*ry+sx*(k-rx)*(k-rx)+sy*(l-ry)*(l-ry));
    }
}
