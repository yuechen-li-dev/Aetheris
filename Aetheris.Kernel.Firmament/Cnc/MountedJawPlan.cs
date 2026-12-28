using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Two independently verified removal regions share one G54 and one tool.
/// The opposite blank remains fully protected, even after its shoulder is cut.</summary>
public sealed class MountedJawPlan
{
    public MountedFixture Fixture { get; }
    internal ContourJawPair Pair { get; }
    public MillingSetup Setup { get; }
    public IReadOnlyDictionary<string,string> Steps { get; }
    public StockVerification[] Stock => [fixedJob.Verification!,movingJob.Verification!];
    readonly CncJob fixedJob,movingJob;
    readonly int bridge;

    public static MountedJawPlan Create(ContourJawPair pair,string library,string mount)
    {
        var reader=CncBinding.ReadShop(library);
        var fixture=MountedFixture.Create(pair,reader,reader.ReadFloor(pair.Shop),reader.ReadMount(mount));
        return new(fixture,pair,library);
    }

    private MountedJawPlan(MountedFixture fixture,ContourJawPair pair,string library)
    {
        Fixture=fixture;
        Pair=pair;
        var steps=new Dictionary<string,string>();
        foreach(var part in fixture.Items)
        {
            var result=FirmamentBuildAndExport.CompileSource(part.Source);
            if(!result.IsSuccess)throw new InvalidDataException(part.Name+" · "+string.Join(" | ",result.Diagnostics.Select(d=>d.Message)));
            steps.Add(part.Name,result.Value.StepText);
        }
        Steps=steps;
        fixedJob=Compile(pair.Fixed,"Fixed");
        movingJob=Compile(pair.Moving,"Moving");
        var first=fixedJob.Setups.Single();
        var second=movingJob.Setups.Single();
        if(first.Tools.Single()!=second.Tools.Single() || first.ClearanceZ!=second.ClearanceZ)
            throw new InvalidDataException("Use a common tool and clearance for both shoulders.");
        var a=first.Program!.Events;
        var b=second.Program!.Events;
        var events=a[..^1].Select(e=>Map(e,1,false)).ToList();
        bridge=events.Count;
        var next=Map(b[3],-1,false);
        events.Add(new("Traverse","Rapid","Pair transfer",null,next.Tool,null,events[^1].To,next.From));
        events.AddRange(b[3..].Select(e=>Map(e,-1,false)));
        var p=fixture.WorkOrigin;
        Setup=new("MountedPair","+Z",[p.X,p.Y,p.Z],first.Clearance,first.ClearanceZ,
            first.Tools,first.Roughing,first.Finishing,[],[])
        {
            Machine=first.Machine,Travel=first.Travel,Program=new("MountedPair",events.ToArray(),true,[])
        };
        CheckAssembly(Setup.Program.Events);

        CncJob Compile(ContourJaw jaw,string side)
        {
            string root=jaw.Name+"-cam/review.firmament";
            var source=ContourJaws.MachiningJob(library,pair.Shop,jaw.Name);
            var snapshot=new FirmamentProjectSnapshot(root,new Dictionary<string,string>{
                [root]=source,[jaw.Name+".firmament"]=jaw.Source,[jaw.Name+"-cam/shop.firmament"]=library});
            var built=FirmamentCncCompiler.CompileProject(snapshot);
            if(built.Job==null)throw new InvalidDataException(side+" · "+string.Join(" | ",built.Diagnostics.Select(x=>x.Message)));
            var job=ToolPlanning.VerifyAndSelect(built.Job);
            if(!job.CanAttemptPost || job.Setups is not [{Program.Events:[{Kind:"Setup"},{Kind:"ToolChange"},{Kind:"Begin"},..,{Kind:"End"}]} s]
                || s.Program.Events.Count(e=>e.Kind=="Begin")!=1)
                throw new InvalidDataException(side+" · expected one verified shoulder pass. "+
                    (job.Verification?.Findings.FirstOrDefault()?.Message ?? job.Setups[0].Paths.FirstOrDefault()?.Refusal));
            // Counterbores are already in the blanks. Confirm their removal
            // cancels column by column before using the solid-blank sweep.
            int nx=(int)Math.Round(job.Removal.Blank.Width/job.Verification!.Pitch);
            int ny=job.Verification.Columns/nx;
            double[] Heights(string name)
            {
                var step=Step242Importer.ImportBody(steps[name]);
                if(!step.IsSuccess)throw new InvalidDataException(name+" · unable to reopen mounted STEP.");
                return StepStockTarget.Read(job.Removal with {FinalBody=step.Value},nx,ny,job.Verification.Pitch);
            }
            var stock=Heights(side+"Stock");
            var target=Heights(side+"Jaw");
            var plain=StepStockTarget.Read(job.Removal,nx,ny,job.Verification.Pitch);
            for(int i=0;i<plain.Length;i++)
                if(Math.Abs(stock[i]-target[i]-(job.Removal.Blank.Top-plain[i]))>1e-6)
                    throw new InvalidDataException(side+" · mounted blank and finished STEP disagree with the shoulder cut.");
            return job;
        }
    }

    // In-plane 180 degree rotation preserves the sign of every arc.
    MotionEvent Map(MotionEvent e,int sign,bool inverse)
    {
        double y=(Fixture.FixedBlank.Y0+Fixture.FixedBlank.Y1)/2;
        MillPoint XY(MillPoint p)=>new(sign*p.X,inverse?sign*p.Y-y:sign*(p.Y+y));
        WorkPose Pose(WorkPose p)=>new(XY(p.XY),p.Z);
        return e with {From=Pose(e.From),To=Pose(e.To),Center=e.Center is { } c?XY(c):null};
    }

    internal void CheckAssembly(IReadOnlyList<MotionEvent> events)
    {
        var tool=Setup.Tools.Single();
        var travel=Setup.Travel!;
        FixtureBox[] first=[..Fixture.Obstacles,Fixture.MovingBlank];
        FixtureBox[] second=[..Fixture.Obstacles,Fixture.FixedBlank];
        for(int i=0;i<events.Count;i++)
        {
            var e=events[i];
            if(i>0 && (e.From.XY.Distance(events[i-1].To.XY)>1e-8 || Math.Abs(e.From.Z-events[i-1].To.Z)>1e-8))
                throw new InvalidDataException($"Mounted event {i+1} is disconnected.");
            if(i==bridge && (e.Kind!="Traverse" || e.Mode!="Rapid" ||
                Math.Min(e.From.Z,e.To.Z)<Setup.ClearanceZ-1e-8))
                throw new InvalidDataException("Transfer between jaws at full clearance.");
            var sweep=new CutterStroke(new(e.From.XY,e.To.XY,e.Center,e.Sweep),0,0,0).Envelope();
            if(!(sweep.X0>=travel.Min.XY.X && sweep.X1<=travel.Max.XY.X && sweep.Y0>=travel.Min.XY.Y &&
                sweep.Y1<=travel.Max.XY.Y && Math.Min(e.From.Z,e.To.Z)>=travel.Min.Z && Math.Max(e.From.Z,e.To.Z)<=travel.Max.Z))
                throw new InvalidDataException($"Mounted event {i+1} exceeds travel. Recenter the vise or use a larger machine.");
            if(e.Mode=="State")continue;
            if(ViseClearance.First(i<=bridge?first:second,Fixture.Clearance,e,tool) is { } hit)
                throw new InvalidDataException($"Mounted event {i+1}: {hit.Component} cannot clear {hit.Obstacle} by {Fixture.Clearance} mm. Lower the obstruction, change the tool projection or increase spacing.");
        }
    }

    public StockVerification[] Replay(byte[] program)
    {
        var decoded=ControllerReplay.Decode(Setup,new LinuxCncReader(program,null)).Program!.Events;
        CheckAssembly(decoded);
        return [Verify(fixedJob,1,3),Verify(movingJob,-1,bridge+1)];

        StockVerification Verify(CncJob job,int sign,int start)
        {
            var setup=job.Setups.Single();
            var events=setup.Program!.Events.ToArray();
            for(int i=3;i<events.Length-1;i++)events[i]=Map(decoded[start+i-3],sign,true);
            // The one shared tool change and spindle span are already checked
            // by Decode. Restore stationary local boundaries for stock replay.
            for(int i=0;i<3;i++)events[i]=events[i] with {From=events[3].From,To=events[3].From};
            events[^1]=events[^1] with {From=events[^2].To,To=events[^2].To};
            var actual=setup with {Program=setup.Program with {Events=events}};
            var stock=StockVerification.Verify(job with {Setups=[actual]},job.Verification!.Pitch);
            if(!stock.Verified || Math.Abs(stock.Removed-job.Verification.Removed)>1e-6)
                throw new InvalidDataException("Mounted stock replay failed. "+stock.Findings.FirstOrDefault()?.Message);
            return stock;
        }
    }
}
