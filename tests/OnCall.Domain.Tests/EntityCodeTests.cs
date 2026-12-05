using OnCall.Domain;

namespace OnCall.Domain.Tests;

public class EntityCodeTests
{
    [Theory]
    [InlineData("AB", null)]
    [InlineData(" ABCDE ", null)]
    [InlineData("ab", null)]
    [InlineData(" Nw1 ", null)]
    [InlineData("", "required")]
    [InlineData("   ", "required")]
    [InlineData(null, "required")]
    [InlineData("A", "2–5 characters")]
    [InlineData("ABCDEF", "2–5 characters")]
    public void Facility_codes_are_2_to_5_characters_after_trimming_and_normalized_to_upper_case(string? code, string? problem)
    {
        if (problem is null)
        {
            Assert.Null(EntityCode.Problem(code));
            Assert.Equal(code!.Trim().ToUpperInvariant(), EntityCode.Normalize(code));
        }
        else
        {
            Assert.Contains(problem, EntityCode.Problem(code));
            Assert.Throws<ArgumentException>(() => EntityCode.Normalize(code));
        }
    }

    [Theory]
    [InlineData("Ab", null)]
    [InlineData(" JSmith ", null)]
    [InlineData("Dr Baker 123", null)]
    [InlineData("", "required")]
    [InlineData("   ", "required")]
    [InlineData(null, "required")]
    [InlineData("J", "2–12 characters")]
    [InlineData("Dr Baker 1234", "2–12 characters")]
    public void Provider_short_names_are_2_to_12_characters_after_trimming_and_keep_their_case(string? shortName, string? problem)
    {
        if (problem is null)
        {
            Assert.Null(ProviderShortName.Problem(shortName));
            Assert.Equal(shortName!.Trim(), ProviderShortName.Normalize(shortName));
        }
        else
        {
            Assert.Contains(problem, ProviderShortName.Problem(shortName));
            Assert.Throws<ArgumentException>(() => ProviderShortName.Normalize(shortName));
        }
    }

    [Fact]
    public void Validate_reports_bad_and_duplicate_short_names_and_codes_within_each_kind()
    {
        var p = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "Al"), new(2, "Bravo", "AL"), new(3, "Charlie", "C")],
            // A facility may share a code with a provider's short name: each is unique within its own kind.
            Facilities = [new(10, "North", "AL"), new(11, "South", "TOOLONG")],
        };
        var errors = p.Validate();
        Assert.Equal(3, errors.Count);
        Assert.Contains(errors, e => e.Contains("Provider short name \"Al\" is used by Alpha, Bravo"));
        Assert.Contains(errors, e => e.Contains("Provider Charlie (3)") && e.Contains("2–12 characters"));
        Assert.Contains(errors, e => e.Contains("Facility South (11)") && e.Contains("2–5 characters"));
    }
}
