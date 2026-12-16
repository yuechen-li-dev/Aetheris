using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record ManufacturingInput(string File, string Sha256);
public sealed record ManufacturingRule(string Field, string Expected, double? Limit, string File,
    FirmamentV2SourceSpan Span, int Line, int Column, string? Note);

internal sealed partial class CncBinding
{
    private bool measureIslandContact;

    private ManufacturingRule[] BindAssertions(Entry? assertion, Entry root)
    {
        if (assertion == null) return [];
        if (assertion.Name != root.Name)
            throw new Rejection("cnc-assertion-target", $"Use Assert Manufacturing {root.Name} to check this job.", assertion.Span);

        var rules = new List<ManufacturingRule>();
        string? note = assertion.Has("note") ? Text(assertion, "note") : null;
        Require("coverage", "Complete");
        Require("stockVerification", "Verified");
        Require("controllerReplay", "Verified");
        if (assertion.Has("maximumToolSelections"))
            Add("maximumToolSelections", "selections", Count(assertion, "maximumToolSelections"));
        if (assertion.Has("maximumFeedTime"))
        {
            double seconds = Measure(assertion, "maximumFeedTime", "s");
            if (seconds <= 0) throw assertion.Error("maximumFeedTime", "Use a positive duration such as 90min.");
            Add("maximumFeedTime", "min", seconds / 60);
        }
        if (assertion.Has("maximumSampledEngagement"))
        {
            double angle = Measure(assertion, "maximumSampledEngagement", "deg");
            if (angle is < 0 or > 180) throw assertion.Error("maximumSampledEngagement", "Use 0deg through 180deg.");
            Add("maximumSampledEngagement", "deg", angle);
        }
        if (assertion.Has("requireBoreCapability"))
            Add("requireBoreCapability", assertion.Identifier("requireBoreCapability"));
        Flag("requireInspectionPlan", "Assigned");
        Flag("requireResolvedTolerances", "Resolved");
        void Flag(string field, string expected)
        {
            if (!assertion.Has(field)) return;
            if (binding.Nominal(assertion.Field(field)) is not LiteralSyntax { Kind: LiteralKind.Boolean, Raw: "true" })
                throw assertion.Error(field, $"Use true to require {field} or omit this check.");
            Add(field, expected);
        }
        assertion.Finish();
        if (rules.Count == 0) throw assertion.Error(null, "Specify at least one manufacturing check.");
        return rules.ToArray();

        void Require(string field, string value)
        {
            if (!assertion.Has(field)) return;
            if (assertion.Identifier(field) != value) throw assertion.Error(field, $"Use {value}.");
            Add(field, value);
        }

        void Add(string field, string expected, double? limit = null)
        {
            var span = assertion.Peek(field)!.Span;
            var origin = projection.Original(binding.OriginalSpan(span) ?? span);
            var path = origin?.Source ?? graph.Root.Path;
            var original = origin == null ? new FirmamentV2SourceSpan(0, 0) : new(origin.Start, origin.Length);
            var location = FirmamentFrontendSchemas.Located(graph.ModuleText(path), "", "", original);
            rules.Add(new(field, expected, limit, graph.IdentityPath(path), original, location.Line!.Value, location.Column!.Value, note));
        }
    }
}
