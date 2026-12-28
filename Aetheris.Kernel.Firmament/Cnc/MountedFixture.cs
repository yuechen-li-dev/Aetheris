using System.Text.Json.Serialization;
using static Aetheris.Kernel.Firmament.Cnc.ContourJaws;

namespace Aetheris.Kernel.Firmament.Cnc;

// Local component origin and yaw in the common top-center G54 frame.
// Threaded receivers and shanks meet at nominal major diameter.
public sealed record MountedItem(string Name,string Phase,JawPlacement Placement,
    [property:JsonIgnore] string Source);

public sealed record MountedFixture(JawMount Mount,double LoadedGap,double FreeGap,double ReleaseTravel,double Clearance,
    double ScrewEngagement,JawPlacement WorkOrigin,FixtureBox FixedBlank,FixtureBox MovingBlank,
    FixtureBox[] Obstacles,MountedItem[] Items)
{
    internal static MountedFixture Create(ContourJawPair pair,CncBinding shop,ShopFloor floor,JawMount mount)
    {
        if(!pair.ConstrainedXYTheta)
            throw new InvalidDataException("Part can turn. Supply a stop diameter and verify the locator before planning the mounted pair.");
        if(pair.Vise!=mount.Vise || floor.Vise!=mount.Vise)
            throw new InvalidDataException("Choose a mount for the selected vise.");
        double V(string key)=>shop.ViseDimension(floor,key);
        double w=V("jawWidth"),d=V("jawDepth"),h=V("jawHeight"),back=V("carrierDepth"),
            rise=V("carrierHeight"),bed=V("bedHeight"),gap=V("clearance");
        double half=pair.Opening/2,slot=pair.Opening-2*d,shoe=-h-rise;
        double pitch=mount.BoltPitch/2,boltY=d/2-mount.BoltFromBack;
        double reach=mount.ScrewLength-(h-4.5);
        if(Math.Abs(pair.Grip-V("grip"))>1e-7 || Math.Abs(pair.Fixed.Seat+pair.Fixed.Wall-d)>1e-7 ||
           Math.Abs(pair.Moving.Seat+pair.Moving.Wall-d)>1e-7 ||
           Math.Abs(pair.Fixed.Installation.Y-pair.Moving.Installation.Y+d-pair.Opening)>1e-7 ||
           Math.Abs(pair.Fixed.Installation.X-pair.Moving.Installation.X)>1e-7 ||
           Math.Abs(pair.Fixed.Installation.Z-pair.Moving.Installation.Z)>1e-7 ||
           pair.Fixed.Installation.RotationDegrees!=0 || pair.Moving.Installation.RotationDegrees!=180)
            throw new InvalidDataException("Regenerate the jaw pair for the selected vise and closed positions.");
        double release=mount.TakeUp+gap;
        if(!(slot>0 && pair.Opening+mount.TakeUp+gap<=V("maxOpening") &&
             mount.TakeUp>1e-8 && mount.TakeUp<slot && mount.SpacerLength<=w && mount.SpacerLength>=mount.BoltPitch))
            throw new InvalidDataException("Check vise travel for the free spacer and insertion clearance. Span the bolt pitch without exceeding jaw width.");
        if(!(mount.SpacerHeight>rise && shoe+mount.SpacerHeight<-pair.Grip-gap))
            throw new InvalidDataException("Spacer must bear against both jaws above the shoes and stay below the cut by the fixture clearance.");
        if(!(pitch>4+gap && w/2-pitch>=4+gap && mount.BoltFromBack>=4+gap &&
             Math.Min(pair.Fixed.Wall,pair.Moving.Wall)-mount.BoltFromBack>=4+gap))
            throw new InvalidDataException("Move the Ø8 counterbores into the continuous back wall, clear of the cut, carrier and ends.");
        if(!(h>4.5+gap && reach>=4 && reach+1+gap<rise))
            throw new InvalidDataException("Change M4 screw length for at least 4 mm engagement and a blind receiver with bottom clearance.");
        var origin=new JawPlacement(pair.Fixed.Installation.X,(pair.Fixed.Installation.Y+pair.Moving.Installation.Y)/2,
            pair.Fixed.Installation.Z+h,0);
        var items=new List<MountedItem>();
        var boxes=new List<FixtureBox>();
        var zero=new JawPlacement(0,0,0,0);
        void Add(string name,string phase,string source,JawPlacement? place=null)=>items.Add(new(name,phase,place??zero,source));
        string Two(Func<string,double,string> feature)=>feature("Left",-pitch)+"\n"+feature("Right",pitch)+"\n";
        string holes=Two((key,x)=>$"    Hole<Counterbore> tie{key} {{ on: +Z; center: [{N(x)}mm, {N(boltY)}mm]; diameter: 4.5mm; counterboreDiameter: 8mm; counterboreDepth: 4.5mm; end: ThroughAll }}");
        FixtureBox Jaw(string side,ContourJaw jaw,int sign)
        {
            var place=new JawPlacement(0,sign*(half-d/2),-h,sign>0?0:180);
            Add(side+"Stock","blank",Block(side+"Stock",0,0,w,d,0,h,holes),place);
            Add(side+"Jaw","finished",Source(side+"Jaw",w,d,h,pair.Grip,jaw.Boundary,holes),place);
            var carrier=side+"Carrier";
            var sockets=Two((key,x)=>$"    Hole<Shaft> thread{key} {{ on: +Z; center: [{N(x)}mm, {N(sign*(half-mount.BoltFromBack))}mm]; diameter: 4mm; end: Blind({N(reach+1)}mm) }}");
            double y=sign*(half+(back-d)/2);
            string fence=$"    Boss fence {{ on: Top; profile: upright; height: {N(rise)}mm }}\n";
            Add(carrier,"both",Block(carrier,0,y,w,d+back,shoe,-h,fence+sockets,
                Rect("upright",0,sign*(half+back/2),w,back)));
            boxes.Add(new(carrier+" shoe",-w/2,w/2,y-(d+back)/2,y+(d+back)/2,shoe,-h));
            boxes.Add(new(carrier+" fence",-w/2,w/2,sign>0?half:-half-back,sign>0?half+back:-half,-h,-h+rise));
            foreach(double x in new[]{-pitch,pitch})
            {
                string name=side+(x<0?"Left":"Right")+"Screw";
                double cy=sign*(half-mount.BoltFromBack);
                Add(name,"both",Fastener(name,x,cy,-4.5,mount.ScrewLength,2,3.5,4));
                // Protect the entire pre-bore, including the land around the head.
                boxes.Add(new(name+" bore",x-4,x+4,cy-4,cy+4,-h-reach,0));
            }
            return new(side+" blank",-w/2,w/2,sign>0?slot/2:-half,sign>0?half:-slot/2,-h,0);
        }
        var a=Jaw("Fixed",pair.Fixed,1);
        var b=Jaw("Moving",pair.Moving,-1);
        double top=shoe+mount.SpacerHeight;
        Add("PreloadSpacer","cut",Block("PreloadSpacer",0,0,mount.SpacerLength,slot,shoe,top));
        Add("FreeSpacer","free",Block("FreeSpacer",0,-mount.TakeUp/2,mount.SpacerLength,slot+mount.TakeUp,shoe,top));
        boxes.Add(new("PreloadSpacer",-mount.SpacerLength/2,mount.SpacerLength/2,-slot/2,slot/2,shoe,top));
        string baseHoles="";
        if(pair.Stop is { } stop)
        {
            double x=stop.Center.X-origin.X,y=stop.Center.Y-origin.Y,r=stop.Diameter/2;
            double railWidth=slot-2*gap,deck=-pair.Grip-gap,root=deck-mount.StopSocket;
            double under=shoe-bed,engagement=16-(bed-3.5);
            if(!(railWidth/2>=Math.Max(1.5,Math.Abs(y)+r)+gap && w/2-Math.Abs(x)>r+gap &&
                 Math.Abs(Math.Abs(x)-pitch)>r+1.5+gap && mount.StopSocket>=stop.Diameter &&
                 root>shoe+gap && engagement>=3 && engagement+1+gap<deck-shoe && bed>3.5+gap))
                throw new InvalidDataException("Locator socket or M3 rail screws lack engagement or clearance. Adjust stop diameter, bolt pitch or rail and bed dimensions.");
            baseHoles=Two((k,u)=>$"    Hole<Counterbore> clearance{k} {{ on: -Z; center: [{N(u)}mm, 0mm]; diameter: 3.4mm; counterboreDiameter: 6mm; counterboreDepth: 3.5mm; end: ThroughAll }}");
            var taps=Two((k,u)=>$"    Hole<Shaft> thread{k} {{ on: -Z; center: [{N(u)}mm, 0mm]; diameter: 3mm; end: Blind({N(engagement+1)}mm) }}");
            var socket=$"    Hole<Shaft> socket {{ on: +Z; center: [{N(x)}mm, {N(y)}mm]; diameter: {N(stop.Diameter)}mm; end: Blind({N(mount.StopSocket)}mm) }}\n";
            // Register the rail on two fitted pins. The clearance screws
            // carry clamp load only. Pins leave with the rail before cutting.
            foreach(int side in new[]{-1,1})
            {
                var key=side<0?"Left":"Right";
                double u=side*pitch/2;
                if(bed<=3.5+gap || pitch-Math.Abs(u)<=4+gap ||
                   Math.Abs(u-x)<=r+1+gap || deck-shoe<=4+gap)
                    throw new InvalidDataException("Move the stop or change the pitch to clear the rail register pins.");
                string bore=$"center: [{N(u)}mm, 0mm]; diameter: 2mm; end: Blind(3.5mm)";
                baseHoles+=$"    Hole<Shaft> dowel{key} {{ on: +Z; {bore} }}\n";
                taps+=$"    Hole<Shaft> dowel{key} {{ on: -Z; {bore} }}\n";
                string id="Register"+key;
                Add(id,"locate",Solid(id,Circle("outline",u,0,1),shoe-3,shoe+3,""));
            }
            Add("StopRail","locate",Block("StopRail",0,0,w,railWidth,shoe,deck,taps+socket));
            Add("StopPin","locate",Solid("StopPin",Circle("outline",x,y,r),root,0,""));
            foreach(double u in new[]{-pitch,pitch})
            {
                string name=u<0?"RailLeftScrew":"RailRightScrew";
                Add(name,"locate",Fastener(name,u,0,under+3.5,16,1.5,2.75,3,true));
            }
        }
        Add("Bed","both",Block("Bed",0,-release/2,w,pair.Opening+2*back+release,shoe-bed,shoe,baseHoles));
        boxes.Add(new("Bed",-w/2,w/2,-half-back-release,half+back,shoe-bed,shoe));
        return new(mount,slot,slot+mount.TakeUp,release,gap,reach,origin,a,b,boxes.ToArray(),items.ToArray());
    }

    static string Rect(string id,double x,double y,double width,double depth)=>
        $"Profile {id} = Rect2 {{ center: [{N(x)}mm, {N(y)}mm]; size: [{N(width)}mm, {N(depth)}mm] }}";
    static string Circle(string id,double x,double y,double r)=>
        $"Profile {id} = Circle2 {{ center: [{N(x)}mm, {N(y)}mm]; radius: {N(r)}mm }}";
    static string Block(string name,double x,double y,double w,double d,double z0,double z1,string cuts="",string more="")=>
        Solid(name,Rect("outline",x,y,w,d)+"\n  "+more,z0,z1,cuts);
    static string Fastener(string name,double x,double y,double shoulder,double length,double r,double head,double height,bool up=false)
    {
        var lower=Circle("outline",x,y,up?head:r);
        var upper=Circle("upper",x,y,up?r:head);
        return Solid(name,lower+"\n  "+upper,shoulder-(up?height:length),shoulder,
            $"    Boss cap {{ on: Top; profile: upper; height: {N(up?length:height)}mm }}\n");
    }
    static string Solid(string name,string profiles,double bottom,double top,string features)=>$$"""
        Model {{name}} {
          units: mm
          {{profiles}}
          Compose body {
            Base baseStock { profile: outline; from: {{N(bottom)}}mm; to: {{N(top)}}mm; role: Stock }
        {{features}}  }
        }
        """+"\n";
}
