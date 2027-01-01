using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Interchange;

/// <summary>The inputs that, with a stored body, reproduce a STEP file exactly.</summary>
public sealed record StoredStepExport(IReadOnlyList<Step242SemanticPmi>? SemanticPmi, Step242ExportOptions? Options)
{
    public KernelResult<string> Export(BrepBody body) => Step242Exporter.ExportBody(body, SemanticPmi, Options);
}

/// <summary>
/// Stores semantic PMI and export options as columns prefixed "step". Null PMI,
/// null options and an empty PMI list stay distinct, because the exporter treats
/// them differently.
/// </summary>
public static class StepExportInputsCodec
{
    public static void Encode(BrepColumns columns, StoredStepExport inputs)
    {
        var pmi = new RecordWriter();
        foreach (var item in inputs.SemanticPmi ?? [])
        {
            pmi.Begin();
            WritePmi(pmi, item);
        }
        columns.Set("stepPmiPresent", [inputs.SemanticPmi is null ? 0 : 1]);
        pmi.Flush(columns, "stepPmi");

        var options = new RecordWriter();
        if (inputs.Options is { } o)
        {
            if (o.ImportedPmi is not null)
                throw new InvalidDataException("usd-brep-unsupported: STEP exports carrying imported PMI are not in format 1.0.");
            options.Begin();
            WriteOptions(options, o);
        }
        options.Flush(columns, "stepOptions");
    }

    public static StoredStepExport? Decode(BrepColumns columns)
    {
        if (!columns.TryGetInts("stepPmiPresent", out var present)) return null;
        var pmiCount = columns.Ints("stepPmiIntOffsets").Length - 1;
        var pmiReader = new RecordReader(columns, "stepPmi", pmiCount);
        var pmi = new List<Step242SemanticPmi>();
        for (var i = 0; i < pmiCount; i++) { pmiReader.Seek(i); pmi.Add(ReadPmi(pmiReader)); pmiReader.End(); }
        var optionCount = columns.Ints("stepOptionsIntOffsets").Length - 1;
        Step242ExportOptions? options = null;
        if (optionCount == 1)
        {
            var reader = new RecordReader(columns, "stepOptions", 1);
            reader.Seek(0);
            options = ReadOptions(reader);
            reader.End();
        }
        else if (optionCount != 0) throw RecordReader.Bad("stepOptions", "holds more than one record");
        return new StoredStepExport(present is [1] ? pmi : null, options);
    }

    private static void WritePmi(RecordWriter w, Step242SemanticPmi item)
    {
        w.Text(item switch
        {
            Step242SemanticPmiHole => "hole",
            Step242SemanticPmiDimension => "dimension",
            Step242SemanticPmiDatum => "datum",
            Step242SemanticPmiNote note => note.Role ?? "note",
            Step242SemanticPmiGeometricTolerance => "geometricTolerance",
            _ => throw new InvalidDataException($"usd-brep-unsupported: semantic PMI kind {item.GetType().Name}.")
        });
        w.Text(item.FeatureId);
        IntList(w, item.GeometricFaceIds);
        switch (item)
        {
            case Step242SemanticPmiHole h:
                w.Double(h.Diameter); Number(w, h.Depth); w.OptionalText(h.HoleFamily); Number(w, h.TolerancePlus); Number(w, h.ToleranceMinus);
                Count(w, h.Quantity); w.OptionalText(h.Name); break;
            case Step242SemanticPmiDimension d:
                w.Text(d.Name); w.Text(d.DimensionKind); w.Double(d.Value); Number(w, d.TolerancePlus); Number(w, d.ToleranceMinus); Count(w, d.Quantity);
                w.OptionalText(d.StandardKind);
                w.Int(d.Location is null ? 0 : 1);
                if (d.Location is { } location) { w.Text(location.From); w.Text(location.To); }
                w.Int(d.LocationFaces is null ? 0 : d.Along is null ? 1 : 2);
                if (d.LocationFaces is { } faces) { IntList(w, faces.From); IntList(w, faces.To); }
                if (d is { LocationFaces: not null, Along: { } along }) { w.Double(along.X); w.Double(along.Y); w.Double(along.Z); }
                break;
            case Step242SemanticPmiDatum datum:
                w.Text(datum.DatumKind); w.Text(datum.Label); w.Text(datum.Target); w.Int(datum.RequiresFaceAssociation ? 1 : 0); break;
            case Step242SemanticPmiNote note:
                w.Text(note.Target); w.Text(note.Text); break;
            case Step242SemanticPmiGeometricTolerance g:
                w.Text(g.Name); w.Text(g.ToleranceKind); w.Double(g.Value); TextList(w, g.DatumReferences); Count(w, g.Quantity);
                TextList(w, g.Modifiers); w.OptionalText(g.ZoneForm); break;
        }
    }

    private static Step242SemanticPmi ReadPmi(RecordReader r)
    {
        var kind = r.Text();
        var feature = r.Text();
        var faces = ReadIntList(r);
        Step242SemanticPmi item = kind switch
        {
            "hole" => new Step242SemanticPmiHole(feature, r.Double(), Number(r), r.OptionalText(), Number(r), Number(r), Count(r)) { Name = r.OptionalText() },
            "dimension" => ReadDimension(r, feature),
            "datum" => new Step242SemanticPmiDatum(feature, r.Text(), r.Text(), r.Text()) { RequiresFaceAssociation = r.Int() == 1 },
            "note" => new Step242SemanticPmiNote(feature, r.Text(), r.Text()),
            Step242NoteRoles.Finish or Step242NoteRoles.Weld => new Step242SemanticPmiNote(feature, r.Text(), r.Text()) { Role = kind },
            "geometricTolerance" => new Step242SemanticPmiGeometricTolerance(feature, r.Text(), r.Text(), r.Double(), ReadTextList(r), Count(r))
                { Modifiers = ReadTextList(r), ZoneForm = r.OptionalText() },
            _ => throw RecordReader.Bad("stepPmi", $"has unknown kind '{kind}'")
        };
        return item with { GeometricFaceIds = faces };
    }

    private static Step242SemanticPmiDimension ReadDimension(RecordReader r, string feature)
    {
        var dimension = new Step242SemanticPmiDimension(feature, r.Text(), r.Text(), r.Double(), Number(r), Number(r), Count(r)) { StandardKind = r.OptionalText() };
        (string, string)? location = r.Int() == 1 ? (r.Text(), r.Text()) : null;
        int ends; (IReadOnlyList<int>, IReadOnlyList<int>)? faces = (ends = r.Int()) > 0 ? (ReadIntList(r), ReadIntList(r)) : null;
        return dimension with { Location = location, LocationFaces = faces, Along = ends == 2 ? new Vector3D(r.Double(), r.Double(), r.Double()) : null };
    }

    private static void WriteOptions(RecordWriter w, Step242ExportOptions o)
    {
        var tolerances = o.ImportedSourceVertexTolerancesMillimetres;
        w.Int((int)o.BrepExportPreflightPolicy, (int)o.BrepExportPreflightMode, o.EmitFullCircleTrimmedCurves ? 1 : 0,
            o.EmitQualifiedPcurves ? 1 : 0, o.IsAuthoredAssemblyDefinition ? 1 : 0);
        Number(w, o.DistanceAccuracyMillimetres);
        Number(w, o.ImportedRecoveryToleranceMillimetres);
        Number(w, o.ImportedBoundaryToleranceMillimetres);
        w.Int(tolerances is null ? -1 : tolerances.Count);
        foreach (var (vertex, tolerance) in tolerances ?? new Dictionary<VertexId, double>()) { w.Int(vertex.Value); w.Double(tolerance); }
        foreach (var text in new[] { o.ProductName, o.ProductId, o.ProductDescription, o.ApplicationName, o.AuthoringSystem }) w.OptionalText(text);
        var h = o.HeaderMetadata;
        foreach (var text in new[] { h.FileName, h.Description, h.CreationTimestamp, h.Author, h.Organization, h.PreprocessorVersion, h.OriginatingSystem, h.Authorization })
            w.OptionalText(text);
    }

    private static Step242ExportOptions ReadOptions(RecordReader r)
    {
        var flags = r.Ints(5);
        var accuracy = Number(r);
        var recovery = Number(r);
        var boundary = Number(r);
        var count = r.Int();
        Dictionary<VertexId, double>? tolerances = count < 0 ? null : [];
        for (var i = 0; i < count; i++) tolerances!.Add(new VertexId(r.Int()), r.Double());
        var product = Enumerable.Range(0, 5).Select(_ => r.OptionalText()).ToArray();
        var header = Enumerable.Range(0, 8).Select(_ => r.OptionalText()).ToArray();
        return new Step242ExportOptions
        {
            BrepExportPreflightPolicy = (BrepExportPreflightPolicy)flags[0],
            BrepExportPreflightMode = (BrepExportPreflightMode)flags[1],
            EmitFullCircleTrimmedCurves = flags[2] == 1,
            EmitQualifiedPcurves = flags[3] == 1,
            IsAuthoredAssemblyDefinition = flags[4] == 1,
            DistanceAccuracyMillimetres = accuracy,
            ImportedRecoveryToleranceMillimetres = recovery,
            ImportedBoundaryToleranceMillimetres = boundary,
            ImportedSourceVertexTolerancesMillimetres = tolerances,
            ProductName = product[0]!, ProductId = product[1]!, ProductDescription = product[2]!, ApplicationName = product[3]!, AuthoringSystem = product[4]!,
            HeaderMetadata = new Step242HeaderMetadata(header[0]!, header[1]!, header[2]!, header[3]!, header[4]!, header[5]!, header[6]!, header[7]!)
        };
    }

    private static void Number(RecordWriter w, double? value) { w.Int(value is null ? 0 : 1); if (value is { } v) w.Double(v); }
    private static double? Number(RecordReader r) => r.Int() == 1 ? r.Double() : null;
    private static void Count(RecordWriter w, int? value) { w.Int(value is null ? 0 : 1); if (value is { } v) w.Int(v); }
    private static int? Count(RecordReader r) => r.Int() == 1 ? r.Int() : null;
    private static void IntList(RecordWriter w, IReadOnlyList<int> values) { w.Int(values.Count); w.Int([.. values]); }
    private static int[] ReadIntList(RecordReader r) => r.Ints(r.Int());
    private static void TextList(RecordWriter w, IReadOnlyList<string> values) { w.Int(values.Count); foreach (var v in values) w.Text(v); }
    private static string[] ReadTextList(RecordReader r) => Enumerable.Range(0, r.Int()).Select(_ => r.Text()).ToArray();
}
