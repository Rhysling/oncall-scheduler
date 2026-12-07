using OnCall.Domain;

namespace OnCall.Data.Tests;

public class HistoryBasisTests
{
    [Fact]
    public void Changes_with_the_earlier_months_used_and_the_history_start_but_not_with_their_status()
    {
        using var t = new TestDb();
        var a = t.Reference.AddProvider("Alpha", "ALP");
        var b = t.Reference.AddProvider("Bravo", "BRA");
        var f = t.Reference.AddFacility("North", "NOR");
        var jan10 = new DateOnly(2026, 1, 10);
        string Basis() => HistoryBasis.Of(new ProblemLoader(t.Db).Load(2026, 2));
        var seen = new HashSet<string> { Basis() };
        void Changed() => Assert.True(seen.Add(Basis()), "the basis should have changed");
        void Unchanged() => Assert.Contains(Basis(), seen);

        t.Schedules.CreateDraft(2026, 1, [new Assignment(f, jan10, a)]);
        Changed(); // January's only draft is used
        var latest = t.Schedules.CreateDraft(2026, 1, [new Assignment(f, jan10, b)]);
        Changed(); // a newer draft replaces it
        t.Schedules.SetProvider(latest, f, jan10.AddDays(1), a);
        Changed(); // the draft used is edited

        t.Schedules.Publish(latest);
        Unchanged(); // the same draft, now published
        t.Schedules.CreateDraft(2026, 1, [new Assignment(f, jan10, a)]);
        Unchanged(); // a draft beside the schedule of record isn't used
        t.Schedules.MoveToHistory(latest, new DateOnly(2026, 2, 1));
        Unchanged(); // same coverage, another status

        t.Schedules.SetProvider(latest, f, jan10, a);
        Changed();
        t.Settings.SetHistoryStartsOn(new DateOnly(2026, 1, 1));
        Changed();
    }
}
