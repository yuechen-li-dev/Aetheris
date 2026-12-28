using System.Globalization;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>XY in supplier coordinates. The wall normal points from the part into the jaw.</summary>
public sealed record GripSpan(MillMove Curve,int Face);
public sealed record GripSection(GripSpan[] Outline,MillMove[][] Holes);
public sealed record JawPlacement(double X,double Y,double Z,int RotationDegrees);
public sealed record ContourJaw(string Name,JawPlacement Installation,double Seat,double Wall,
    double ContactArea,int[] ContactFaces,MillMove[] Boundary,string Source);
public sealed record JawStop(int Face,MillPoint Contact,MillPoint Center,double Diameter,double From,double To,string Source);
public sealed record ContourJawPair(string Shop,string Vise,double Opening,double Grip,double ContactFrom,double ContactTo,
    int CirChecks,ContourJaw Fixed,ContourJaw Moving,bool JawsAloneConstrainXYTheta,JawStop? Stop)
{
    public bool ConstrainedXYTheta => JawsAloneConstrainXYTheta || Stop!=null;
}

internal sealed partial class CncBinding
{
    internal double ViseDimension(ShopFloor floor,string key) => Length(entries[floor.Vise],key);
}

/// <summary>Nominal pair for a pre-profiled XY workpiece. Match exposed tangent
/// lands, relieve the rest. Each local +Y points outboard, +Z is the insertion axis.</summary>
public static class ContourJaws
{
    const double Tol=1e-6;
    internal static string N(double x)=>x.ToString("0.############",CultureInfo.InvariantCulture);
    internal static MillPoint At(MillMove e,double t)
    {
        if(e.Center is not { } c)
            return new(e.Start.X+(e.End.X-e.Start.X)*t,e.Start.Y+(e.End.Y-e.Start.Y)*t);
        var angle=Math.Atan2(e.Start.Y-c.Y,e.Start.X-c.X)+e.Sweep*t;
        var r=e.Start.Distance(c);
        return new(c.X+r*Math.Cos(angle),c.Y+r*Math.Sin(angle));
    }

    // Exact support of a finite line/circular span in an arbitrary XY direction.
    internal static double Support(MillMove e,double x,double y)
    {
        double Dot(MillPoint p)=>x*p.X+y*p.Y;
        var h=Math.Max(Dot(e.Start),Dot(e.End));
        if(e.Center is not { } c)return h;
        var start=Math.Atan2(e.Start.Y-c.Y,e.Start.X-c.X);
        var delta=((Math.Atan2(y,x)-start)*Math.Sign(e.Sweep)+Math.Tau)%Math.Tau;
        return delta<=Math.Abs(e.Sweep)+1e-10 ? Math.Max(h,Dot(c)+e.Start.Distance(c)*double.Hypot(x,y)) : h;
    }

    public static ContourJawPair Plan(BrepBody body,GripSection section,double bottom,double top,double bandLow,double bandHigh,
        string library,string profile,double? stopDiameter=null)
    {
        BrepLocalEditValidation.RequireQualified(body,.001);
        return Plan(section,bottom,top,bandLow,bandHigh,library,profile,stopDiameter);
    }

    internal static ContourJawPair Plan(GripSection section,double bottom,double top,double bandLow,double bandHigh,
        string library,string profile,double? stopDiameter=null)
    {
        var shop=CncBinding.ReadShop(library);
        var floor=shop.ReadFloor(profile);
        double V(string key)=>shop.ViseDimension(floor,key);
        var width=V("jawWidth");
        var depth=V("jawDepth");
        var height=V("jawHeight");
        var grip=V("grip");
        var wall=V("minimumWall");
        var gap=V("clearance");
        var seat=V("seat");
        var minimum=V("minimumSeat");
        if(!(minimum>0 && V("minimumGrip")>0 && wall>0 && width>0 && V("minOpening")<V("maxOpening")))
            throw new InvalidDataException("Use positive minimum grip, seat and wall dimensions and check the vise travel.");
        var tool=floor.Mounted(floor.Finish.Tool);
        if(tool.Cutter.Kind!="FlatEndMill" || tool.Cutter.FluteLength<grip)
            throw new InvalidDataException("Select a flat finishing mill with enough flute length for the grip depth.");
        if(!(grip<top-bottom && height-grip>=wall && minimum<=seat && seat<=depth-wall && gap>0))
            throw new InvalidDataException("Reduce grip or seat depth to retain the minimum back and floor walls and expose the workpiece.");
        var low=Math.Max(bottom,bandLow);
        var high=Math.Min(bottom+grip,bandHigh);
        if(high-low<V("minimumGrip") || bandHigh<bottom+grip-Tol)
            throw new InvalidDataException("The constant section does not cover enough grip above the lower edge break. Change the grip or orient the part.");
        var outline=section.Outline;
        double Max(double x,double y)=>outline.Max(s=>Support(s.Curve,x,y));
        double cx=(Max(1,0)-Max(-1,0))/2;
        if(Max(1,0)+Max(-1,0)>width+Tol)
            throw new InvalidDataException("Choose wider jaw blanks to span the complete gripping outline.");
        var field=Field(outline.Select(s=>s.Curve));
        int checks=0;
        var normals=new List<Vector3D>();
        Vector3D Contact(MillPoint p,double u,double v) =>
            new(u,v,((p.X-cx)*v-(p.Y-(Max(0,1)-Max(0,-1))/2)*u)/width);
        var a=Build("FixedJaw",1);
        var b=Build("MovingJaw",-1);
        var opening=a.Installation.Y-b.Installation.Y+depth;
        if(opening<V("minOpening") || opening>V("maxOpening") || opening-2*depth<gap)
            throw new InvalidDataException("Change jaw depth or seat width to fit vise travel and keep the two toes apart.");
        bool located=Constrained(normals);
        JawStop? stop=null;
        if(!located && stopDiameter is double diameter)
        {
            double radius=diameter/2;
            // A separate locating pin must fit between the toes even before
            // cutting the reliefs. Try the middle of each straight flank.
            foreach(var span in outline.Where(s=>s.Curve.Center==null).OrderByDescending(s=>s.Curve.Length))
            {
                var line=span.Curve;
                if(line.Length<2*gap)continue;
                var point=At(line,.5);
                double u=(line.End.Y-line.Start.Y)/line.Length,v=(line.Start.X-line.End.X)/line.Length;
                var center=new MillPoint(point.X+u*radius,point.Y+v*radius);
                if(center.Y+radius+gap>a.Installation.Y-depth/2 ||
                   center.Y-radius-gap<b.Installation.Y+depth/2 || Math.Abs(center.X-cx)+radius>width/2)continue;
                checks++;
                double distance=field.Evaluate(new(center.X,center.Y,0));
                if(!double.IsFinite(distance)||Math.Abs(distance-radius)>Tol ||
                   !Constrained([..normals,Contact(point,u,v)]))continue;
                var source=$$"""
                    // Exposed stop tip in part coordinates. Supply its mounting separately.
                    Model LocatorTip {
                      units: mm
                      Profile pin = Circle2 { center: [{{N(center.X)}}mm, {{N(center.Y)}}mm]; radius: {{N(radius)}}mm }
                      Compose stop {
                        Base tip { profile: pin; from: {{N(bottom)}}mm; to: {{N(bottom+grip)}}mm; role: Stock }
                      }
                    }
                    """+"\n";
                stop=new(span.Face,point,center,diameter,bottom,bottom+grip,source);
                break;
            }
            if(stop==null)throw new InvalidDataException("No clear straight flank for this stop. Try a smaller diameter or an external locator.");
        }
        return new(profile,floor.Vise,opening,grip,low,high,checks,a,b,located,stop);

        ContourJaw Build(string name,int sign)
        {
            // Local coordinates put the supporting horizontal tangent at y=0.
            var y=Max(0,sign);
            double shelf=seat;
            foreach(var hole in section.Holes)
                shelf=Math.Min(shelf,y-hole.Max(e=>Support(e,0,sign))-gap);
            if(shelf<minimum-Tol)throw new InvalidDataException($"{name}: a bore interrupts the minimum seat. Move the bore or use a different fixture.");
            MillPoint Local(MillPoint p)=>new(sign*(p.X-cx),sign*p.Y-y);
            MillPoint World(MillPoint p)=>new(cx+sign*p.X,sign*(y+p.Y));
            var arcs=new List<(MillPoint C,double R,int Face,double Left,double Right)>();
            var flats=new List<GripSpan>();
            foreach(var span in outline)
            {
                var e=span.Curve;
                var p=Local(e.Start);
                var q=Local(e.End);
                if(e.Center is not { } center)
                {
                    if(Math.Abs(p.Y)<Tol && Math.Abs(q.Y)<Tol)flats.Add(span);
                    continue;
                }
                var c=Local(center);
                var r=p.Distance(c);
                if(e.Sweep<=0 || Math.Abs(c.Y+r)>Tol || Support(e,0,sign)<y-Tol)continue;
                double start=Math.Atan2(p.Y-c.Y,p.X-c.X);
                double turn=(Math.PI/2-start+Math.Tau)%Math.Tau;
                if(turn>Math.Tau-1e-7)turn=0;
                arcs.Add((c,r,span.Face,e.Sweep-turn,turn));
            }
            if(arcs.Count==0)throw new InvalidDataException($"{name}: choose a grip direction with a convex round shoulder at each side of the land.");
            var first=arcs.Min(a=>a.C.X);
            var last=arcs.Max(a=>a.C.X);
            if(Math.Abs(flats.Sum(f=>f.Curve.Length)-(last-first))>Tol)
                throw new InvalidDataException($"{name}: support lands are interrupted. Select a continuous gripping band.");
            var contacts=new List<int>(flats.Select(f=>f.Face));
            var left=Side(-1,first);
            var right=Side(1,last);
            var path=new List<MillMove>();
            void Line(MillPoint p,MillPoint q){if(p.Distance(q)>Tol)path.Add(new(p,q));}
            Line(left.End,left.Tangent);
            path.Add(new(left.Tangent,new(first,0),left.Center,-left.Angle));
            Line(new(first,0),new(last,0));
            path.Add(new(new(last,0),right.Tangent,right.Center,-right.Angle));
            Line(right.Tangent,right.End);
            // Endpoint normals span each matched arc (< pi) and flat.
            normals.Add(Contact(World(new(first,0)),0,sign));
            normals.Add(Contact(World(new(last,0)),0,sign));
            normals.Add(Contact(World(left.Tangent),-sign*Math.Sin(left.Angle),sign*Math.Cos(left.Angle)));
            normals.Add(Contact(World(right.Tangent),sign*Math.Sin(right.Angle),sign*Math.Cos(right.Angle)));
            var contactLength=last-first+left.Angle*left.Radius+right.Angle*right.Radius;
            // The exact support tests above bound the tangent runouts. CIR checks
            // the installed wall against the full outline, including concavities.
            foreach(var move in path)
            {
                double samples=Math.Ceiling(move.Length/Math.Min(.1,gap/2));
                if(!(samples>=1 && samples<=100000))
                    throw new InvalidDataException("Check stock dimensions and vise clearance before sampling this contact.");
                int n=(int)samples;
                for(int i=0;i<=n;i++)
                {
                    var p=World(At(move,(double)i/n));
                    var d=field.Evaluate(new(p.X,p.Y,0));
                    checks++;
                    if(!double.IsFinite(d)||d < -Tol || move.Center!=null && d>Tol)
                        throw new InvalidDataException($"{name}: wall fails the section distance check at ({N(p.X)}, {N(p.Y)}). Change the grip direction.");
                }
            }
            Line(right.End,new(width/2,right.End.Y));
            Line(new(width/2,right.End.Y),new(width/2,depth-shelf));
            Line(new(width/2,depth-shelf),new(-width/2,depth-shelf));
            Line(new(-width/2,depth-shelf),new(-width/2,left.End.Y));
            Line(new(-width/2,left.End.Y),left.End);
            var shift=depth/2-shelf;
            MillPoint Center(MillPoint p)=>p with {Y=p.Y-shift};
            var boundary=path.Select(m=>new MillMove(Center(m.Start),Center(m.End),
                m.Center is { } c?Center(c):null,m.Sweep)).ToArray();
            var placement=new JawPlacement(cx,sign*(y+shift),bottom+grip-height,sign==1?0:180);
            return new(name,placement,shelf,depth-shelf,contactLength*(high-low),contacts.Distinct().ToArray(),
                boundary,Source(name,width,depth,height,grip,boundary));

            (MillPoint Center,double Radius,double Angle,MillPoint Tangent,MillPoint End) Side(int direction,double x)
            {
                var arc=arcs.Where(a=>Math.Abs(a.C.X-x)<Tol).MaxBy(a=>direction<0?a.Left:a.Right);
                if(arc.R<=tool.Cutter.Diameter/2+Tol)
                    throw new InvalidDataException($"{name}: choose a mill smaller than Ø{N(2*arc.R)} mm for the shoulder.");
                // Keep a positively drafted release along Y. Shorten the contact
                // continuously when its tangent would intersect another lobe.
                var limit=Math.Min(Math.PI/4,direction<0?arc.Left:arc.Right);
                bool Clear(double angle)
                {
                    double u=direction*Math.Sin(angle),v=Math.Cos(angle);
                    return arc.R*(1-v)<shelf-gap && Max(u*sign,v*sign)-u*sign*cx-v*y<=u*x+v*arc.C.Y+arc.R+1e-9;
                }
                double angle=limit;
                if(!Clear(0))throw new InvalidDataException($"{name}: increase seat width or reduce clearance.");
                if(!Clear(limit))
                {
                    double lo=0,hi=limit;
                    for(int i=0;i<42;i++){double m=(lo+hi)/2;if(Clear(m))lo=m;else hi=m;}
                    angle=lo*.9;
                }
                if(angle<.05)throw new InvalidDataException($"{name}: insufficient exposed arc to locate laterally. Rotate the part or use a stop.");
                contacts.Add(arc.Face);
                var tangent=new MillPoint(x+direction*arc.R*Math.Sin(angle),arc.R*(Math.Cos(angle)-1));
                double length=Math.Min(width/2-direction*tangent.X,(tangent.Y+shelf)/Math.Tan(angle));
                return (arc.C,arc.R,angle,tangent,new(tangent.X+direction*length,tangent.Y-length*Math.Tan(angle)));
            }
        }
    }

    // Frictionless first-order planar form closure. Rank alone misses
    // unilateral escapes. A separating plane through the origin can be
    // rotated until it contains two independent generators of the cone.
    internal static bool Constrained(List<Vector3D> rows)
    {
        bool independent=false;
        for(int i=0;i<rows.Count;i++)
        for(int j=0;j<i;j++)
        {
            var axis=rows[i].Cross(rows[j]);
            if(axis.Length<Tol)continue;
            independent=true;
            double eps=Tol*axis.Length;
            if(!rows.Any(r=>r.Dot(axis)>eps)||!rows.Any(r=>r.Dot(axis)<-eps))return false;
        }
        return independent;
    }

    internal static SdfNode Field(IEnumerable<MillMove> moves)
    {
        var edges=moves.Select(m=>m.Center is { } c
            ? (SdfProfileEdge)new SdfProfileArc((c.X,c.Y),c.Distance(m.Start),
                Math.Atan2(m.Start.Y-c.Y,m.Start.X-c.X),m.Sweep)
            : new SdfProfileLine((m.Start.X,m.Start.Y),(m.End.X,m.End.Y)));
        return SdfProfileExtrusionNode.TryCreate([edges],-1,1)
            ?? throw new InvalidDataException("The gripping loop exceeds CIR precision.");
    }

    /// <summary>Review one pre-sized blank held independently on the lower stock.
    /// The exported wall is the machining target. All motion is derived again from Compose.</summary>
    public static string MachiningJob(string library,string profile,string name)
    {
        var shop=CncBinding.ReadShop(library);
        var floor=shop.ReadFloor(profile);
        var pass=floor.Finish;
        var material=floor.Mounted(pass.Tool).CuttingData?.Material ??
            throw new InvalidDataException("Declare cutting data for the jaw mill.");
        string V(string key)=>N(shop.ViseDimension(floor,key))+"mm";
        return $$"""
            schema CNC
            // One centered, pre-sized blank. Independent vise, work zero at top center.
            // Review actual stock, fasteners and clamping before use.
            include Workpiece: Part = Firmament("../{{name}}").{{name}};
            include "shop";
            Static Billet: RectangularStock = RectangularStock {
              material: {{System.Text.Json.JsonSerializer.Serialize(material)}}
              width: {{V("jawWidth")}}
              depth: {{V("jawDepth")}}
              bottom: 0mm
              top: {{V("jawHeight")}}
            }
            Instance Holding: VisePlateCycle {
              vise: {{floor.Vise}}
              facing: {{pass.Name}}
              breakthrough: {{N(floor.Breakthrough)}}mm
            }
            Instance CutJaw: MillingSetup {
              axis: +Z
              machine: {{floor.Machine.Name}}
              origin: [0mm, 0mm, Billet.top]
              clearance: {{N(floor.Clearance)}}mm
              travelMin: [-{{N(floor.TravelX)}}mm, -{{N(floor.TravelY)}}mm, -{{N(floor.TravelDown)}}mm]
              travelMax: [{{N(floor.TravelX)}}mm, {{N(floor.TravelY)}}mm, {{N(floor.TravelUp)}}mm]
              tools: [{{pass.Tool}}]
              roughing: {{pass.Name}}
              finishing: {{pass.Name}}
              plateCycle: Holding
            }
            Job JawReview { target: Workpiece; stock: Billet; setups: [CutJaw] }
            """+"\n";
    }

    internal static string Trace(MillMove[] path)
    {
        var guides=new StringBuilder();
        var names=new List<string>();
        void Point(string id,MillPoint p)=>guides.AppendLine($"    Point2 {id} {{ position: [{N(p.X)}mm, {N(p.Y)}mm] }}");
        for(int i=0;i<path.Length;i++)Point("P"+i,path[i].Start);
        for(int i=0;i<path.Length;i++)
        {
            var j=(i+1)%path.Length;
            if(path[i].Center is { } c)
            {
                Point("C"+i,c);
                if(path[i].Sweep<0)
                {
                    guides.AppendLine($"    Arc2 A{i} {{ center: C{i}; from: P{j}; to: P{i} }}");
                    names.Add($"Reverse A{i} as E{i}");
                }
                else
                {
                    guides.AppendLine($"    Arc2 E{i} {{ center: C{i}; from: P{i}; to: P{j} }}");
                    names.Add("E"+i);
                }
            }
            else
            {
                guides.AppendLine($"    Line2 E{i} {{ from: P{i}; to: P{j} }}");
                names.Add("E"+i);
            }
        }
        return $$"""
              Concept Struct GripLayout on XY {
            {{guides}}  }
              Profile wall using GripLayout { Loop Outer { {{string.Join(" |> ",names)}} |> Close } }
            """;
    }

    internal static string Source(string name,double width,double depth,double height,double grip,MillMove[] path,string holes="")
    {
        return $$"""
            // Local XY is centered on the blank. +Y points to the carrier.
            Model {{name}} {
              units: mm
            {{Trace(path)}}
              Profile stock = Rect2 { center: [0mm, 0mm]; size: [{{N(width)}}mm, {{N(depth)}}mm] }
              Compose jaw {
                Base backing { profile: stock; from: 0mm; to: {{N(height-grip)}}mm; role: Stock }
                Boss land { on: Top; profile: wall; height: {{N(grip)}}mm }
            {{holes}}  }
            }
            """+"\n";
    }
}
