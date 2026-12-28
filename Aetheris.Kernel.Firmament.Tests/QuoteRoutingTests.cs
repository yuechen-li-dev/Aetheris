using Aetheris.Kernel.Firmament.Cnc;
using Xunit;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite","Cnc")]
public sealed class QuoteRoutingTests
{
    static readonly string Library = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
        "../../../../fixtures/Canonical/CNC/quoting.firmament"));
    static readonly QuoteLot Lot = new(7, new(100,6,MakeMinutes:60),new(130,4,"B"),new(180,1,"S"));

    [Theory]
    [InlineData("Economy","Make","Buy")]
    [InlineData("Busy","Buy","Subcontract")]
    [InlineData("Rush","Subcontract","Buy")]
    public void SameLotDifferentShop(string policy,string winner,string runner)
    {
        var result = QuoteRouting.Evaluate(Library,policy,[Lot]).Single();
        Assert.Equal(winner,result.Winner?.Id);
        Assert.Equal(runner,result.RunnerUp);
        Assert.False(result.TieBroken);
        if (policy=="Busy")
        {
            var make = result.Candidates.Single(c=>c.Id=="Make");
            Assert.Empty(make.Scores);
            Assert.Contains(make.Rules,r=>!r.Result.Passed && r.Result.Code=="capacity");
        }
    }

    [Fact]
    public void NoEligibleOfferAndStableTie()
    {
        var shared = new QuoteOffer(100,2,MakeMinutes:10);
        var results = QuoteRouting.Evaluate(Library,"Restricted",[
            Lot with { DueDays=2 }, Lot with { Buy=Lot.Buy with { DirectUsd=100 } },
            new(3,shared,shared,shared),Lot with { Make=Lot.Make with { Geometry=true } }]);
        Assert.Null(results[0].Winner);
        Assert.All(results[0].Candidates,c=>Assert.Empty(c.Scores));
        Assert.True(results[1].TieBroken);
        Assert.Equal("Buy",results[1].Winner?.Id);
        Assert.Equal("Make",results[2].Winner?.Id);
        Assert.Null(results[2].RunnerUp);
        Assert.Equal("Buy",results[3].Winner?.Id);
        Assert.Equal("Make",QuoteRouting.Evaluate(Library,"Planning",[Lot with { Make=Lot.Make with { Geometry=true } }]).Single().Winner?.Id);
    }

    [Fact]
    public void InvalidPolicyDoesNotFallBack()
    {
        Assert.Throws<InvalidDataException>(()=>QuoteRouting.Evaluate(Library,"Unknown",[Lot]));
        Assert.Throws<InvalidDataException>(()=>QuoteRouting.Evaluate(Library.Replace("480","-1"),"Economy",[Lot]));
        Assert.Throws<InvalidDataException>(()=>QuoteRouting.Evaluate(Library.Replace("dayValueUsd: Float","dayValueUsd: Length"),"Economy",[Lot]));
    }
}
