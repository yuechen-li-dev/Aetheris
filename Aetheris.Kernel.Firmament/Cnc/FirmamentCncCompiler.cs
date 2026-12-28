using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Modules;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record CncTool(string Name, string Kind, double Diameter, double FluteLength, double Length,
    int? Flutes = null, double? PointAngle = null, double? TipDiameter = null);
public sealed record CncAssembly(string Name, int Slot, CncTool Cutter, double Stickout, double HolderDiameter)
{
    public CuttingData? CuttingData { get; init; }
    public double? ShankDiameter { get; init; }
}
public sealed record MillingPolicy(string Name, string Tool, double MaxStepDown, double MaxStepOver,
    double WallAllowance, double FloorAllowance);
public sealed record WorkBand(double From, double To, double RemovalVolume);
public sealed record WorkHole(string Name, double X, double Y, double EntryZ, double EndZ, double Diameter,
    double? SeatDiameter, double? SeatDepth, string[] MatchingDrills)
{
    public double? SinkAngle { get; init; }
    // Only a capability-checked alternative can change the effective finish diameter.
    // Rough drilling, PMI and the CAD definition retain the nominal size.
    internal double? FinishTarget { get; init; }
    internal double CutDiameter(string stage, PlateCycle cycle) => stage switch
    {
        "Counterbore" or "Countersink" => SeatDiameter!.Value,
        "BoreRough" => Diameter - 2 * cycle.Profile!.BoreAllowance,
        "BoreFinish" => FinishTarget ?? Diameter,
        _ => Diameter
    };
}
public sealed record MillingSetup(string Name, string Axis, double[] Origin, double Clearance, double ClearanceZ,
    CncAssembly[] Tools, MillingPolicy Roughing, MillingPolicy Finishing, WorkBand[] Bands, WorkHole[] Holes)
{
    public MillingPath[] Paths { get; init; } = [];
    public PlateCycle? PlateCycle { get; init; }
    public FlipRegistration? Transfer { get; init; }
    public bool Flipped => Transfer?.To == Name;
    public double[] PartOrigin => Flipped ? [Origin[0],-Origin[1],-Origin[2]] : Origin;
    public MotionProgram? Program { get; init; }
    public MachineLimits? Machine { get; init; }
    public ProcessPlan? Process { get; init; }
    public TravelLimits? Travel { get; init; }
    public MillingPolicy[] IslandRoughingOptions { get; init; } = [];
    public MillingPolicy[] IslandFloorOptions { get; init; } = [];
    public MillingPolicy? IslandRoughing { get; init; }
    public MillingPolicy? IslandFloor { get; init; }
    public bool MinimizeToolChanges { get; init; }
    internal bool MeasureIslandContact { get; init; }
    public string? IslandClearing { get; init; }
    // Indices into the canonical coverage operation / stage sequence.
    public int[]? ScheduledPasses { get; init; }
}
public sealed record CncJob(string Name, string Target, string Stock, string Material, MillingSetup[] Setups,
    RemovalReport Removal, SetupCoverage[] Coverage)
{
    public bool Complete => Coverage.Length > 0 && Coverage.Length == Setups.Length &&
        Setups.All(s => s.Program is { Ready: true } program && program.Setup == s.Name &&
            Coverage.Count(c => c.Setup == s.Name && c.Complete) == 1);
    public StockVerification? Verification { get; init; }
    public ToolComparison? Comparison { get; init; }
    public ScheduleComparison? Schedule { get; init; }
    public bool PlanReady => Complete && Verification?.Verified == true && Setups.All(s => s.Process?.Ready == true);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ControllerReplay? Controller { get; internal init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ReplayFailure { get; internal init; }
    internal BoreCapability[] BoreCapabilities { get; init; } = [];
    internal BoreDecision? BoreDecision { get; init; }
    internal ManufacturingRule[] Rules { get; init; } = [];
    internal ManufacturingInput[] Inputs { get; init; } = [];
    public InspectionPlan InspectionPlan { get; internal init; } = new([]);
    public ManufacturingReport Manufacturing => ManufacturingReport.Evaluate(this);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasManufacturingAssertions => Rules.Length > 0;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanAttemptPost => PlanReady && (!HasManufacturingAssertions || Manufacturing.PlanSatisfied);
    public bool CanPost => PlanReady && Controller?.Stock.Verified == true &&
        (!HasManufacturingAssertions || Manufacturing.Satisfied);
}
public sealed record CncCompilation(CncJob? Job, IReadOnlyList<FirmamentV2ValidationDiagnostic> Diagnostics)
{
    public bool IsSuccess => Job != null && Diagnostics.Count == 0;
}

/// <summary>Bind a CNC job through the shared syntax, project graph and dimensional evaluator.
/// Compiles a setup review only. No machine commands are generated.</summary>
public static class FirmamentCncCompiler
{
    public static CncCompilation Compile(string path) => Compile(Path.GetFullPath(path), null);

    public static CncCompilation CompileProject(FirmamentProjectSnapshot project) => Compile(project.RootDocument, project);

    private static CncCompilation Compile(string path, FirmamentProjectSnapshot? project)
    {
        try
        {
            var source = project == null ? File.ReadAllText(path) : project.Documents.GetValueOrDefault(path);
            if (source == null) return Failure("cnc-input", $"Missing root document '{path}'.", path);
            var frontend = FirmamentFrontendSchemas.Select(source);
            if (!frontend.IsSuccess) return new(null, frontend.LocatedDiagnostics);
            if (frontend.Schema != FirmamentFrontendSchema.CNC)
                return Failure("cnc-schema", "Begin the job with schema CNC.", path);
            var graph = FirmamentModuleGraph.Load(frontend.Source, path, project);
            if (graph.Diagnostics.Count > 0)
                return new(null, graph.Diagnostics.Select(d => new FirmamentV2ValidationDiagnostic(d.Code, "error", d.Message)
                {
                    SourceFile = d.SourceSpan?.Source ?? path,
                    SourceSpan = d.SourceSpan is { } span ? new(span.Start, span.Length) : null
                }).ToArray());
            var projection = graph.ProjectSource(graph.Root);
            var binding = new FirmamentDomainBinding(projection.Text, path, "Job", new HashSet<string>());
            try
            {
                var job = new CncBinding(graph, binding, projection).Bind();
                // The frontend blanks the schema directive before projection. Identify the authored text.
                var inputs = graph.Dependencies.Select(d => new ManufacturingInput(graph.IdentityPath(d.Path),
                    d.IsRoot ? FirmamentDependencyLock.HashText(source) : d.Sha256.ToLowerInvariant()))
                    .OrderBy(d => d.File, StringComparer.Ordinal).ToArray();
                return new(job with { Inputs = inputs }, []);
            }
            catch (CncBinding.Rejection error)
            {
                var origin = projection.Original(error.Original ? error.Span : binding.OriginalSpan(error.Span) ?? error.Span);
                var file = origin?.Source ?? path;
                var text = file == path ? source : project == null ? File.ReadAllText(file) : project.Documents.GetValueOrDefault(file, "");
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

internal sealed partial class CncBinding(FirmamentModuleGraph graph, FirmamentDomainBinding binding, FirmamentModuleGraph.Projection projection)
{
    internal sealed class Rejection(string code, string message, FirmamentV2SourceSpan span, bool original = false) : Exception(message)
    {
        internal bool Original => original;
        internal string Code { get; } = code;
        internal FirmamentV2SourceSpan Span { get; } = span;
    }

    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<(Entry, string), FirmamentNumericEvaluation.Value> values = [];
    private readonly HashSet<(Entry, string)> resolving = [];
    private readonly Dictionary<string, CncTool> cutters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MachineLimits> machines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CncAssembly> assemblies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MillingPolicy> policies = new(StringComparer.Ordinal);

    private Entry? ReadLibrary()
    {
        var document = binding.Document;
        var concepts = binding.Concepts;
        CheckBinding();
        binding.BindCommonRequirements(document.Statements);
        CheckBinding();
        Entry? assertion = null;
        foreach (var statement in document.Statements)
        {
            if (statement is DeclarationSyntax common && binding.OwnsCommonDeclaration(common))
            {
                if (common.Type.Name.Text == "Concept" && common.Name is { } contract &&
                    (IsBuiltIn(contract.Text) || contract.Text == "Job"))
                    throw new Rejection("cnc-contract", $"'{contract.Text}' is a built-in CNC type. Choose another contract name.", contract.Span);
                if (common.Type.Name.Text == "Static" && common.Annotation is ReferenceSyntax typeName &&
                    (concepts.HasContract(typeName.Name.Text) || IsBuiltIn(typeName.Name.Text) && !IsCatalogType(typeName.Name.Text)))
                    throw new Rejection("cnc-instance-required", $"Use Instance {common.Name?.Text}: {typeName.Name.Text} {{ ... }} for a checked instance. Static binds a data value.", common.Span);
                if (common.Type.Name.Text == "Static" && common.Name is { } id &&
                    binding.TryRecord(id.Text, out var record) && IsCatalogType(record.TypeName))
                {
                    // Read the bound fields after ordinary Record validation and with overrides.
                    var fields = record.Fields.Keys.Order(StringComparer.Ordinal).Select(key =>
                    {
                        var member = new MemberSyntax(new ReferenceSyntax(id, id.Span), new(key, id.Span), id.Span);
                        // Nominal numeric conversion erases the distinction between Int and Float.
                        if (key is "flutes" or "minRpm" or "maxRpm" or "maxSlot" or "rpm" && (!binding.TryValue(member, out var count) || count.Type != FirmamentV2PrimitiveType.Int))
                            throw new Rejection("cnc-binding", $"Declare {record.TypeName}.{key} as Int.", id.Span);
                        return new FieldSyntax(member.Member, binding.Nominal(member), id.Span);
                    }).ToArray();
                    Add(common with { Body = new(fields,common.Span), Initializer = null }, id, record.TypeName);
                }
                continue;
            }
            if (statement is not DeclarationSyntax { Name: { } name, Body: not null, HasParameterList: false,
                Type.Arguments.Count: 0, Initializer: null, ResultType: null, Clauses.Count: 0, Occurrence: false, Target: null } d)
                throw new Rejection("cnc-declaration", "Use a Job, shared data or a typed Instance.", statement.Span);
            if (d.Type.Name.Text == "Manufacturing" && d.Modifiers is [{ Name.Text: "Assert", Arguments.Count: 0 }] && d.Annotation == null)
            {
                if (assertion != null) throw new Rejection("cnc-assertion", "Combine the checks in one Assert Manufacturing block.", d.Span);
                assertion = new(d, name.Text, "Manufacturing");
                continue;
            }
            var job = d.Type.Name.Text == "Job" && d.Modifiers.Count == 0 && d.Annotation == null;
            var kind = job ? "Job" : d.Type.Name.Text == "Struct" && d.Modifiers is [{ Name.Text: "Concept", Arguments.Count: 0 }]
                && d.Annotation is ReferenceSyntax type ? type.Name.Text : null;
            if (kind == null || !job && kind == "Job")
                throw new Rejection("cnc-declaration", "Use Job Name or Instance Name: Contract.", d.Span);
            Add(d,name,kind);
        }
        void Add(DeclarationSyntax declaration, IdentifierSyntax id, string kind)
        {
            if (!entries.TryAdd(id.Text,new(declaration,id.Text,kind,KindOf)))
                throw new Rejection("cnc-duplicate", $"'{id.Text}' is declared twice. Give each item a unique name.", id.Span);
        }
        void CheckBinding()
        {
            if (binding.Diagnostics.FirstOrDefault(d => d.Severity is "error" or "fatal") is { } error)
                throw new Rejection(error.Code,error.Message,error.SourceSpan ?? new(0,0),original:true);
        }
        foreach (var item in entries.Values.Where(e => IsInventory(e.Kind) && e.Kind != "RectangularStock"))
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
        foreach (var limits in Of("MachineLimits"))
        {
            var machine = new MachineLimits(limits.Name, Count(limits,"minRpm"), Count(limits,"maxRpm"),
                Rate(limits,"maxFeedMmPerMin"), Count(limits,"maxSlot"), Coolant(limits));
            if (machine.MaxRpm < machine.MinRpm) throw limits.Error("maxRpm","Set maxRpm at or above minRpm.");
            machines.Add(limits.Name, machine);
        }
        var recipes = Of("CuttingData").ToDictionary(r => r.Name, r => new CuttingData(r.Name,
            Text(r,"material"), Length(r,"cutterDiameter"), Count(r,"rpm"), Rate(r,"feedMmPerMin"),
            Rate(r,"entryMmPerMin"), Coolant(r)), StringComparer.Ordinal);
        foreach (var a in Of("ToolAssembly"))
        {
            var cutter = a.Link("cutter", cutters);
            var projection = Length(a, "stickout");
            if (projection < cutter.FluteLength || projection >= cutter.Length)
                throw a.Error("stickout", $"Expose the full flute length of {cutter.Name} and leave some shank in the holder.");
            var holder = Length(a, "holderDiameter");
            if (holder < cutter.Diameter) throw a.Error("holderDiameter", "Use a holder envelope at least as wide as this cutter.");
            var shank = a.Has("shankDiameter") ? Length(a,"shankDiameter") : cutter.Diameter;
            if (shank > holder) throw a.Error("shankDiameter","Choose a holder at least as wide as the shank.");
            assemblies.Add(a.Name, new(a.Name, Count(a, "slot"), cutter, projection, holder)
            {
                ShankDiameter = shank,
                CuttingData = a.Has("cuttingData") ? a.Link("cuttingData", recipes) : null
            });
        }
        // A library can also contain unselected passes and unrelated construction
        // values. Recognize the pass shape structurally, regardless of contract name.
        var passTypes = concepts.Contracts.Where(c => PassMembers.Keys.All(c.Members.ContainsKey))
            .Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var item in entries.Values.Where(e => !IsBuiltIn(e.Kind) && e.Kind != "Job" &&
            (passTypes.Contains(e.Kind) || PassMembers.Keys.All(e.Has))))
            policies.Add(item.Name, Policy(item,concepts));
        BindFloors();
        BindJawMounts();
        BindQuotePolicies();
        return assertion;
    }

    private void CheckClaims(Func<Entry,bool> ordinary)
    {
        binding.Concepts.ValidateClaims(d => d.Name != null && entries.TryGetValue(d.Name.Text,out var e) && ordinary(e));
        if (binding.Diagnostics.FirstOrDefault(d => d.Severity is "error" or "fatal") is { } error)
            throw new Rejection(error.Code,error.Message,error.SourceSpan ?? new(0,0),original:true);
    }

    internal CncJob Bind()
    {
        var assertion = ReadLibrary();
        var document = binding.Document;
        var concepts = binding.Concepts;
        var jobs = Of("Job");
        if (jobs.Length != 1) throw new Rejection("cnc-job", "Declare exactly one Job.", document.Span);
        var root = jobs[0];
        var rules = BindAssertions(assertion, root);
        measureIslandContact = rules.Any(r => r.Field == "maximumSampledEngagement");
        var target = root.Identifier("target");
        var stock = root.Link("stock", entries);
        if (stock.Kind != "RectangularStock")
            throw root.Error("stock", "Select one RectangularStock for the job.");
        // A catalog can contain several sizes and with-derived blanks. Only the
        // job's selection enters the planner, but validate every declared blank.
        var blanks = Of("RectangularStock").ToDictionary(item => item.Name, BindStock);
        var (blank,material) = blanks[stock.Name];
        var capabilityTypes = concepts.Contracts.Where(c => BoreMembers.Keys.All(c.Members.ContainsKey))
            .Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var capabilities = entries.Values.Where(e => capabilityTypes.Contains(e.Kind))
            .ToDictionary(e => e.Name, e => BindCapability(e, concepts), StringComparer.Ordinal);
        var approved = root.Has("boreCapabilities") ? root.Names("boreCapabilities") : [];
        if (approved.Length > 6 || approved.Any(n => !capabilities.ContainsKey(n)))
            throw root.Error("boreCapabilities", "Select up to six declared bore capability instances.");
        if (approved.Length > 0 && !rules.Any(r => r.Field == "requireBoreCapability"))
            throw root.Error("boreCapabilities", "Name the controlled diameter with requireBoreCapability in Assert Manufacturing.");
        var selected = approved.Select(n => capabilities[n]).ToArray();
        if (selected.Select(c => c.Tool).Distinct().Count() != selected.Length)
            throw root.Error("boreCapabilities", "Choose one evidence revision per assembly.");
        bool Ordinary(Entry e) => !quotePolicies.ContainsKey(e.Name) && !mounts.ContainsKey(e.Name) && !floors.ContainsKey(e.Name) && !capabilities.ContainsKey(e.Name) && e.Kind != "Job" && !IsBuiltIn(e.Kind) && !policies.ContainsKey(e.Name);
        CheckClaims(Ordinary);

        var setupNames = root.Names("setups");
        if (!setupNames.ToHashSet().SetEquals(Of("MillingSetup").Select(s => s.Name)))
            throw root.Error("setups", "List each declared MillingSetup exactly once.");
        var report = InspectTarget(root, target, blank);
        var inspection = BindInspection(root, report.Inspection?.Characteristics ?? []);
        var inventory = MachiningInventory.Derive(report);
        var transfer = BindFlip(root,setupNames,report);
        var setups = setupNames.Select(n => Setup(entries[n], report, inventory,transfer)).ToArray();
        if (transfer != null && setups.Any(s => s.PlateCycle?.Vise == null))
            throw root.Error("setups","Use a VisePlateCycle on both sides to check the new seating and grip.");
        if (transfer == null && setups.Length > 1 && setups.Any(s => s.PlateCycle?.Vise != null))
            throw root.Error("setups", "Use one vise setup. Stock transfer and reclamping require separate verification.");
        if (setups.Length > 1 && setups.Any(s => s.PlateCycle?.Profile != null))
            throw root.Error("setups", "Keep the bonded part in one setup. Stock transfer and rebonding are unsupported.");
        foreach (var item in entries.Values.Where(e => !Ordinary(e))) item.Finish();
        var coverage = setups.Select(inventory.Assess).ToArray();
        for (int i = 0; i < setups.Length; i++)
        {
            var stockForSetup = setups[i].Flipped ? transfer!.Back(report.Blank) : report.Blank;
            var setup = setups[i] with { Program = MotionProgram.Build(setups[i], coverage[i], stockForSetup) };
            setups[i] = setup with { Process = ProcessPlan.Assess(setup, coverage[i], material) };
        }
        return new(root.Name, target, stock.Name, material, setups, report, coverage)
        {
            Rules = rules, InspectionPlan = inspection, BoreCapabilities = selected
        };
    }

    private string? KindOf(string name) => entries.TryGetValue(name, out var e) ? e.Kind : null;

    private Entry[] Of(string kind) => entries.Values.Where(e => e.Kind == kind).ToArray();

    private (Blank Blank, string Material) BindStock(Entry stock)
    {
        if (binding.Nominal(stock.Field("material")) is not LiteralSyntax { Kind: LiteralKind.String } label
            || FirmamentSyntaxValues.Reference(label) is not { } material || string.IsNullOrWhiteSpace(material))
            throw stock.Error("material", "Name the stock material in quotes.");
        var blank = new Blank(Length(stock, "width"), Length(stock, "depth"), Mm(stock, "bottom"), Mm(stock, "top"));
        if (blank.Top <= blank.Bottom) throw stock.Error("top", "Set top above bottom in part coordinates.");
        return (blank,material);
    }

    private static bool IsInventory(string kind) => kind is "RectangularStock" or "FlatEndMill" or "Drill" or "Counterbore" or "BoringTool" or "ChamferMill";
    private static bool IsCatalogType(string kind) => IsInventory(kind) || kind is "MachineLimits" or "CuttingData";
    private static bool IsBuiltIn(string kind) => IsCatalogType(kind) || kind is "ToolAssembly" or "MillingSetup" or "PlateCycle" or "ProfiledPlateCycle" or "VisePlateCycle" or "BondedPad" or "InspectionStep";

    private RemovalReport InspectTarget(Entry job, string target, Blank blank)
    {
        var binding = graph.InventoryBindings.FirstOrDefault(b => b.Name == target && b.SourceSpan.Source == graph.Root.Path);
        if (binding == null || binding.GeometryOnly || !graph.TryReference(binding.DefinitionIdentity, out var part) || part.Kind != "Part"
            || part.Module == null || part.Export == null || part.Export.Modifiers.Count != 0)
            throw job.Error("target", "Use a typed Part include naming a concrete Compose or drilled Box model.");
        var product = graph.ProjectSource(part.Module, part.Export, partContext: true);
        try { return ComposeRemoval.Inspect(product.Text, Path.GetDirectoryName(part.Path)!, blank, graph.Project?.Documents); }
        catch (InvalidDataException error)
        {
            throw new Rejection("cnc-removal", $"{part.Definition}: {error.Message}", job.Field("target").Span);
        }
    }

    private static readonly Dictionary<string, string> PassMembers = new(StringComparer.Ordinal)
    {
        ["tool"] = "ToolAssembly", ["maxStepDown"] = "Length", ["maxStepOver"] = "Length",
        ["wallAllowance"] = "Length", ["floorAllowance"] = "Length"
    };

    private MillingPolicy Policy(Entry p, FirmamentConcepts concepts)
    {
        if (!concepts.HasContract(p.Kind))
            throw p.Error(null, $"Unknown CNC type '{p.Kind}'. For milling policies declare a structural Concept.");
        var tool = p.Link("tool", assemblies);
        if (tool.Cutter.Kind != "FlatEndMill") throw p.Error("tool", "Choose a mounted flat end mill for milling.");
        var down = Length(p, "maxStepDown");
        var over = Length(p, "maxStepOver");
        var wall = Mm(p, "wallAllowance");
        var floor = Mm(p, "floorAllowance");
        if (down > tool.Cutter.FluteLength) throw p.Error("maxStepDown", "Limit step-down to the cutter flute length.");
        if (over > tool.Cutter.Diameter) throw p.Error("maxStepOver", "Limit step-over to the cutter diameter.");
        if (wall < 0 || floor < 0) throw p.Error(wall < 0 ? "wallAllowance" : "floorAllowance", "Leave zero or positive stock.");
        if (!concepts.CheckMembers(p.Kind, PassMembers, p.Name, p.Span, exact: true)) throw Diagnostic(concepts.Diagnostics.Last());
        return new(p.Name, tool.Name, down, over, wall, floor);
    }

    private MillingSetup Setup(Entry s, RemovalReport report, MachiningInventory inventory, FlipRegistration? transfer)
    {
        if (s.Field("axis") is not UnarySyntax { Operator: UnaryOperator.Positive, Operand: ReferenceSyntax { Name.Text: "Z" } })
            throw s.Error("axis", "Only +Z access is supported. Reorient the part for a top-side setup.");
        var origin = s.List("origin");
        if (origin.Length != 3) throw s.Error("origin", "Specify the work origin as [X, Y, Z] in mm.");
        var xyz = origin.Select(e => Number(e, "mm")).ToArray();
        bool back = transfer?.To == s.Name;
        if (back)
        {
            if (xyz[0]!=0 || xyz[1]!=0 || Math.Abs(xyz[2]-report.Blank.Bottom)>1e-7)
                throw s.Error("origin","Re-zero at [0mm, 0mm, Billet.bottom] in part coordinates before cutting the back.");
            xyz[2] = -xyz[2];
            report = report with { Blank = transfer!.Back(report.Blank) };
        }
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
        if (transfer != null)
            bands = inventory.SplitBands(transfer,back,xyz[2]);
        var holes = report.Features.Where(f => f.Diameter.HasValue &&
                (transfer == null || back == (f.SeatDiameter == null))).Select(f =>
            new WorkHole(f.Name, f.X!.Value - xyz[0], (back ? -f.Y!.Value : f.Y!.Value) - xyz[1],
                (back ? -f.From : f.To) - xyz[2], (transfer != null ? report.Blank.Bottom : f.From) - xyz[2],
                f.Diameter!.Value, f.SeatDiameter, f.SeatDepth, tools.Where(a => a.Cutter.Kind == "Drill"
                    && Math.Abs(a.Cutter.Diameter - f.Diameter.Value) < 1e-8).Select(a => a.Name).ToArray()) { SinkAngle = f.SinkAngle }).ToArray();
        MillingPolicy[] Options(string field) => !s.Has(field) ? [] : s.Names(field).Select(n =>
            policies.TryGetValue(n, out var pass) && tools.Any(t => t.Name == pass.Tool) ? pass :
                throw s.Error(field, $"Select a milling policy with a mounted tool for '{n}'.")).ToArray();
        var setup = new MillingSetup(s.Name, "+Z", xyz, clearance, report.Blank.Top - xyz[2] + clearance, tools, rough, finish, bands, holes)
        {
            Transfer = transfer,
            IslandRoughingOptions = Options("islandRoughingOptions"),
            IslandFloorOptions = Options("islandFloorOptions")
        };
        if ((1L + setup.IslandRoughingOptions.Length) * (1L + setup.IslandFloorOptions.Length) > 6)
            throw s.Error(null, "Limit island choices to six combinations including the original passes.");
        if (s.Has("machine")) setup = setup with { Machine = s.Link("machine",machines) };
        setup = setup with { MeasureIslandContact = measureIslandContact };
        if (s.Has("islandClearing"))
        {
            string mode = Text(s,"islandClearing");
            if (mode is not ("Raster" or "Contour" or "Adaptive"))
                throw s.Error("islandClearing","Use Raster, Contour or Adaptive for the island roughing study.");
            setup = setup with { IslandClearing = mode };
        }
        if (s.Has("passOrder"))
            setup = setup with { MinimizeToolChanges = Text(s,"passOrder") switch
            {
                "Original" => false,
                "MinimizeToolChanges" => true,
                _ => throw s.Error("passOrder","Choose \"Original\" or \"MinimizeToolChanges\".")
            }};
        if (s.Has("travelMin") || s.Has("travelMax"))
        {
            WorkPose Limit(string name)
            {
                var parts = s.List(name);
                if (parts.Length != 3) throw s.Error(name,"Declare tool-tip limits as [X, Y, Z] in work coordinates.");
                return new(new(Number(parts[0],"mm"), Number(parts[1],"mm")), Number(parts[2],"mm"));
            }
            var low = Limit("travelMin");
            var high = Limit("travelMax");
            if (low.XY.X >= high.XY.X || low.XY.Y >= high.XY.Y || low.Z >= high.Z)
                throw s.Error("travelMax","Each travel maximum must exceed the corresponding minimum.");
            setup = setup with { Travel = new(low,high) };
        }
        if (s.Has("plateCycle"))
        {
            var p = s.Link("plateCycle", entries);
            if (p.Kind is not ("PlateCycle" or "ProfiledPlateCycle" or "VisePlateCycle"))
                throw s.Error("plateCycle", "Select a PlateCycle, ProfiledPlateCycle or VisePlateCycle.");
            var face = p.Link("facing", policies);
            if (face.WallAllowance != 0 || face.FloorAllowance != 0)
                throw p.Error("facing", "Face to final size using a zero-allowance policy.");
            var drill = p.Kind == "PlateCycle" || p.Has("drill") ? p.Link("drill", assemblies) : null;
            var seat = p.Kind == "PlateCycle" || p.Has("counterbore") ? p.Link("counterbore", assemblies) : null;
            if (drill is { Cutter.Kind: not "Drill" }) throw p.Error("drill", "Select a drill assembly.");
            if (seat is { Cutter.Kind: not "Counterbore" }) throw p.Error("counterbore", "Select a flat-bottom counterbore assembly.");
            var cycle = new PlateCycle(face, drill?.Name, seat?.Name, Length(p,"breakthrough"), []);
            if (p.Kind == "PlateCycle")
            {
                var center = p.List("exitCenter");
                if (center.Length != 2) throw p.Error("exitCenter", "Provide the relief center in part XY.");
                cycle = cycle with { Reliefs = [new(new(Number(center[0],"mm")-xyz[0], Number(center[1],"mm")-xyz[1]),
                    Length(p,"exitDiameter"), Length(p,"exitDepth"))] };
            }
            else if (p.Kind == "VisePlateCycle")
            {
                var chamfer = p.Has("chamfer") ? p.Link("chamfer",assemblies) : null;
                if (chamfer != null && chamfer.Cutter.Kind != "ChamferMill")
                    throw p.Error("chamfer","Select a chamfer mill for countersinks.");
                cycle = cycle with { Vise = BindVise(p,setup,report), ViseChamfer = chamfer?.Name };
            }
            else cycle = BindProfile(p, cycle, xyz);
            setup = setup with { PlateCycle = cycle };
        }
        var requirements = inventory.Assess(setup);
        if (setup.PlateCycle?.Vise != null && requirements.Operations.Any(o => o.Kind is "Profile" or "Chamfer"))
            throw s.Error("plateCycle","Profiling would remove the jaw contact. Use stock at final XY size without a rim finish, or use a bonded profile cycle.");
        if (setup.IslandClearing != null && requirements.Operations.Count(o => o.Kind == "Island") != 1)
            throw s.Error("islandClearing","The clearing study requires one circular island. Remove islandClearing for this setup.");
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
        foreach (var row in pad.Has("reliefs") ? pad.List("reliefs") : [])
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
        bool boring = p.Has("boreDrill");
        if (boring && cycle.Drill == null)
            throw p.Error("drill", "Name the primary drill explicitly when using bore finishing.");
        if (boring != p.Has("boreFinish") || boring != p.Has("boreAllowance"))
            throw p.Error(null,"Supply boreDrill, boreFinish and boreAllowance together or omit all three for drilled sizes.");
        return cycle with { Reliefs = reliefs.ToArray(), Profile = new(support,profile,p.Has("chamfer") ? Tool("chamfer","ChamferMill") : null,
            boring ? Tool("boreDrill","Drill") : null,boring ? Tool("boreFinish","BoringTool") : null,
            boring ? Length(p,"boreAllowance") : 0) };
    }

    private string Text(Entry item, string field)
    {
        if (binding.Nominal(item.Field(field)) is LiteralSyntax { Kind: LiteralKind.String } label &&
            FirmamentSyntaxValues.Reference(label) is { } text && !string.IsNullOrWhiteSpace(text)) return text;
        throw item.Error(field,"Use a nonempty string.");
    }

    private string Coolant(Entry item, string field = "coolant") => Text(item,field) switch
    {
        "Off" => "Off",
        "Flood" => "Flood",
        _ => throw item.Error(field,"Use \"Off\" or \"Flood\".")
    };

    private double Rate(Entry item, string field)
    {
        double feed = Measure(item,field,"");
        return feed > 0 ? feed : throw item.Error(field,"Enter a positive feed in mm/min.");
    }

    private double Measure(Entry item, string field, string unit)
    {
        return Number(item.Field(field),unit,item,$"{item.Name}.{field}");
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

    private double Number(ExpressionSyntax e, string unit, Entry? owner = null, string? label = null)
    {
        var value = Evaluate(e,owner);
        if (value.Unit != unit)
            throw new Rejection("cnc-measure", $"{(label is null ? "" : label + ": ")}Expected {Quantity(unit)}, found {Quantity(value.Unit)}. Check units and member references.", e.Span);
        return value.Number;
    }

    private static string Quantity(string unit) => unit switch
    {
        "" => "a plain number",
        "mm" => "a length in mm",
        "deg" or "rad" => $"an angle ({unit})",
        "s" or "ms" or "min" => $"a time ({unit})",
        _ => $"a quantity in {unit}"
    };

    // The shared binder owns data expressions. Follow domain object links only
    // for members left in the nominal AST, independent of declaration order.
    private FirmamentNumericEvaluation.Value Evaluate(ExpressionSyntax expression, Entry? owner)
    {
        if (!FirmamentNumericEvaluation.TryEvaluate(binding.Nominal(expression), out var value,
            resolveMember: member => ResolveMember(member,owner)) || !double.IsFinite(value.Number))
            throw new Rejection("cnc-measure","Expected a finite quantity. Check units and member references.", expression.Span);
        return value;
    }

    private FirmamentNumericEvaluation.Value ResolveMember(MemberSyntax member, Entry? owner)
    {
        var target = ObjectAt(member.Target,0);
        var field = member.Member.Text;
        var key = (target,field);
        if (values.TryGetValue(key,out var scalar)) return scalar;
        if (resolving.Count >= 128 || !resolving.Add(key))
            throw new Rejection("cnc-member-cycle",$"Cyclic or excessively deep reference to '{target.Name}.{field}'.",member.Span);
        var expression = target.Peek(field) ??
            throw new Rejection("cnc-member",$"Unknown member '{target.Name}.{field}'.",member.Span);
        values[key] = scalar = Evaluate(expression,target);
        resolving.Remove(key);
        return scalar;

        Entry ObjectAt(ExpressionSyntax node, int depth)
        {
            if (depth >= 128) throw new Rejection("cnc-member","Member path is too deep.",node.Span);
            var reference = node switch
            {
                ReferenceSyntax id => owner?.Peek(id.Name.Text) ?? id,
                MemberSyntax link => ObjectAt(link.Target,depth+1).Peek(link.Member.Text),
                _ => null
            };
            if (reference is ReferenceSyntax name && entries.TryGetValue(name.Name.Text,out var entry)) return entry;
            throw new Rejection("cnc-member",$"Expected a named object at '{FirmamentSyntaxValues.Reference(node)}'.",node.Span);
        }
    }

    private static Rejection Diagnostic(FirmamentV2ValidationDiagnostic d) => new(d.Code, d.Message, d.SourceSpan ?? new(0, 0));

    private sealed class Entry(DeclarationSyntax declaration, string name, string kind, Func<string, string?>? kindOf = null)
    {
        public string Name => name;
        public string Kind => kind;
        public FirmamentV2SourceSpan Span => declaration.Span;
        private readonly FirmamentSyntaxFields fields = new(declaration, []);
        private readonly HashSet<FieldSyntax> read = [];
        public ExpressionSyntax? Peek(string field) => declaration.Body!.Statements.OfType<FieldSyntax>()
            .FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text,field))?.Value;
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
            if (items.TryGetValue(key, out var value)) return value;
            // Name what the field takes and what the reference is, so a Record
            // passed where an instance belongs is distinguishable from a typo.
            var expected = items.Keys.Select(k => kindOf?.Invoke(k)).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var want = expected.Length == 0 ? "a matching declaration" : string.Join(" or ", expected);
            var actual = kindOf?.Invoke(key);
            var candidates = items.Keys.Order(StringComparer.Ordinal).Take(8).ToArray();
            var available = candidates.Length == 0 ? "" : $" Available: {string.Join(", ", candidates)}{(items.Count > candidates.Length ? ", ..." : "")}.";
            throw Error(field, actual is null
                ? $"'{key}' is not declared as {want}.{available}"
                : $"'{key}' is a {actual}; {field} needs {want}.{available}");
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
