using System.Text;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record InspectionProbe(double BallDiameter = 2, double StemDiameter = 0.8, double Reach = 40, bool TopOnly = false);
public sealed record FixturePost(string Name, double X, double Y, double Radius, double Top);
public sealed record FixturePlate(double X0, double Y0, double X1, double Y1, double Bottom, double Top);
public sealed record Locator(string Datum, FixturePost Post, Point3D Contact, Vector3D Normal, string? Problem);
public sealed record FixtureReview(FixturePlate Part, FixturePlate Plate, Locator[] Locators, int[] RankByDatum,
    string[] Problems, InspectionProbe Probe, ProbeCheck[] Checks, InspectionItem[] Notes, string[] Omitted)
{
    public bool GeometryOnly { get; init; }
    public string Schema => "aetheris/inspection-fixture/1";
    public string[] SeatedConstraints => RankByDatum is [3,5,6]
        ? ["Tz, Rx, Ry", Locators[3].Normal.X!=0 ? "Tx, Rz" : "Ty, Rz", Locators[5].Normal.X!=0 ? "Tx" : "Ty"] : [];
    public bool Located => Problems.Length == 0;
    public bool AllReachable => Checks.All(c => c.Reachable);
    public bool NeedsReview => !Located || !AllReachable || Checks.Any(c => c.Review != null);
    public string Assumptions => (GeometryOnly ? "Proposed contacts only. No supplier datum scheme or tolerance acceptance. " : "") + "Nominal 3-2-1 location with continuous seating against all three datums. Supply preload separately. " +
        "Discrete touch access only. Review retention, uncertainty, sampling, probe indexing and transfers before use.";
}

/// <summary>Propose an ordinary editable Compose solid. Always read locator geometry back from the compiled solid.</summary>
public sealed class InspectionFixture
{
    private readonly InspectionGeometry part;
    private readonly Characteristic[] rows;
    private readonly string[] frame;
    private readonly Vector3D[] normals;
    private readonly string[] omitted;
    private readonly bool geometryOnly;

    // A supplier file without semantic PMI can support an access trial, never a claim
    // about the drawing. Never replace a partial or ambiguous PMI scheme with this one.
    private static Characteristic[] AccessTrial(InspectionGeometry plate)
    {
        var recovery = plate.Recovered ?? throw new InvalidDataException("Add PMI or select a pinned drilled STEP plate.");
        var rows = new List<Characteristic>();
        void Add(string name,string kind,int[] faces,string[] refs)
        {
            var item = new InspectionItem(name,name,kind,"Access only"){Faces=faces,DatumReferences=refs,Targets=[name]};
            rows.Add(new(item,"Proposed",[new(name,faces)],null));
        }
        var stock=recovery.Sections.Single(s=>s.Kind=="Profile");
        var exterior=stock.WallFaces.Append(stock.CapFace).ToHashSet();
        foreach(var (name,normal) in new[]{("A",new Vector3D(0,0,-1)),("B",new Vector3D(-1,0,0)),("C",new Vector3D(0,-1,0))})
        {
            var ids = plate.Faces.Values.Where(p=>exterior.Contains(p.Id) && p.Normal.Dot(normal)>1-1e-8).Select(p=>p.Id).ToArray();
            if (ids.Length!=1) throw new InvalidDataException($"Choose an unambiguous planar datum for {name}.");
            Add(name,"Datum",ids,[]);
        }
        // A plate may have only its outside cut. Include the actual radii and
        // top land rather than claiming access from the locator planes alone.
        if (stock.Radius!=null || recovery is { Sections.Length:1, Cuts.Length:0 })
        {
            var deck=plate.Faces.Values.Single(p=>p.Normal.Z>1-Eps && Math.Abs(p.Low-stock.To)<Eps);
            Add("Outside profile","Probe access",[deck.Id,..stock.WallFaces],["A","B","C"]);
        }
        foreach(var section in recovery.Sections.Where(s=>s.Kind!="Profile"))
            Add(section.Feature,"Probe access",[section.CapFace,..section.WallFaces],["A","B","C"]);
        foreach(var cut in recovery.Cuts)
        {
            Add(cut.Feature,"Probe access",cut.WallFaces,["A","B","C"]);
            var seats = cut.WallFaces.Where(i=>plate.Faces[i].HalfAngle==0 && plate.Faces[i].Low>plate.Base.Bottom+Eps).ToArray();
            if (seats.Length>0) Add(cut.Feature+" seat","counterbore depth",seats,["A","B","C"]);
        }
        return rows.ToArray();
    }
    private readonly InspectionItem[] notes;
    private static readonly string[] Names = ["pad1","pad2","pad3","stop1","stop2","endStop"];
    private const double Eps = 1e-6;

    public InspectionFixture(FirmamentStepExportResult model, string[]? select = null, bool allowAccessTrial = false)
    {
        var scope = CharacteristicPlan.From(model)?.Items;
        part = new(model);
        geometryOnly = scope == null;
        if (scope==null && !allowAccessTrial) throw new InvalidDataException("Add semantic PMI and a three-plane datum frame.");
        scope ??= AccessTrial(part);
        notes = scope.Where(c => c.Item.Note != null).Select(c => c.Item).ToArray();
        var geometry = scope.Where(c => c.Item.Note == null).ToArray();
        if (select != null && (select.Length == 0 || select.Any(n => geometry.Count(c => c.Item.Name == n) != 1)))
            throw new InvalidDataException("Select one or more unique geometric characteristic names from the part.");
        if (geometry.GroupBy(c=>c.Item.Name).Any(g=>g.Count()>1))
            throw new InvalidDataException("Give geometric characteristics unique names before planning access.");
        var wanted = geometry.Where(c => select == null || select.Contains(c.Item.Name)).ToArray();
        var references = wanted.Select(c => c.Item.DatumReferences).Where(d => d.Count > 0).ToArray();
        var frames = references.Any(d => d.Count == 3) ? references : geometry.Select(c => c.Item.DatumReferences).ToArray();
        frame = frames.FirstOrDefault(d => d.Count == 3)?.ToArray()
            ?? throw new InvalidDataException("Specify the primary, secondary and tertiary datums on a position control.");
        if (frame.Distinct().Count() != 3 || frames.Any(d => !frame.Take(d.Count).SequenceEqual(d)))
            throw new InvalidDataException("Select checks sharing one ordered three-plane datum frame.");
        normals = frame.Select((name,i) =>
        {
            var matches = geometry.Where(c => c.Item.Kind == "Datum" && c.Item.Name == name).ToArray();
            if (matches.Length != 1 || matches[0].Review != null || matches[0].Item.Faces.Count != 1)
                throw new InvalidDataException($"Bind datum {name} to one planar face.");
            return part.Datum(matches[0].Item.Faces[0],i == 0,name);
        }).ToArray();
        if (Math.Abs(normals[1].Dot(normals[2])) > Eps)
            throw new InvalidDataException("Use perpendicular side datums.");
        rows = geometry.Where(c => wanted.Contains(c) || (c.Item.Kind == "Datum" && frame.Contains(c.Item.Name))).ToArray();
        omitted = geometry.Except(rows).Select(c => c.Item.Name).ToArray();
    }

    public string Generate()
    {
        var b = part.Base;
        double w = b.X1-b.X0, d = b.Y1-b.Y0, x = b.X0+w/2, y = b.Y0+d/2;
        double radius = Math.Min(3, Math.Floor(Math.Min(w,d)*1000/22)/1000);
        if (radius<=0) throw new InvalidDataException("Plate is too small for the proposed supports.");
        var source = new StringBuilder();
        void Line(FormattableString line) => source.AppendLine(FormattableString.Invariant(line));
        if (geometryOnly) Line($"// Proposed A = bottom, B = -X, C = -Y. Access trial only. Confirm against the drawing.");
        Line($"// Inspection only. Seat against {frame[0]}, {frame[1]}, {frame[2]} in order. Recheck after editing.");
        Line($"Model InspectionNest {{");
        Line($"  units: mm");
        Line($"  Static lift: Length = 18mm");
        Line($"  Static stopHeight: Length = {Math.Min(4,(b.Top-b.Bottom)/3):0.#########}mm");
        Line($"  Profile outline = Rect2 {{ center: [{x:0.#########}mm, {y:0.#########}mm]; size: [{w+24:0.#########}mm, {d+24:0.#########}mm] }}");
        for (var i=0;i<6;i++)
        {
            double px, py;
            if (i<3)
            {
                // Search within separate sectors. Keep the complete pad away from openings.
                var candidates = from u in new[] { .30,.36,.24,.40,.18 }
                                 from v in new[] { .30,.37,.22,.16 }
                                 from shift in (i == 2 ? new[]{0,.10,-.10,.18,-.18} : new[]{0.0})
                                 let a = x + (i == 2 ? shift : i == 0 ? -u : u)*w
                                 let h = y + (i == 2 ? v : -v)*d
                                 where part.Seated(a,h,radius)
                                 select (a,h);
                (px,py) = candidates.DefaultIfEmpty((x+(i==2 ? 0 : i==0 ? -.3 : .3)*w,y+(i==2 ? .3 : -.3)*d)).First();
            }
            else
            {
                var n = normals[i==5 ? 2 : 1];
                var u = i==5 ? 0 : i==3 ? -.27 : .27;
                px = x + (n.X == 0 ? u*w : n.X*(w/2+radius));
                py = y + (n.Y == 0 ? u*d : n.Y*(d/2+radius));
            }
            Line($"  Profile {Names[i]}Circle = Circle2 {{ center: [{px:0.#########}mm, {py:0.#########}mm]; radius: {radius:0.#########}mm }}");
        }
        Line($"  Compose nest {{");
        Line($"    Base plate {{ profile: outline; from: {b.Bottom-10:0.#########}mm - lift; to: {b.Bottom:0.#########}mm - lift; role: Stock }}");
        for (int i=0;i<6;i++)
            Line($"    Boss {Names[i]} {{ on: plate.Top; profile: {Names[i]}Circle; height: {(i<3 ? "lift" : "lift + stopHeight")} }}");
        Line($"  }}");
        Line($"}}");
        return source.ToString();
    }

    public FixtureReview Review(FirmamentStepExportResult nest, InspectionProbe probe)
    {
        if (!(probe.BallDiameter > probe.StemDiameter && probe.StemDiameter > 0 && probe.Reach > probe.BallDiameter &&
            double.IsFinite(probe.Reach))) throw new InvalidDataException("Use finite lengths in mm with reach > ball diameter > stem diameter > 0.");
        var fixture = new InspectionGeometry(nest,Names);
        var plate = fixture.Base;
        var b = part.Base;
        var errors = new List<string>();
        if (plate.Top >= b.Bottom-Eps) errors.Add("Lower the plate below the part and leave room for the underside stylus.");
        var locators = new List<Locator>();
        for (int i=0;i<6;i++)
        {
            var post = fixture.Posts[i];
            int k = i<3 ? 0 : i<5 ? 1 : 2;
            var n = normals[k];
            var (name,x,y,r,top) = post;
            string? problem = null;
            Point3D point;
            if (k==0)
            {
                point = new(x,y,b.Bottom);
                if (Math.Abs(top-b.Bottom)>Eps) problem = top>b.Bottom ? "Pad penetrates the part. Lower it." : "Pad leaves a gap. Raise it.";
                else if (!part.Seated(x,y,r)) problem = "Move the whole pad onto solid datum material, away from openings.";
            }
            else
            {
                point = new Point3D(x,y,(b.Bottom+top)/2)-n*r;
                double delta = n.X != 0 ? n.X*(point.X-(n.X<0?b.X0:b.X1)) : n.Y*(point.Y-(n.Y<0?b.Y0:b.Y1));
                if (Math.Abs(delta)>Eps) problem = delta>0 ? "Close the gap to the side datum." : "Move the stop out of the part.";
                else if (top<=b.Bottom+Eps || top>=part.SideTop(normals[k])-Eps)
                    problem = "Raise the stop above the underside and keep it below the edge break.";
                else if (!part.OnSide(point,n)) problem = "Move the stop onto the straight datum wall.";
            }
            if (problem != null) errors.Add($"{name} · {problem}");
            locators.Add(new(frame[k],post,point,n,problem));
        }
        var center = new Point3D((b.X0+b.X1)/2,(b.Y0+b.Y1)/2,b.Bottom);
        int[] ranks = [..new[]{3,5,6}.Select(count => Rank(locators.Take(count).Where(l=>l.Problem==null),center))];
        if (ranks[2]!=6) errors.Add($"Constraint rank {ranks[2]}/6. Spread three seated pads into a triangle and separate the two secondary stops.");
        var turns = Enumerable.Range(0,3).Select(i => (locators[i].Contact-center).Cross(locators[(i+1)%3].Contact-center).Z).ToArray();
        if (!turns.All(v=>v>Eps) && !turns.All(v=>v< -Eps)) errors.Add("Surround the footprint center with the support triangle.");
        var access = new InspectionAccess(part, fixture, probe);
        var checks = rows.Select(access.Check).ToArray();
        foreach (var check in checks)
        {
            var missing = check.Item.DatumReferences.Where(d => !checks.Any(c => c.Item.Kind=="Datum" && c.Item.Name==d && c.Reachable));
            if (missing.Any()) check.Review = $"Resolve access to datum {string.Join(", ",missing)} first. " + check.Review;
        }
        return new(b,plate,locators.ToArray(),ranks,errors.ToArray(),probe,checks,notes,omitted) { GeometryOnly=geometryOnly };
    }

    // A seated point constrains n · (translation + rotation × r). Rank tests independence, not force closure.
    private static int Rank(IEnumerable<Locator> contacts, Point3D origin)
    {
        var rows = contacts.Select(l =>
        {
            var n = l.Normal;
            var m = (l.Contact-origin).Cross(n);
            return new[]{n.X,n.Y,n.Z,m.X,m.Y,m.Z};
        }).ToArray();
        int rank = 0;
        for (int col=0;col<6 && rank<rows.Length;col++)
        {
            var pivot = Enumerable.Range(rank,rows.Length-rank).MaxBy(i=>Math.Abs(rows[i][col]));
            if (Math.Abs(rows[pivot][col])<Eps) continue;
            (rows[rank],rows[pivot]) = (rows[pivot],rows[rank]);
            for(int i=rank+1;i<rows.Length;i++)
            {
                var f = rows[i][col]/rows[rank][col];
                for(int j=col;j<6;j++) rows[i][j]-=f*rows[rank][j];
            }
            rank++;
        }
        return rank;
    }
}
