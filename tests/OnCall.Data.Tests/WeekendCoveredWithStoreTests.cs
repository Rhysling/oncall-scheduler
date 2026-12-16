using OnCall.Domain;

namespace OnCall.Data.Tests;

/// <summary>Weekend-covered facilities: stored, checked, loaded, and followed by hand edits.</summary>
public class WeekendCoveredWithStoreTests
{
    private static readonly DateOnly Fri = new(2027, 2, 5), Mon = new(2027, 2, 8);

    private sealed record Setup(int F, int L, int W, int B);

    private static Setup Facilities(TestDb t)
    {
        var f = t.Reference.AddFacility("With", "WTH");
        var l = t.Reference.AddFacility("Linked", "LNK", coveredWithId: f);
        var b = t.Reference.AddFacility("Fallback", "FBK");
        var w = t.Reference.AddFacility("Weekend", "WKD", weekendWithId: f, weekendFallbackId: b);
        return new Setup(f, l, w, b);
    }

    [Fact]
    public void Weekend_links_are_stored_checked_and_loaded()
    {
        using var t = new TestDb();
        var (f, l, w, b) = Facilities(t);
        var row = t.Reference.Facilities().Single(x => x.Id == w);
        Assert.Equal((f, b), (row.WeekendWithId, row.WeekendFallbackId));

        // A second facility can't name F too, nor can a facility be covered with W, nor can W chain.
        Assert.Throws<ArgumentException>(() => t.Reference.AddFacility("Second", "SEC", weekendWithId: f));
        Assert.Throws<ArgumentException>(() => t.Reference.AddFacility("OnW", "ONW", coveredWithId: w));
        var fallbackRow = t.Reference.Facilities().Single(x => x.Id == b);
        Assert.Throws<ArgumentException>(() => t.Reference.UpdateFacility(fallbackRow with { CoveredWithId = f })); // F already has L
        Assert.Throws<ArgumentException>(() => t.Reference.UpdateFacility(row with { WeekendWithId = null })); // fallback without "with"

        var p = new ProblemLoader(t.Db).Load(2027, 2);
        Assert.Equal(f, p.WeekendWithOf(w));
        Assert.Equal(b, p.WeekendFallbackOf(w));
        Assert.Equal([f, b], p.PartnersOf(w, Fri));
        Assert.Empty(p.PartnersOf(w, Mon));
        Assert.Equal(l, p.LinkedOf(f));
    }

    [Fact]
    public void Loader_includes_weekend_partners_even_when_they_are_inactive()
    {
        using var t = new TestDb();
        var f = t.Reference.AddFacility("With", "WTH", activeTo: new DateOnly(2027, 1, 31));
        var w = t.Reference.AddFacility("Weekend", "WKD", weekendWithId: f);
        var p = new ProblemLoader(t.Db).Load(2027, 2);
        Assert.Contains(p.Facilities, x => x.Id == f);
        Assert.False(p.RequiresCoverage(f, Fri));
        Assert.Empty(p.Validate());
        Assert.Equal(f, p.WeekendWithOf(w));
    }

    [Fact]
    public void W_follows_its_partner_on_a_weekend_hand_edit()
    {
        using var t = new TestDb();
        var (f, l, w, b) = Facilities(t);
        var (alpha, bravo, charlie) = (t.Reference.AddProvider("Alpha", "ALP"), t.Reference.AddProvider("Bravo", "BRA"),
            t.Reference.AddProvider("Charlie", "CHA"));
        var nolan = t.Reference.AddProvider("Nolan", "NOL", noBalancing: true);
        var id = t.Schedules.CreateDraft(2027, 2,
        [
            new Assignment(f, Fri, alpha), new Assignment(l, Fri, nolan), new Assignment(w, Fri, alpha), new Assignment(b, Fri, charlie),
            new Assignment(f, Mon, alpha), new Assignment(l, Mon, nolan), new Assignment(w, Mon, alpha), new Assignment(b, Mon, charlie),
        ]);

        t.Schedules.SetProvider(id, f, Fri, bravo);
        t.Schedules.SetProvider(id, f, Mon, bravo);
        var slots = t.Schedules.Get(id)!.Slots.ToDictionary(s => (s.FacilityId, s.Date), s => s.ProviderId);
        Assert.Equal(bravo, slots[(w, Fri)]); // followed on the weekend
        Assert.Equal(alpha, slots[(w, Mon)]); // not on a weekday
    }

    [Fact]
    public void Giving_the_linked_facility_a_no_balancing_provider_moves_W_to_the_with_facility_provider()
    {
        using var t = new TestDb();
        var (f, l, w, b) = Facilities(t);
        var (alpha, bravo, charlie) = (t.Reference.AddProvider("Alpha", "ALP"), t.Reference.AddProvider("Bravo", "BRA"),
            t.Reference.AddProvider("Charlie", "CHA"));
        var nolan = t.Reference.AddProvider("Nolan", "NOL", noBalancing: true);
        var id = t.Schedules.CreateDraft(2027, 2,
            [new Assignment(f, Fri, alpha), new Assignment(l, Fri, alpha), new Assignment(w, Fri, bravo), new Assignment(b, Fri, charlie)]);

        t.Schedules.SetProvider(id, l, Fri, nolan);
        var slots = t.Schedules.Get(id)!.Slots.ToDictionary(s => (s.FacilityId, s.Date), s => s.ProviderId);
        Assert.Equal(nolan, slots[(l, Fri)]);
        Assert.Equal(alpha, slots[(w, Fri)]); // Bravo loses W

        // Back to Alpha: W is left with Alpha (three facilities, reported by the score) for the user to fix.
        t.Schedules.SetProvider(id, l, Fri, alpha);
        slots = t.Schedules.Get(id)!.Slots.ToDictionary(s => (s.FacilityId, s.Date), s => s.ProviderId);
        Assert.Equal(alpha, slots[(w, Fri)]);
    }
}
