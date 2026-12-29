using System.Globalization;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Number = Aetheris.Kernel.Firmament.FirmamentV2.Syntax.FirmamentNumericEvaluation.Value;

namespace Aetheris.Kernel.Firmament.FirmamentV2;

public static partial class FirmamentLanguageOutlineService
{
    // One catalog per outline, created only if a specialization takes named data.
    // Selectors address the originating declaration, which can be shared.
    private sealed class ControlCatalog(FirmamentDataBinding binding, FirmamentV2TemplateExpansion.DataCatalog data,
        FirmamentCompileTimeValues scalars, List<Entry> entries)
    {
        public static ControlCatalog? Read(string source, List<Entry> entries)
        {
            var binding = new FirmamentDataBinding(source);
            if (binding.Diagnostics.Count != 0) return null;
            var errors = new List<string>();
            var scalars = new FirmamentCompileTimeValues(source);
            scalars.UseDataBinding(binding);
            var data = FirmamentV2TemplateExpansion.ReadDataCatalog(binding.Source, errors, scalars, initialize: true);
            return errors.Count != 0 || scalars.Diagnostics.Any(d => d.Severity is "error" or "fatal")
                ? null : new(binding, data, scalars, entries);
        }

        public bool Describe(string parameter, ReferenceSyntax type, ReferenceSyntax argument,
            List<FirmamentTemplateValue> values, List<FirmamentTemplatePreset> presets, Dictionary<string, Number> numbers)
        {
            var identity = binding.ResolveIdentity("value", argument.Name.Text, argument.Span.Start);
            if (!data.Records.TryGetValue(identity, out var root) ||
                root.TypeName != binding.ResolveIdentity("type", type.Name.Text, type.Span.Start)) return false;
            Visit(root, parameter);
            return true;

            void Visit(TemplateStaticRecordIr record, string path, FirmamentV2SourceSpan? inlineSelector = null)
            {
                var schema = data.Types[record.TypeName];
                if (record.SelectedRow is { } selected)
                {
                    var (table, row, selector) = selected;
                    var original = binding.OriginalSpan(inlineSelector ?? selector);
                    var key = table.KeyField;
                    var options = new List<FirmamentTemplateOption>();
                    for (var i = 0; i < table.Columns.First().Value.Length; ++i)
                    {
                        // Integer selectors are zero-based offsets in the binder, even on keyed tables.
                        var token = key is null || schema.Fields[key] == "int"
                            ? i.ToString(CultureInfo.InvariantCulture) : table.Columns[key][i];
                        var fields = table.Columns.OrderBy(c => c.Key, StringComparer.Ordinal)
                            .Select(c => Leaf(c.Key, schema.Fields[c.Key], c.Value[i], binding.DisplayName(table.Name))).ToArray();
                        options.Add(new(token, fields));
                    }
                    var owner = entries.FirstOrDefault(e => e.Kind == "Static" && FirmamentCompileTimeValues.Encloses(e.Syntax.Span, original));
                    if (owner is not null)
                    {
                        var current = Text(binding.OriginalSource, original);
                        var literal = current == options[row].Selector || current == row.ToString(CultureInfo.InvariantCulture);
                        presets.Add(new(path, binding.DisplayName(table.Name), binding.DisplayName(table.RowType), key, row,
                            owner.Id, Span(original), current, literal, options));
                    }
                }

                foreach (var (field, expression) in record.Fields.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    var member = path + "." + field;
                    var fieldType = schema.Fields[field];
                    if (data.Types.ContainsKey(fieldType) && data.Records.TryGetValue(expression, out var child))
                    {
                        Visit(child, member, record.OriginOf(field).Selector);
                        continue;
                    }
                    var ownerName = record.InlineRow ? record.Name : binding.DisplayName(record.OriginOf(field).Owner);
                    var descriptor = Leaf(member, fieldType, expression, ownerName);
                    values.Add(descriptor);
                    if (descriptor.Number is { } n) numbers[member] = new(n, descriptor.Unit!);
                }
            }
        }

        private FirmamentTemplateValue Leaf(string path, string type, string expression, string origin)
        {
            var nominal = scalars.NominalExpression(expression);
            var numeric = FirmamentNumericEvaluation.TryEvaluate(nominal, out var value);
            return new(path, binding.DisplayName(type), nominal, origin, numeric ? value.Number : null, numeric ? value.Unit : null);
        }
    }
}
