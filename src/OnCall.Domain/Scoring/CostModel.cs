namespace OnCall.Domain.Scoring;

/// <summary>
/// The cost of each soft term, defined once. The Evaluator and the solver both use these functions, so
/// they cannot disagree about what a term costs. 0 means the preference was met (or there was none). Costs are
/// non-negative, except that a facility preference above the default earns a credit (see FacilityPreferenceCost).
/// </summary>
public static class CostModel
{
    /// <summary>
    /// Cost incurred when the provider IS assigned to this facility (any day), measured from the default: 0 at the
    /// default (3), positive below it, negative (a credit) above it. Every slot that needs coverage gets exactly one
    /// provider, so measuring from the default instead of from the top only shifts the total by a constant: the
    /// best schedule is the same, and a month with no facility preferences entered scores 0 here.
    /// </summary>
    public static int FacilityPreferenceCost(ScheduleProblem problem, int providerId, int facilityId)
    {
        var pref = problem.FacilityPreferenceOf(providerId, facilityId);
        return pref == FacilityPreference.Cannot
            ? 0 // a hard violation, reported separately
            : (FacilityPreference.Default - pref) * problem.Weights.FacilityPreference;
    }

    /// <summary>Cost incurred when the provider IS assigned on a date they asked to avoid.</summary>
    public static int AvoidedDateCost(ScheduleProblem problem, int providerId, DateOnly date)
    {
        var pref = problem.DatePreferenceOf(providerId, date);
        return pref is DatePreference.AvoidStrongly or DatePreference.Avoid
            ? -pref * problem.Weights.DatePreference
            : 0;
    }

    /// <summary>Cost incurred when the provider is NOT assigned on a date they asked for (soft preference only).</summary>
    public static int MissedPreferredDateCost(ScheduleProblem problem, int providerId, DateOnly date)
    {
        var pref = problem.DatePreferenceOf(providerId, date);
        return pref is DatePreference.Prefer or DatePreference.PreferStrongly
            ? pref * problem.Weights.DatePreference
            : 0;
    }
}
