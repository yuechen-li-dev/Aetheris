namespace Aetheris.Kernel.Firmament.Cnc;

internal sealed partial class SweptStock
{
    internal static StockVerification Register(ContourTurn plan,MillingSetup a,MillingSetup b)=>
        StockVerification.CreateGrid(plan.Envelope,.1).Turn(plan,a,b);

    private StockVerification Turn(ContourTurn plan,MillingSetup a,MillingSetup b)
    {
        var blank=plan.Envelope;
        var pair=plan.Pair;
        var fixture=plan.Fixture;
        var p=fixture.WorkOrigin;
        double area=Pitch*Pitch,half=Pitch/Math.Sqrt(2);
        var target=StepStockTarget.Read(plan.Target,nx,ny,Pitch);
        if(plan.Start!=null)StepStockTarget.Read(plan.Start,nx,ny,Pitch).CopyTo(heights,0);
        var front=new Columns(heights);
        var shape=ContourJaws.Field(plan.Section.Outline.Select(e=>e.Curve));
        if(plan.Start!=null)
        {
            // Preserve uncertainty along the preform perimeter. A sampled center
            // alone cannot say the entire column started solid (or empty).
            for(int j=0;j<ny;j++)
            for(int i=0;i<nx;i++)
            {
                int k=j*nx+i;
                double edge=shape.Evaluate(new(X(i),-Y(j),0));
                if(!double.IsFinite(edge) || (front.Mid[k]>blank.Bottom?edge:-edge)>Epsilon)
                    throw new InvalidDataException("OP10 · Incoming STEP does not reproduce the supplied outline.");
                if(Math.Abs(edge)<=half)
                {
                    front.Low[k]=blank.Bottom;
                    front.High[k]=blank.Top;
                }
            }
        }
        double initial=heights.Sum(z=>z-blank.Bottom)*area;
        var passes=new List<StockPass>();
        double removed=0;
        void Cut(MillingSetup setup,Blank stock,Columns result,Columns? prior)
        {
            var failure=Sweep(setup,stock,result,prior,passes,ref removed);
            if(failure!=null)throw new InvalidDataException(setup.Name+" · "+failure.Findings[0].Message);
        }
        Cut(a,blank,front,null);
        var runs=new List<OpenRow>();
        int empty=0,left=0,right=0;
        double fixedGap=double.PositiveInfinity,movingGap=double.PositiveInfinity;
        double firstMin=0,firstMax=0,volume=0,pinGap=double.PositiveInfinity;
        var fixedWall=ContourJaws.Field(pair.Fixed.Boundary);
        var movingWall=ContourJaws.Field(pair.Moving.Boundary);
        var pin=pair.Stop;
        var registration=new FlipRegistration(a.Name,b.Name,pin==null?"Contour":"Contour + stop",
            pin?.Center??new(p.X,p.Y),-plan.Top,-plan.Bottom);
        if(!pair.ConstrainedXYTheta || Math.Abs(b.Origin[2]+blank.Bottom)>Epsilon ||
            b.Origin[0]!=0 || b.Origin[1]!=0)
            throw new InvalidDataException("OP20 · Reset G54 on the raw back and verify the contour and stop.");
        for(int j=0;j<ny;j++)
        for(int i=0;i<nx;i++)
        {
            int k=j*nx+i;
            // No resampling. Part-space index (i,j) in OP10 maps to (i,ny-1-j) in OP20.
            double x=X(i),y=-Y(j),z=front.Mid[k];
            firstMin+=(front.Low[k]-blank.Bottom)*area;
            firstMax+=(front.High[k]-blank.Bottom)*area;
            bool present=z>blank.Bottom+Epsilon;
            void Reject(string issue)=>throw new InvalidDataException(
                $"OP20 · {issue} at ({x:0.###}, {y:0.###}) mm after X180. Check OP10, the flip and installed jaws.");
            if(present && Math.Abs(z+plan.Bottom)>Epsilon)Reject("The seating face is not flat");
            if(Math.Abs(z-target[k])>Epsilon)Reject("Remaining stock differs from the OP10 STEP");
            double edge=shape.Evaluate(new(x,y,0));
            foreach(var h in a.Holes)edge=Math.Max(edge,h.Diameter/2-double.Hypot(x-h.X,y+h.Y));
            if(!double.IsFinite(edge) || (present?edge:-edge)>Epsilon)Reject("Stock misses the supplier section");
            if(!present)
            {
                empty++;
                if(i==0 || front.Mid[k-1]>blank.Bottom+Epsilon)
                {
                    int end=i+1;
                    while(end<nx && front.Mid[j*nx+end]<=blank.Bottom+Epsilon)end++;
                    runs.Add(new(j,i,end-i));
                }
                continue;
            }
            volume+=(z-blank.Bottom)*area;
            void Seat(FixtureBox box,ContourJaw jaw,int sign,ref int count)
            {
                double u=x-p.X,v=y-p.Y;
                if(u<box.X0 || u>box.X1 || v<box.Y0 || v>box.Y1)return;
                var wall=sign>0?fixedWall:movingWall;
                double d=wall.Evaluate(new(sign*(x-jaw.Installation.X),sign*(y-jaw.Installation.Y),0));
                if(!(d>=-Epsilon))Reject("Material intersects "+jaw.Name);
                if(sign>0)fixedGap=Math.Min(fixedGap,d);
                else movingGap=Math.Min(movingGap,d);
                if(Math.Abs(jaw.Installation.Z-box.Z0-pair.Grip+z)>Epsilon)
                    Reject("Seat height differs on "+jaw.Name);
                if(front.Low[k]>=-plan.Bottom-Epsilon && d>half && edge < -half)count++;
            }
            Seat(fixture.FixedBlank,pair.Fixed,1,ref left);
            Seat(fixture.MovingBlank,pair.Moving,-1,ref right);
            if(pin!=null)
            {
                double gap=pin.Center.Distance(new(x,y))-pin.Diameter/2;
                if(gap < -Epsilon)Reject("Material intersects the locator pin");
                pinGap=Math.Min(gap,pinGap);
            }
        }
        if(plan.Target.StepVolume<firstMin-Epsilon || plan.Target.StepVolume>firstMax+Epsilon)
            throw new InvalidDataException("OP10 · Transferred STEP falls outside the sweep bounds.");
        if(left==0 || right==0 || fixedGap>2*half || movingGap>2*half || pin!=null && pinGap>2*half)
            throw new InvalidDataException("OP20 · Missing support on a seat or contact with a jaw wall or locator. Check the installed contour and stop.");
        if(Math.Abs(initial-volume-removed)>1e-6*Math.Max(1,initial))
            throw new InvalidDataException("OP10 · Removed and transferred volumes do not balance.");
        var receipt=new StockTransfer(registration,a.Program!.Events.Length,removed,volume,empty,left,right,null,runs.ToArray());

        // The jaw slot no longer contains the preload spacer. Enclose the entire
        // finished jaws and all locator hardware conservatively for back facing.
        var hardware=fixture.Obstacles.Where(box=>box.Name!="PreloadSpacer")
            .Append(fixture.FixedBlank).Append(fixture.MovingBlank).ToList();
        if(pin!=null)
        {
            hardware.Add(new("Stop rail and registers",fixture.FixedBlank.X0,fixture.FixedBlank.X1,
                fixture.MovingBlank.Y1,fixture.FixedBlank.Y0,fixture.Obstacles.Single(o=>o.Name=="Bed").Z0,
                -pair.Grip-fixture.Clearance));
            double r=pin.Diameter/2,x=pin.Center.X-p.X,y=pin.Center.Y-p.Y;
            hardware.Add(new("Locator",x-r,x+r,y-r,y+r,pin.From-p.Z-fixture.Mount.StopSocket,pin.To-p.Z));
        }
        var offset=plan.BackOriginInJaws;
        WorkPose Jaw(WorkPose q)=>new(new(q.XY.X+offset.XY.X,q.XY.Y+offset.XY.Y),q.Z+offset.Z);
        foreach(var m in b.Program!.Events)
        {
            if(m.Mode=="State")continue;
            var local=m with {From=Jaw(m.From),To=Jaw(m.To),Center=m.Center is {} c?new(c.X-p.X,c.Y-p.Y):null};
            if(ViseClearance.First(hardware,fixture.Clearance,local,b.Tools.Single()) is { } hit)
                throw new InvalidDataException($"OP20 · {hit.Component} cannot clear {hit.Obstacle} by {fixture.Clearance} mm. Reduce grip or change the fixture.");
        }

        var back=new Columns(Enumerable.Repeat(-blank.Bottom,heights.Length).ToArray());
        Cut(b with {Transfer=registration},plan.BackBlank,back,front);
        double final=0,min=0,max=0;
        for(int k=0;k<heights.Length;k++)
        {
            double thickness=Math.Max(0,front.Mid[k]+back.Mid[k]);
            double expected=target[k]>blank.Bottom+Epsilon?plan.Top-plan.Bottom:0;
            if(Math.Abs(thickness-expected)>Epsilon || expected>0 && Math.Abs(back.Mid[k]-plan.Top)>Epsilon)
                throw new InvalidDataException($"OP20 · Wrong thickness or datum at column {k}. Check back allowance and facing depth.");
            final+=thickness*area;
            min+=Math.Max(0,front.Low[k]+back.Low[k])*area;
            max+=Math.Max(0,front.High[k]+back.High[k])*area;
        }
        if(Math.Abs(initial-final-removed)>1e-6*Math.Max(1,initial))
            throw new InvalidDataException("OP20 · Final volume and both cuts do not balance.");
        double exact=plan.Target.StepVolume*(plan.Top-plan.Bottom)/(plan.BackBlank.Top-plan.Bottom);
        if(exact<min-Epsilon || exact>max+Epsilon)
            throw new InvalidDataException("OP20 · Faced section volume falls outside the sweep bounds.");
        double start=plan.Start?.StepVolume??blank.Volume;
        return new StockVerification("Verified",receipt.FirstEvents+b.Program.Events.Length,heights.Length,Pitch,
            half,Epsilon,removed,start-max,start-min,passes.ToArray(),[]){Transfer=receipt};
    }
}
