using System.Globalization;
using System.Text;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Cnc;

/// <summary>A review proposal for the standard shop.firmament. No verification or post authority.</summary>
public sealed record CncSetupProposal(string Model, Blank Blank, string Source, int Exits, string[] Tools)
{
    public StepPlateEvidence? RecoveredPlate { get; init; }

    public static CncSetupProposal FromStep(string text, out string part, bool useVise = false, bool flip = false)
    {
        var hash = Modules.FirmamentDependencyLock.HashText(text.Replace("\r\n","\n",StringComparison.Ordinal).Replace('\r','\n'));
        part = $$"""
            Model SupplierPlate {
                units: mm
                InlineStep part { path: "supplier.step"; textSha256: "{{hash}}" }
            }
            """ + "\n";
        return Generate(part, new Dictionary<string,string> { ["supplier.step"] = text },useVise,flip);
    }

    public static CncSetupProposal Generate(string part) => Generate(part, new Dictionary<string,string>());

    public static CncSetupProposal Generate(string part, IReadOnlyDictionary<string,string> resources, bool useVise = false, bool flip = false)
    {
        useVise |= flip;
        PerimeterPlanning.Box footprint = default;
        Blank Stock(PrismaticSectionStackConstruction stack)
        {
            var bottom = stack.Slabs.MinBy(s => s.From);
            if (bottom?.MaterialRegions is not [var region])
                throw new InvalidDataException("Use one connected rectangular footprint on the bottom of the plate.");
            footprint = PerimeterPlanning.Footprint(region.Outer);
            var (x0,y0,x1,y1) = footprint;
            if (useVise)
            {
                if (Math.Abs(x0+x1)>1e-7 || Math.Abs(y0+y1)>1e-7)
                    throw new InvalidDataException("Center the footprint on XY for pre-sized vise stock.");
                return new(x1-x0,y1-y0,bottom.From,stack.Slabs.Max(s => s.To)+2);
            }
            // The stock representation is centered in world XY. Keep a 4 mm profile strip
            // on the near side and stay within the 6 mm perimeter step on the far side.
            if (Math.Abs(x0+x1) > 2 || Math.Abs(y0+y1) > 2)
                throw new InvalidDataException("Center the base in XY to keep both profile strips within the review mill's step-over.");
            return new(2*Math.Max(-x0,x1)+8, 2*Math.Max(-y0,y1)+8, bottom.From, stack.Slabs.Max(s => s.To)+2);
        }
        var report = ComposeRemoval.InspectCore(part, ".", Stock, resources);
        var blank = report.Blank;
        if (report.ShadowVolume > 1e-6 || report.OutsideStack is not ([] or [{ Kind: "Chamfer", Support: "Top" }]))
            throw new InvalidDataException("Use top-accessible features and at most one top outside chamfer. An undercut or other finish needs a separate operation.");

        if (useVise && report.OutsideStack.Length != 0)
            throw new InvalidDataException("Finish the outside rim in another setup or select the bonded profile cycle.");
        var holes = report.Features.Where(f => f.Diameter.HasValue).ToArray();
        var (left,bottom,right,top) = footprint;
        const double inset = 1, gap = 0.5;
        var reliefs = new List<string>();
        if (!useVise && (right-left <= 2*inset || top-bottom <= 2*inset))
            throw new InvalidDataException("Use a larger base or a custom fixture. The inset leaves no pad area.");
        for (int i=0; i<holes.Length; i++)
        {
            var h = holes[i];
            if (Math.Abs(h.From-blank.Bottom) > 1e-7)
                throw new InvalidDataException($"{h.Name} is blind. The review cycle needs through holes exiting the underside.");
            if (useVise) continue;
            double x = h.X!.Value, y = h.Y!.Value, diameter = h.Diameter!.Value, r = diameter/2+gap;
            if (x-r <= left+inset || x+r >= right-inset || y-r <= bottom+inset || y+r >= top-inset)
                throw new InvalidDataException($"Move {h.Name} farther from the edge or design a custom support. Its drill exit needs more than 1.5 mm of wall for this pad.");
            foreach (var other in holes.Take(i))
                if (double.Hypot(x-other.X!.Value,y-other.Y!.Value) <= r+other.Diameter!.Value/2+gap)
                    throw new InvalidDataException($"Separate {h.Name} and {other.Name} or design a custom support. The exit reliefs overlap.");
            // 118 degree point, 0.3 mm breakthrough, at least another millimeter below the tip.
            var depth = Math.Ceiling(diameter/2/Math.Tan(59*Math.PI/180)+1.3);
            reliefs.Add($"[{Mm(x)}, {Mm(y)}, {Mm(2*r)}, {Mm(depth)}]");
        }

        var pockets = report.Bands.SelectMany(b => b.Regions).Where(r => r.Kind == "Pocket");
        var radius = pockets.Select(r => MillArea.Read(r,false,blank,[0,0,0]).Radius).DefaultIfEmpty(double.PositiveInfinity).Min();
        if (radius <= 2.200001)
            throw new InvalidDataException("Increase the smallest pocket radius above 2.2 mm or supply a smaller end mill and roughing allowance.");
        bool narrow = radius <= 3.200001;
        bool planar = report.Features.Any(f => f.Kind is "Pocket" or "Boss");
        var tools = new List<string>();
        var names = new List<string>();
        var declarations = new StringBuilder();
        int lastSlot = 2;
        void Mount(string name, string kind, double diameter, string shape, string data, int projection)
        {
            if (diameter > 24) throw new InvalidDataException($"Select a custom tool and holder for the {Mm(diameter)} {kind}.");
            int slot = ++lastSlot;
            names.Add(name);
            tools.Add($"T{slot} · {kind} Ø{Number(diameter)}");
            declarations.AppendLine($$"""
                Static {{name}}Cutter: {{kind}} = {{kind}} { diameter: {{Mm(diameter)}}; {{shape}} }
                Static {{name}}Data: CuttingData = {{data}} with { cutterDiameter: {{Mm(diameter)}} }
                Instance {{name}}: ToolAssembly { cutter: {{name}}Cutter; cuttingData: {{name}}Data; slot: {{slot}}; stickout: {{projection}}mm; holderDiameter: 32mm }
                """);
        }
        if (planar)
        {
            if (!narrow) { names.Add("Rougher"); tools.Add("T1 · FlatEndMill Ø6"); }
            names.Add("Finisher");
            tools.Add("T2 · FlatEndMill Ø4");
        }
        Mount("ProfileTool","FlatEndMill",12,"fluteLength: 22mm; length: 75mm; flutes: 3","RoughData",36);
        foreach (var diameter in holes.Select(h => h.Diameter!.Value).Distinct().Order())
            Mount("Shaft"+(lastSlot+1),"Drill",diameter,"fluteLength: 40mm; length: 80mm; pointAngle: 118deg","DrillData",46);
        foreach (var diameter in holes.Where(h => h.Kind == "Counterbore").Select(h => h.SeatDiameter!.Value).Distinct().Order())
            Mount("Seat"+(lastSlot+1),"Counterbore",diameter,"fluteLength: 15mm; length: 60mm; flutes: 3","SeatData",30);
        var sinks = holes.Where(h => h.Kind == "Countersink").ToArray();
        bool bevel = sinks.Length > 0 || report.OutsideStack.Length > 0;
        if (bevel)
        {
            if (sinks.Any(h => h.SinkAngle != 90 || h.Diameter <= 2))
                throw new InvalidDataException("Use a 90 degree countersink with a shaft above 2 mm or supply a matching tapered tool.");
            Mount("EdgeTool","ChamferMill",Math.Max(14,sinks.Select(s => s.SeatDiameter!.Value+2).DefaultIfEmpty().Max()),
                "tipDiameter: 2mm; pointAngle: 90deg; fluteLength: 12mm; length: 55mm; flutes: 2","FinishData",26);
        }
        if (lastSlot > 12) throw new InvalidDataException("Reduce the number of distinct tool sizes or supply a larger magazine.");
        var nest = useVise ? "// Stock is pre-sized in X and Y. Check the actual clamping band." : $$"""
            Instance Nest: BondedPad {
                center: [{{Mm((left+right)/2)}}, {{Mm((bottom+top)/2)}}]
                width: {{Mm(right-left-2*inset)}}
                depth: {{Mm(top-bottom-2*inset)}}
                height: 16mm
                {{(reliefs.Count == 0 ? "" : "reliefs: [" + string.Join(", ",reliefs) + "]")}}
            }
            """;
        var second = "";
        if (flip)
        {
            var datum = FlipRegistration.Datum(holes);
            if (planar || datum == null)
                throw new InvalidDataException(FlipRegistration.Requirements);
            blank = blank with { Bottom = blank.Bottom - 1 };
            second = $$"""
                Instance Op20: MillingSetup {
                    axis: +Z
                    flipFrom: Op10
                    flipAxis: +X
                    datumHole: "{{datum.Name}}"
                    datumXY: [{{Mm(datum.X!.Value)}}, {{Mm(-datum.Y!.Value)}}]
                    origin: [0mm, 0mm, Billet.bottom]
                    machine: ReviewMill
                    clearance: 5mm
                    travelMin: [-150mm, -110mm, -50mm]
                    travelMax: [150mm, 110mm, 30mm]
                    tools: [{{string.Join(", ",names)}}]
                    roughing: Perimeter
                    finishing: Perimeter
                    plateCycle: Cycle
                }
                """;
        }
        var source = $$"""
            schema CNC
            // Proposed software review only. Check tooling, support, material and cutting data independently.
            include Workpiece: Part = Firmament("part").{{report.Model}};
            include "shop";

            Static Billet: RectangularStock = RectangularStock {
                material: "6061-T6 aluminum"
                width: {{Mm(blank.Width)}}
                depth: {{Mm(blank.Depth)}}
                bottom: {{Mm(blank.Bottom)}}
                top: {{Mm(blank.Top)}}
            }
            {{nest}}

            {{declarations}}
            Instance Perimeter: MillPass {
                tool: ProfileTool
                maxStepDown: 3mm
                maxStepOver: 6mm
                wallAllowance: 0mm
                floorAllowance: 0mm
            }
            {{(narrow ? "Instance Compact: MillPass { tool: Finisher; maxStepDown: 2mm; maxStepOver: 1mm; wallAllowance: 0.2mm; floorAllowance: 0.1mm }" : "")}}
            Instance Cycle: {{(useVise ? "VisePlateCycle" : "ProfiledPlateCycle")}} {
                facing: Perimeter
                breakthrough: 0.3mm
                {{(useVise ? "vise: ReviewVise" : "support: Nest\n    profile: Perimeter")}}
                {{(bevel ? "chamfer: EdgeTool" : "")}}
            }
            Instance Op10: MillingSetup {
                axis: +Z
                machine: ReviewMill
                origin: [0mm, 0mm, Billet.top]
                clearance: 5mm
                travelMin: [-150mm, -110mm, -50mm]
                travelMax: [150mm, 110mm, 30mm]
                tools: [{{string.Join(", ",names)}}]
                roughing: {{(!planar ? "Perimeter" : narrow ? "Compact" : "Bulk")}}
                finishing: {{(planar ? "Finish" : "Perimeter")}}
                // passOrder: "MinimizeToolChanges"
                plateCycle: Cycle
            }
            {{second}}
            Job ReviewJob { target: Workpiece; stock: Billet; setups: [{{(flip ? "Op10, Op20" : "Op10")}}] }
            """;
        return new(report.Model,blank,source.ReplaceLineEndings("\n")+"\n",holes.Length,tools.ToArray())
        {
            RecoveredPlate = report.RecoveredPlate
        };
    }

    private static string Number(double n) => n.ToString("0.############", CultureInfo.InvariantCulture);
    private static string Mm(double n) => Number(n)+"mm";
}
