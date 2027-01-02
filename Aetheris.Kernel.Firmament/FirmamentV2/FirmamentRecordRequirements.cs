using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using System.Collections.Immutable;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

/// <summary><c>Require name => condition</c> in a Record: a rule about its own fields that every value keeps.</summary>
internal sealed record RecordRequirementIr(string Name, ExpressionSyntax Condition, FirmamentV2SourceSpan SourceSpan);

/// <summary>Checks the rules of a Record on each value of it, where the value is stated: a Static, a derived Record, a Table
/// row, a Set entry or an array element. The conditions are those of a Template's Require and have the same evaluator.</summary>
internal static class FirmamentRecordRequirements
{
    internal const string Failed = FirmamentV2TemplateExpansion.Prefix + "record-require-failed";
    internal const string Invalid = FirmamentV2TemplateExpansion.Prefix + "record-require-invalid";

    internal static bool Any(DocumentSyntax document) => FirmamentSyntaxTraversal.Declarations(document)
        .Any(d => d.Type.Name.Text == "Record" && d.Body?.Statements.Any(s => s is DeclarationSyntax { Type.Name.Text: "Require" }) == true);

    internal static void Check(string source, IReadOnlyDictionary<string, TemplateRecordTypeIr> types,
        IReadOnlyDictionary<string, ImmutableHashSet<string>> enums, IReadOnlyDictionary<string, TemplateStaticTableIr> tables,
        IReadOnlyDictionary<string, TemplateStaticRecordIr> records, List<string> diagnostics, FirmamentCompileTimeValues? scalars, bool collections)
    {
        if (types.Values.All(t => t.Requirements.IsEmpty)) return;
        var concepts = new FirmamentConcepts(source, scalars);
        var before = diagnostics.Count;
        foreach (var type in types.Values) CheckConditions(type, types, enums, concepts, source, diagnostics, scalars);
        // Without bound scalars a cell that names a Static has no value yet; the binding pass checks it.
        if (diagnostics.Count > before || scalars is null) return;
        foreach (var table in tables.Values)
        {
            if (!types.TryGetValue(table.RowType, out var type) || type.Requirements.IsEmpty || table.Columns.Count == 0) continue;
            for (var row = 0; row < table.Columns.Values.Min(c => c.Length); row++)
            {
                var at = row;
                var label = table.Name + "[" + (table.KeyField is { } key && table.Columns.TryGetValue(key, out var keys) ? keys[row] : row.ToString(System.Globalization.CultureInfo.InvariantCulture)) + "]";
                CheckValue(new(label, type.Name, table.Columns.ToImmutableDictionary(c => c.Key, c => c.Value[at], StringComparer.Ordinal), table.SourceSpan),
                    types, enums, records, concepts, source, diagnostics, scalars, scalars.TableCell(table.Name, table.KeyField, row));
            }
        }
        foreach (var record in records.Values)
        {
            // A selected row, or another name for a value, was checked where it was stated.
            if (record.InlineRow || !record.Provenance.Contains("; overrides:", StringComparison.Ordinal)
                && (record.SelectedRow is not null || record.Provenance.Contains("; derivedFrom:", StringComparison.Ordinal))) continue;
            CheckValue(record, types, enums, records, concepts, source, diagnostics, scalars, scalars.OriginalDeclaration("Static", record.Name));
        }
        if (collections) CheckCollections();

        // The entries of a Set and the elements of an array have no declaration of their own. Each is bound as the value of one.
        void CheckCollections()
        {
            foreach (var d in FirmamentV2TemplateExpansion.DataDeclarations(source).Where(d => d.Type.Name.Text == "Static" && d.Name is not null))
            {
                var set = d.Annotation is SpecializationSyntax { Target: ReferenceSyntax { Name.Text: "Set" }, Arguments.Count: 1 };
                var element = d.Annotation switch { SpecializationSyntax s when set => s.Arguments[0].Value, IndexSyntax { Index: null } array => array.Target, _ => null };
                if (FirmamentSyntaxValues.Reference(element) is not { } type || !types.TryGetValue(type, out var schema) || schema.Requirements.IsEmpty) continue;
                var name = d.Name!.Text;
                if (set)
                    foreach (var entry in (d.Body ?? (d.Initializer as ObjectSyntax)?.Body)?.Statements.OfType<MappingSyntax>() ?? [])
                        Bind(type, source.Substring(entry.Value.Span.Start, entry.Value.Span.Length).TrimEnd().TrimEnd(';'), Display(scalars, name) + "." + entry.Key.Text, scalars.SetEntry(name, entry.Key.Text));
                else if (d.Initializer is SequenceSyntax { Kind: SequenceKind.List } list)
                    for (var i = 0; i < list.Items.Count; i++)
                        Bind(type, source.Substring(list.Items[i].Value.Span.Start, list.Items[i].Value.Span.Length), Display(scalars, name) + "[" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "]", scalars.ArrayElement(name, i));
            }

            void Bind(string type, string value, string label, FirmamentV2SourceSpan? location)
            {
                var broken = new List<FirmamentV2ValidationDiagnostic>();
                var bound = FirmamentV2TemplateExpansion.BindRecordExpression(source, type, value, "__RecordValue", [], label: label, broken: broken);
                foreach (var rule in broken.Where(r => !diagnostics.Contains(r.MatchCode)))
                {
                    diagnostics.Add(rule.MatchCode);
                    scalars.RequirementError(rule.MatchCode, rule.Message, location);
                }
                // Arrays admit a tolerance in a Length field, which a named Record does not. The fields as written still have to keep the rules.
                if (bound is null && broken.Count == 0 && FirmamentSyntaxParser.ParseExpression(value).Expression is ObjectSyntax literal)
                    CheckValue(new(label, type, literal.Body.Statements.OfType<FieldSyntax>().GroupBy(f => f.Name.Text, StringComparer.Ordinal)
                        .ToImmutableDictionary(g => g.Key, g => FirmamentSyntaxWriter.Expression(g.Last().Value), StringComparer.Ordinal), new(0, 0)),
                        types, enums, records, concepts, source, diagnostics, scalars, location);
            }
        }
    }

    // The condition itself, before any value: unknown fields, units and a result that is not Bool.
    private static void CheckConditions(TemplateRecordTypeIr type, IReadOnlyDictionary<string, TemplateRecordTypeIr> types,
        IReadOnlyDictionary<string, ImmutableHashSet<string>> enums, FirmamentConcepts concepts, string source, List<string> diagnostics, FirmamentCompileTimeValues? scalars)
    {
        if (type.Requirements.IsEmpty) return;
        var samples = Cases(type, types, enums);
        Sample(type, "", 0);
        foreach (var requirement in type.Requirements)
        {
            var condition = new FirmamentSyntaxSubstitution(samples).Expression(requirement.Condition);
            if (concepts.Test(condition, typeOnly: true, out var problem) is not null) continue;
            var code = Invalid + ":" + type.Name + "." + requirement.Name;
            if (diagnostics.Contains(code)) continue;
            diagnostics.Add(code);
            scalars?.RequirementError(code, $"'{requirement.Name}' of Record {Display(scalars, type.Name)} cannot be checked. {problem} It may use the Record's fields, Statics, Concepts and Pow, Sqrt, Sin, Cos or Tan.",
                scalars.OriginalRequirement(type.Name, requirement.Name));
        }

        void Sample(TemplateRecordTypeIr owner, string prefix, int depth)
        {
            foreach (var (field, fieldType) in owner.Fields)
                if (types.TryGetValue(fieldType, out var nested)) { if (depth < 8) Sample(nested, prefix + field + ".", depth + 1); }
                else if (enums.TryGetValue(fieldType, out var cases)) samples[prefix + field] = Case(fieldType, cases.Order(StringComparer.Ordinal).FirstOrDefault() ?? "");
                else if (FirmamentV2Parser.TryParseLetType(fieldType, out _)) samples[prefix + field] = FirmamentConcepts.Sample(fieldType, owner.SourceSpan);
        }
    }

    private static void CheckValue(TemplateStaticRecordIr value, IReadOnlyDictionary<string, TemplateRecordTypeIr> types,
        IReadOnlyDictionary<string, ImmutableHashSet<string>> enums, IReadOnlyDictionary<string, TemplateStaticRecordIr> records,
        FirmamentConcepts concepts, string source, List<string> diagnostics, FirmamentCompileTimeValues scalars, FirmamentV2SourceSpan? location)
    {
        if (!types.TryGetValue(value.TypeName, out var type) || type.Requirements.IsEmpty) return;
        var flattened = new List<string>();
        var fields = Cases(type, types, enums);
        foreach (var (path, text) in FirmamentV2TemplateExpansion.FlattenRecordFields(value, types, records, flattened))
        {
            var owner = FieldType(type, path, types);
            if (owner is null || FirmamentSyntaxParser.ParseExpression(text).Expression is not { } expression) continue;
            fields[path] = enums.ContainsKey(owner) ? Case(owner, text[(text.LastIndexOf('.') + 1)..].Trim()) : scalars.NominalExpression(expression);
        }
        if (flattened.Count > 0) return; // a cycle; its owner reports it
        foreach (var requirement in type.Requirements)
        {
            var holds = concepts.Test(new FirmamentSyntaxSubstitution(fields).Expression(requirement.Condition), typeOnly: false, out var problem);
            if (holds == true) continue;
            var name = Display(scalars, value.Name);
            var code = Failed + ":" + type.Name + "." + requirement.Name + ":" + name;
            if (diagnostics.Contains(code)) continue;
            diagnostics.Add(code);
            var authored = Text(source, requirement.Condition, new Dictionary<string, ExpressionSyntax>());
            scalars.RequirementError(code, $"{name} does not meet '{requirement.Name}' of Record {Display(scalars, type.Name)}: {authored}. "
                + (holds is null ? problem : $"With its values: {Text(source, requirement.Condition, fields)}."), location);
        }
    }

    // A case stands for itself in a comparison, with the name of its Enum, so that equal names of two Enums stay different.
    // A bare case is left out when two Enums of the Record have it, or a field has its name.
    private static Dictionary<string, ExpressionSyntax> Cases(TemplateRecordTypeIr type, IReadOnlyDictionary<string, TemplateRecordTypeIr> types,
        IReadOnlyDictionary<string, ImmutableHashSet<string>> enums)
    {
        var used = new HashSet<string>(StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal);
        Visit(type);
        var result = new Dictionary<string, ExpressionSyntax>(StringComparer.Ordinal);
        foreach (var name in used)
            foreach (var item in enums[name])
            {
                result[name + "." + item] = Case(name, item);
                if (!type.Fields.ContainsKey(item) && used.Count(u => enums[u].Contains(item)) == 1) result[item] = Case(name, item);
            }
        return result;

        void Visit(TemplateRecordTypeIr record)
        {
            if (!seen.Add(record.Name)) return;
            foreach (var field in record.Fields.Values)
                if (enums.ContainsKey(field)) used.Add(field);
                else if (types.TryGetValue(field, out var nested)) Visit(nested);
        }
    }
    private static LiteralSyntax Case(string type, string name) => new(LiteralKind.String, "\"" + type + "." + name + "\"", new(0, 0));

    private static string? FieldType(TemplateRecordTypeIr type, string path, IReadOnlyDictionary<string, TemplateRecordTypeIr> types)
    {
        var parts = path.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            if (!type.Fields.TryGetValue(parts[i], out var field)) return null;
            if (i == parts.Length - 1) return types.ContainsKey(field) ? null : field;
            if (!types.TryGetValue(field, out var nested)) return null;
            type = nested;
        }
        return null;
    }

    // The condition as it was written, with each field replaced by its value.
    private static string Text(string source, ExpressionSyntax condition, IReadOnlyDictionary<string, ExpressionSyntax> fields)
    {
        var text = source.Substring(condition.Span.Start, condition.Span.Length);
        var covered = int.MaxValue;
        foreach (var reference in FirmamentSyntaxTraversal.Expressions(condition).Where(e => e is ReferenceSyntax or MemberSyntax)
            .OrderByDescending(e => e.Span.Start + e.Span.Length).ThenByDescending(e => e.Span.Length))
        {
            if (FirmamentSyntaxValues.Reference(reference) is not { } name || !fields.TryGetValue(name, out var value)
                || reference.Span.Start + reference.Span.Length > covered) continue;
            covered = reference.Span.Start;
            var shown = value is LiteralSyntax { Kind: LiteralKind.String } item && item.Span.Length == 0
                ? item.Raw.Trim('"').Split('.')[^1] : FirmamentSyntaxWriter.Expression(value);
            text = text.Remove(reference.Span.Start - condition.Span.Start, reference.Span.Length).Insert(reference.Span.Start - condition.Span.Start, shown);
        }
        return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string Display(FirmamentCompileTimeValues? scalars, string name)
    {
        var end = name.IndexOf('[');
        return scalars is null ? name : end < 0 ? scalars.DisplayDataName(name) : scalars.DisplayDataName(name[..end]) + name[end..];
    }
}

internal sealed partial class FirmamentCompileTimeValues
{
    internal void RequirementError(string code, string message, FirmamentV2SourceSpan? location) =>
        diagnostics.Add(new(code.Split(':')[0], "error", message) { SourceSpan = location, IsOriginalSource = location is not null,
            Stage = "Record requirement", ProducerCode = code });

    internal FirmamentV2SourceSpan? OriginalRequirement(string record, string name) => Original("Record", record)?.Body?.Statements
        .OfType<DeclarationSyntax>().FirstOrDefault(d => d.Type.Name.Text == "Require" && d.Name?.Text == name) is { } rule ? InOriginal(rule.Span) : null;

    /// <summary>The key of a Table row, or its first cell.</summary>
    internal FirmamentV2SourceSpan? TableCell(string table, string? column, int row)
    {
        var columns = Original("Table", table)?.Body?.Statements.OfType<FieldSyntax>().ToArray() ?? [];
        return (columns.FirstOrDefault(c => c.Name.Text == column) ?? columns.FirstOrDefault())?.Value is SequenceSyntax cells && row < cells.Items.Count
            ? InOriginal(cells.Items[row].Span) : null;
    }

    internal FirmamentV2SourceSpan? SetEntry(string set, string entry) => Original("Static", set)?.Body?.Statements
        .OfType<MappingSyntax>().FirstOrDefault(m => m.Key.Text == entry) is { } item ? InOriginal(item.Span) : null;

    internal FirmamentV2SourceSpan? ArrayElement(string array, int index) => Original("Static", array)?.Initializer is SequenceSyntax list && index < list.Items.Count
        ? InOriginal(list.Items[index].Span) : null;

    private FirmamentV2SourceSpan InOriginal(FirmamentV2SourceSpan span) => dataBinding?.OriginalSpan(span) ?? span;
    private DeclarationSyntax? Original(string type, string name)
    {
        originalSyntax ??= FirmamentSyntaxParser.Parse(source).Document;
        var found = FirmamentSyntaxTraversal.Declarations(originalSyntax).Where(d => d.Type.Name.Text == type && d.Name?.Text == name).Take(2).ToArray();
        return found.Length == 1 ? found[0] : null;
    }
}
