using Aetheris.Sparse;

internal static partial class Perforated
{
    static readonly PlateModel Model=new(L,W,H,Radius,E,Nu,Force,40,16);

    sealed partial class LocalMesh(double px,double py)
    {
        readonly PlateMesh mesh=new(Model,px,py);
        internal int Split(HashSet<Tile> marked)=>mesh.Split(marked);

        internal static void Patch()
        {
            foreach(int rot in new[]{3,4})
            foreach(double curvature in new[]{0d,3d})
            {
                const double h=.0025;
                var v=new double[10];
                double W(double x)=>.001+.1*x-curvature*x*x/2;
                v[2]=W(0); v[7]=W(h); v[rot]=-.1; v[rot+5]=-.1+curvature*h;
                double Mid(int d)=>PlateMesh.Tie(0,5,d,rot,h).Sum(t=>t.Weight*v[t.Dof]);
                if(Math.Abs(Mid(2)-W(h/2))>1e-16 || Math.Abs(Mid(rot)-(-.1+curvature*h/2))>1e-14)
                    throw new Exception("Hanging edge failed bending patch");
            }
        }

        internal Tile[] RimOwners(RimRun rim)
        {
            var owners=new Tile[Samples];
            for(int i=0;i<Samples;i++) owners[i]=mesh.At(Radius*Math.Cos(Angle(i)),rim.CenterY+Radius*Math.Sin(Angle(i)));
            return owners;
        }

        internal (PlateRun Run,Tile[] Owners,Cell[] Cells,int Slaves) Solve(RimRun rim,Sampling? sampling=null,Warpage? warpage=null)
        {
            var owners=RimOwners(rim);
            var v=mesh.Solve(0,rim.CenterY,sampling==null?null:sampling.Integrate,warpage?.Kernel);
            void Recover(double[] all,RimRun run)=>run.RecoverPlate(all,(i,_,_)=>
                (mesh.Bounds(owners[i]),v.Nodes[owners[i]]));
            Recover(v.U,rim);
            rim.CheckPlate=(free,run)=>Recover(v.Expand(free),run);
            warpage?.Check(mesh,owners,rim,v);
            PlateRun run=new(v.Matrix,v.Rhs,v.Work/Force,v.Solver.Iterations,v.Solver.RelativeResidual,
                Math.Abs(v.Reaction/Force+1),Math.Abs(v.InternalWork/v.Work-1),Math.Abs(v.RootMoment/(Force*L)-1),
                rim.Top.Max(t=>Math.Abs(t.Hoop)),v.AreaError,v.Cuts);
            return (run,owners,v.Nodes.Keys.Select(mesh.Bounds).ToArray(),v.Slaves);
        }
    }
}
