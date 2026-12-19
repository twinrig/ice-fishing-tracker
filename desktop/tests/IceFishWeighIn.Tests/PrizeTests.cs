using System.Text.Json;
using IceFishWeighIn.Core;
using Xunit;

namespace IceFishWeighIn.Tests;

public class PrizeTests
{
    [Fact]
    public void GroupsIncludeOverallYouthAndSpeciesWithoutAdult()
    {
        Assert.Equal(
            ["Overall", "Teenage 13 to 17", "Kids 12 & Under", "Crappie", "Perch", "Bluegill"],
            Prizes.Groups(["Teenage 13 to 17", "Kids 12 & Under"], ["Crappie", "Perch", "Bluegill"]));
        Assert.Equal(["Overall"], Prizes.Groups([]));
        Assert.DoesNotContain("Adult", Prizes.Groups(["Teenage 13 to 17", "Kids 12 & Under"], ["Crappie", "Perch"]));
    }

    [Fact]
    public void DefaultsMatchApprovedTournamentPrizes()
    {
        var defaults = Prizes.Defaults(
            ["Teenage 13 to 17", "Kids 12 & Under"],
            ["Walleye", "Perch", "Pike", "Crappie", "Bluegill"]);

        var overall = Prizes.For(defaults, "Overall");
        Assert.Equal(20, overall.Count);
        Assert.Equal("$5,000", Prizes.At(overall, 1));
        Assert.Equal("Prize Winner", Prizes.At(overall, 2));
        Assert.Equal("Prize Winner", Prizes.At(overall, 20));
        Assert.Equal("", Prizes.At(overall, 21));

        foreach (var youth in new[] { "Kids 12 & Under", "Teenage 13 to 17" })
        {
            var pz = Prizes.For(defaults, youth);
            Assert.Equal(15, pz.Count);
            Assert.Equal("$750", Prizes.At(pz, 1));
            Assert.Equal("$400", Prizes.At(pz, 2));
            Assert.Equal("$350", Prizes.At(pz, 3));
            Assert.Equal("Prize Winner", Prizes.At(pz, 4));
            Assert.Equal("Prize Winner", Prizes.At(pz, 15));
            Assert.Equal("", Prizes.At(pz, 16));
        }

        foreach (var panfish in new[] { "Crappie", "Perch", "Bluegill" })
        {
            var pz = Prizes.For(defaults, panfish);
            Assert.Equal(1, pz.Count);
            Assert.Equal("Prize Winner", Prizes.At(pz, 1));
            Assert.Equal("", Prizes.At(pz, 2));
        }

        Assert.Equal(0, Prizes.For(defaults, "Walleye").Count);
        Assert.Equal(0, Prizes.For(defaults, "Pike").Count);
        Assert.Equal(0, Prizes.For(defaults, "Adult").Count);
    }

    [Fact]
    public void ResizeKeepsCustomTextAndFillsNewPlacesWithDefault()
    {
        var start = new PrizeSet { Count = 2, Prizes = ["$5,000", "$2,000"] };
        var grown = Prizes.Resize(start, 4);
        Assert.Equal(4, grown.Count);
        Assert.Equal(["$5,000", "$2,000", "Prize Winner", "Prize Winner"], grown.Prizes);

        var shrunk = Prizes.Resize(grown, 1);
        Assert.Equal(1, shrunk.Count);
        Assert.Equal(["$5,000"], shrunk.Prizes);

        Assert.Empty(Prizes.Resize(grown, 0).Prizes!);
    }

    [Fact]
    public void AtReturnsPrizeUpToCountAndBlankAfter()
    {
        var set = Prizes.Norm(new PrizeSet { Count = 3, Prizes = ["$5,000", "", "Trophy"] });
        Assert.Equal("", Prizes.At(set, 0));
        Assert.Equal("$5,000", Prizes.At(set, 1));
        Assert.Equal("Prize Winner", Prizes.At(set, 2)); // blank falls back to default
        Assert.Equal("Trophy", Prizes.At(set, 3));
        Assert.Equal("", Prizes.At(set, 4));
    }

    [Fact]
    public void TournamentDeserializesAgeGroupPrizesSnakeCase()
    {
        var json = """
        {
          "id": "11111111-1111-1111-1111-111111111111",
          "name": "Winter Classic", "year": 2027,
          "age_group_prizes": {
            "Overall": { "count": 2, "prizes": ["$5,000", "Prize Winner"] },
            "Kids 12 & Under": { "count": 1, "prizes": ["$750"] },
            "Crappie": { "count": 1, "prizes": ["Prize Winner"] }
          }
        }
        """;
        var t = JsonSerializer.Deserialize<Tournament>(json, Json.Options)!;
        Assert.Equal("$5,000", Prizes.At(Prizes.For(t.AgeGroupPrizes, "Overall"), 1));
        Assert.Equal("$750", Prizes.At(Prizes.For(t.AgeGroupPrizes, "Kids 12 & Under"), 1));
        Assert.Equal("Prize Winner", Prizes.At(Prizes.For(t.AgeGroupPrizes, "Crappie"), 1));
        Assert.Equal("", Prizes.At(Prizes.For(t.AgeGroupPrizes, "Crappie"), 2));
        Assert.Equal("", Prizes.At(Prizes.For(t.AgeGroupPrizes, "Missing"), 1));
    }
}
