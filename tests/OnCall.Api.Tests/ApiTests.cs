using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using OnCall.Api.Auth;
using OnCall.Api.Endpoints;
using OnCall.Data;
using OnCall.Domain;
using OnCall.Solver;

namespace OnCall.Api.Tests;

public class AuthTests
{
    [Fact]
    public async Task Api_requires_login()
    {
        using var factory = new ApiFactory();
        var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/providers")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.Post("/api/auth/login", new LoginRequest("admin", "wrong"))).StatusCode);

        var client = await factory.LoggedInClient();
        Assert.Equal("admin", (await (await client.GetAsync("/api/auth/me")).Read<CurrentUser>()).Username);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/providers")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/providers")).StatusCode);
    }

    [Fact]
    public void Password_hashes_verify()
    {
        var hash = PasswordHash.Create("correct horse");
        Assert.True(PasswordHash.Verify("correct horse", hash));
        Assert.False(PasswordHash.Verify("wrong", hash));
        Assert.False(PasswordHash.Verify("x", "not-a-hash"));
    }

    [Fact]
    public async Task OpenApi_document_lists_the_operations()
    {
        using var factory = new ApiFactory();
        var doc = await factory.CreateClient().GetStringAsync("/openapi/v1.json");
        Assert.Contains("GenerateSchedule", doc);
        Assert.Contains("ImportHistory", doc);
    }

    [Fact]
    public async Task Unknown_api_route_is_404()
    {
        using var factory = new ApiFactory();
        var client = await factory.LoggedInClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/nope")).StatusCode);
    }
}

public class ReferenceApiTests
{
    [Fact]
    public async Task Providers_crud_with_errors_mapped_to_status_codes()
    {
        using var factory = new ApiFactory();
        var client = await factory.LoggedInClient();

        var created = await (await client.Post("/api/providers", new ProviderInput(" Alpha ", " Al ", null))).Read<ProviderRow>();
        Assert.Equal(("Alpha", "Al"), (created.Name, created.ShortName)); // trimmed, case kept
        Assert.Equal(HttpStatusCode.Conflict, (await client.Post("/api/providers", new ProviderInput("alpha", "AX", null))).StatusCode);
        var sameShortName = await client.Post("/api/providers", new ProviderInput("Bravo", "AL", null));
        Assert.Equal(HttpStatusCode.Conflict, sameShortName.StatusCode);
        Assert.Contains("already uses the short name", await sameShortName.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/providers", new ProviderInput(" ", "BR", null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/providers", new ProviderInput("Bravo", "B", null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/providers", new ProviderInput("Bravo", "Bravo-Charlie", null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.Put("/api/providers/999", new ProviderInput("X", "XX", null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.Put($"/api/providers/{created.Id}", new ProviderInput("Alpha", "AlphaDoc12", null))).StatusCode);
        Assert.Equal("AlphaDoc12", (await (await client.GetAsync("/api/providers")).Read<List<ProviderRow>>()).Single().ShortName); // edits too

        await client.Put($"/api/providers/{created.Id}/fte-periods", new[] { new FtePeriodDto(new(2026, 1, 1), null, 50) });
        var fte = await (await client.GetAsync($"/api/providers/{created.Id}/fte-periods")).Read<List<FtePeriodDto>>();
        Assert.Equal(50, Assert.Single(fte).FtePercent);
    }

    [Fact]
    public async Task Weekend_holiday_is_rejected_with_a_message()
    {
        using var factory = new ApiFactory();
        var client = await factory.LoggedInClient();
        var response = await client.Put("/api/holidays/2027-12-25", new HolidayInput("Christmas"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("observed weekday", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Rules_are_validated_and_round_trip()
    {
        using var factory = new ApiFactory();
        var client = await factory.LoggedInClient();
        var a = (await (await client.Post("/api/providers", new ProviderInput("Alpha", "ALP", null))).Read<ProviderRow>()).Id;
        var b = (await (await client.Post("/api/providers", new ProviderInput("Bravo", "BRA", null))).Read<ProviderRow>()).Id;

        var bad = new RuleDto(0, RuleType.KeepApart, a, 999, null, null, RuleStrength.Hard, null, null, null, null, true, null);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/rules", bad)).StatusCode);
        var missing = new RuleDto(0, RuleType.MonthlyLimit, a, null, null, null, null, null, 8, null, null, true, null);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/rules", missing)).StatusCode);

        var good = new RuleDto(0, RuleType.DayOfWeek, b, null, [DayOfWeek.Friday, DayOfWeek.Monday], DatePreference.Forbidden,
            null, null, null, new(2027, 1, 1), null, true, "clinic");
        var saved = await (await client.Post("/api/rules", good)).Read<RuleDto>();
        var listed = Assert.Single(await (await client.GetAsync("/api/rules")).Read<List<RuleDto>>());
        Assert.Equal(saved.Id, listed.Id);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Friday], listed.Days);
        Assert.Equal("clinic", listed.Note);
    }
}

public class HistoryImportTests
{
    private static async Task<HttpClient> Seeded(ApiFactory factory)
    {
        var client = await factory.LoggedInClient();
        await client.Post("/api/providers", new ProviderInput("Smith, Jane", "JS", null));
        await client.Post("/api/providers", new ProviderInput("Bravo", "BRA", null));
        await client.Post("/api/facilities", new FacilityInput("North", "NOR", null, null, null));
        return client;
    }

    private static Task<HttpResponseMessage> Import(HttpClient c, string csv, bool dryRun = false) =>
        c.PostAsync($"/api/coverage/import?dryRun={dryRun}", new StringContent(csv, Encoding.UTF8, "text/csv"));

    [Fact]
    public async Task Errors_import_nothing_and_are_reported_by_line()
    {
        using var factory = new ApiFactory();
        var client = await Seeded(factory);
        var csv = "Date,Facility,Provider\n2026-01-01,North,\"Smith, Jane\"\n2026-01-02,Nowhere,Bravo\n2026-01-03,North,Nobody\nnot-a-date,North,Bravo\n";
        var result = await (await Import(client, csv)).Read<ImportResult>();
        Assert.Equal(0, result.Imported);
        Assert.Equal([3, 4, 5], result.Errors.Select(e => e.Line).ToArray());
        Assert.Empty(await (await client.GetAsync("/api/coverage?from=2026-01-01&to=2026-12-31")).Read<List<Assignment>>());
    }

    [Fact]
    public async Task Dry_run_checks_without_importing_then_import_sets_history_start()
    {
        using var factory = new ApiFactory();
        var client = await Seeded(factory);
        var csv = "provider,date,facility\n\"Smith, Jane\",2026-01-15,North\nBravo,1/16/2026,North\n";

        var dry = await (await Import(client, csv, dryRun: true)).Read<ImportResult>();
        Assert.Equal((true, 2, 0), (dry.DryRun, dry.Rows, dry.Imported));
        Assert.Empty(await (await client.GetAsync("/api/coverage?from=2026-01-01&to=2026-12-31")).Read<List<Assignment>>());

        var real = await (await Import(client, csv)).Read<ImportResult>();
        Assert.Equal(2, real.Imported);
        Assert.Equal(new DateOnly(2026, 1, 1), real.HistoryStartSetTo);
        Assert.Equal(new DateOnly(2026, 1, 1), (await (await client.GetAsync("/api/settings/history-start")).Read<HistoryStartDto>()).Date);
        Assert.Equal(2, (await (await client.GetAsync("/api/coverage?from=2026-01-01&to=2026-12-31")).Read<List<Assignment>>()).Count);
    }

    [Fact]
    public async Task Rows_can_use_short_names_and_codes_and_a_value_that_is_one_short_name_and_another_name_is_refused()
    {
        using var factory = new ApiFactory();
        var client = await Seeded(factory);
        var codes = "date,facility,provider\n2026-01-01,nor,js\n2026-01-02,North,BRA\n";
        Assert.Equal(2, (await (await Import(client, codes, dryRun: true)).Read<ImportResult>()).Rows);

        // A provider named "Bra" makes "BRA" ambiguous: Bravo's short name, Bra's name.
        await client.Post("/api/providers", new ProviderInput("Bra", "BR", null));
        var result = await (await Import(client, codes, dryRun: true)).Read<ImportResult>();
        Assert.Contains("one provider's short name and another's name", Assert.Single(result.Errors).Message);
    }

    [Fact]
    public async Task Conflicting_rows_are_rejected_and_two_facilities_a_day_is_a_warning()
    {
        using var factory = new ApiFactory();
        var client = await Seeded(factory);
        await client.Post("/api/facilities", new FacilityInput("South", "SOU", null, null, null));
        var csv = "date,facility,provider\n2026-01-01,North,Bravo\n2026-01-01,North,\"Smith, Jane\"\n2026-01-02,North,Bravo\n2026-01-02,South,Bravo\n";
        var result = await (await Import(client, csv)).Read<ImportResult>();
        Assert.Equal(0, result.Imported);
        Assert.Contains("different provider", Assert.Single(result.Errors).Message);
        Assert.Contains("covers 2 facilities on 2026-01-02 (NOR, SOU)", Assert.Single(result.Warnings).Message);

        // Without the conflict, it imports, the warning with it.
        var ok = await (await Import(client, "date,facility,provider\n2026-01-02,North,Bravo\n2026-01-02,South,Bravo\n")).Read<ImportResult>();
        Assert.Equal((2, 0, 1), (ok.Imported, ok.Errors.Count, ok.Warnings.Count));
    }

    [Fact]
    public async Task A_provider_may_cover_a_facility_and_the_one_covered_with_it_on_one_day()
    {
        using var factory = new ApiFactory();
        var client = await Seeded(factory);
        var north = (await (await client.GetAsync("/api/facilities")).Read<List<FacilityRow>>()).Single().Id;
        await client.Post("/api/facilities", new FacilityInput("Linked", "LNK", null, null, null, CoveredWithId: north));
        await client.Post("/api/facilities", new FacilityInput("South", "SOU", null, null, null));
        var csv = "date,facility,provider\n2026-01-01,North,Bravo\n2026-01-01,LNK,Bravo\n2026-01-02,LNK,Bravo\n2026-01-02,South,Bravo\n";
        var result = await (await Import(client, csv, dryRun: true)).Read<ImportResult>();
        Assert.Empty(result.Errors);
        var warning = Assert.Single(result.Warnings); // only the unlinked pair on Jan 2
        Assert.Contains("2026-01-02", warning.Message);
    }

    [Fact]
    public async Task Rows_after_the_current_month_are_refused()
    {
        using var factory = new ApiFactory(); // today: 2027-02-15
        var client = await Seeded(factory);
        var result = await (await Import(client, "date,facility,provider\n2027-02-28,North,Bravo\n2027-03-01,North,Bravo\n", dryRun: true)).Read<ImportResult>();
        Assert.Contains("after the current month", Assert.Single(result.Errors).Message);
        Assert.Equal(3, result.Errors[0].Line);
    }

    [Fact]
    public async Task Import_makes_a_history_schedule_that_is_not_scored_and_lists_missing_days()
    {
        using var factory = new ApiFactory();
        var client = await Seeded(factory);
        var csv = "date,facility,provider\n2026-01-01,North,Bravo\n2026-01-02,North,JS\n";

        var dry = await (await Import(client, csv, dryRun: true)).Read<ImportResult>();
        var month = Assert.Single(dry.Months);
        Assert.Equal((2026, 1, (int?)null, 2, 29), (month.Year, month.Month, month.ScheduleId, month.Added, month.MissingDays.Count));

        var result = await (await Import(client, csv)).Read<ImportResult>();
        var id = Assert.Single(result.Months).ScheduleId!.Value;
        var detail = await (await client.GetAsync($"/api/schedules/{id}")).Read<ScheduleDetailDto>();
        Assert.Equal(ScheduleStatus.History, detail.Schedule.Status);
        Assert.Null(detail.Evaluation);
        Assert.Equal(29, detail.MissingDays.Count);
        Assert.Equal(new DateOnly(2026, 1, 3), detail.MissingDays[0].Date);
        Assert.Equal("import", Assert.Single(await (await client.GetAsync($"/api/schedules/{id}/audit")).Read<List<AssignmentChangeRow>>()).Field);

        // No drafts for a month in history.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/schedules/generate", new GenerateRequest(2026, 1, 5))).StatusCode);
    }

    [Fact]
    public async Task A_later_import_adds_to_history_and_fails_on_a_conflict_with_it()
    {
        using var factory = new ApiFactory();
        var client = await Seeded(factory);
        await client.Post("/api/facilities", new FacilityInput("South", "SOU", null, null, null));
        await Import(client, "date,facility,provider\n2026-01-01,North,Bravo\n");

        // The same row again is skipped; a new one is added.
        var more = await (await Import(client, "date,facility,provider\n2026-01-01,North,Bravo\n2026-01-02,North,Bravo\n")).Read<ImportResult>();
        Assert.Equal((2, 1), (more.Rows, more.Imported));

        var conflicts = await (await Import(client,
            "date,facility,provider\n2026-01-01,North,JS\n2026-01-02,South,Bravo\n2026-01-03,North,JS\n")).Read<ImportResult>();
        Assert.Equal(0, conflicts.Imported);
        Assert.Equal([2], conflicts.Errors.Select(e => e.Line).ToArray());
        Assert.Contains("already recorded in history with Bravo", conflicts.Errors[0].Message);
        Assert.Contains("covers 2 facilities on 2026-01-02 (NOR, SOU; 1 already in history)", Assert.Single(conflicts.Warnings).Message);
        Assert.Equal(3, conflicts.Warnings[0].Line);
        Assert.Equal(2, (await (await client.GetAsync("/api/coverage?from=2026-01-01&to=2026-01-31")).Read<List<Assignment>>()).Count);
    }

    [Fact]
    public async Task Import_into_a_month_with_a_published_schedule_fails()
    {
        using var factory = new ApiFactory();
        var client = await Seeded(factory);
        var draft = await (await client.Post("/api/schedules/generate", new GenerateRequest(2026, 1, 5))).Read<SolveOutcomeDto>();
        await (await client.PostAsync($"/api/schedules/{draft.ScheduleId}/publish", null)).Read<ScheduleDetailDto>();

        var result = await (await Import(client, "date,facility,provider\n2025-12-31,North,Bravo\n2026-01-31,North,Bravo\n")).Read<ImportResult>();
        Assert.Equal(0, result.Imported);
        Assert.Equal(3, Assert.Single(result.Errors).Line);
        Assert.Contains("2026-01 has a published schedule", result.Errors[0].Message);
    }
}

public class SettingsApiTests
{
    [Fact]
    public async Task Weights_are_saved_validated_and_can_go_back_to_the_defaults()
    {
        using var factory = new ApiFactory();
        var client = await factory.LoggedInClient();
        var defaults = await (await client.GetAsync("/api/settings/weights/defaults")).Read<ScoringWeights>();
        Assert.Equal(ScoringWeights.Default, defaults);
        Assert.Equal(defaults, await (await client.GetAsync("/api/settings/weights")).Read<ScoringWeights>());

        var changed = defaults with { BackToBackWeekends = 0, DatePreference = 15 };
        Assert.Equal(HttpStatusCode.NoContent, (await client.Put("/api/settings/weights", changed)).StatusCode);
        Assert.Equal(changed, await (await client.GetAsync("/api/settings/weights")).Read<ScoringWeights>());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Put("/api/settings/weights", defaults with { WeekendHandoff = -1 })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.Put("/api/settings/history-start", new HistoryStartDto(new(2026, 1, 1)))).StatusCode);
        Assert.Equal(new DateOnly(2026, 1, 1), (await (await client.GetAsync("/api/settings/history-start")).Read<HistoryStartDto>()).Date);
        await client.Put("/api/settings/history-start", new HistoryStartDto(null));
        Assert.Null((await (await client.GetAsync("/api/settings/history-start")).Read<HistoryStartDto>()).Date);
    }
}

public class ScheduleWorkflowTests
{
    /// <summary>6 providers, 2 facilities, February 2027.</summary>
    private static async Task<(HttpClient Client, int[] Providers, int[] Facilities)> Seeded(ApiFactory factory)
    {
        var client = await factory.LoggedInClient();
        var providers = new List<int>();
        foreach (var name in new[] { "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot" })
            providers.Add((await (await client.Post("/api/providers", new ProviderInput(name, name[..3].ToUpperInvariant(), null))).Read<ProviderRow>()).Id);
        var facilities = new List<int>();
        foreach (var name in new[] { "North", "South" })
            facilities.Add((await (await client.Post("/api/facilities", new FacilityInput(name, name[..3].ToUpperInvariant(), null, null, null))).Read<FacilityRow>()).Id);
        return (client, providers.ToArray(), facilities.ToArray());
    }

    [Fact]
    public async Task Generate_edit_pin_resolve_publish_and_audit()
    {
        using var factory = new ApiFactory();
        var (client, p, f) = await Seeded(factory);
        var feb1 = new DateOnly(2027, 2, 1);

        // Generate a draft.
        var outcome = await (await client.Post("/api/schedules/generate", new GenerateRequest(2027, 2, 5))).Read<SolveOutcomeDto>();
        // Identical providers with no preferences: the best schedule is found fast but often not proven best in time.
        Assert.Contains(outcome.Status, new[] { SolveStatus.Optimal, SolveStatus.Feasible });
        var id = outcome.ScheduleId!.Value;
        var draft = await (await client.GetAsync($"/api/schedules/{id}")).Read<ScheduleDetailDto>();
        Assert.True(draft.Evaluation!.IsFeasible);
        Assert.Equal(outcome.Objective, draft.Evaluation.TotalCost); // API score = solver objective
        Assert.Equal(56, draft.Slots.Count);

        // Hand edit: put a different provider on North, Feb 1 and pin it. The response is re-scored.
        var current = draft.Slots.Single(s => s.FacilityId == f[0] && s.Date == feb1).ProviderId;
        var southFeb1 = draft.Slots.Single(s => s.FacilityId == f[1] && s.Date == feb1).ProviderId;
        var other = p.First(x => x != current && x != southFeb1);
        var edited = await (await client.Put($"/api/schedules/{id}/slots/{f[0]}/{feb1:yyyy-MM-dd}", new SlotInput(other, null))).Read<ScheduleDetailDto>();
        Assert.True(edited.Evaluation!.TotalCost >= draft.Evaluation.TotalCost);
        await client.Put($"/api/schedules/{id}/slots/{f[0]}/{feb1:yyyy-MM-dd}/pinned", new PinInput(true));

        // Re-solve keeps the pin in a new draft.
        var resolved = await (await client.Post($"/api/schedules/{id}/resolve", new ResolveRequest(5))).Read<SolveOutcomeDto>();
        Assert.Contains(resolved.Status, new[] { SolveStatus.Optimal, SolveStatus.Feasible });
        var second = await (await client.GetAsync($"/api/schedules/{resolved.ScheduleId}")).Read<ScheduleDetailDto>();
        var pinnedSlot = second.Slots.Single(s => s.FacilityId == f[0] && s.Date == feb1);
        Assert.Equal((other, true), (pinnedSlot.ProviderId, pinnedSlot.Pinned));
        Assert.Equal(2, (await (await client.GetAsync("/api/schedules?year=2027&month=2")).Read<List<ScheduleRow>>()).Count);

        // Publish; a second publish for the month is refused; the published one can't be deleted.
        await (await client.PostAsync($"/api/schedules/{resolved.ScheduleId}/publish", null)).Read<ScheduleDetailDto>();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/schedules/{id}/publish", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/schedules/{resolved.ScheduleId}")).StatusCode);

        // The month now takes no new draft or re-solve; the older draft is frozen, but can be deleted.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/schedules/generate", new GenerateRequest(2027, 2, 5))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post($"/api/schedules/{id}/resolve", new ResolveRequest(5))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post($"/api/schedules/{id}/copy", new NameInput(null))).StatusCode);
        Assert.Equal(resolved.ScheduleId, (await (await client.GetAsync($"/api/schedules/{id}")).Read<ScheduleDetailDto>()).SupersededById);
        Assert.Null((await (await client.GetAsync($"/api/schedules/{resolved.ScheduleId}")).Read<ScheduleDetailDto>()).SupersededById);

        // A snapshot was saved before the publish; the refused one left none behind.
        var snapshots = await (await client.GetAsync("/api/db/snapshots")).Read<List<SnapshotRow>>();
        Assert.Equal(["Before publishing February 2027"], snapshots.Select(s => s.Note));

        // Editing the published schedule is audited.
        var feb2 = feb1.AddDays(1);
        var slot = second.Slots.First(s => s.Date == feb2);
        var busy = second.Slots.Where(s => s.Date == feb2).Select(s => s.ProviderId).ToHashSet();
        await (await client.Put($"/api/schedules/{resolved.ScheduleId}/slots/{slot.FacilityId}/{feb2:yyyy-MM-dd}/backup",
            new BackupInput(p.First(x => !busy.Contains(x)), "on standby"))).Read<ScheduleDetailDto>();
        var audit = await (await client.GetAsync($"/api/schedules/{resolved.ScheduleId}/audit")).Read<List<AssignmentChangeRow>>();
        Assert.Equal(("backup", "admin", "on standby"), (Assert.Single(audit).Field, audit[0].ChangedBy, audit[0].Reason));

        // Both runs were recorded.
        var runs = await (await client.GetAsync("/api/solver-runs?year=2027&month=2")).Read<List<SolverRunRow>>();
        Assert.Equal(2, runs.Count);

        // February is the current month, so it can be moved to history: no longer scored, still audited.
        var history = await (await client.Post($"/api/schedules/{resolved.ScheduleId}/history", new ReasonInput("month over"))).Read<ScheduleDetailDto>();
        Assert.Equal(ScheduleStatus.History, history.Schedule.Status);
        Assert.Null(history.Evaluation);
        Assert.All(history.Slots, s => Assert.False(s.Pinned));
        audit = await (await client.GetAsync($"/api/schedules/{resolved.ScheduleId}/audit")).Read<List<AssignmentChangeRow>>();
        Assert.Equal(["backup", "history"], audit.Select(a => a.Field).ToArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.Post("/api/schedules/generate", new GenerateRequest(2027, 2, 5))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"/api/schedules/{resolved.ScheduleId}")).StatusCode);
    }

    [Fact]
    public async Task A_later_month_is_solved_against_earlier_drafts_and_must_be_resolved_when_they_change()
    {
        using var factory = new ApiFactory();
        var (client, p, _) = await Seeded(factory);
        async Task<ScheduleDetailDto> Get(int id) => await (await client.GetAsync($"/api/schedules/{id}")).Read<ScheduleDetailDto>();
        async Task<ScheduleDetailDto> Generate(int month)
        {
            var outcome = await (await client.Post("/api/schedules/generate", new GenerateRequest(2027, month, 5))).Read<SolveOutcomeDto>();
            return await Get(outcome.ScheduleId!.Value);
        }

        var jan = await Generate(1);
        Assert.Empty(jan.EarlierDrafts);
        Assert.Null(jan.ResolveReason);

        // March can't be generated while February has no schedule at all.
        var refused = await client.Post("/api/schedules/generate", new GenerateRequest(2027, 3, 5));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("2027-02 has none", await refused.Content.ReadAsStringAsync());

        // February is solved against January's draft, and is up to date.
        var feb = await Generate(2);
        Assert.Equal([jan.Schedule.Id], feb.EarlierDrafts.Select(d => d.Id));
        Assert.Null(feb.ResolveReason);

        // Editing January's draft puts February out of date; it can't be published (nor can it while January isn't).
        var jan31 = new DateOnly(2027, 1, 31);
        var slot = jan.Slots.First(s => s.Date == jan31);
        await client.Put($"/api/schedules/{jan.Schedule.Id}/slots/{slot.FacilityId}/{jan31:yyyy-MM-dd}",
            new SlotInput(p.First(x => jan.Slots.Where(s => s.Date == jan31).All(s => s.ProviderId != x)), null));
        feb = await Get(feb.Schedule.Id);
        Assert.Contains("Re-solve", feb.ResolveReason);

        // Re-solved, it is up to date again; publishing the January draft it used changes nothing.
        var resolved = await (await client.Post($"/api/schedules/{feb.Schedule.Id}/resolve", new ResolveRequest(5))).Read<SolveOutcomeDto>();
        Assert.Null((await Get(resolved.ScheduleId!.Value)).ResolveReason);
        await (await client.PostAsync($"/api/schedules/{jan.Schedule.Id}/publish", null)).Read<ScheduleDetailDto>();
        Assert.Empty((await Get(resolved.ScheduleId!.Value)).EarlierDrafts);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync($"/api/schedules/{feb.Schedule.Id}/publish", null)).StatusCode);
        var published = await (await client.PostAsync($"/api/schedules/{resolved.ScheduleId}/publish", null)).Read<ScheduleDetailDto>();
        Assert.Equal(ScheduleStatus.Published, published.Schedule.Status);
    }

    [Fact]
    public async Task Impossible_month_returns_conflicts_and_no_draft()
    {
        using var factory = new ApiFactory();
        var (client, p, _) = await Seeded(factory);
        var feb3 = new DateOnly(2027, 2, 3);
        foreach (var provider in p.Take(3)) // three Musts, two facilities
            await client.Put($"/api/preferences/dates/{provider}/{feb3:yyyy-MM-dd}", new PreferenceInput(DatePreference.Must));

        var outcome = await (await client.Post("/api/schedules/generate", new GenerateRequest(2027, 2, 5))).Read<SolveOutcomeDto>();
        Assert.Equal(SolveStatus.Infeasible, outcome.Status);
        Assert.Null(outcome.ScheduleId);
        var conflict = Assert.Single(outcome.Conflicts);
        Assert.Equal(3, conflict.Items.Count);
        Assert.All(conflict.Items, i => Assert.Equal(ConflictKind.Must, i.Kind));
        Assert.Empty(await (await client.GetAsync("/api/schedules?year=2027&month=2")).Read<List<ScheduleRow>>());
    }
}

/// <summary>The UI's TypeScript client is generated from this document, so it must list every endpoint, typed strictly.</summary>
public class OpenApiTests
{
    [Fact]
    public async Task Document_lists_every_endpoint_with_plain_number_types()
    {
        using var factory = new ApiFactory();
        var client = await factory.LoggedInClient();
        var json = await (await client.GetAsync("/openapi/v1.json")).Content.ReadAsStringAsync();
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var paths = doc.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToHashSet();

        var endpoints = factory.Services.GetRequiredService<Microsoft.AspNetCore.Routing.EndpointDataSource>().Endpoints
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/'))
            .Where(p => p.StartsWith("/api/") && !p.Contains("{**"))
            .Select(p => System.Text.RegularExpressions.Regex.Replace(p, @"\{(\w+)(:\w+)?\}", "{$1}").TrimEnd('/'))
            .ToHashSet();
        Assert.Empty(endpoints.Except(paths));

        // Numbers sent as strings are refused, so the schema says "integer", not "integer | string".
        Assert.DoesNotContain("\"pattern\"", json);
    }
}
