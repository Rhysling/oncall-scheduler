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
            if (assigned.Count > 1)
                violations.Add(new(Rules.ProviderDoubleBooked, $"{P(p.Id)} is assigned to {assigned.Count} facilities on {d:yyyy-MM-dd}."));
            if (assigned.Count > 0 && !problem.IsActive(p.Id, d))
                violations.Add(new(Rules.ProviderInactive, $"{P(p.Id)} is assigned on {d:yyyy-MM-dd} but is not active then (outside their FTE periods)."));
            if (assigned.Count > 0 && pref == DatePreference.Forbidden)
                violations.Add(new(Rules.ForbiddenDate, $"{P(p.Id)} is assigned on {d:yyyy-MM-dd}, which is Forbidden for them."));
            if (assigned.Count == 0 && pref == DatePreference.Must)
                violations.Add(new(Rules.MustDateMissed, $"{P(p.Id)} must work {d:yyyy-MM-dd} but is not assigned."));

            if (assigned.Count == 0)
            {
                var missed = CostModel.MissedPreferredDateCost(problem, p.Id, d);
                if (missed > 0)
                    costs.Add(new(Rules.MissedPreferredDate, p.Id, d, null, missed, $"{P(p.Id)} asked for {d:yyyy-MM-dd} (preference +{pref}) but is not assigned."));
            }
        }

        // Per-assignment soft costs and the Cannot rule.
        foreach (var a in valid)
        {
            if (problem.FacilityPreferenceOf(a.ProviderId, a.FacilityId) == FacilityPreference.Cannot)
                violations.Add(new(Rules.CannotFacility, $"{P(a.ProviderId)} is assigned to {F(a.FacilityId)} on {a.Date:yyyy-MM-dd}, which they cannot cover."));

            var facilityCost = CostModel.FacilityPreferenceCost(problem, a.ProviderId, a.FacilityId);
            if (facilityCost > 0)
                costs.Add(new(Rules.FacilityPreference, a.ProviderId, a.Date, a.FacilityId, facilityCost,
                    $"{P(a.ProviderId)} at {F(a.FacilityId)} on {a.Date:yyyy-MM-dd} (facility preference {problem.FacilityPreferenceOf(a.ProviderId, a.FacilityId)} of {FacilityPreference.Highest})."));

            var avoidedCost = CostModel.AvoidedDateCost(problem, a.ProviderId, a.Date);
            if (avoidedCost > 0)
                costs.Add(new(Rules.AvoidedDate, a.ProviderId, a.Date, a.FacilityId, avoidedCost,
                    $"{P(a.ProviderId)} is assigned on {a.Date:yyyy-MM-dd}, which they asked to avoid (preference {problem.DatePreferenceOf(a.ProviderId, a.Date)})."));
        }

        // Balancing: one item per provider off their fair share, plus one for the largest deviation (counted again).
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

            var worst = rows.MaxBy(r => r.DeviationTenths)!;
            if (worst.DeviationTenths > 0)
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
                costs.Add(new(Rules.WeekendHandoff, to.Value, pair.To, pair.FacilityId, problem.Weights.WeekendHandoff,
                    $"{F(pair.FacilityId)}, weekend of {pair.Weekend.Label}: handoff {pair.From:ddd} → {pair.To:ddd} ({P(from.Value)} → {P(to.Value)})."));
            }
        }

        if (problem.Weights.BackToBackWeekends > 0)
        {
            bool Worked(int providerId, Weekend w) =>
                WeekendRules.WorkedInHistory(problem, providerId, w)
                || WeekendRules.CurrentDays(problem, w).Any(d => byProviderDay[(providerId, d)].Any());

            foreach (var pair in WeekendRules.BackToBackPairs(problem))
            foreach (var p in problem.Providers)
                if (Worked(p.Id, pair.First) && Worked(p.Id, pair.Second))
                    costs.Add(new(Rules.BackToBackWeekends, p.Id, pair.Second.Friday, null, problem.Weights.BackToBackWeekends,
                        $"{P(p.Id)} works back-to-back weekends {pair.First.Label} and {pair.Second.Label}."));
        }

        return new EvaluationResult(costs.Sum(c => c.Cost), costs, violations);
    }
}
