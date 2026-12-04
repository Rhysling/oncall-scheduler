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
    public void Codes_are_2_to_5_characters_after_trimming_and_normalized_to_upper_case(string? code, string? problem)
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

    [Fact]
    public void Validate_reports_bad_and_duplicate_codes_within_each_kind()
    {
        var p = new ScheduleProblem
        {
            Year = 2027, Month = 2,
            Providers = [new(1, "Alpha", "AL"), new(2, "Bravo", "al"), new(3, "Charlie", "C")],
            // A facility may share a code with a provider: codes are unique per kind.
            Facilities = [new(10, "North", "AL")],
        };
        var errors = p.Validate();
        Assert.Equal(2, errors.Count);
        Assert.Contains(errors, e => e.Contains("Provider code \"AL\" is used by Alpha, Bravo"));
        Assert.Contains(errors, e => e.Contains("Provider Charlie (3)") && e.Contains("2–5 characters"));
    }
}
