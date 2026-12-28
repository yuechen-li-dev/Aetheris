using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Cnc;

public sealed record QuotePolicy(string Name, double MaxMakeMinutes, double DayValueUsd,
    bool AllowGeometry, bool AllowSubcontract);

// Prices are comparable direct costs for the same complete lot, before margin.
public sealed record QuoteOffer(double? DirectUsd, int? Days, string? Reference = null,
    double? MakeMinutes = null, bool Geometry = false, string? Problem = null);
public sealed record QuoteLot(int? DueDays, QuoteOffer Make, QuoteOffer Buy, QuoteOffer Subcontract);

public static class QuoteRouting
{
    public static IReadOnlyList<JudgmentModelResult<string>> Evaluate(
        string library, string profile, IReadOnlyList<QuoteLot> lots)
    {
        var policy = CncBinding.ReadShop(library).ReadQuotePolicy(profile);
        var model = new JudgmentModel<string, QuoteLot>("quote-v1/" + policy.Name,
            [new("lot", LotCost), new("delivery", Delivery), new("shop", Shop)],
            [new("evaluated-cost", 1, Score)]);
        return lots.Select(lot =>
        {
            if (lot is not { Make: not null, Buy: not null, Subcontract: not null })
                throw new InvalidDataException("Supply Make, Buy and Subcontract entries, using null prices for missing offers.");
            return model.Evaluate(lot, [new("Make", "Make"), new("Buy", "Buy"), new("Subcontract", "Subcontract")]);
        }).ToArray();

        static QuoteOffer Offer(string route, QuoteLot lot) => route switch
        {
            "Make" => lot.Make, "Buy" => lot.Buy, "Subcontract" => lot.Subcontract,
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };

        static JudgmentRuleEvidence LotCost(string route, QuoteLot lot)
        {
            var offer = Offer(route,lot);
            if (!string.IsNullOrWhiteSpace(offer.Problem)) return new(false,"incomplete",0,0,offer.Problem);
            if (offer.DirectUsd is not (> 0 and <= 9e13))
                return new(false,"missing-cost",0,0,"Supply a positive direct cost for the complete lot.");
            if (route != "Make" && string.IsNullOrWhiteSpace(offer.Reference))
                return new(false,"missing-offer",0,0,"Enter a supplier quote reference for this revision and quantity.");
            return new(true,"priced",offer.DirectUsd.Value,0,offer.Geometry
                ? "High estimate for unverified geometry." : "Lot cost before margin and minimum.");
        }

        static JudgmentRuleEvidence Delivery(string route, QuoteLot lot)
        {
            var offer = Offer(route,lot);
            if (lot.DueDays is <= 0) return new(false,"invalid-due",0,0,"Use a positive whole delivery limit or leave it blank.");
            if (offer.Days is not > 0) return new(false,"missing-lead",0,0,"Enter a positive whole lead time in days.");
            if (offer.Days > lot.DueDays)
                return new(false,"late",offer.Days.Value,lot.DueDays!.Value,$"Lead time of {Lead(offer)} exceeds the {lot.DueDays}-day limit.");
            return new(true,"on-time",offer.Days.Value,lot.DueDays ?? 0,Lead(offer)+".");
        }

        JudgmentRuleEvidence Shop(string route, QuoteLot lot)
        {
            var offer = Offer(route,lot);
            if (route == "Subcontract" && !policy.AllowSubcontract)
                return new(false,"outsourcing",0,0,"This policy prohibits subcontracting.");
            if (route != "Make")
                return new(true,"external",0,0,"External supply.");
            if (offer.Geometry && !policy.AllowGeometry)
                return new(false,"rough",0,0,"Provide manual time and stock cost or CAM evidence. Rough geometry is excluded.");
            if (offer.MakeMinutes is not > 0 || !double.IsFinite(offer.MakeMinutes.Value))
                return new(false,"missing-time",0,0,"Supply the in-house time for this lot.");
            var minutes = offer.MakeMinutes.Value;
            bool fits = minutes <= policy.MaxMakeMinutes;
            return new(fits,"capacity",minutes,policy.MaxMakeMinutes,
                FormattableString.Invariant($"{minutes:0.##} min {(fits ? "within" : "exceeds")} {policy.MaxMakeMinutes} min per lot."));
        }

        static string Lead(QuoteOffer offer) => offer.Days == 1 ? "1 day" : $"{offer.Days} days";

        JudgmentScoreEvidence Score(string route, QuoteLot lot)
        {
            var offer = Offer(route,lot);
            double evaluated = offer.DirectUsd!.Value + offer.Days!.Value * policy.DayValueUsd;
            // Monotonically decreasing bounded utility. The day value is internal only.
            return new(1 / (1 + evaluated / 1000), evaluated, "USD",
                FormattableString.Invariant($"Direct cost plus {Lead(offer)} × ${policy.DayValueUsd}/day."));
        }
    }
}

internal sealed partial class CncBinding
{
    readonly Dictionary<string,QuotePolicy> quotePolicies = new(StringComparer.Ordinal);

    internal QuotePolicy ReadQuotePolicy(string name) => quotePolicies.TryGetValue(name,out var policy) ? policy :
        throw new InvalidDataException($"Unknown quote policy '{name}'. Choose {string.Join(", ",quotePolicies.Keys)}.");

    private void BindQuotePolicies()
    {
        var required = new Dictionary<string,string>
        {
            ["maxMakeMinutes"]="Float", ["dayValueUsd"]="Float", ["allowGeometry"]="Bool", ["allowSubcontract"]="Bool"
        };
        foreach (var contract in binding.Concepts.Contracts.Where(c => c.Name=="QuotePolicy" || required.Keys.All(c.Members.ContainsKey)))
        foreach (var e in Of(contract.Name))
        {
            if (!binding.Concepts.CheckMembers(e.Kind,required,e.Name,e.Span,exact:true))
                throw Diagnostic(binding.Concepts.Diagnostics.Last());
            double Amount(string field)
            {
                var n = Measure(e,field,"");
                return n >= 0 && double.IsFinite(n) ? n : throw e.Error(field,"Use a finite nonnegative value.");
            }
            bool Flag(string field) => binding.Nominal(e.Field(field)) is LiteralSyntax { Kind: LiteralKind.Boolean } flag
                ? flag.Raw=="true" : throw e.Error(field,"Use true or false.");
            quotePolicies.Add(e.Name,new(e.Name,Amount("maxMakeMinutes"),Amount("dayValueUsd"),
                Flag("allowGeometry"),Flag("allowSubcontract")));
            e.Finish();
        }
    }
}
