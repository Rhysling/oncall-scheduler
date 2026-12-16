namespace OnCall.Domain.Scoring;

public static class Rules
{
    // Soft
    public const string FacilityPreference = "FacilityPreference";
    public const string AvoidedDate = "AvoidedDate";
    public const string MissedPreferredDate = "MissedPreferredDate";
    public const string BalanceTotalMonth = "BalanceTotalMonth";
    public const string BalanceTotalRolling = "BalanceTotalRolling";
    public const string BalanceWeekendRolling = "BalanceWeekendRolling";
    public const string BalanceHolidayRolling = "BalanceHolidayRolling";
    public const string WeekendHandoff = "WeekendHandoff";
    public const string BackToBackWeekends = "BackToBackWeekends";
    public const string SplitWeekend = "SplitWeekend";

    // Ad hoc (soft or hard, depending on the rule's strength)
    public const string KeepApart = "KeepApart";
    public const string Requires = "Requires";
    public const string ConsecutiveDays = "ConsecutiveDays";
    public const string MonthlyLimit = "MonthlyLimit";

    // Hard
    public const string Uncovered = "Uncovered";
    public const string DoubleCovered = "DoubleCovered";
    public const string ProviderDoubleBooked = "ProviderDoubleBooked";
    public const string ForbiddenDate = "ForbiddenDate";
    public const string MustDateMissed = "MustDateMissed";
    public const string CannotFacility = "CannotFacility";
    public const string ProviderInactive = "ProviderInactive";
    public const string CoverageNotNeeded = "CoverageNotNeeded";
    public const string InvalidAssignment = "InvalidAssignment";
    /// <summary>A no-balancing provider on a slot without an affirmative preference, or with a negative one.</summary>
    public const string NoBalancingSlot = "NoBalancingSlot";
    /// <summary>A balanced provider at a linked facility without also covering the facility it is covered with.</summary>
    public const string CoveredWith = "CoveredWith";
    /// <summary>
    /// A weekend-covered facility not covered as <see cref="ScheduleProblem.WeekendCoverOn"/> says: by its weekend
    /// partner's provider when it should be, or paired by a balanced provider when it should have its own.
    /// </summary>
    public const string WeekendCoveredWith = "WeekendCoveredWith";
}

/// <summary>One soft-rule cost, explained.</summary>
public sealed record CostItem(string Rule, int ProviderId, DateOnly? Date, int? FacilityId, int Cost, string Description);

/// <summary>One broken hard rule, explained.</summary>
public sealed record Violation(string Rule, string Description);

public sealed record EvaluationResult(int TotalCost, IReadOnlyList<CostItem> Costs, IReadOnlyList<Violation> Violations)
{
    public bool IsFeasible => Violations.Count == 0;

    public IReadOnlyDictionary<string, int> CostByRule =>
        Costs.GroupBy(c => c.Rule).ToDictionary(g => g.Key, g => g.Sum(c => c.Cost));
}

/// <summary>
/// Scores any schedule (generated, hand-edited or partial) against the rules. This is the single source of
/// truth for the fit score; the solver's objective must equal <see cref="EvaluationResult.TotalCost"/>.
/// </summary>
public static class Evaluator
{
    public static EvaluationResult Evaluate(ScheduleProblem problem, IReadOnlyCollection<Assignment> schedule)
    {
        var costs = new List<CostItem>();
        var violations = new List<Violation>();
        var providers = problem.Providers.ToDictionary(p => p.Id);
        var facilities = problem.Facilities.ToDictionary(f => f.Id);
        string P(int id) => providers.TryGetValue(id, out var p) ? p.Name : $"provider #{id}";
        string F(int id) => facilities.TryGetValue(id, out var f) ? f.Name : $"facility #{id}";
        // Names the day-of-week rule behind a date preference, if that is where it came from.
        string Why(int providerId, DateOnly d) => problem.WeeklyRuleFor(providerId, d) is { } r ? $" (weekly rule {r.Id})" : "";

        // Keep only assignments that refer to real things in this month; report the rest.
        var valid = new List<Assignment>();
        foreach (var a in schedule)
        {
            if (!providers.ContainsKey(a.ProviderId) || !facilities.ContainsKey(a.FacilityId) || !problem.IsInMonth(a.Date))
                violations.Add(new(Rules.InvalidAssignment, $"{P(a.ProviderId)} at {F(a.FacilityId)} on {a.Date:yyyy-MM-dd}: unknown provider/facility or date outside {problem.FirstDay:yyyy-MM}."));
            else
                valid.Add(a);
        }

        // Facility-day coverage.
        var byFacilityDay = valid.ToLookup(a => (a.FacilityId, a.Date));
        foreach (var f in problem.Facilities)
        foreach (var d in problem.Days)
        {
            var count = byFacilityDay[(f.Id, d)].Count();
            var required = problem.RequiresCoverage(f.Id, d);
            if (required && count == 0)
                violations.Add(new(Rules.Uncovered, $"{F(f.Id)} has no provider on {d:yyyy-MM-dd}."));
            if (count > 1)
                violations.Add(new(Rules.DoubleCovered, $"{F(f.Id)} has {count} providers on {d:yyyy-MM-dd}: {string.Join(", ", byFacilityDay[(f.Id, d)].Select(a => P(a.ProviderId)))}."));
            if (!required && count > 0)
                violations.Add(new(Rules.CoverageNotNeeded, $"{F(f.Id)} does not need coverage on {d:yyyy-MM-dd} but has an assignment."));
        }

        // Provider-level hard rules.
        var byProviderDay = valid.ToLookup(a => (a.ProviderId, a.Date));
        foreach (var p in problem.Providers)
        foreach (var d in problem.Days)
        {
            var assigned = byProviderDay[(p.Id, d)].ToList();
            var pref = problem.DatePreferenceOf(p.Id, d);
            if (!problem.IsOneDayOfWork(assigned.Select(a => a.FacilityId).ToList(), d))
                violations.Add(new(Rules.ProviderDoubleBooked, $"{P(p.Id)} is assigned to {assigned.Count} facilities on {d:yyyy-MM-dd}: {string.Join(", ", assigned.Select(a => F(a.FacilityId)))}."));
            if (assigned.Count > 0 && !problem.IsActive(p.Id, d))
                violations.Add(new(Rules.ProviderInactive, $"{P(p.Id)} is assigned on {d:yyyy-MM-dd} but is not active then (outside their FTE periods)."));
            if (assigned.Count > 0 && pref == DatePreference.Forbidden)
                violations.Add(new(Rules.ForbiddenDate, $"{P(p.Id)} is assigned on {d:yyyy-MM-dd}, which is Forbidden for them{Why(p.Id, d)}."));
            if (assigned.Count == 0 && pref == DatePreference.Must)
                violations.Add(new(Rules.MustDateMissed, $"{P(p.Id)} must work {d:yyyy-MM-dd}{Why(p.Id, d)} but is not assigned."));

            if (assigned.Count == 0)
            {
                var missed = CostModel.MissedPreferredDateCost(problem, p.Id, d);
                if (missed > 0)
                    costs.Add(new(Rules.MissedPreferredDate, p.Id, d, null, missed, $"{P(p.Id)} asked for {d:yyyy-MM-dd} (preference +{pref}{Why(p.Id, d)}) but is not assigned."));
            }
        }

        // Weekend-covered facilities: covered by the partner's provider on paired days, and by a provider of their own
        // (not a balanced provider paired with a partner) on the others.
        var cover = problem.WeekendCoverFor(valid);
        int? ProviderAt(int facilityId, DateOnly d) => byFacilityDay[(facilityId, d)].Select(a => (int?)a.ProviderId).FirstOrDefault();
        foreach (var w in problem.Facilities.Where(f => problem.IsWeekendCovered(f.Id)))
        foreach (var d in problem.Days.Where(CalendarRules.IsWeekend))
        {
            if (ProviderAt(w.Id, d) is not { } at) continue; // uncovered or not needed: reported above
            var mode = cover(w.Id, d);
            if (mode != WeekendCover.Own)
            {
                var partner = mode == WeekendCover.With ? problem.WeekendWithOf(w.Id)!.Value : problem.WeekendFallbackOf(w.Id)!.Value;
                var expected = ProviderAt(partner, d);
                if (expected is not null && expected != at)
                    violations.Add(new(Rules.WeekendCoveredWith,
                        $"{P(at)} covers {F(w.Id)} on {d:ddd yyyy-MM-dd}, but on weekends {F(w.Id)} is covered with {F(partner)} that day{(mode == WeekendCover.Fallback ? " (as its fallback)" : "")}, so {P(expected.Value)} should cover it."));
            }
            else if (!problem.IsNoBalancing(at)
                     && problem.PartnersOf(w.Id, d).FirstOrDefault(f => ProviderAt(f, d) == at) is var paired and > 0
                     && byProviderDay[(at, d)].Count() == 2)
            {
                violations.Add(new(Rules.WeekendCoveredWith,
                    $"{P(at)} covers {F(w.Id)} with {F(paired)} on {d:ddd yyyy-MM-dd}, but {F(w.Id)} needs a provider of its own that day."));
            }
        }

        // Per-assignment soft costs and the Cannot rule.
        foreach (var a in valid)
        {
            var facilitiesThatDay = byProviderDay[(a.ProviderId, a.Date)].Select(x => x.FacilityId).ToList();
            if (problem.HostOf(a.FacilityId) is { } host && !problem.IsNoBalancing(a.ProviderId) && !facilitiesThatDay.Contains(host))
                violations.Add(new(Rules.CoveredWith, $"{P(a.ProviderId)} covers {F(a.FacilityId)} on {a.Date:yyyy-MM-dd} without {F(host)}; {F(a.FacilityId)} is covered with {F(host)}, so only a no-balancing provider may cover it alone."));

            if (problem.FacilityPreferenceOf(a.ProviderId, a.FacilityId) == FacilityPreference.Cannot)
                violations.Add(new(Rules.CannotFacility, $"{P(a.ProviderId)} is assigned to {F(a.FacilityId)} on {a.Date:yyyy-MM-dd}, which they cannot cover."));
            else if (problem.IsNoBalancing(a.ProviderId) && problem.DatePreferenceOf(a.ProviderId, a.Date) != DatePreference.Forbidden
                     && !problem.IsNoBalancingAllowed(a.ProviderId, a.FacilityId, a.Date))
                violations.Add(new(Rules.NoBalancingSlot, problem.IsNegative(a.ProviderId, a.FacilityId, a.Date)
                    ? $"{P(a.ProviderId)} (no balancing) is assigned to {F(a.FacilityId)} on {a.Date:yyyy-MM-dd}, which they have a negative preference for (date {problem.DatePreferenceOf(a.ProviderId, a.Date)}{Why(a.ProviderId, a.Date)}, facility {problem.FacilityPreferenceOf(a.ProviderId, a.FacilityId)}){(problem.IsPinned(a.ProviderId, a.FacilityId, a.Date) ? "; a pin allows any date, but not a disliked facility" : "; pin the slot to allow it")}."
                    : $"{P(a.ProviderId)} (no balancing) is assigned to {F(a.FacilityId)} on {a.Date:yyyy-MM-dd}, which neither the date nor the facility is preferred for; pin the slot to allow it."));

            var facilityCost = CostModel.FacilityPreferenceCost(problem, a.ProviderId, a.FacilityId);
            if (facilityCost != 0)
                costs.Add(new(Rules.FacilityPreference, a.ProviderId, a.Date, a.FacilityId, facilityCost,
                    $"{P(a.ProviderId)} at {F(a.FacilityId)} on {a.Date:yyyy-MM-dd} (facility preference {problem.FacilityPreferenceOf(a.ProviderId, a.FacilityId)}; default {FacilityPreference.Default})."));

            // Once per day: a linked facility covered with its host doesn't count the day again.
            var avoidedCost = problem.CountsAsOwnDay(a.FacilityId, a.Date, facilitiesThatDay) ? CostModel.AvoidedDateCost(problem, a.ProviderId, a.Date) : 0;
            if (avoidedCost > 0)
                costs.Add(new(Rules.AvoidedDate, a.ProviderId, a.Date, a.FacilityId, avoidedCost,
                    $"{P(a.ProviderId)} is assigned on {a.Date:yyyy-MM-dd}, which they asked to avoid (preference {problem.DatePreferenceOf(a.ProviderId, a.Date)}{Why(a.ProviderId, a.Date)})."));
        }

        // Balancing: one item per provider off their fair share, plus one for the largest deviation among the
        // providers active this month (counted again).
        foreach (var rule in Balancing.ActiveRules(problem))
        {
            var rows = Balancing.Measure(problem, rule, valid);
            if (rows.Count == 0) continue;
            var window = rule.WindowLabel(problem);
            string Line(BalanceRow r) =>
                $"{P(r.ProviderId)}: {r.Count} {rule.What} in {window} vs fair share {Balancing.Days(r.TargetTenths)} " +
                $"({(r.Count * Balancing.Scale >= r.TargetTenths ? "+" : "−")}{Balancing.Days(r.DeviationTenths)})";

            foreach (var r in rows.Where(r => r.DeviationTenths > 0))
                costs.Add(new(rule.Name, r.ProviderId, null, null, rule.Weight * r.DeviationTenths, Line(r) + "."));

            var worst = rows.Where(r => Balancing.CountsForLargest(problem, r.ProviderId)).MaxBy(r => r.DeviationTenths);
            if (worst is { DeviationTenths: > 0 })
                costs.Add(new(rule.Name, worst.ProviderId, null, null, rule.Weight * worst.DeviationTenths,
                    $"Largest deviation, counted again: {Line(worst)}."));
        }

        // Weekends: who covered each known day, from this schedule or from history.
        int? CoveredBy(int facilityId, DateOnly d) => problem.IsInMonth(d)
            ? byFacilityDay[(facilityId, d)].Select(a => (int?)a.ProviderId).FirstOrDefault()
            : problem.HistoryProviderAt(facilityId, d);

        if (problem.Weights.WeekendHandoff > 0)
        {
            foreach (var pair in WeekendRules.HandoffPairs(problem))
            {
                var (from, to) = (CoveredBy(pair.FacilityId, pair.From), CoveredBy(pair.FacilityId, pair.To));
                if (from is null || to is null || from == to) continue; // an uncovered day is already a violation
                if (problem.IsNoBalancing(from.Value) || problem.IsNoBalancing(to.Value)) continue; // NBTPs are exempt
                costs.Add(new(Rules.WeekendHandoff, to.Value, pair.To, pair.FacilityId, problem.Weights.WeekendHandoff,
                    $"{F(pair.FacilityId)}, weekend of {pair.Weekend.Label}: handoff {pair.From:ddd} → {pair.To:ddd} ({P(from.Value)} → {P(to.Value)})."));
            }
        }

        if (problem.Weights.SplitWeekend > 0)
        {
            foreach (var t in WeekendRules.SplitTriples(problem))
            {
                var (fri, sat, sun) = (CoveredBy(t.FacilityId, t.Weekend.Friday),
                    CoveredBy(t.FacilityId, t.Weekend.Saturday), CoveredBy(t.FacilityId, t.Weekend.Sunday));
                if (fri is null || sat is null || sun is null || fri != sun || sat == fri) continue;
                if (problem.IsNoBalancing(fri.Value) || problem.IsNoBalancing(sat.Value)) continue; // NBTPs are exempt
                costs.Add(new(Rules.SplitWeekend, fri.Value, t.Weekend.Sunday, t.FacilityId, problem.Weights.SplitWeekend,
                    $"{F(t.FacilityId)}, weekend of {t.Weekend.Label}: split weekend ({P(fri.Value)} Fri and Sun, {P(sat.Value)} Sat)."));
            }
        }

        if (problem.Weights.BackToBackWeekends > 0)
        {
            bool Worked(int providerId, Weekend w) =>
                WeekendRules.WorkedInHistory(problem, providerId, w)
                || WeekendRules.CurrentDays(problem, w).Any(d => byProviderDay[(providerId, d)].Any());

            foreach (var pair in WeekendRules.BackToBackPairs(problem))
            foreach (var p in problem.BalancedProviders) // NBTPs are exempt
                if (Worked(p.Id, pair.First) && Worked(p.Id, pair.Second))
                    costs.Add(new(Rules.BackToBackWeekends, p.Id, pair.Second.Friday, null, problem.Weights.BackToBackWeekends,
                        $"{P(p.Id)} works back-to-back weekends {pair.First.Label} and {pair.Second.Label}."));
        }

        // Ad hoc rules: Hard strength → violation; otherwise unit cost × occurrences (or days outside a range).
        bool Works(int providerId, DateOnly d) => byProviderDay[(providerId, d)].Any();
        foreach (var check in AdHocChecks.For(problem))
        {
            var (units, providerId, date, text) = check switch
            {
                BothWorkCheck c when Works(c.Apart.ProviderA, c.Date) && Works(c.Apart.ProviderB, c.Date) =>
                    (1, c.Apart.ProviderB, (DateOnly?)c.Date,
                        $"{P(c.Apart.ProviderA)} and {P(c.Apart.ProviderB)} are both on call {c.Date:ddd yyyy-MM-dd}"),
                WorksWithoutCheck c when Works(c.Requires.ProviderId, c.Date) && !Works(c.Requires.RequiredProviderId, c.Date) =>
                    (1, c.Requires.ProviderId, c.Date,
                        $"{P(c.Requires.ProviderId)} is on call {c.Date:ddd yyyy-MM-dd} without {P(c.Requires.RequiredProviderId)}"),
                ConsecutiveCheck c when c.CurrentDays.All(d => Works(c.ProviderId, d)) =>
                    (1, c.ProviderId, c.End,
                        $"{P(c.ProviderId)} is on call {c.Consecutive.MaxDays + 1} days in a row ({c.Start:MMM d}–{c.End:MMM d}); limit {c.Consecutive.MaxDays}"),
                MonthlyCountCheck c => MonthlyUnits(c) is var (outside, count) && outside > 0
                    ? (outside, c.Limit.ProviderId, null,
                        $"{P(c.Limit.ProviderId)} has {count} days in {problem.FirstDay:MMM yyyy}; allowed {c.Limit.MinDays?.ToString() ?? "0"}–{c.Limit.MaxDays?.ToString() ?? "any"}")
                    : (0, 0, null, ""),
                _ => (0, 0, null, ""),
            };
            if (units == 0) continue;

            var rule = AdHocChecks.RuleName(check);
            var label = $"{text} (rule {check.Rule.Id}{(check.Rule.Note is { } n ? $": {n}" : "")}).";
            if (check.Strength == RuleStrength.Hard)
                violations.Add(new(rule, label));
            else
                costs.Add(new(rule, providerId, date, null, units * AdHocChecks.UnitCost(problem, check), label));
        }

        (int Outside, int Count) MonthlyUnits(MonthlyCountCheck c)
        {
            var count = problem.Days.Count(d => Works(c.Limit.ProviderId, d));
            var under = c.Limit.MinDays is { } min ? Math.Max(0, min - count) : 0;
            var over = c.Limit.MaxDays is { } max ? Math.Max(0, count - max) : 0;
            return (under + over, count);
        }

        return new EvaluationResult(costs.Sum(c => c.Cost), costs, violations);
    }
}
