namespace Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

/// <summary>Matches retained syntax by lexical declaration/mapping ownership, never by
/// concatenated offsets. Generated nodes with no authored counterpart remain unmapped.</summary>
internal sealed class FirmamentSyntaxOrigins(DocumentSyntax original, DocumentSyntax input)
{
    private readonly IReadOnlyDictionary<string, FirmamentV2SourceSpan> authored = Index(original);
    private readonly IReadOnlyDictionary<string, FirmamentV2SourceSpan> incoming = Index(input);
    private Dictionary<FirmamentV2SourceSpan, FirmamentV2SourceSpan>? locations;
    internal FirmamentV2SourceSpan? Find(FirmamentV2SourceSpan span)
    {
        locations ??= incoming.Where(p => authored.ContainsKey(p.Key)).GroupBy(p => p.Value)
            .Where(g => g.Select(p => authored[p.Key]).Distinct().Count() == 1)
            .ToDictionary(g => g.Key, g => authored[g.First().Key]);
        return locations.GetValueOrDefault(span);
    }
    private static IReadOnlyDictionary<string, FirmamentV2SourceSpan> Index(DocumentSyntax syntax)
    {
        var result = new Dictionary<string, FirmamentV2SourceSpan>(StringComparer.Ordinal);
        void Scope(IReadOnlyList<StatementSyntax> statements, string path)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var statement in statements)
            {
                var label = statement switch
                {
                    DeclarationSyntax declaration => declaration.Type.Name.Text + " " + declaration.Name?.Text,
                    MappingSyntax mapping => "mapping " + mapping.Key.Text,
                    FieldSyntax f => "field " + f.Name.Text,
                    ExpressionStatementSyntax { Value: CallSyntax { Target: ReferenceSyntax r } } => "call " + r.Name.Text,
                    _ => statement.GetType().Name
                };
                var ordinal = counts.GetValueOrDefault(label); counts[label] = ordinal + 1;
                var identity = path + "/" + label + "#" + ordinal;
                result[identity] = statement.Span;
                if (statement is FieldSyntax field)
                {
                    result[identity + "/name"] = field.Name.Span;
                    Expression(field.Value, identity + "/value");
                }
                if (statement is DeclarationSyntax d)
                {
                    if (d.Name is {} name) result[identity + "/name"] = name.Span;
                    if (d.Body is not null) Scope(d.Body.Statements, identity);
                    Arguments(d.Parameters, identity + "/parameters");
                    foreach (var modifier in d.Modifiers.Where(m => m.Name.Text == "Template"))
                        Arguments(modifier.Arguments, identity + "/template");
                    // Only explicitly overridden fields have a counterpart in
                    // the expanded instance body. Inherited fields use the owner.
                    if (d.Initializer is WithSyntax variant && d.Type.Name.Text == "Struct" &&
                        d.Modifiers is [{ Name.Text: "Concept" }] && d.Body == null)
                        Scope(variant.Body.Statements, identity);
                    else if (d.Initializer is not null) Expression(d.Initializer, identity + "/initializer");
                }
                if (statement is ExpressionStatementSyntax e) Expression(e.Value, identity + "/expression");
                if (statement is ReturnSyntax returned) Expression(returned.Value, identity + "/return");
                if (statement is MappingSyntax m) Scope([m.Value], identity);
                if (statement is StatementBlockSyntax b) Scope(b.Body.Statements, identity);
            }
        }
        void Arguments(IReadOnlyList<ArgumentSyntax> arguments, string path)
        {
            for (var index = 0; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                var identity = path + "/" + index + ":" + argument.Name?.Text;
                result[identity] = argument.Span;
                Expression(argument.Value, identity + "/value");
                if (argument.Default is not null) Expression(argument.Default, identity + "/default");
            }
        }
        void Expression(ExpressionSyntax expression, string path)
        {
            result[path] = expression.Span;
            switch (expression)
            {
                case CallSyntax call: Arguments(call.Arguments, path); break;
                case SpecializationSyntax specialization: Arguments(specialization.Arguments, path); break;
                case WithSyntax with: Scope(with.Body.Statements, path); break;
                case ObjectSyntax obj: Scope(obj.Body.Statements, path); break;
                case SequenceSyntax sequence: Arguments(sequence.Items, path); break;
                case MemberSyntax member: Expression(member.Target, path + "/target"); break;
                case MatchSyntax match:
                    Expression(match.Scrutinee, path + "/scrutinee");
                    for (var index = 0; index < match.Arms.Count; index++)
                    {
                        var arm = match.Arms[index];
                        var identity = path + "/arm/" + index;
                        result[identity] = arm.Span;
                        Expression(arm.Pattern, identity + "/pattern");
                        Expression(arm.Value, identity + "/value");
                    }
                    break;
            }
        }
        Scope(syntax.Statements, "document"); return result;
    }
}
