using Aetheris.Sparse;

namespace Aetheris.FEA.Mechanics.Layered;

internal readonly record struct Tile(int I,int J,int Size);
internal sealed record PlateModel(double L,double W,double H,double Radius,double E,double Nu,double Force,int Nx,int Ny);

// Keep dyadic addresses exact even on a phase-shifted grid. Void leaves
// participate in neighbor lookup and balancing but have no stiffness.
internal sealed partial class PlateMesh(PlateModel data,double px=0,double py=0)
{
    internal int LeafCount => leaves.Count;
    const int Unit=128;
    readonly PlateIntegration circle=new(data.Radius);
    int Nx=>data.Nx;
    int Ny=>data.Ny;
    double L=>data.L;
    double W=>data.W;
    double H=>data.H;
    double Force=>data.Force;
    double Radius=>data.Radius;
    double E=>data.E;
    double Nu=>data.Nu;
    readonly double[] xs=Axis(data.Nx,data.L,px),ys=Axis(data.Ny,data.W,py);
    readonly HashSet<Tile> leaves=new(from i in Enumerable.Range(0,data.Nx)
                                     from j in Enumerable.Range(0,data.Ny)
                                     select new Tile(i*Unit,j*Unit,Unit));
    static double[] Axis(int n,double span,double phase)
    {
        double Grid(int i)=>span*((i+(i==0 || i==n?0:phase))/n-.5);
        var axis=new double[n*Unit+1];
        for(int i=0;i<n;i++)
        for(int k=0;k<Unit;k++) axis[i*Unit+k]=Grid(i)+(Grid(i+1)-Grid(i))*k/Unit;
        axis[^1]=Grid(n);
        return axis;
    }

    Tile Find(int i,int j)
    {
        for(int h=1;h<=Unit;h*=2)
        {
            var t=new Tile(i/h*h,j/h*h,h);
            if(leaves.Contains(t)) return t;
        }
        throw new InvalidOperationException($"Missing leaf at {i},{j}");
    }
    static int Bin(double[] axis,double v)
    {
        int i=Array.BinarySearch(axis,v);
        return i>=0?i:~i-1;
    }
    internal Tile At(double x,double y)=>Find(Bin(xs,x),Bin(ys,y));
    internal Cell Bounds(Tile t)=>new(xs[t.I],ys[t.J],xs[t.I+t.Size]-xs[t.I],ys[t.J+t.Size]-ys[t.J]);
    IEnumerable<Tile> Neighbors(Tile t)
    {
        // With 2:1 balance, each side sees at most two neighbors.
        int[] offsets=[-1,0,t.Size-1,t.Size];
        foreach(int a in offsets)
        foreach(int b in offsets)
        {
            int i=t.I+a,j=t.J+b;
            if((a<0 || a>=t.Size || b<0 || b>=t.Size) &&
                i>=0 && j>=0 && i<Nx*Unit && j<Ny*Unit) yield return Find(i,j);
        }
    }

    internal int Split(HashSet<Tile> marked)
    {
        if(marked.Any(t=>t.Size==1)) return 0;
        // Include one buffer around stresses of interest, then recursively
        // balance at corners too so a slave never depends on another slave.
        foreach(var t in marked.ToArray())
            foreach(var b in Neighbors(t)) if(b.Size>=t.Size) marked.Add(b);
        var queue=new Queue<Tile>(marked);
        while(queue.TryDequeue(out var t))
            foreach(var b in Neighbors(t))
                if(b.Size>t.Size && marked.Add(b)) queue.Enqueue(b);
        foreach(var t in marked)
        {
            int h=t.Size/2;
            if(!leaves.Remove(t) || h==0) throw new InvalidOperationException("Invalid split");
            for(int a=0;a<4;a++) leaves.Add(new(t.I+a%2*h,t.J+a/2*h,h));
        }
        return marked.Count;
    }

    internal readonly record struct Term(int Dof,double Weight);

    // Match the projected shear on both half edges. For w' + beta
    // constant, integrating the linear rotation to h/2 gives this offset.
    internal static Term[] Tie(int a,int b,int component,int rotation,double h)
        =>component==2 ? [new(a+2,.5),new(b+2,.5),new(a+rotation,-h/8),new(b+rotation,h/8)]
                       : [new(a+component,.5),new(b+component,.5)];

    internal delegate List<(double R,double S,double Weight)> Integrator(Cell cell,List<(double R,double S,double Weight)> rule);
    internal sealed record State(CsrMatrix Matrix,double[] Rhs,PcgResult Solver,double[] U,
        Func<double[],double[]> Expand,Dictionary<Tile,int[]> Nodes,(double X,double Y)[] Locations,
        double Work,double InternalWork,double Reaction,double RootMoment,double RootTorsion,double AreaError,int Cuts,
        int Slaves,double[] Fractions,TimeSpan Assembly,TimeSpan Solve,
        double ElementWork,double Applied,double LoadedWidth,double LoadFirstMoment,int EdgeCount,IReadOnlyList<double> History);

    internal State Solve(double cx,double cy,Integrator? sampling=null,Warpage? warpage=null,MechanicsSolveOptions? options=null)
    {
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var fractions=new List<double>();
        int Key(int i,int j)=>i*ys.Length+j;
        int[] Corners(Tile t)=>[Key(t.I,t.J),Key(t.I+t.Size,t.J),Key(t.I,t.J+t.Size),Key(t.I+t.Size,t.J+t.Size)];
        var elements=new Dictionary<Tile,(int[] Nodes,double[,] Ke)>();
        var section=PlateElement.Section([Ply.Iso(H,E,Nu)]);
        var regular=new Dictionary<(int,int,int),double[,]>();
        double area=0;
        int cuts=0;
        foreach(var t in leaves.OrderBy(t=>t.I).ThenBy(t=>t.J))
        {
            var (x,y,dx,dy)=Bounds(t);
            var rule=Rule(t,cx,cy);
            if(rule is {Count:0}) continue;
            if(rule!=null && sampling!=null) rule=sampling(new(x-cx,y-cy,dx,dy),rule);
            fractions.Add(rule==null?1:rule.Sum(p=>p.Weight)/4);
            double[,] ke;
            if(rule!=null)
            {
                cuts++;
                area+=rule.Sum(p=>p.Weight)*dx*dy/4;
                ke=PlateElement.Element(dx,dy,section,true,rule);
            }
            else
            {
                area+=dx*dy;
                // Only the outer base intervals differ from the interior.
                static int Band(int i,int n)=>i<Unit?0:i>=(n-1)*Unit?2:1;
                var key=(Band(t.I,Nx),Band(t.J,Ny),t.Size);
                if(!regular.TryGetValue(key,out var cached))
                    regular[key]=cached=PlateElement.Element(dx,dy,section,true);
                ke=cached;
            }
            elements[t]=(Corners(t),ke);
        }

        var corners=elements.Values.SelectMany(e=>e.Nodes).ToHashSet();
        var ties=new Dictionary<int,(int A,int B,int Rot,double H)>();
        void Edge(int a,int b,int rot,double h)
        {
            int m=(a+b)/2;
            if(corners.Contains(m)) ties.Add(m,(a,b,rot,h));
        }
        foreach(var (t,(nodes,_)) in elements)
        {
            if(t.Size==1) continue;
            var (_,_,dx,dy)=Bounds(t);
            Edge(nodes[0],nodes[1],3,dx); Edge(nodes[2],nodes[3],3,dx);
            Edge(nodes[0],nodes[2],4,dy); Edge(nodes[1],nodes[3],4,dy);
        }
        var masters=corners.Except(ties.Keys).Order().ToArray();
        var ids=masters.Concat(ties.Keys).Select((key,i)=>(key,i)).ToDictionary(p=>p.key,p=>5*p.i);
        var prolong=new Term[5*corners.Count][];
        int size=5*masters.Length;
        for(int i=0;i<size;i++) prolong[i]=[new(i,1)];
        foreach(var (m,(a,b,rot,h)) in ties)
        {
            if(ids[a]>=size || ids[b]>=size) throw new InvalidOperationException("Unbalanced mesh");
            for(int d=0;d<5;d++) prolong[ids[m]+d]=Tie(ids[a],ids[b],d,rot,h);
        }
        var k=new SparseBuilder(size,size);
        var load=new double[size];
        double applied=0,loadedWidth=0,firstMoment=0;
        int edgeCount=0;
        var map=new Term[20][];
        foreach(var (t,(nodes,ke)) in elements)
        {
            for(int a=0;a<4;a++) nodes[a]=ids[nodes[a]];
            for(int a=0;a<20;a++) map[a]=prolong[nodes[a/5]+a%5];
            // Assemble P^T K P and P^T f before clamping.
            for(int a=0;a<20;a++)
            for(int b=0;b<20;b++)
            {
                if(ke[a,b]==0) continue;
                foreach(var r in map[a])
                foreach(var c in map[b]) k.Add(r.Dof,c.Dof,ke[a,b]*(r.Weight*c.Weight));
            }
            if(t.I+t.Size==Nx*Unit)
            {
                double f=Force*Bounds(t).Dy/(2*W);
                loadedWidth+=Bounds(t).Dy;
                applied+=2*f;
                firstMoment+=f*(ys[t.J]+ys[t.J+t.Size]);
                edgeCount++;
                foreach(var r in map[7]) load[r.Dof]+=r.Weight*f;
                foreach(var r in map[17]) load[r.Dof]+=r.Weight*f;
            }
        }
        int firstFree=5*masters.Count(m=>m<ys.Length);
        var assembly=clock.Elapsed;
        var history=new List<double>();
        var (matrix,rhs,xsol,solved,u,_,scale,active)=PlateSystem.SolvePlateSystem(k,load,firstFree,options,history);
        if(active.Length!=size-firstFree) throw new InvalidOperationException("Inactive master");
        var solveTime=clock.Elapsed-assembly;
        double[] Expand(double[] free)
        {
            var all=new double[prolong.Length];
            for(int i=0;i<active.Length;i++) all[active[i]]=free[i]*scale[active[i]];
            for(int i=size;i<all.Length;i++)
                foreach(var r in prolong[i]) all[i]+=r.Weight*all[r.Dof];
            return all;
        }
        var all=Expand(xsol);
        // Integrate element energy before reduction, independently of the assembled matrix.
        double elementWork=0;
        foreach(var (nodes,ke) in elements.Values)
            for(int i=0;i<20;i++)
            for(int j=0;j<20;j++)
                elementWork+=all[nodes[i/5]+i%5]*ke[i,j]*all[nodes[j/5]+j%5];
        var nodesByTile=elements.ToDictionary(pair=>pair.Key,pair=>pair.Value.Nodes);
        warpage?.Recover(this,cx,cy,nodesByTile,prolong,all,masters.Length,firstFree/5,options);
        var forces=new double[size];
        k.Freeze().Multiply(u,forces);
        double work=Dot(load,u),reaction=0,moment=0;
        for(int j=0;j<firstFree;j+=5) {reaction+=forces[j+2]; moment+=forces[j+3];}
        var locations=new (double,double)[ids.Count];
        foreach(var (key,offset) in ids) locations[offset/5]=(xs[key/ys.Length],ys[key%ys.Length]);
        double torsion=0;
        for(int j=0;j<firstFree;j+=5) torsion+=locations[j/5].Item2*forces[j+2]-forces[j+4];
        return new(matrix,rhs,solved,all,Expand,nodesByTile,locations,work,Dot(u,forces),reaction,moment,torsion,
            Math.Abs(area/(L*W-(Openings.Count==0?Math.PI*Radius*Radius:Openings.Sum(o=>o.Area)))-1),cuts,ties.Count,fractions.ToArray(),assembly,solveTime,elementWork,applied,loadedWidth,firstMoment,edgeCount,history);
    }

    static double Dot(double[] a,double[] b)
    {
        double sum=0;
        for(int i=0;i<a.Length;i++) sum+=a[i]*b[i];
        return sum;
    }
}
