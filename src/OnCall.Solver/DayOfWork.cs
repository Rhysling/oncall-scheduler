using Google.OrTools.Sat;
using OnCall.Domain;

namespace OnCall.Solver;

/// <summary>
/// The one-facility-a-day rule and the linked-facility rules (<see cref="Facility.CoveredWithId"/>), shared by the
/// solver and the infeasibility explainer. See <see cref="ScheduleProblem.IsOneDayOfWork"/> for the rule itself.
/// </summary>
internal static class DayOfWork
{
    /// <summary>
    /// Adds, for every provider and day, the one-day-of-work rule (one facility, or a host and its linked facility
    /// together), and for every linked facility L with host H:
    /// <list type="bullet">
    /// <item>a balanced provider covers L only together with H;</item>
    /// <item>on a day both need coverage, the provider at H also covers L, unless another no-balancing provider does.</item>
    /// </list>
    /// With <paramref name="linkGuard"/> (the explainer), the linked-facility rules for L hold only while its guard
    /// is on; with it off, L is an ordinary facility. Returns each provider-day's day literals: at most one is true,
    /// and one is true exactly when the provider works that day, so a day covering H and L counts once.
    /// </summary>
    public static ILookup<(int P, DateOnly D), BoolVar> Add(ScheduleProblem problem, CpModel model,
        IReadOnlyDictionary<(int P, int F, DateOnly D), BoolVar> x, Func<int, BoolVar>? linkGuard = null)
    {
        var days = problem.Days.ToList();
        var dayLits = new List<((int P, DateOnly D) Key, BoolVar Lit)>();
        BoolVar? X(int p, int f, DateOnly d) => x.TryGetValue((p, f, d), out var v) ? v : null;

        foreach (var p in problem.Providers)
        foreach (var d in days)
        {
            var mine = problem.Facilities.Where(f => x.ContainsKey((p.Id, f.Id, d))).Select(f => (f.Id, Var: x[(p.Id, f.Id, d)])).ToList();

            // At most one facility that is not linked...
            var unlinked = mine.Where(m => !problem.IsLinked(m.Id)).ToList();
            if (unlinked.Count > 1) model.AddAtMostOne(unlinked.Select(m => (ILiteral)m.Var));
            dayLits.AddRange(unlinked.Select(m => ((p.Id, d), m.Var)));

            // ...and a linked facility with nothing but its host.
            foreach (var (l, xl) in mine.Where(m => problem.IsLinked(m.Id)))
            {
                var h = problem.HostOf(l)!.Value;
                var others = mine.Where(m => m.Id != l && m.Id != h).Select(m => m.Var).ToList();
                if (others.Count > 0) model.Add(xl + LinearExpr.Sum(others) <= 1);

                var guard = linkGuard?.Invoke(l);
                var xh = X(p.Id, h, d);
                if (guard is not null && xh is not null) model.Add(xl + xh <= 1).OnlyEnforceIf(guard.Not()); // rule off: ordinary facility

                if (!p.NoBalancing)
                {
                    // Only together with the host.
                    var rule = xh is null ? model.Add(xl == 0) : model.Add(xl <= xh);
                    if (guard is not null) rule.OnlyEnforceIf(guard);
                    else continue; // the host's literal already counts the day
                }

                // The day literal for L on its own: x[L] ∧ ¬x[H].
                if (xh is null) { dayLits.Add(((p.Id, d), xl)); continue; }
                var alone = model.NewBoolVar($"alone_p{p.Id}_f{l}_{d:yyyyMMdd}");
                model.AddImplication(alone, xl);
                model.AddImplication(alone, xh.Not());
                model.AddBoolOr([alone, xl.Not(), xh]);
                dayLits.Add(((p.Id, d), alone));
            }
        }

        // The provider at the host also covers the linked facility, unless another no-balancing provider does.
        foreach (var lf in problem.Facilities.Where(f => problem.IsLinked(f.Id)))
        {
            var h = problem.HostOf(lf.Id)!.Value;
            var guard = linkGuard?.Invoke(lf.Id);
            foreach (var d in days)
            {
                if (!problem.RequiresCoverage(lf.Id, d) || !problem.RequiresCoverage(h, d)) continue;
                foreach (var p in problem.Providers)
                {
                    if (X(p.Id, h, d) is not { } xh) continue;
                    var coverL = problem.Providers
                        .Where(q => q.Id == p.Id || q.NoBalancing)
                        .Select(q => X(q.Id, lf.Id, d)).OfType<BoolVar>().ToList();
                    var rule = model.Add(xh <= LinearExpr.Sum(coverL));
                    if (guard is not null) rule.OnlyEnforceIf(guard);
                }
            }
        }

        return dayLits.ToLookup(t => t.Key, t => t.Lit);
    }
}
