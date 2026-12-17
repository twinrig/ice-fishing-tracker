using System.Text.Json;
using IceFishWeighIn.Core;

namespace IceFishWeighIn.Tests;

public class PrizeTests
{
    [Fact]
    public void ResizeDefaultsNewPlacesAndKeepsCustomText()
    {
        var p = Prizes.Resize(null, 15);
        Assert.Equal(15, p.Count);
        Assert.All(p.Prizes!, x => Assert.Equal("Prize Winner", x));
        p.Prizes![0] = "Rod & reel";
        var down = Prizes.Resize(p, 3);
        Assert.Equal(["Rod & reel", "Prize Winner", "Prize Winner"], down.Prizes);
        var up = Prizes.Resize(down, 5);
        Assert.Equal(["Rod & reel", "Prize Winner", "Prize Winner", "Prize Winner", "Prize Winner"], up.Prizes);
        Assert.Equal(0, Prizes.Resize(up, 0).Count);
        Assert.Equal(100, Prizes.Resize(up, 500).Count);
    }

    [Fact]
    public void PrizeAtOnlyForPlacesWithinCount()
    {
        var p = Prizes.Norm(new PrizeSet { Count = 2, Prizes = ["Big rod", ""] });
        Assert.Equal("Big rod", Prizes.At(p, 1));
        Assert.Equal("Prize Winner", Prizes.At(p, 2));
        Assert.Equal("", Prizes.At(p, 3));
        Assert.Equal("", Prizes.At(null, 1));
    }

    [Fact]
    public void GroupsAreAdultPlusYouthDivisions()
    {
        Assert.Equal(["Adult", "Teenage 13 to 17", "Kids 12 & Under"], Prizes.Groups(["Teenage 13 to 17", "Kids 12 & Under"]));
        Assert.Equal(["Adult"], Prizes.Groups(["Adult"]));
    }

    [Fact]
    public void OlderTournamentWithoutColumnLoadsAsNull()
    {
        var t = JsonSerializer.Deserialize<Tournament>("""{"id":"00000000-0000-0000-0000-000000000001","name":"T","year":2026,"age_groups":["Kids 12 & Under"]}""", Json.Options)!;
        Assert.Null(t.AgeGroupPrizes);
        var t2 = JsonSerializer.Deserialize<Tournament>("""{"id":"00000000-0000-0000-0000-000000000001","name":"T","year":2026,"age_group_prizes":{"Adult":{"count":2,"prizes":["A","B"]}}}""", Json.Options)!;
        Assert.Equal(2, t2.AgeGroupPrizes!["Adult"].Count);
        Assert.Equal("B", Prizes.At(Prizes.For(t2.AgeGroupPrizes, "Adult"), 2));
        Assert.Equal(0, Prizes.For(t2.AgeGroupPrizes, "Kids 12 & Under").Count);
    }
}
