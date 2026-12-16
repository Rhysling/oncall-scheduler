using OnCall.Domain;

namespace OnCall.Data.Tests;

/// <summary>
/// Weekend-covered facilities: stored, checked, loaded, and followed by hand edits. The setup is the real one:
/// W (SLH) covered on weekends with F (AH), which has L (SEO) covered with it every day, with fallback B (MBMC).
/// </summary>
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

        // A second facility can't name F too, nor can a facility be covered with W, nor can the fallback be linked.
        Assert.Throws<ArgumentException>(() => t.Reference.AddFacility("Second", "SEC", weekendWithId: f));
        Assert.Throws<ArgumentException>(() => t.Reference.AddFacility("OnW", "ONW", coveredWithId: w));
        var other = t.Reference.AddFacility("Other", "OTH");
        var fallbackRow = t.Reference.Facilities().Single(x => x.Id == b);
        Assert.Throws<ArgumentException>(() => t.Reference.UpdateFacility(fallbackRow with { CoveredWithId = other }));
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

    private sealed record People(int Alpha, int Bravo, int Charlie, int Nolan);

    private static People Providers(TestDb t) => new(t.Reference.AddProvider("Alpha", "ALP"),
        t.Reference.AddProvider("Bravo", "BRA"), t.Reference.AddProvider("Charlie", "CHA"),
        t.Reference.AddProvider("Nolan", "NOL", noBalancing: true));

    private static Dictionary<(int, DateOnly), int> Slots(TestDb t, int id) =>
        t.Schedules.Get(id)!.Slots.ToDictionary(s => (s.FacilityId, s.Date), s => s.ProviderId);

    [Fact]
    public void W_follows_the_fallback_on_a_weekend_hand_edit()
    {
        using var t = new TestDb();
        var (f, l, w, b) = Facilities(t);
        var (alpha, bravo, charlie, _) = Providers(t);
        var id = t.Schedules.CreateDraft(2027, 2,
        [
            new Assignment(f, Fri, alpha), new Assignment(l, Fri, alpha), new Assignment(w, Fri, charlie), new Assignment(b, Fri, charlie),
            new Assignment(f, Mon, alpha), new Assignment(l, Mon, alpha), new Assignment(w, Mon, charlie), new Assignment(b, Mon, charlie),
        ]);

        t.Schedules.SetProvider(id, b, Fri, bravo);
        t.Schedules.SetProvider(id, b, Mon, bravo);
        var slots = Slots(t, id);
        Assert.Equal(bravo, slots[(w, Fri)]); // followed on the weekend
        Assert.Equal(charlie, slots[(w, Mon)]); // not on a weekday

        // Changing F (and with it L) leaves W with the fallback's provider.
        t.Schedules.SetProvider(id, f, Fri, charlie);
        slots = Slots(t, id);
        Assert.Equal((charlie, charlie, bravo), (slots[(f, Fri)], slots[(l, Fri)], slots[(w, Fri)]));
    }

    [Fact]
    public void A_no_balancing_provider_at_the_linked_facility_moves_W_to_the_with_facility_provider_and_back()
    {
        using var t = new TestDb();
        var (f, l, w, b) = Facilities(t);
        var (alpha, _, charlie, nolan) = Providers(t);
        var id = t.Schedules.CreateDraft(2027, 2,
            [new Assignment(f, Fri, alpha), new Assignment(l, Fri, alpha), new Assignment(w, Fri, charlie), new Assignment(b, Fri, charlie)]);

        t.Schedules.SetProvider(id, l, Fri, nolan);
        var slots = Slots(t, id);
        Assert.Equal((alpha, nolan, alpha, charlie), (slots[(f, Fri)], slots[(l, Fri)], slots[(w, Fri)], slots[(b, Fri)]));

        // Back to F's provider: W goes back to the fallback's provider.
        t.Schedules.SetProvider(id, l, Fri, alpha);
        slots = Slots(t, id);
        Assert.Equal((alpha, alpha, charlie), (slots[(f, Fri)], slots[(l, Fri)], slots[(w, Fri)]));
    }

    [Fact]
    public void A_with_facility_provider_who_cannot_cover_W_leaves_it_with_the_fallback()
    {
        using var t = new TestDb();
        var (f, l, w, b) = Facilities(t);
        var (alpha, _, charlie, nolan) = Providers(t);
        t.Preferences.SetFacilityPreference(alpha, w, FacilityPreference.Cannot);
        var id = t.Schedules.CreateDraft(2027, 2,
            [new Assignment(f, Fri, alpha), new Assignment(l, Fri, alpha), new Assignment(w, Fri, charlie), new Assignment(b, Fri, charlie)]);

        t.Schedules.SetProvider(id, l, Fri, nolan);
        Assert.Equal(charlie, Slots(t, id)[(w, Fri)]);
    }
}
