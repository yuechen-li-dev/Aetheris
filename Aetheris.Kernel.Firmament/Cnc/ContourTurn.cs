using static Aetheris.Kernel.Firmament.Cnc.ContourJaws;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Machine the underside first. After X180 the stock is in supplier coordinates
/// and can use the same fixed jaw, moving jaw and pin as the fit review.</summary>
public sealed class ContourTurn
{
    public MillingSetup Front { get; }
    public MillingSetup Back { get; }
    public Blank Envelope { get; }
    public string Intermediate { get; }
    public string? Preform { get; }
    public string[] Outstanding { get; }
    public StockVerification Verification { get; }
    public double Bottom { get; }
    public double Top { get; }
    internal ContourJawPair Pair { get; }
    internal MountedFixture Fixture { get; }
    internal GripSection Section { get; }
    internal RemovalReport Target { get; }
    internal RemovalReport? Start { get; }
    readonly SetupCoverage first,second;

    public ContourTurn(MountedJawPlan mounted,GripSection section,
        double bottom,double top,double low,double high,string library,bool preformed)
    {
        var pair=mounted.Pair;
        Pair=pair;
        Fixture=mounted.Fixture;
        Section=section;
        Bottom=bottom;
        Top=top;
        var reader=CncBinding.ReadShop(library);
        var shop=reader.ReadFloor(pair.Shop);
        if(Fixture.Mount!=reader.ReadMount(Fixture.Mount.Name) || Fixture.Mount.Vise!=shop.Vise)
            throw new InvalidDataException("Use the same shop mount for jaw machining and stock registration.");
        var face=shop.Mounted(shop.Facing.Tool);
        if(!(top>bottom && shop.Above>0 && shop.Below>0 && pair.Grip<top-bottom &&
             Math.Abs(Fixture.WorkOrigin.Z-bottom-pair.Grip)<1e-7 && shop.Facing.FloorAllowance==0 &&
             shop.Facing.WallAllowance==0 && shop.Facing.MaxStepOver<=face.Cutter.Diameter))
            throw new InvalidDataException("Check jaw height and face allowances. Use a full-coverage facing pass with zero finish allowance.");
        Outstanding=low>bottom+1e-7 || high<top-1e-7
            ? ["Finish and inspect supplier edge breaks separately. The transfer target retains square edges."] : [];
        var outline=section.Outline.Select(s=>s.Curve).ToArray();
        if(outline.Length==0 || !outline.Any(e=>e.Center!=null) || section.Holes.Length>64)
            throw new InvalidDataException("Use a closed contour with curved shoulders and up to 64 through bores.");
        double Extent(double x,double y)=>outline.Max(e=>Support(e,x,y));
        // The verification envelope surrounds the stock. In preform mode its
        // empty exterior is excluded before the very first cutter stroke.
        double Span(double x,double y)=>2*Math.Ceiling(10*(Math.Max(Extent(x,y),Extent(-x,-y))+
            Math.Min(4,shop.Facing.MaxStepOver))-1e-7)/10;
        Envelope=new(Span(1,0),Span(0,1),-top-shop.Below,-bottom+shop.Above);
        if(Envelope.Width*Envelope.Depth>20000 || !double.IsFinite(Envelope.Volume))
            throw new InvalidDataException("Use a transfer envelope within two million 0.1 mm columns.");
        var through=new List<WorkHole>();
        var reliefs=new List<ExitRelief>();
        var tools=new List<CncAssembly>{face};
        var holes=new List<string>();
        foreach(var loop in section.Holes)
        {
            if(loop.Length==0 || loop[0].Center is not { } center)
                throw new InvalidDataException("Use circular through bores in the profiled blank.");
            double r=center.Distance(loop[0].Start);
            if(loop.Any(m=>m.Center is not { } p || center.Distance(p)>1e-7 || Math.Abs(center.Distance(m.Start)-r)>1e-7)
                || Math.Abs(Math.Abs(loop.Sum(m=>m.Sweep))-Math.Tau)>1e-7)
                throw new InvalidDataException("The full exit circle is required for a through drill.");
            var drill=shop.Select("Drill",2*r);
            if(!tools.Contains(drill))tools.Add(drill);
            string id="Bore"+through.Count;
            through.Add(new(id,center.X,-center.Y,-shop.Above,Envelope.Bottom-Envelope.Top,2*r,null,null,[drill.Name]));
            reliefs.Add(new(new(center.X,-center.Y),2*(r+shop.Gap),8));
            holes.Add($"    Hole<Shaft> {id} {{ on: +Z; center: [{N(center.X)}mm, {N(-center.Y)}mm]; diameter: {N(2*r)}mm; end: ThroughAll }}");
        }
        // Reflection changes the winding. Reverse traversal as well to retain
        // a CCW outer loop, including the original signed concave arcs.
        static MillPoint Mirror(MillPoint p)=>new(p.X,-p.Y);
        var trace=Trace(outline.Reverse().Select(e=>new MillMove(Mirror(e.End),Mirror(e.Start),
            e.Center is { } c?Mirror(c):null,e.Sweep)).ToArray());
        string Model(string name,double z,string cuts)=>$$"""
            Model {{name}} {
              units: mm
            {{trace}}
              Compose work {
                Base stock { profile: wall; from: {{N(Envelope.Bottom)}}mm; to: {{N(z)}}mm; role: Stock }
            {{cuts}}
              }
            }
            """+"\n";
        Intermediate=Model("AfterFront",-bottom,string.Join("\n",holes));
        Target=ComposeRemoval.Inspect(Intermediate,".",Envelope);
        if(preformed)
        {
            Preform=Model("Incoming",Envelope.Top,"");
            Start=ComposeRemoval.Inspect(Preform,".",Envelope);
        }
        var pad=new BondedPad(new(0,0),Envelope.Width,Envelope.Depth,16);
        if(!preformed)
        {
            // The pad inset only has meaning for a footprint the perimeter mill
            // can actually cut. Diagnose unsupported outlines before drill exits.
            var outer=Target.Bands.SelectMany(b=>b.Regions).FirstOrDefault(r=>r.Kind=="Exterior");
            PerimeterPlanning.Box box;
            try
            {
                if(outer==null)throw new InvalidDataException("No isolated exterior strip.");
                box=PerimeterPlanning.Read(outer,[0,0,0],Envelope);
            }
            catch(InvalidDataException error)
            {
                throw new InvalidDataException("OP10 · Billet profiling requires a rounded rectangle. Supply the finished outside with --turn preform for other contours. "+error.Message,error);
            }
            double inset=Math.Max(shop.Inset,box.Corner*(1-Math.Sqrt(.5))+.05);
            pad=new(new((box.X0+box.X1)/2,(box.Y0+box.Y1)/2),
                box.X1-box.X0-2*inset,box.Y1-box.Y0-2*inset,16);
        }
        if(pad.Width<=0 || pad.Depth<=0 || tools.DistinctBy(t=>t.Slot).Count()!=tools.Count)
            throw new InvalidDataException("Check bonded support dimensions and assign distinct slots to the facing and drilling tools.");
        foreach(var exit in reliefs)
            if(Math.Abs(exit.Center.X-pad.Center.X)+exit.Diameter/2>=pad.Width/2 ||
               Math.Abs(exit.Center.Y-pad.Center.Y)+exit.Diameter/2>=pad.Depth/2 ||
               reliefs.Any(other=>!ReferenceEquals(exit,other) && exit.Center.Distance(other.Center)<=(exit.Diameter+other.Diameter)/2))
                throw new InvalidDataException("Keep separate drill reliefs inside the OP10 bonded support.");
        MillingSetup Setup(string name,double z,CncAssembly[] selected,WorkHole[] drills,PlateCycle cycle)=>
            new(name,"+Z",[0,0,z],shop.Clearance,shop.Clearance,selected,shop.Facing,shop.Facing,[],drills)
            {
                Machine=shop.Machine,PlateCycle=cycle,Travel=new(new(new(-shop.TravelX,-shop.TravelY),-shop.TravelDown),
                    new(new(shop.TravelX,shop.TravelY),shop.TravelUp))
            };
        var a=Setup("OP10",Envelope.Top,tools.ToArray(),through.ToArray(),
            new(shop.Facing,null,null,shop.Breakthrough,reliefs.ToArray(),new(pad,shop.Facing,null,null,null,0)));
        var inventory=MachiningInventory.Derive(Target);
        SetupCoverage FrontWork(MillingSetup s)
        {
            var all=inventory.Assess(s);
            if(!preformed)return all;
            if(all.Operations.Count(o=>o.Kind=="Profile")!=1)
                throw new InvalidDataException("Expected one preformed outside profile.");
            // Only the outside was supplied. Keep all facing and bore obligations.
            double area=Start!.StepVolume/(Envelope.Top-Envelope.Bottom);
            var remaining=all.Operations.Where(o=>o.Kind!="Profile").Select(o=>o.Kind=="Facing"
                ? o with {Shares=[],FinishVolume=area*shop.Above} : o).ToArray();
            double required=Start.StepVolume-Target.StepVolume;
            if(Math.Abs(remaining.Sum(o=>o.Volume??0)-required)>1e-6*Math.Max(1,required))
                throw new InvalidDataException("OP10 · Preform volume does not match facing and drill obligations.");
            return all with { Operations=remaining,RequiredVolume=required };
        }
        var paths=PlatePlanning.Plan(a,Target,FrontWork(a));
        if(paths.FirstOrDefault(p=>p.Refusal!=null) is { } refused)
            throw new InvalidDataException($"OP10 {refused.Kind} · {refused.Refusal}"+(preformed?"":" Use a supplied preform for non-rectangular outlines."));
        a=a with { Paths=MillLinking.Connect(paths,a.ClearanceZ) };
        first=FrontWork(a);
        Front=Finish(a,first,Envelope);

        var b=Setup("OP20",-Envelope.Bottom,[face],[],new(shop.Facing,null,null,0,[]));
        var backStock=BackBlank;
        var pass=PlatePlanning.Face(backStock,b,shop.Facing,face,0,-shop.Below);
        b=b with { Paths=[new("face/top","Facing",0,-shop.Below,null,[pass])] };
        double volume=Target.StepVolume*shop.Below/(top-bottom+shop.Below);
        second=new(b.Name,[new("face/top","Facing",null,0,-shop.Below,[],[],1,"Planned",0,[],"","")
            {FinishVolume=volume}],volume,0);
        Back=Finish(b,second,backStock);
        Verification=Verify(Front,Back);

        MillingSetup Finish(MillingSetup s,SetupCoverage work,Blank blank)
        {
            if(!work.Complete)throw new InvalidDataException(s.Name+" · "+string.Join(" ",work.Operations.Where(o=>o.Status!="Planned").Select(o=>o.Reason)));
            s=s with { Program=MotionProgram.Build(s,work,blank) };
            var process=ProcessPlan.Assess(s,work,face.CuttingData?.Material??"");
            if(!s.Program.Ready || !process.Ready)
                throw new InvalidDataException(s.Name+" · "+string.Join(" ",s.Program.Errors.Concat(process.Findings.Select(f=>f.Message))));
            return s with { Process=process };
        }
    }

    // OP20 G54 in the mounted jaw frame, measured from the installed blank tops.
    public WorkPose BackOriginInJaws=>new(new(Clean(-Fixture.WorkOrigin.X),Clean(-Fixture.WorkOrigin.Y)),
        BackBlank.Top-Fixture.WorkOrigin.Z);
    static double Clean(double coordinate)=>Math.Abs(coordinate)<1e-10?0:coordinate;

    internal Blank BackBlank=>Envelope with { Bottom=Bottom,Top=-Envelope.Bottom };

    public StockVerification Replay(byte[] op10,byte[] op20)=>Verify(
        ControllerReplay.Decode(Front,new LinuxCncReader(op10,ControllerReplay.Front)),
        ControllerReplay.Decode(Back,new LinuxCncReader(op20,ControllerReplay.Back)));

    private StockVerification Verify(MillingSetup a,MillingSetup b)
    {
        Check(a,first,Envelope);
        Check(b,second,BackBlank);
        return SweptStock.Register(this,a,b);

        static void Check(MillingSetup s,SetupCoverage coverage,Blank stock)
        {
            var issues=MotionProgram.Replay(s,coverage,stock,s.Program!.Events);
            if(issues.Length>0)throw new InvalidDataException(s.Name+" · "+issues[0]);
        }
    }
}
