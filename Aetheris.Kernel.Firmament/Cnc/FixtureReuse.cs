namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>Distances along local +Y. Positive cut removes steel, missing stock cannot be milled back.</summary>
public sealed record JawRevision(string Jaw,double ContactMm2,double SupportedSeatMm2,double BackWallMm,
    double CutMm,double CutAtX,double MissingMm,double MissingAtX,double? RecutVolumeMm3);

/// <summary>Nominal reuse of the full specified lands, with the original mounting and preload kit.</summary>
public sealed record FixtureReuse(string Decision,string Reason,JawRevision[] Jaws,double ClearanceMm,
    double NewFeedMinutes,double ReuseFeedMinutes,string[] Outstanding)
{
    const double Tol=1e-7;

    public static FixtureReuse Review(MountedJawPlan previous,MountedJawPlan current,ContourTurn transfer)
    {
        if(!ReferenceEquals(current.Fixture,transfer.Fixture) || !transfer.Verification.Verified ||
           transfer.Verification.Transfer is not {} receipt || !current.Pair.ConstrainedXYTheta)
            throw new InvalidDataException("Verify the revised stock transfer in these mounted jaws before checking reuse.");
        var a=previous.Pair;
        var b=current.Pair;
        var fixture=current.Fixture;
        if(a.Shop!=b.Shop || previous.Fixture.Mount!=fixture.Mount || Math.Abs(a.Grip-b.Grip)>Tol)
            throw new InvalidDataException("Compare the same shop, grip and mount.");
        double area=Math.Pow(transfer.Verification.Pitch,2);
        JawRevision[] sides=[Compare(a.Fixed,b.Fixed,receipt.FixedSupportColumns*area,b.Grip),
                             Compare(a.Moving,b.Moving,receipt.MovingSupportColumns*area,b.Grip)];
        double feed=current.Setup.Program!.Events.Where(e=>e.Mode=="Feed").Sum(e=>e.Length/e.FeedMmPerMin!.Value);
        FixtureReuse Result(string decision,string why)=>new(decision,why,sides,fixture.Clearance,feed,
            decision=="Keep"?0:feed,transfer.Outstanding);

        // A different gap also changes the spacer, bed and possibly stop rail.
        // A changed register cannot be credited as the same verified fixture.
        if(Math.Abs(a.Opening-b.Opening)>Tol)
            return Result("Replace","The loaded opening changed. Review a new spacer and registration before using the revised fixture.");
        if(!SameStop())
            return Result("Replace","The locator moved or changed diameter. The existing rail cannot locate this revision as planned.");
        var loss=sides.MaxBy(x=>x.MissingMm)!;
        if(loss.MissingMm>Tol)
            return Result("Replace",FormattableString.Invariant(
                $"{loss.Jaw} lacks {loss.MissingMm:0.######} mm at local X {loss.MissingAtX:0.######} mm. Recutting cannot restore the specified shoulder."));
        var cut=sides.MaxBy(x=>x.CutMm)!;
        if(cut.CutMm<=Tol)
            return Result("Keep","Both shoulder profiles and the mounting kit match. Recheck seating and wear before loading the revised stock.");
        // The old solid contains the target and is contained in the same bolted blank.
        // Repeating the entire verified blank pass removes exactly the difference.
        return Result("Recut",FormattableString.Invariant(
            $"{cut.Jaw} needs up to {cut.CutMm:0.######} mm removed at local X {cut.CutAtX:0.######} mm. Use the full mounted pass under preload."));

        bool SameStop()
        {
            if(a.Stop==null || b.Stop==null)return a.Stop==null && b.Stop==null;
            static MillPoint Center(JawStop stop,JawPlacement origin)=>new(stop.Center.X-origin.X,stop.Center.Y-origin.Y);
            return Math.Abs(a.Stop.Diameter-b.Stop.Diameter)<=Tol &&
                Center(a.Stop,previous.Fixture.WorkOrigin).Distance(Center(b.Stop,fixture.WorkOrigin))<=Tol;
        }
    }

    // The front of each M20 shoulder is a single-valued graph y(x), including
    // the horizontal toes. Back, floor and tie holes are common to both blanks.
    static JawRevision Compare(ContourJaw prior,ContourJaw target,double seatArea,double grip)
    {
        var old=Wall(prior);
        var next=Wall(target);
        if(Math.Abs(old[0].Start.X-next[0].Start.X)>Tol || Math.Abs(old[^1].End.X-next[^1].End.X)>Tol ||
           Math.Abs(prior.Seat+prior.Wall-target.Seat-target.Wall)>Tol)
            throw new InvalidDataException("Use the same jaw blank dimensions.");
        double cut=0,missing=0,cutX=0,missingX=0;
        foreach(var a in old)
        foreach(var b in next)
        {
            double lo=Math.Max(a.Start.X,b.Start.X),hi=Math.Min(a.End.X,b.End.X);
            if(hi<lo)continue;
            void Check(double x)
            {
                if(x<lo || x>hi)return;
                double d=Y(b,x)-Y(a,x);
                if(!double.IsFinite(d))throw new InvalidDataException("Invalid circular jaw shoulder.");
                if(d>cut){cut=d;cutX=x;}
                if(-d>missing){missing=-d;missingX=x;}
            }
            Check(lo);
            Check(hi);
            // At interior extrema the tangents agree. On an upper circle
            // -sin(tangent angle) = (x-cx)/r, a linear function of x.
            var (m,c)=SlopeCoordinate(a);
            var (n,d)=SlopeCoordinate(b);
            if(m!=n)Check((d-c)/(m-n));
        }
        double volume=(next.Sum(Integral)-old.Sum(Integral))*grip;
        return new(target.Name,target.ContactArea,seatArea,target.Wall,cut,cutX,missing,missingX,
            missing>Tol?null:cut<=Tol?0:Math.Max(0,volume));
    }

    static MillMove[] Wall(ContourJaw jaw)
    {
        // A toe may close the cyclic boundary after the rear face.
        var spans=jaw.Boundary.Where(e=>e.End.X>e.Start.X).OrderBy(e=>e.Start.X).ToArray();
        if(spans.Length==0 || spans.Zip(spans.Skip(1)).Any(p=>p.First.End.Distance(p.Second.Start)>Tol) ||
            spans.Any(e=>e.Center is {} p && (e.Sweep>=0 || e.Sweep < -Math.PI || e.Start.Y<=p.Y || e.End.Y<=p.Y)))
            throw new InvalidDataException("Expected a continuous line and upper-arc jaw wall.");
        return spans;
    }

    static (double M,double C) SlopeCoordinate(MillMove e)
    {
        if(e.Center is not {} center)return (0,(e.Start.Y-e.End.Y)/e.Length);
        double r=center.Distance(e.Start);
        return (1/r,-center.X/r);
    }

    static double Y(MillMove e,double x)=>e.Center is {} c
        ? c.Y+Math.Sqrt(Math.Pow(c.Distance(e.Start),2)-Math.Pow(x-c.X,2))
        : e.Start.Y+(e.End.Y-e.Start.Y)*(x-e.Start.X)/(e.End.X-e.Start.X);

    static double Integral(MillMove e)
    {
        double trapezoid=(e.End.X-e.Start.X)*(e.Start.Y+e.End.Y)/2;
        return e.Center is {} c?trapezoid-Math.Pow(c.Distance(e.Start),2)*(e.Sweep-Math.Sin(e.Sweep))/2:trapezoid;
    }
}
