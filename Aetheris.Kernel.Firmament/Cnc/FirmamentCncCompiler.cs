using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record CncTool(string Name, string Kind, double Diameter, double FluteLength, double Length,
    int? Flutes = null, double? PointAngle = null, double? TipDiameter = null);
public sealed record CncAssembly(string Name, int Slot, CncTool Cutter, double Stickout, double HolderDiameter);
public sealed record MillingPolicy(string Name, string Tool, double MaxStepDown, double MaxStepOver,
    double WallAllowance, double FloorAllowance);
public sealed record WorkBand(double From, double To, double RemovalVolume);
public sealed record WorkHole(string Name, double X, double Y, double EntryZ, double EndZ, double Diameter,
    double? SeatDiameter, double? SeatDepth, string[] MatchingDrills);
public sealed record MillingSetup(string Name, string Axis, double[] Origin, double Clearance, double ClearanceZ,
    CncAssembly[] Tools, MillingPolicy Roughing, MillingPolicy Finishing, WorkBand[] Bands, WorkHole[] Holes)
{
    public MillingPath[] Paths { get; init; } = [];
    public PlateCycle? PlateCycle { get; init; }
    public MotionProgram? Program { get; init; }
}
public sealed record CncJob(string Name, string Target, string Stock, string Material, MillingSetup[] Setups,
    RemovalReport Removal, SetupCoverage[] Coverage)
{
    public bool Complete => Coverage.Length > 0 && Coverage.All(c => c.Complete) &&
        Setups.All(s => s.Program is { Ready: true });
    // A complete operation plan still needs independent verification and a controller post.
    public bool CanPost => false;
}
public sealed record CncCompilation(CncJob? Job, IReadOnlyList<FirmamentV2ValidationDiagnostic> Diagnostics)
{
    public bool IsSuccess => Job != null && Diagnostics.Count == 0;
}

/// <summary>Bind a CNC job through the shared syntax, project graph and dimensional evaluator.
/// Compiles a setup review only. No machine commands are generated.</summary>
public static class FirmamentCncCompiler
{
    public static CncCompilation Compile(string path)
    {
        path = Path.GetFullPath(path);
        try
        {
            var source = File.ReadAllText(path);
            var frontend = FirmamentFrontendSchemas.Select(source);
            if (!frontend.IsSuccess) return new(null, frontend.LocatedDiagnostics);
            if (frontend.Schema != FirmamentFrontendSchema.CNC)
                return Failure("cnc-schema", "Begin the job with schema CNC.", path);
            var graph = FirmamentModuleGraph.Load(frontend.Source, path);
            if (graph.Diagnostics.Count > 0)
                return new(null, graph.Diagnostics.Select(d => new FirmamentV2ValidationDiagnostic(d.Code, "error", d.Message)
                {
                    SourceFile = d.SourceSpan?.Source ?? path,
                    SourceSpan = d.SourceSpan is { } span ? new(span.Start, span.Length) : null
                }).ToArray());
            var projection = graph.ProjectSource(graph.Root);
            try
            {
                return new(new CncBinding(graph, projection.Text).Bind(), []);
            }
            catch (CncBinding.Rejection error)
            {
                var origin = projection.Original(error.Span);
                var file = origin?.Source ?? path;
                var text = file == path ? source : File.ReadAllText(file);
                var span = origin == null ? new FirmamentV2SourceSpan(0, 0) : new(origin.Start, origin.Length);
                return new(null, [FirmamentFrontendSchemas.Located(text, error.Code, error.Message, span) with
                    { SourceFile = file, Stage = "CNC binding", Target = null }]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failure("cnc-input", ex.Message, path);
        }
    }

    private static CncCompilation Failure(string code, string message, string path) =>
        new(null, [new(code, "error", message) { SourceFile = path }]);
}

internal sealed class CncBinding(FirmamentModuleGraph graph, string source)
{
    internal sealed class Rejection(string code, string message, FirmamentV2SourceSpan span) : Exception(message)
    {
        internal string Code { get; } = code;
        internal FirmamentV2SourceSpan Span { get; } = span;
    }

    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FirmamentNumericEvaluation.Value> values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CncTool> cutters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CncAssembly> assemblies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MillingPolicy> policies = new(StringComparer.Ordinal);

    internal CncJob Bind()
    {
        var syntax = FirmamentSyntaxParser.Parse(source);
        if (!syntax.IsSuccess) throw Diagnostic(syntax.Diagnostics[0]);
        var concepts = new FirmamentConcepts(source);
        if (concepts.Diagnostics.Count > 0) throw Diagnostic(concepts.Diagnostics[0]);
        foreach (var statement in syntax.Document.Statements)
        {
            if (statement is not DeclarationSyntax { Name: { } name, Body: not null, HasParameterList: false,
                Type.Arguments.Count: 0, Initializer: null, ResultType: null, Clauses.Count: 0, Occurrence: false, Target: null } d)
                throw new Rejection("cnc-declaration", "Use a Job, a structural Concept or a typed Concept Struct.", statement.Span);
            if (d.Type.Name.Text == "Concept" && d.Modifiers.Count == 0 && concepts.HasContract(name.Text))
            {
                if (IsBuiltIn(name.Text) || name.Text == "Job")
                    throw new Rejection("cnc-contract", $"'{name.Text}' is a built-in CNC type. Choose another contract name.", name.Span);
                continue;
            }
            var job = d.Type.Name.Text == "Job" && d.Modifiers.Count == 0 && d.Annotation == null;
            var kind = job ? "Job" : d.Type.Name.Text == "Struct" && d.Modifiers is [{ Name.Text: "Concept", Arguments.Count: 0 }]
                && d.Annotation is ReferenceSyntax type ? type.Name.Text : null;
            if (kind == null || !job && kind == "Job")
                throw new Rejection("cnc-declaration", "Use Job Name or Concept Struct Name: Type.", d.Span);
            if (!entries.TryAdd(name.Text, new(d, name.Text, kind)))
                throw new Rejection("cnc-duplicate", $"'{name.Text}' is declared twice. Give each item a unique name.", name.Span);
        }
        var jobs = Of("Job");
        if (jobs.Length != 1) throw new Rejection("cnc-job", "Declare exactly one Job.", syntax.Document.Span);
        var root = jobs[0];
        var target = root.Identifier("target");
        var stock = root.Link("stock", entries);
        if (stock.Kind != "RectangularStock" || Of("RectangularStock").Length != 1)
            throw root.Error("stock", "Use one RectangularStock for the job.");
        if (stock.Field("material") is not LiteralSyntax { Kind: LiteralKind.String } label
            || FirmamentSyntaxValues.Reference(label) is not { } material || string.IsNullOrWhiteSpace(material))
            throw stock.Error("material", "Name the stock material in quotes.");
        var blank = new Blank(Length(stock, "width"), Length(stock, "depth"), Mm(stock, "bottom"), Mm(stock, "top"));
        if (blank.Top <= blank.Bottom) throw stock.Error("top", "Set top above bottom in part coordinates.");
        foreach (var item in entries.Values.Where(e => e.Kind is "FlatEndMill" or "Drill" or "Counterbore" or "BoringTool" or "ChamferMill"))
        {
            var diameter = Length(item, "diameter");
            var flute = Length(item, "fluteLength");
            var length = Length(item, "length");
            if (flute >= length) throw item.Error("fluteLength", "Leave shank length beyond the flutes.");
            var tool = item.Kind != "Drill"
                ? new CncTool(item.Name, item.Kind, diameter, flute, length, Flutes: Count(item, "flutes"))
                : new CncTool(item.Name, item.Kind, diameter, flute, length, PointAngle: Measure(item, "pointAngle", "deg"));
            if (tool.PointAngle is <= 0 or >= 180) throw item.Error("pointAngle", "Choose a drill point angle between 0 and 180 degrees.");
            if (item.Kind == "ChamferMill")
            {
                tool = tool with { PointAngle = Measure(item,"pointAngle","deg"), TipDiameter = Length(item,"tipDiameter") };
                if (tool.PointAngle != 90 || tool.TipDiameter >= diameter || (diameter-tool.TipDiameter)/2 > flute)
                    throw item.Error("tipDiameter", "Use a 90 degree mill with a smaller flat tip and flutes covering the taper.");
            }
            cutters.Add(item.Name, tool);
        }
        foreach (var a in Of("ToolAssembly"))
        {
            var cutter = a.Link("cutter", cutters);
            var projection = Length(a, "stickout");
            if (projection < cutter.FluteLength || projection >= cutter.Length)
                throw a.Error("stickout", $"Expose the full flute length of {cutter.Name} and leave some shank in the holder.");
            var holder = Length(a, "holderDiameter");
            if (holder < cutter.Diameter) throw a.Error("holderDiameter", "Use a holder envelope at least as wide as this cutter.");
            assemblies.Add(a.Name, new(a.Name, Count(a, "slot"), cutter, projection, holder));
        }
        foreach (var policy in entries.Values.Where(e => e.Kind != "Job" && !IsBuiltIn(e.Kind)))
            policies.Add(policy.Name, Policy(policy, concepts));

        var setupNames = root.Names("setups");
        if (!setupNames.ToHashSet().SetEquals(Of("MillingSetup").Select(s => s.Name)))
            throw root.Error("setups", "List each declared MillingSetup exactly once.");
        var report = InspectTarget(root, target, blank);
        var inventory = MachiningInventory.Derive(report);
        var setups = setupNames.Select(n => Setup(entries[n], report, inventory)).ToArray();
        if (setups.Length > 1 && setups.Any(s => s.PlateCycle?.Profile != null))
            throw root.Error("setups", "Keep the bonded part in one setup. Stock transfer and rebonding are unsupported.");
        foreach (var item in entries.Values) item.Finish();
        var coverage = setups.Select(inventory.Assess).ToArray();
        for (int i = 0; i < setups.Length; i++)
            setups[i] = setups[i] with { Program = MotionProgram.Build(setups[i], coverage[i], report.Blank) };
        return new(root.Name, target, stock.Name, material, setups, report, coverage);
    }

    private Entry[] Of(string kind) => entries.Values.Where(e => e.Kind == kind).ToArray();
    private static bool IsBuiltIn(string kind) => kind is "RectangularStock" or "FlatEndMill" or "Drill" or "ToolAssembly"
        or "MillingSetup" or "Counterbore" or "PlateCycle" or "ProfiledPlateCycle" or "BondedPad" or "BoringTool" or "ChamferMill";

    private RemovalReport InspectTarget(Entry job, string target, Blank blank)
    {
        var binding = graph.InventoryBindings.FirstOrDefault(b => b.Name == target && b.SourceSpan.Source == graph.Root.Path);
        if (binding == null || binding.GeometryOnly || !graph.TryReference(binding.DefinitionIdentity, out var part) || part.Kind != "Part"
            || part.Module == null || part.Export == null || part.Export.Modifiers.Count != 0)
            throw job.Error("target", "Use a typed Part include naming a concrete Firmament Compose export.");
        var product = graph.ProjectSource(part.Module, part.Export, partContext: true);
        try { return ComposeRemoval.Inspect(product.Text, Path.GetDirectoryName(part.Path)!, blank); }
        catch (InvalidDataException error)
        {
            throw new Rejection("cnc-removal", $"{part.Definition}: {error.Message}", job.Field("target").Span);
        }
    }

    private MillingPolicy Policy(Entry p, FirmamentConcepts concepts)
    {
        if (!concepts.HasContract(p.Kind))
            throw p.Error(null, $"Unknown CNC type '{p.Kind}'. For milling policies declare a structural Concept.");
        var tool = p.Link("tool", assemblies);
        if (tool.Cutter.Kind != "FlatEndMill") throw p.Error("tool", "Choose a mounted flat end mill for milling.");
        // Resolve the policy's own tool link so a cutter swap updates every dependent dimension.
        var scope = new Dictionary<string, FirmamentNumericEvaluation.Value>(values)
        {
            ["tool.cutter.diameter"] = new(tool.Cutter.Diameter, "mm"),
            ["tool.cutter.fluteLength"] = new(tool.Cutter.FluteLength, "mm"),
            ["tool.stickout"] = new(tool.Stickout, "mm")
        };
        var down = Number(p.Field("maxStepDown"), "mm", scope);
        var over = Number(p.Field("maxStepOver"), "mm", scope);
        var wall = Number(p.Field("wallAllowance"), "mm", scope);
        var floor = Number(p.Field("floorAllowance"), "mm", scope);
        if (down <= 0 || over <= 0) throw p.Error(down <= 0 ? "maxStepDown" : "maxStepOver", "Use a positive milling increment.");
        if (down > tool.Cutter.FluteLength) throw p.Error("maxStepDown", "Limit step-down to the cutter flute length.");
        if (over > tool.Cutter.Diameter) throw p.Error("maxStepOver", "Limit step-over to the cutter diameter.");
        if (wall < 0 || floor < 0) throw p.Error(wall < 0 ? "wallAllowance" : "floorAllowance", "Leave zero or positive stock.");
        var types = new Dictionary<string, string> { ["tool"] = "ToolAssembly", ["maxStepDown"] = "Length",
            ["maxStepOver"] = "Length", ["wallAllowance"] = "Length", ["floorAllowance"] = "Length" };
        if (!concepts.CheckMembers(p.Kind, types, p.Name, p.Span)) throw Diagnostic(concepts.Diagnostics.Last());
        return new(p.Name, tool.Name, down, over, wall, floor);
    }

    private MillingSetup Setup(Entry s, RemovalReport report, MachiningInventory inventory)
    {
        if (s.Field("axis") is not UnarySyntax { Operator: UnaryOperator.Positive, Operand: ReferenceSyntax { Name.Text: "Z" } })
            throw s.Error("axis", "Only +Z access is supported. Reorient the part for a top-side setup.");
        var origin = s.List("origin");
        if (origin.Length != 3) throw s.Error("origin", "Specify the work origin as [X, Y, Z] in mm.");
        var xyz = origin.Select(e => Number(e, "mm")).ToArray();
        var clearance = Length(s, "clearance");
        var tools = s.Names("tools").Select(n => assemblies.TryGetValue(n, out var a) ? a :
            throw s.Error("tools", $"'{n}' must name a ToolAssembly.")).ToArray();
        if (tools.Select(a => a.Slot).Distinct().Count() != tools.Length)
            throw s.Error("tools", "Give each mounted tool a different slot in this setup.");
        var rough = Pass("roughing");
        var finish = Pass("finishing");
        if (finish.FloorAllowance != 0 || finish.WallAllowance != 0)
            throw s.Error("finishing", "Choose a policy with zero floor and wall allowance for the final pass.");

        var bands = report.Bands.Select(b => new WorkBand(b.From - xyz[2], b.To - xyz[2], b.Volume)).ToArray();
        var holes = report.Features.Where(f => f.Diameter.HasValue).Select(f =>
            new WorkHole(f.Name, f.X!.Value - xyz[0], f.Y!.Value - xyz[1], f.To - xyz[2], f.From - xyz[2],
                f.Diameter!.Value, f.SeatDiameter, f.SeatDepth, tools.Where(a => a.Cutter.Kind == "Drill"
                    && Math.Abs(a.Cutter.Diameter - f.Diameter.Value) < 1e-8).Select(a => a.Name).ToArray())).ToArray();
        var setup = new MillingSetup(s.Name, "+Z", xyz, clearance, report.Blank.Top - xyz[2] + clearance, tools, rough, finish, bands, holes);
        if (s.Has("plateCycle"))
        {
            var p = s.Link("plateCycle", entries);
            if (p.Kind is not ("PlateCycle" or "ProfiledPlateCycle")) throw s.Error("plateCycle", "Select a PlateCycle or ProfiledPlateCycle.");
            var face = p.Link("facing", policies);
            if (face.WallAllowance != 0 || face.FloorAllowance != 0)
                throw p.Error("facing", "Face to final size using a zero-allowance policy.");
            var drill = p.Link("drill", assemblies);
            var seat = p.Link("counterbore", assemblies);
            if (drill.Cutter.Kind != "Drill") throw p.Error("drill", "Select a drill assembly.");
            if (seat.Cutter.Kind != "Counterbore") throw p.Error("counterbore", "Select a flat-bottom counterbore assembly.");
            var cycle = new PlateCycle(face, drill.Name, seat.Name, Length(p,"breakthrough"), []);
            if (p.Kind == "PlateCycle")
            {
                var center = p.List("exitCenter");
                if (center.Length != 2) throw p.Error("exitCenter", "Provide the relief center in part XY.");
                cycle = cycle with { Reliefs = [new(new(Number(center[0],"mm")-xyz[0], Number(center[1],"mm")-xyz[1]),
                    Length(p,"exitDiameter"), Length(p,"exitDepth"))] };
            }
            else
            {
                cycle = BindProfile(p, cycle, xyz);
            }
            setup = setup with { PlateCycle = cycle };
        }
        var requirements = inventory.Assess(setup);
        if (setup.PlateCycle?.Profile != null && requirements.Operations.Count(o => o.Kind == "Profile") != 1)
            throw s.Error("plateCycle","A bonded profile cycle requires a single outside profile to verify the pad footprint.");
        var paths = PlatePlanning.Plan(setup, report, requirements);
        return setup with { Paths = MillLinking.Connect(paths, setup.ClearanceZ) };

        MillingPolicy Pass(string field)
        {
            var policy = s.Link(field, policies);
            if (!tools.Any(a => a.Name == policy.Tool))
                throw s.Error(field, $"Add {policy.Tool} to this setup's tools or select another policy.");
            return policy;
        }
    }

    private PlateCycle BindProfile(Entry p, PlateCycle cycle, double[] origin)
    {
        var pad = p.Link("support", entries);
        if (pad.Kind != "BondedPad") throw p.Error("support","Declare a BondedPad under the retained footprint.");
        var center = pad.List("center");
        if (center.Length != 2) throw pad.Error("center","Provide [X, Y] in part coordinates.");
        MillPoint XY(ExpressionSyntax x, ExpressionSyntax y) => new(Number(x,"mm")-origin[0],Number(y,"mm")-origin[1]);
        var support = new BondedPad(XY(center[0],center[1]),Length(pad,"width"),Length(pad,"depth"),Length(pad,"height"));
        var reliefs = new List<ExitRelief>();
        foreach (var row in pad.List("reliefs"))
        {
            if (row is not SequenceSyntax { Kind: SequenceKind.List, Items.Count: 4 } list ||
                list.Items.Any(i => i.Name != null || i.Default != null))
                throw pad.Error("reliefs","Give each relief as [X, Y, diameter, depth].");
            var values = list.Items.Select(i => i.Value).ToArray();
            var r = new ExitRelief(XY(values[0],values[1]),Number(values[2],"mm"),Number(values[3],"mm"));
            if (r.Diameter <= 0 || r.Depth <= 0 || r.Depth >= support.Height ||
                Math.Abs(r.Center.X-support.Center.X)+r.Diameter/2 >= support.Width/2 ||
                Math.Abs(r.Center.Y-support.Center.Y)+r.Diameter/2 >= support.Depth/2 ||
                reliefs.Any(other => other.Center.Distance(r.Center) <= (r.Diameter+other.Diameter)/2))
                throw pad.Error("reliefs","Keep positive, separated reliefs inside the pad with material below each floor.");
            reliefs.Add(r);
        }
        var profile = p.Link("profile", policies);
        if (profile.FloorAllowance != 0 || profile.WallAllowance != 0)
            throw p.Error("profile","Use a zero-allowance perimeter pass.");
        string Tool(string key, string kind)
        {
            var tool = p.Link(key,assemblies);
            return tool.Cutter.Kind == kind ? tool.Name : throw p.Error(key,$"Select a {kind} assembly.");
        }
        return cycle with { Reliefs = reliefs.ToArray(), Profile = new(support,profile,Tool("chamfer","ChamferMill"),
            Tool("boreDrill","Drill"),Tool("boreFinish","BoringTool"),Length(p,"boreAllowance")) };
    }

    private double Measure(Entry item, string field, string unit)
    {
        var n = Number(item.Field(field), unit);
        values[$"{item.Name}.{field}"] = new(n, unit);
        return n;
    }

    private double Mm(Entry item, string field) => Measure(item, field, "mm");
    private double Length(Entry item, string field)
    {
        var n = Mm(item, field);
        return n > 0 ? n : throw item.Error(field, "Use a length greater than zero.");
    }
    private int Count(Entry item, string field)
    {
        var n = Measure(item, field, "");
        return n > 0 && n <= int.MaxValue && Math.Truncate(n) == n ? (int)n : throw item.Error(field, "Use a positive integer.");
    }

    private double Number(ExpressionSyntax e, string unit, Dictionary<string, FirmamentNumericEvaluation.Value>? scope = null)
    {
        if (!FirmamentNumericEvaluation.TryEvaluate(e, out var value, scope ?? values) || value.Unit != unit || !double.IsFinite(value.Number))
            throw new Rejection("cnc-measure", $"Expected a finite {(unit == "" ? "number" : unit + " quantity")}. Check units and member references.", e.Span);
        return value.Number;
    }

    private static Rejection Diagnostic(FirmamentV2ValidationDiagnostic d) => new(d.Code, d.Message, d.SourceSpan ?? new(0, 0));

    private sealed class Entry(DeclarationSyntax declaration, string name, string kind)
    {
        public string Name => name;
        public string Kind => kind;
        public FirmamentV2SourceSpan Span => declaration.Span;
        private readonly FirmamentSyntaxFields fields = new(declaration, []);
        private readonly HashSet<FieldSyntax> read = [];
        public bool Has(string field) => declaration.Body!.Statements.OfType<FieldSyntax>().Any(f => f.Name.Text == field);
        public ExpressionSyntax Field(string field)
        {
            var matches = fields.TakeAll(field);
            if (matches.Count != 1) throw Error(field, $"Specify '{field}' exactly once.");
            read.Add(matches[0]);
            return matches[0].Value;
        }

        public string Identifier(string field) => Field(field) is ReferenceSyntax r ? r.Name.Text :
            throw Error(field, "Use a named reference.");
        public T Link<T>(string field, Dictionary<string, T> items)
        {
            var key = Identifier(field);
            return items.TryGetValue(key, out var value) ? value : throw Error(field, $"Unknown or incompatible reference '{key}'.");
        }
        public ExpressionSyntax[] List(string field) =>
            Field(field) is SequenceSyntax { Kind: SequenceKind.List, Items.Count: > 0 } list &&
            list.Items.All(i => i.Name == null && i.Default == null) ? list.Items.Select(i => i.Value).ToArray() :
            throw Error(field, "Use a nonempty list in brackets.");
        public string[] Names(string field)
        {
            var names = List(field).Select(e => e is ReferenceSyntax r ? r.Name.Text :
                throw Error(field, "Use a list of names.")).ToArray();
            return names.Distinct().Count() == names.Length ? names : throw Error(field, "Remove duplicate references.");
        }
        public void Finish()
        {
            foreach (var statement in declaration.Body!.Statements)
                if (statement is not FieldSyntax f || !read.Contains(f))
                    throw new Rejection("cnc-unsupported-field", $"Unexpected {(statement as FieldSyntax)?.Name.Text ?? "statement"} in {name} ({kind}).", statement.Span);
        }
        public Rejection Error(string? field, string message) => new("cnc-binding", $"{name}.{field ?? kind}: {message}",
            declaration.Body!.Statements.OfType<FieldSyntax>().FirstOrDefault(f => f.Name.Text == field)?.Span ?? Span);
    }
}
