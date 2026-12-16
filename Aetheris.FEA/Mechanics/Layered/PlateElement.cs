using Aetheris.Sparse;

namespace Aetheris.FEA.Mechanics.Layered;

// Orthotropic principal axes aligned with the rectangle. SI, bottom to top, perfectly bonded.
internal readonly record struct Ply(double H, double Ex, double Ey, double NuXY, double Gxy, double Gxz, double Gyz)
{
    public static Ply Iso(double h, double e, double nu)
    {
        var g = e/(2*(1+nu));
        return new(h,e,e,nu,g,g,g);
    }
}

// Rectangular Reissner-Mindlin element. u(x,y,z) = (u0+z*bx, v0+z*by, w).
// Five unknowns per node independently of the number of section layers.
internal static class PlateElement
{
    internal static double[,] Section(Ply[] stack)
    {
        if (stack.Length==0) throw new ArgumentException("Missing layer");
        var c = new double[8,8];
        double a = -stack.Sum(p=>p.H)/2;
        foreach (var p in stack)
        {
            var d = 1-p.NuXY*p.NuXY*p.Ey/p.Ex;
            if (!double.IsFinite(p.H+p.Ex+p.Ey+p.Gxy+p.Gxz+p.Gyz+d) ||
                !(p.H>0 && p.Ex>0 && p.Ey>0 && p.Gxy>0 && p.Gxz>0 && p.Gyz>0 && d>0))
                throw new ArgumentException("Invalid ply or non-positive plane stress law");
            double b = a+p.H;
            double[,] q = {{p.Ex/d,p.NuXY*p.Ey/d,0},{p.NuXY*p.Ey/d,p.Ey/d,0},{0,0,p.Gxy}};
            for (int i=0;i<3;i++)
            for (int j=0;j<3;j++)
            {
                // Exact zeroth, first and second moments. Keep extension/bending coupling.
                double m = q[i,j]*p.H;
                c[i,j] += m;
                c[i,j+3] += m*(a+b)/2;
                c[i+3,j] += m*(a+b)/2;
                c[i+3,j+3] += m*(a*a+a*b+b*b)/3;
            }
            // First-order approximation only. No interlaminar stress prediction.
            c[6,6] += (5.0/6)*p.Gxz*p.H;
            c[7,7] += (5.0/6)*p.Gyz*p.H;
            a = b;
        }
        return c;
    }

    internal static double[,] Element(double dx, double dy, double[,] c, bool project,
        IEnumerable<(double R,double S,double Weight)>? rule=null)
    {
        var k = new double[20,20];
        double g = 1/Math.Sqrt(3);
        rule ??= [(-g,-g,1),(-g,g,1),(g,-g,1),(g,g,1)];
        foreach (var (r,s,weight) in rule)
        {
            var b = new double[8,20];
            for (int n=0;n<4;n++)
            {
                int i=5*n, x=2*(n%2)-1, y=2*(n/2)-1;
                double nx=x*(1+y*s)/(2*dx), ny=y*(1+x*r)/(2*dy);
                double shape=(1+x*r)*(1+y*s)/4;
                b[0,i]=nx; b[1,i+1]=ny; b[2,i]=ny; b[2,i+1]=nx;
                b[3,i+3]=nx; b[4,i+4]=ny; b[5,i+3]=ny; b[5,i+4]=nx;
                // For affine rectangles the x shear is linear in s only, y shear in r only.
                // Project rotations to match the gradients. Keep full 2x2 quadrature.
                b[6,i+2]=nx; b[6,i+3]=project ? (1+y*s)/4 : shape;
                b[7,i+2]=ny; b[7,i+4]=project ? (1+x*r)/4 : shape;
            }
            var cb=new double[8,20];
            for (int i=0;i<8;i++)
            for (int j=0;j<20;j++)
            for (int m=0;m<8;m++) cb[i,j]+=c[i,m]*b[m,j];
            for (int i=0;i<20;i++)
            for (int j=i;j<20;j++)
            {
                double v=0;
                for (int m=0;m<8;m++) v+=b[m,i]*cb[m,j];
                k[i,j]+=v*weight*dx*dy/4;
                k[j,i]=k[i,j];
            }
        }
        return k;
    }
}
