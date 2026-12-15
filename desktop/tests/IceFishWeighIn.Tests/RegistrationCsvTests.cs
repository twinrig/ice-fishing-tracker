using IceFishWeighIn.Core;

namespace IceFishWeighIn.Tests;

/// <summary>The registration-system export: "Ticket: First Name,Ticket: Last Name,Ticket: Age,Email,Order: Phone Number,,Item".
/// The fixture uses made-up names, emails and phones (example.com / 555 numbers).</summary>
public class RegistrationCsvTests
{
    static readonly Tournament T = new()
    {
        Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), Name = "Fest", Year = 2026, EventDate = "2026-02-07",
        AgeGroups = ["Teenage 13 to 17", "Kids 12 & Under"],
        AgeGroupRanges = new() { ["Teenage 13 to 17"] = new() { Min = 13, Max = 17 }, ["Kids 12 & Under"] = new() { Max = 12 } },
    };

    static string Fixture() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "registration-export.csv"));

    [Fact]
    public void RegistrationExportFixture()
    {
        var plan = ImportPlan.Build(Fixture(), T, [], out var err);
        Assert.Null(err);
        Assert.Equal(27, plan.Items.Count);
        var news = plan.NewRows.ToList();
        Assert.Equal(25, news.Count);
        var tests = plan.Items.Where(i => i.Test).ToList();
        Assert.Equal(2, tests.Count);
        Assert.All(tests, i => { Assert.Equal("skip", i.Status); Assert.Contains("looks like a test entry – skipped", i.Warnings); });
        Assert.Equal(["Test 1A Test 1A", "Test 1 Test 1"], tests.Select(i => i.Name));

        Assert.Equal("Ava Sorenson", news[0].Name);
        Assert.Equal(9, news[0].Age);
        Assert.Equal("Kids 12 & Under", news[0].Division);
        Assert.Equal(2, news[0].Holes);
        Assert.Equal("(605) 555-0101", news[0].Phone);
        Assert.Equal("fam.sorenson@example.com", news[0].Email);
        Assert.All(news, i => Assert.Empty(i.Warnings));
        Assert.Equal(1, news.Single(i => i.Name == "Nora Sorenson").Holes);
        Assert.Equal("6055550102", news.Single(i => i.Name == "Owen Brandt").Phone);
        Assert.Equal("605-555-0103", news.Single(i => i.Name == "Mason Delgado").Phone);
        // Families share email + phone but are different anglers: every id is distinct.
        Assert.Equal(25, news.Select(i => i.Id).Distinct().Count());
        Assert.False(plan.NoEmailCol); Assert.False(plan.NoPhoneCol);
        Assert.Null(plan.IdHeader);

        // Re-importing the same file adds nothing.
        var again = ImportPlan.Build(Fixture(), T, news.Select(n => n.Id), out _);
        Assert.Empty(again.NewRows);
    }

    [Fact]
    public void HolesTextFromRegistrationExport()
    {
        Assert.Equal(1, Divisions.ParseHoles("One Hole Ticket"));
        Assert.Equal(2, Divisions.ParseHoles("Two Hole Ticket"));
        Assert.Equal(2, Divisions.ParseHoles("two hole ticket"));
    }

    [Fact]
    public void OldFormatsStillWorkAndKeepTheirIds()
    {
        var csv = "Name,Age,Email,Phone,Holes\nJane Doe,9,j@x.com,5551234567,2\nBob Roe,40,b@x.com,5559876543,1";
        var plan = ImportPlan.Build(csv, T, [], out var err);
        Assert.Null(err);
        Assert.Equal(["Jane Doe", "Bob Roe"], plan.NewRows.Select(i => i.Name));
        Assert.Equal(Csv.HashUuid($"{T.Id}|jane doe|j@x.com|5551234567|"), plan.Items[0].Id);

        // A "Ticket" column was already a hole-ticket header; the prefix rule must not steal it.
        var t2 = ImportPlan.Build("Full Name,Age,Ticket\nAnn Lee,10,Two Hole Ticket", T, [], out err);
        Assert.Null(err);
        Assert.Equal("Ann Lee", t2.Items[0].Name);
        Assert.Equal(2, t2.Items[0].Holes);

        // Single name column plus separate first/last: the name column wins, as before.
        var t3 = ImportPlan.Build("Name,First Name,Last Name\nAnn Lee,Ann,Lee", T, [], out err);
        Assert.Null(err);
        Assert.Equal("Ann Lee", t3.Items[0].Name);
    }

    [Fact]
    public void SplitNamesWithoutPrefixAndMissingLastName()
    {
        var plan = ImportPlan.Build("First Name,Last Name,Age,Item\nAnn,Lee,10,One Hole Ticket\nCher,,8,Two Hole Ticket\n,Solo,7,", T, [], out var err);
        Assert.Null(err);
        Assert.Equal(["Ann Lee", "Cher", "Solo"], plan.Items.Select(i => i.Name));
        Assert.Equal(1, plan.Items[0].Holes);
        Assert.Equal(2, plan.Items[1].Holes);
    }

    [Fact]
    public void TestFlagLooksAtFirstOrLastName()
    {
        var plan = ImportPlan.Build("Ticket: First Name,Ticket: Last Name\nReal,Testerson\nAnn,Test\ntest,Person\nContest,Winner", T, [], out _);
        Assert.Equal([true, true, true, false], plan.Items.Select(i => i.Test)); // "Testerson" starts with "Test"
        var single = ImportPlan.Build("Name\nTest Person\nAnn Test\nContest Winner", T, [], out _);
        Assert.Equal([true, true, false], single.Items.Select(i => i.Test));
    }

    [Fact]
    public void EmptyHeaderColumnsAreIgnoredAndMissingNameStillErrors()
    {
        var plan = ImportPlan.Build(",,Name,Age\n,,Ann Lee,10", T, [], out var err);
        Assert.Null(err);
        Assert.Equal("Ann Lee", plan.Items[0].Name);
        ImportPlan.Build("Age,Email\n10,a@b.c", T, [], out err);
        Assert.StartsWith("CSV must have a \"name\" column", err);
    }
}
