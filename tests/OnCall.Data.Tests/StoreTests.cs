using Microsoft.Data.Sqlite;
using OnCall.Domain;

namespace OnCall.Data.Tests;

public class MigratorTests
{
    [Fact]
    public void Migrations_apply_once_and_record_their_version()
    {
        using var t = new TestDb(); // already migrated
        Assert.Equal(Migrator.All().Max(m => m.Version), Migrator.CurrentVersion(t.Db));
        Assert.Empty(Migrator.Migrate(t.Db));
    }
}

public class ReferenceStoreTests
{
    [Fact]
    public void Providers_can_be_added_updated_and_deleted()
    {
        using var t = new TestDb();
        var id = t.Reference.AddProvider("Alpha", "ALP", "notes");
        t.Reference.UpdateProvider(new ProviderRow(id, "Alpha Smith", "ASM", null));
        Assert.Equal("Alpha Smith", Assert.Single(t.Reference.Providers()).Name);
        t.Reference.DeleteProvider(id);
        Assert.Empty(t.Reference.Providers());
        Assert.Throws<KeyNotFoundException>(() => t.Reference.DeleteProvider(id));
    }

    [Fact]
    public void No_balancing_flag_is_stored_and_reaches_the_problem()
    {
        using var t = new TestDb();
        var alpha = t.Reference.AddProvider("Alpha", "ALP");
        var nolan = t.Reference.AddProvider("Nolan", "NOL", noBalancing: true);
        Assert.False(t.Reference.Providers().Single(p => p.Id == alpha).NoBalancing);
        Assert.True(t.Reference.Providers().Single(p => p.Id == nolan).NoBalancing);

        t.Reference.UpdateProvider(new ProviderRow(alpha, "Alpha", "ALP", null, NoBalancing: true));
        t.Reference.UpdateProvider(new ProviderRow(nolan, "Nolan", "NOL", null));
        var problem = new ProblemLoader(t.Db).Load(2027, 2);
        Assert.True(problem.IsNoBalancing(alpha));
        Assert.False(problem.IsNoBalancing(nolan));
        Assert.True(ProblemSnapshot.FromJson(ProblemSnapshot.ToJson(problem)).IsNoBalancing(alpha));
    }

    [Fact]
    public void Placing_a_no_balancing_provider_by_hand_pins_the_slot()
    {
        using var t = new TestDb();
        var alpha = t.Reference.AddProvider("Alpha", "ALP");
        var nolan = t.Reference.AddProvider("Nolan", "NOL", noBalancing: true);
        var north = t.Reference.AddFacility("North", "NOR");
        var store = new ScheduleStore(t.Db);
        var (d1, d2) = (new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 2));
        var id = store.CreateDraft(2027, 2, [new Assignment(north, d1, alpha), new Assignment(north, d2, alpha)], "draft");

        store.SetProvider(id, north, d1, nolan);
        store.SetProvider(id, north, d2, alpha); // unchanged: a balanced provider is not pinned
        var slots = store.Get(id)!.Slots.ToDictionary(x => x.Date);
        Assert.True(slots[d1].Pinned);
        Assert.False(slots[d2].Pinned);
    }

    [Fact]
    public void Provider_names_and_short_names_are_unique_ignoring_case()
    {
        using var t = new TestDb();
        var alpha = t.Reference.AddProvider("Alpha", "Alp");
        var bravo = t.Reference.AddProvider("Bravo", "BRA");
        Assert.Contains("named", Assert.Throws<DuplicateValueException>(() => t.Reference.AddProvider("ALPHA", "AX")).Message);
        Assert.Contains("short name \"Alp\" (Alpha)",
            Assert.Throws<DuplicateValueException>(() => t.Reference.AddProvider("Charlie", "ALP")).Message);
        Assert.Throws<DuplicateValueException>(() => t.Reference.UpdateProvider(new ProviderRow(bravo, "Bravo", "alp", null)));
        t.Reference.UpdateProvider(new ProviderRow(alpha, "Alpha", " alp ", null)); // its own short name: fine; trimmed, case kept
        Assert.Equal("alp", t.Reference.Providers().Single(p => p.Id == alpha).ShortName);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("A")]
    [InlineData("Abcdefghijklm")]
    public void Provider_short_names_must_be_2_to_12_characters(string shortName)
    {
        using var t = new TestDb();
        Assert.Throws<ArgumentException>(() => t.Reference.AddProvider("Alpha", shortName));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("A")]
    [InlineData("ABCDEF")]
    public void Facility_codes_must_be_2_to_5_characters(string code)
    {
        using var t = new TestDb();
        Assert.Throws<ArgumentException>(() => t.Reference.AddFacility("North", code));
    }

    [Fact]
    public void Provider_short_names_keep_their_case_and_the_database_enforces_the_rules_too()
    {
        using var t = new TestDb();
        var id = t.Reference.AddProvider("Smith, Jane", "  JSmith  ");
        Assert.Equal("JSmith", t.Reference.Providers().Single(p => p.Id == id).ShortName);

        // Straight SQL, bypassing the store: the triggers and unique index still refuse bad short names.
        using var s = t.Db.Open();
        s.Execute("INSERT INTO provider (name, short_name) VALUES ('Baker', 'Dr Baker 123')"); // 12, mixed case: fine
        Assert.Throws<SqliteException>(() => s.Execute("INSERT INTO provider (name, short_name) VALUES ('Lopes', 'L')"));
        Assert.Throws<SqliteException>(() => s.Execute("INSERT INTO provider (name) VALUES ('Lopes')"));
        Assert.Throws<SqliteException>(() => s.Execute("INSERT INTO provider (name, short_name) VALUES ('Lopes', 'jsmith')")); // taken
        Assert.Throws<SqliteException>(() => s.Execute("INSERT INTO provider (name, short_name) VALUES ('Lopes', ' Lopes')"));
        Assert.Throws<SqliteException>(() => s.Execute("UPDATE provider SET short_name = 'Thirteen char' WHERE name = 'Baker'"));
    }

    [Fact]
    public void Codes_are_trimmed_and_upper_cased_and_the_database_enforces_the_rules_too()
    {
        using var t = new TestDb();
        var id = t.Reference.AddFacility("North", "  no  ");
        Assert.Equal("NO", t.Reference.Facilities().Single(f => f.Id == id).Code);

        // Straight SQL, bypassing the store: the triggers and unique index still refuse bad codes.
        using var s = t.Db.Open();
        Assert.Throws<SqliteException>(() => s.Execute("INSERT INTO facility (name, code) VALUES ('South', 'S')"));
        Assert.Throws<SqliteException>(() => s.Execute("INSERT INTO facility (name) VALUES ('South')"));
        Assert.Throws<SqliteException>(() => s.Execute("INSERT INTO facility (name, code) VALUES ('South', 'NO')"));
        Assert.Throws<SqliteException>(() => s.Execute("INSERT INTO facility (name, code) VALUES ('South', 'so')")); // lower case
        Assert.Throws<SqliteException>(() => s.Execute("UPDATE facility SET code = 'No'"));
        Assert.Throws<SqliteException>(() => s.Execute("UPDATE facility SET code = 'TOOLONG'"));
    }

    [Fact]
    public void Fte_periods_are_replaced_and_overlaps_rejected()
    {
        using var t = new TestDb();
        var id = t.Reference.AddProvider("Alpha", "ALP");
        t.Reference.SetFtePeriods(id, [new FtePeriod(id, new(2026, 1, 1), new(2026, 6, 30), 100), new FtePeriod(id, new(2026, 7, 1), null, 50)]);
        Assert.Equal(2, t.Reference.FtePeriods(id).Count);
        Assert.Throws<ArgumentException>(() =>
            t.Reference.SetFtePeriods(id, [new FtePeriod(id, new(2026, 1, 1), null, 100), new FtePeriod(id, new(2026, 7, 1), null, 50)]));
        Assert.Equal(2, t.Reference.FtePeriods(id).Count); // unchanged
    }

    [Fact]
    public void Database_rejects_weekend_holidays()
    {
        using var t = new TestDb();
        t.Reference.SetHoliday(new DateOnly(2027, 12, 24), "Christmas (observed)"); // Friday
        Assert.Throws<SqliteException>(() => t.Reference.SetHoliday(new DateOnly(2027, 12, 25), "Christmas")); // Saturday
        Assert.Single(t.Reference.Holidays(new(2027, 1, 1), new(2027, 12, 31)));
    }

    [Fact]
    public void Facility_active_range_and_closures_are_stored()
    {
        using var t = new TestDb();
        var f = t.Reference.AddFacility("North", "NOR", new(2027, 1, 1), null);
        t.Reference.SetClosure(f, new(2027, 2, 3), "renovation");
        var row = Assert.Single(t.Reference.Facilities());
        Assert.False(row.IsActiveOn(new(2026, 12, 31)));
        Assert.Equal("renovation", Assert.Single(t.Reference.Closures(new(2027, 2, 1), new(2027, 2, 28))).Reason);
    }
}

public class PreferenceStoreTests
{
    [Fact]
    public void Preferences_upsert_and_clear()
    {
        using var t = new TestDb();
        var p = t.Reference.AddProvider("Alpha", "ALP");
        var f = t.Reference.AddFacility("North", "NOR");
        var d = new DateOnly(2027, 2, 3);

        t.Preferences.SetDatePreference(p, d, DatePreference.Avoid);
        t.Preferences.SetDatePreference(p, d, DatePreference.Forbidden);
        Assert.Equal(DatePreference.Forbidden, Assert.Single(t.Preferences.DatePreferences(d, d)).Value);
        t.Preferences.ClearDatePreference(p, d);
        Assert.Empty(t.Preferences.DatePreferences(d, d));

        t.Preferences.SetFacilityPreference(p, f, FacilityPreference.Cannot);
        Assert.Equal(FacilityPreference.Cannot, Assert.Single(t.Preferences.FacilityPreferences()).Value);
        Assert.Throws<ArgumentOutOfRangeException>(() => t.Preferences.SetFacilityPreference(p, f, 9));
    }
}

public class RuleStoreTests
{
    [Fact]
    public void Every_rule_type_round_trips()
    {
        using var t = new TestDb();
        var a = t.Reference.AddProvider("Alpha", "ALP");
        var b = t.Reference.AddProvider("Bravo", "BRA");
        AdHocRule[] rules =
        [
            new DayOfWeekRule(a, new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Friday }, DatePreference.Forbidden)
                { Id = 0, From = new(2027, 1, 1), To = new(2027, 6, 30), Note = "clinic" },
            new KeepApartRule(a, b, RuleStrength.Hard, new HashSet<DayOfWeek> { DayOfWeek.Tuesday }) { Id = 0 },
            new RequiresRule(b, a, RuleStrength.Mild) { Id = 0, Enabled = false },
            new ConsecutiveDaysRule(null, 3, RuleStrength.Mild) { Id = 0 },
            new MonthlyLimitRule(a, null, 8, RuleStrength.Strong) { Id = 0 },
        ];
        var ids = rules.Select(t.Rules.Add).ToList();
        var loaded = t.Rules.All();

        Assert.Equal(rules.Length, loaded.Count);
        for (var i = 0; i < rules.Length; i++)
        {
            var expected = rules[i] with { Id = ids[i] };
            var actual = loaded[i];
            Assert.Equal(expected.GetType(), actual.GetType());
            Assert.Equal(AdHocRuleJson.ToStored(expected), AdHocRuleJson.ToStored(actual));
            Assert.Equal((expected.Id, expected.From, expected.To, expected.Enabled, expected.Note),
                (actual.Id, actual.From, actual.To, actual.Enabled, actual.Note));
        }
    }

    [Fact]
    public void Rules_can_be_updated_and_deleted()
    {
        using var t = new TestDb();
        var a = t.Reference.AddProvider("Alpha", "ALP");
        var id = t.Rules.Add(new ConsecutiveDaysRule(null, 3, RuleStrength.Mild) { Id = 0 });
        t.Rules.Update(new MonthlyLimitRule(a, 2, null, RuleStrength.Hard) { Id = id });
        Assert.IsType<MonthlyLimitRule>(Assert.Single(t.Rules.All()));
        t.Rules.Delete(id);
        Assert.Empty(t.Rules.All());
    }
}

public class SettingsStoreTests
{
    [Fact]
    public void Weights_default_until_set_and_missing_keys_keep_defaults()
    {
        using var t = new TestDb();
        Assert.Equal(ScoringWeights.Default, t.Settings.Weights());

        t.Settings.SetWeights(ScoringWeights.Default with { BalanceTotalMonth = 5 });
        Assert.Equal(5, t.Settings.Weights().BalanceTotalMonth);

        t.Settings.Set("scoring_weights", """{"DatePreference": 12}""");
        Assert.Equal(ScoringWeights.Default with { DatePreference = 12 }, t.Settings.Weights());
    }

    [Fact]
    public void History_start_can_be_set_and_cleared()
    {
        using var t = new TestDb();
        t.Settings.SetHistoryStartsOn(new DateOnly(2026, 1, 1));
        Assert.Equal(new DateOnly(2026, 1, 1), t.Settings.HistoryStartsOn());
        t.Settings.SetHistoryStartsOn(null);
        Assert.Null(t.Settings.HistoryStartsOn());
    }
}

public class ScheduleStoreTests
{
    private static readonly DateOnly Feb1 = new(2027, 2, 1);

    private static (TestDb T, int A, int B, int C, int F) Seed()
    {
        var t = new TestDb();
        return (t, t.Reference.AddProvider("Alpha", "ALP"), t.Reference.AddProvider("Bravo", "BRA"), t.Reference.AddProvider("Charlie", "CHA"), t.Reference.AddFacility("North", "NOR"));
    }

    [Fact]
    public void Draft_edits_are_not_audited()
    {
        var (t, a, b, _, f) = Seed();
        using var _t = t;
        var id = t.Schedules.CreateDraft(2027, 2, [new Assignment(f, Feb1, a)]);
        t.Schedules.SetProvider(id, f, Feb1, b);
        t.Schedules.SetProvider(id, f, Feb1.AddDays(1), a);
        Assert.Equal(2, t.Schedules.Get(id)!.Slots.Count);
        Assert.Empty(t.Schedules.AuditTrail(id));
    }

    [Fact]
    public void Published_edits_are_audited_and_the_audit_is_append_only()
    {
        var (t, a, b, c, f) = Seed();
        using var _t = t;
        var id = t.Schedules.CreateDraft(2027, 2, [new Assignment(f, Feb1, a)]);
        t.Schedules.Publish(id);

        t.Schedules.SetProvider(id, f, Feb1, b, "admin", "swap");
        t.Schedules.SetBackup(id, f, Feb1, c, "admin");
        t.Schedules.SetProvider(id, f, Feb1, null, "admin", "left uncovered");

        var audit = t.Schedules.AuditTrail(id);
        Assert.Equal(["provider", "backup", "provider"], audit.Select(x => x.Field).ToArray());
        Assert.Equal((a, b), (audit[0].OldProviderId!.Value, audit[0].NewProviderId!.Value));
        Assert.Null(audit[2].NewProviderId);

        using var s = t.Db.Open();
        Assert.Throws<SqliteException>(() => s.Execute("UPDATE assignment_change SET reason = 'x'"));
        Assert.Throws<SqliteException>(() => s.Execute("DELETE FROM assignment_change"));
    }

    [Fact]
    public void Only_one_published_schedule_per_month_and_it_cannot_be_deleted()
    {
        var (t, a, _, _, f) = Seed();
        using var _t = t;
        var first = t.Schedules.CreateDraft(2027, 2, [new Assignment(f, Feb1, a)]);
        var second = t.Schedules.CreateDraft(2027, 2, []);
        t.Schedules.Publish(first);

        Assert.Throws<InvalidOperationException>(() => t.Schedules.Publish(second));
        Assert.Throws<SqliteException>(() => t.Schedules.DeleteDraft(first));
        t.Schedules.DeleteDraft(second);
        Assert.Equal(first, t.Schedules.GetOfRecord(2027, 2)!.Schedule.Id);
    }

    [Fact]
    public void Assigning_the_backup_as_provider_clears_the_backup()
    {
        var (t, a, b, _, f) = Seed();
        using var _t = t;
        var id = t.Schedules.CreateDraft(2027, 2, [new Assignment(f, Feb1, a)]);
        t.Schedules.SetBackup(id, f, Feb1, b);
        t.Schedules.SetProvider(id, f, Feb1, b);
        var slot = Assert.Single(t.Schedules.Get(id)!.Slots);
        Assert.Equal((b, (int?)null), (slot.ProviderId, slot.BackupProviderId));
    }

    [Fact]
    public void Rejects_dates_outside_the_month_and_backups_without_a_provider()
    {
        var (t, a, b, _, f) = Seed();
        using var _t = t;
        var id = t.Schedules.CreateDraft(2027, 2, []);
        Assert.Throws<ArgumentException>(() => t.Schedules.SetProvider(id, f, new DateOnly(2027, 3, 1), a));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.SetBackup(id, f, Feb1, b));
    }

    [Fact]
    public void Copy_as_draft_keeps_backups_and_pins()
    {
        var (t, a, b, _, f) = Seed();
        using var _t = t;
        var id = t.Schedules.CreateDraft(2027, 2, [new Assignment(f, Feb1, a)]);
        t.Schedules.SetBackup(id, f, Feb1, b);
        t.Schedules.SetPinned(id, f, Feb1, true);
        var copy = t.Schedules.Get(t.Schedules.CopyAsDraft(id))!;
        Assert.Equal(ScheduleStatus.Draft, copy.Schedule.Status);
        Assert.Equal(new ScheduleSlot(f, Feb1, a, b, true), Assert.Single(copy.Slots));
    }
}

public class HistoryScheduleTests
{
    private static readonly DateOnly Jan10 = new(2026, 1, 10);
    private static readonly DateOnly Today = new(2026, 12, 6);

    private static (TestDb T, int A, int B, int F, int G) Seed()
    {
        var t = new TestDb();
        return (t, t.Reference.AddProvider("Alpha", "ALP"), t.Reference.AddProvider("Bravo", "BRA"),
            t.Reference.AddFacility("North", "NOR"), t.Reference.AddFacility("South", "SOU"));
    }

    [Fact]
    public void Import_creates_one_history_schedule_per_month_and_feeds_the_coverage_of_record()
    {
        var (t, a, _, f, _) = Seed();
        using var _t = t;
        var rows = Enumerable.Range(0, 365).Select(i => new Assignment(f, new DateOnly(2026, 1, 1).AddDays(i), a)).ToList();

        var months = t.Schedules.ImportHistory(rows);

        Assert.Equal(12, months.Count);
        Assert.All(months, m => Assert.True(m.Created));
        Assert.Equal(365, months.Sum(m => m.Added));
        Assert.All(t.Schedules.List(2026), s => Assert.Equal(ScheduleStatus.History, s.Status));
        Assert.Equal(365, t.Coverage.CoverageOfRecord(new(2026, 1, 1), new(2026, 12, 31)).Count);
        var audit = Assert.Single(t.Schedules.AuditTrail(months[0].ScheduleId));
        Assert.Equal(("import", "Imported 31 rows", (int?)null), (audit.Field, audit.Reason, audit.FacilityId));
    }

    [Fact]
    public void A_second_import_adds_to_the_month_skips_rows_already_there_and_fails_on_a_different_provider()
    {
        var (t, a, b, f, g) = Seed();
        using var _t = t;
        var id = t.Schedules.ImportHistory([new Assignment(f, Jan10, a)]).Single().ScheduleId;

        var second = t.Schedules.ImportHistory([new Assignment(f, Jan10, a), new Assignment(g, Jan10, b)]).Single();
        Assert.Equal((id, false, 1), (second.ScheduleId, second.Created, second.Added));
        Assert.Equal(2, t.Schedules.Get(id)!.Slots.Count);

        Assert.Throws<InvalidOperationException>(() => t.Schedules.ImportHistory([new Assignment(f, Jan10.AddDays(1), a), new Assignment(f, Jan10, b)]));
        Assert.Equal(2, t.Schedules.Get(id)!.Slots.Count); // nothing from the failed import
        Assert.Equal(2, t.Schedules.AuditTrail(id).Count);
    }

    [Fact]
    public void Import_into_a_month_with_a_published_schedule_fails()
    {
        var (t, a, _, f, _) = Seed();
        using var _t = t;
        t.Schedules.Publish(t.Schedules.CreateDraft(2026, 1, [new Assignment(f, Jan10, a)]));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.ImportHistory([new Assignment(f, Jan10.AddDays(1), a)]));
    }

    [Fact]
    public void A_month_in_history_gets_no_new_drafts_and_nothing_published()
    {
        var (t, a, _, f, _) = Seed();
        using var _t = t;
        var draft = t.Schedules.CreateDraft(2026, 1, []);
        var history = t.Schedules.ImportHistory([new Assignment(f, Jan10, a)]).Single().ScheduleId;

        Assert.Throws<InvalidOperationException>(() => t.Schedules.CreateDraft(2026, 1, []));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.CopyAsDraft(history));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.Publish(draft));
        t.Schedules.DeleteDraft(draft); // an older draft can still be deleted
        Assert.Throws<SqliteException>(() => t.Schedules.DeleteDraft(history));
    }

    [Fact]
    public void A_published_month_gets_no_new_drafts_and_its_older_drafts_are_frozen_but_deletable()
    {
        var (t, a, b, f, _) = Seed();
        using var _t = t;
        var older = t.Schedules.CreateDraft(2026, 1, [new Assignment(f, Jan10, a)]);
        var published = t.Schedules.CreateDraft(2026, 1, [new Assignment(f, Jan10, a)]);
        t.Schedules.Publish(published);

        Assert.Equal(published, t.Schedules.SupersededBy(older));
        Assert.Null(t.Schedules.SupersededBy(published));

        Assert.Throws<InvalidOperationException>(() => t.Schedules.CreateDraft(2026, 1, []));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.CopyAsDraft(published));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.CopyAsDraft(older));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.SetProvider(older, f, Jan10, b));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.SetBackup(older, f, Jan10, b));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.SetPinned(older, f, Jan10, true));
        Assert.Throws<InvalidOperationException>(() => t.Schedules.Rename(older, "x"));
        Assert.Equal(a, t.Schedules.Get(older)!.Slots.Single().ProviderId);

        t.Schedules.SetProvider(published, f, Jan10, b); // the published schedule is still edited in place
        t.Schedules.DeleteDraft(older);
        Assert.Null(t.Schedules.Get(older));
    }

    [Fact]
    public void Moving_to_history_needs_a_published_schedule_for_the_current_month_or_earlier()
    {
        var (t, a, _, f, _) = Seed();
        using var _t = t;
        var draft = t.Schedules.CreateDraft(2026, 12, [new Assignment(f, new(2026, 12, 1), a)]);
        Assert.Throws<InvalidOperationException>(() => t.Schedules.MoveToHistory(draft, Today));

        t.Schedules.Publish(draft);
        var future = t.Schedules.CreateDraft(2027, 1, []);
        t.Schedules.Publish(future);
        Assert.Throws<InvalidOperationException>(() => t.Schedules.MoveToHistory(future, Today));

        t.Schedules.MoveToHistory(draft, Today, "admin", "month over");
        Assert.Equal(ScheduleStatus.History, t.Schedules.Get(draft)!.Schedule.Status);
        Assert.Throws<InvalidOperationException>(() => t.Schedules.MoveToHistory(draft, Today));
    }

    [Fact]
    public void Publishing_needs_every_earlier_month_published_or_history()
    {
        var (t, a, _, f, _) = Seed();
        using var _t = t;
        t.Schedules.ImportHistory([new Assignment(f, Jan10, a)]);
        var feb = t.Schedules.CreateDraft(2026, 2, []);
        t.Schedules.CreateDraft(2026, 2, []); // a leftover draft beside the one published doesn't block
        var mar = t.Schedules.CreateDraft(2026, 3, []);

        var e = Assert.Throws<InvalidOperationException>(() => t.Schedules.Publish(mar));
        Assert.Contains("2026-02", e.Message);

        t.Schedules.Publish(feb);
        t.Schedules.Publish(mar);

        var may = t.Schedules.CreateDraft(2026, 5, []); // April has no schedule at all: a gap blocks too
        e = Assert.Throws<InvalidOperationException>(() => t.Schedules.Publish(may));
        Assert.Contains("2026-04", e.Message);
    }

    [Fact]
    public void Earlier_months_are_solved_from_the_schedule_of_record_or_else_the_latest_draft()
    {
        var (t, a, b, f, _) = Seed();
        using var _t = t;
        Assert.Empty(t.Schedules.EmptyMonthsBefore(2026, 3)); // no schedules at all
        t.Schedules.ImportHistory([new Assignment(f, Jan10, a)]);
        t.Schedules.CreateDraft(2026, 2, [new Assignment(f, new(2026, 2, 1), a)]);
        var latest = t.Schedules.CreateDraft(2026, 2, [new Assignment(f, new(2026, 2, 1), b)]);
        Assert.Equal(["2026-03"], t.Schedules.EmptyMonthsBefore(2026, 4)); // a draft is enough; March has nothing

        Assert.Equal([latest], t.Schedules.DraftsUsedBefore(2026, 3).Select(s => s.Id));
        Assert.Equal([a, b], t.Coverage.CoverageForSolving(new(2026, 1, 1), new(2026, 2, 28)).Select(x => x.ProviderId));

        // Once February has a schedule of record, its drafts are no longer used.
        var published = t.Schedules.CreateDraft(2026, 2, [new Assignment(f, new(2026, 2, 1), a)]);
        t.Schedules.Publish(published);
        Assert.Empty(t.Schedules.DraftsUsedBefore(2026, 3));
        Assert.Equal([a, a], t.Coverage.CoverageForSolving(new(2026, 1, 1), new(2026, 2, 28)).Select(x => x.ProviderId));
    }

    [Fact]
    public void Publishing_with_a_history_basis_needs_the_draft_solved_against_the_same_history()
    {
        var (t, _, _, _, _) = Seed();
        using var _t = t;
        var current = t.Schedules.CreateDraft(2026, 1, [], historyBasis: "B2");
        var stale = t.Schedules.CreateDraft(2026, 1, [], historyBasis: "B1");
        var unknown = t.Schedules.CreateDraft(2026, 1, []);

        Assert.Contains("changed since this draft was solved", Assert.Throws<InvalidOperationException>(() => t.Schedules.Publish(stale, "B2")).Message);
        Assert.Contains("doesn't record the history", Assert.Throws<InvalidOperationException>(() => t.Schedules.Publish(unknown, "B2")).Message);
        Assert.Equal("B1", t.Schedules.HistoryBasisOf(t.Schedules.CopyAsDraft(stale))); // a copy keeps the basis
        t.Schedules.Publish(current, "B2");
        Assert.Equal(ScheduleStatus.Published, t.Schedules.Get(current)!.Schedule.Status);
    }

    [Fact]
    public void Moving_to_history_needs_every_earlier_month_in_history()
    {
        var (t, _, _, _, _) = Seed();
        using var _t = t;
        var oct = t.Schedules.CreateDraft(2026, 10, []);
        t.Schedules.CreateDraft(2026, 11, []); // a leftover draft in the same month doesn't matter
        var nov = t.Schedules.CreateDraft(2026, 11, []);
        t.Schedules.Publish(oct);
        t.Schedules.Publish(nov);

        var e = Assert.Throws<InvalidOperationException>(() => t.Schedules.MoveToHistory(nov, Today));
        Assert.Contains("2026-10", e.Message);

        t.Schedules.MoveToHistory(oct, Today);
        t.Schedules.MoveToHistory(nov, Today);
    }

    [Fact]
    public void A_gap_month_blocks_moving_later_months_to_history()
    {
        var (t, a, _, f, _) = Seed();
        using var _t = t;
        t.Schedules.ImportHistory([new Assignment(f, new(2026, 9, 1), a)]);
        var nov = t.Schedules.CreateDraft(2026, 11, []);
        using (var s = t.Db.Open()) // published directly, skipping the publish check, to set up the gap
            s.Execute("UPDATE schedule SET status = 'Published', published_at = 'x' WHERE id = $id", ("$id", nov));

        var e = Assert.Throws<InvalidOperationException>(() => t.Schedules.MoveToHistory(nov, Today));
        Assert.Contains("2026-10", e.Message);
    }

    [Fact]
    public void History_keeps_the_published_audit_trail_audits_edits_and_has_no_pins()
    {
        var (t, a, b, f, _) = Seed();
        using var _t = t;
        var nb = t.Reference.AddProvider("Nobal", "NB");
        using (var s = t.Db.Open()) s.Execute("UPDATE provider SET no_balancing = 1 WHERE id = $id", ("$id", nb));
        var id = t.Schedules.CreateDraft(2026, 11, [new Assignment(f, new(2026, 11, 1), a)]);
        t.Schedules.SetPinned(id, f, new(2026, 11, 1), true);
        t.Schedules.Publish(id);
        t.Schedules.SetProvider(id, f, new(2026, 11, 1), b, "admin", "swap");

        t.Schedules.MoveToHistory(id, Today);
        Assert.False(Assert.Single(t.Schedules.Get(id)!.Slots).Pinned);
        t.Schedules.SetProvider(id, f, new(2026, 11, 2), nb, "admin", "what happened");
        Assert.False(t.Schedules.Get(id)!.Slots.Single(x => x.ProviderId == nb).Pinned); // no automatic pin
        Assert.Throws<InvalidOperationException>(() => t.Schedules.SetPinned(id, f, new(2026, 11, 1), true));

        Assert.Equal(["provider", "history", "provider"], t.Schedules.AuditTrail(id).Select(x => x.Field).ToArray());
    }

    [Fact]
    public void The_database_refuses_to_move_a_status_backwards()
    {
        var (t, a, _, f, _) = Seed();
        using var _t = t;
        var id = t.Schedules.ImportHistory([new Assignment(f, Jan10, a)]).Single().ScheduleId;
        using var s = t.Db.Open();
        Assert.Throws<SqliteException>(() => s.Execute("UPDATE schedule SET status = 'Published', published_at = 'x', history_at = NULL WHERE id = $id", ("$id", id)));
        Assert.Throws<SqliteException>(() => s.Execute("INSERT INTO schedule (year, month, status, history_at) VALUES (2026, 1, 'History', 'x')"));
    }
}
