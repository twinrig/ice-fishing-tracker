using IceFishWeighIn.Core;

namespace IceFishWeighIn.Tests;

/// <summary>Setup → event date must accept future dates (the old code reused the birth-date parser with
/// asOf 9999-12-31, so 2027-01-01 failed with "gives an age over 120").</summary>
public class EventDateTests
{
    [Theory]
    [InlineData("2027-01-01", "2027-01-01")]
    [InlineData("2027-1-1", "2027-01-01")]
    [InlineData("2027/01/01", "2027-01-01")]
    [InlineData("2027.01.01", "2027-01-01")]
    [InlineData("1/1/2027", "2027-01-01")]
    [InlineData("01/01/2027", "2027-01-01")]
    [InlineData("1/1/27", "2027-01-01")]
    [InlineData(" 2026-02-07 ", "2026-02-07")]
    [InlineData("2/29/2028", "2028-02-29")]
    [InlineData("1900-01-01", "1900-01-01")]
    public void AcceptsAndNormalizes(string raw, string expected)
    {
        var (d, e) = Divisions.ParseEventDate(raw);
        Assert.Null(e);
        Assert.Equal(expected, d);
    }

    [Theory]
    [InlineData("2027-02-30")]
    [InlineData("2/29/2027")]
    [InlineData("2027-13-01")]
    [InlineData("2027-00-10")]
    [InlineData("next friday")]
    [InlineData("01-2027")]
    public void RejectsInvalidDates(string raw)
    {
        var (d, e) = Divisions.ParseEventDate(raw);
        Assert.Null(d);
        Assert.NotNull(e);
    }

    [Fact]
    public void BlankIsNullAndBirthDateRulesAreUnchanged()
    {
        Assert.Equal((null, null), Divisions.ParseEventDate(""));
        Assert.Equal((null, null), Divisions.ParseEventDate(null));
        // Birth dates keep their age limit and "after the tournament" check.
        Assert.Contains("over 120", Divisions.ParseBirthDate("1800-01-01", "2026-02-07").error);
        Assert.Contains("after the tournament", Divisions.ParseBirthDate("2027-01-01", "2026-02-07").error);
    }
}
