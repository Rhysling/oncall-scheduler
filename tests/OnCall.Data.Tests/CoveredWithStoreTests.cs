using OnCall.Domain;

namespace OnCall.Data.Tests;

/// <summary>Linked facilities ("covered with"): stored, checked, loaded, and followed by hand edits.</summary>
public class CoveredWithStoreTests
{
    private static readonly DateOnly Feb1 = new(2027, 2, 1);

    [Fact]
    public void Link_is_stored_checked_and_cleared_when_the_host_is_deleted()
    {
        using var t = new TestDb();
        var host = t.Reference.AddFacility("Host", "HST");
        var linked = t.Reference.AddFacility("Linked", "LNK", coveredWithId: host);
        Assert.Equal(host, t.Reference.Facilities().Single(f => f.Id == linked).CoveredWithId);

        Assert.Throws<ArgumentException>(() => t.Reference.AddFacility("Second", "SEC", coveredWithId: host)); // one per host
        Assert.Throws<ArgumentException>(() => t.Reference.AddFacility("Chain", "CHN", coveredWithId: linked)); // one level
        var row = t.Reference.Facilities().Single(f => f.Id == host);
        Assert.Throws<ArgumentException>(() => t.Reference.UpdateFacility(row with { CoveredWithId = host })); // itself

        t.Reference.DeleteFacility(host);
        Assert.Null(t.Reference.Facilities().Single(f => f.Id == linked).CoveredWithId);
    }

    [Fact]
    public void Loader_includes_the_host_of_a_linked_facility_even_when_the_host_is_inactive()
    {
        using var t = new TestDb();
        var host = t.Reference.AddFacility("Host", "HST", activeTo: Feb1.AddDays(-1));
        var linked = t.Reference.AddFacility("Linked", "LNK", coveredWithId: host);
        var p = new ProblemLoader(t.Db).Load(2027, 2);
        Assert.Equal(host, p.HostOf(linked));
        Assert.False(p.RequiresCoverage(host, Feb1));
    }

    [Fact]
    public void Linked_slot_follows_its_host_on_a_hand_edit_unless_someone_else_covers_it()
    {
        using var t = new TestDb();
        var host = t.Reference.AddFacility("Host", "HST");
        var linked = t.Reference.AddFacility("Linked", "LNK", coveredWithId: host);
        var (a, b, n) = (t.Reference.AddProvider("Alpha", "ALP"), t.Reference.AddProvider("Bravo", "BRA"),
            t.Reference.AddProvider("Nolan", "NOL", noBalancing: true));
        var feb2 = Feb1.AddDays(1);
        var id = t.Schedules.CreateDraft(2027, 2,
            [new Assignment(host, Feb1, a), new Assignment(linked, Feb1, a), new Assignment(host, feb2, a), new Assignment(linked, feb2, n)]);

        t.Schedules.SetProvider(id, host, Feb1, b);
        t.Schedules.SetProvider(id, host, feb2, b);
        var slots = t.Schedules.Get(id)!.Slots.ToDictionary(s => (s.FacilityId, s.Date), s => s.ProviderId);
        Assert.Equal(b, slots[(linked, Feb1)]); // followed
        Assert.Equal(n, slots[(linked, feb2)]); // the no-balancing provider stays

        t.Schedules.SetProvider(id, host, Feb1, null);
        Assert.DoesNotContain(t.Schedules.Get(id)!.Slots, s => s.Date == Feb1);
    }

    [Fact]
    public void A_linked_slot_does_not_follow_its_host_on_a_history_schedule()
    {
        // A history schedule (a Calendar) is a record of what happened, so each facility is edited independently.
        using var t = new TestDb();
        var host = t.Reference.AddFacility("Host", "HST");
        var linked = t.Reference.AddFacility("Linked", "LNK", coveredWithId: host);
        var (a, b) = (t.Reference.AddProvider("Alpha", "ALP"), t.Reference.AddProvider("Bravo", "BRA"));
        var jan10 = new DateOnly(2026, 1, 10);
        var id = t.Schedules.ImportHistory([new Assignment(host, jan10, a), new Assignment(linked, jan10, a)]).Single().ScheduleId;

        t.Schedules.SetProvider(id, host, jan10, b, "admin", "correction");

        var slots = t.Schedules.Get(id)!.Slots.ToDictionary(s => (s.FacilityId, s.Date), s => s.ProviderId);
        Assert.Equal(b, slots[(host, jan10)]);   // the host changed
        Assert.Equal(a, slots[(linked, jan10)]); // the linked facility did not follow
    }
}
