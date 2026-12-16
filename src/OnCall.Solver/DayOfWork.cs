using Google.OrTools.Sat;
using OnCall.Domain;

namespace OnCall.Solver;

/// <summary>
/// The one-facility-a-day rule, the linked-facility rules (<see cref="Facility.CoveredWithId"/>) and the
/// weekend-covered-facility rules (<see cref="Facility.WeekendWithId"/>), shared by the solver and the infeasibility
/// explainer. See <see cref="ScheduleProblem.IsOneDayOfWork"/> and <see cref="ScheduleProblem.WeekendCoverOn"/> for
/// the rules themselves.
/// </summary>
internal static class DayOfWork
{
    /// <summary>
    /// Adds, for every provider and day, the one-day-of-work rule (one facility, or two that are partners that day:
    /// <see cref="ScheduleProblem.PartnersOf"/>), and for every linked facility L with host H:
    /// <list type="bullet">
    /// <item>a balanced provider covers L only together with H;</item>
    /// <item>on a day both need coverage, the provider at H also covers L, unless another no-balancing provider does.</item>
    /// </list>
    /// and for every weekend-covered facility W on each weekend day, the pairing <see cref="ScheduleProblem.WeekendCoverOn"/>
    /// describes (see <see cref="AddWeekendCover"/>).
    /// With <paramref name="linkGuard"/> and <paramref name="weekendGuard"/> (the explainer), the rules for L or W hold
    /// only while its guard is on; with it off, L or W is an ordinary facility. Returns each provider-day's day
    /// literals: at most one is true, and one is true exactly when the provider works that day, so a day covering two
    /// partner facilities counts once.
    /// </summary>
    public static ILookup<(int P, DateOnly D), BoolVar> Add(ScheduleProblem problem, CpModel model,
        IReadOnlyDictionary<(int P, int F, DateOnly D), BoolVar> x, Func<int, BoolVar>? linkGuard = null,
        Func<int, BoolVar>? weekendGuard = null)
    {
        var days = problem.Days.ToList();
        var dayLits = new List<((int P, DateOnly D) Key, BoolVar Lit)>();
        BoolVar? X(int p, int f, DateOnly d) => x.TryGetValue((p, f, d), out var v) ? v : null;
        BoolVar? GuardOf(int f) => problem.IsLinked(f) ? linkGuard?.Invoke(f) : weekendGuard?.Invoke(f);

        foreach (var p in problem.Providers)
        foreach (var d in days)
        {
            var mine = problem.Facilities.Where(f => x.ContainsKey((p.Id, f.Id, d))).Select(f => (f.Id, Var: x[(p.Id, f.Id, d)])).ToList();

            // At most one facility without partners that day...
            var single = mine.Where(m => problem.PartnersOf(m.Id, d).Count == 0).ToList();
            if (single.Count > 1) model.AddAtMostOne(single.Select(m => (ILiteral)m.Var));
            dayLits.AddRange(single.Select(m => ((p.Id, d), m.Var)));

            // ...and a facility with partners only alone or with one of them.
            foreach (var (s, xs) in mine.Where(m => problem.PartnersOf(m.Id, d).Count > 0))
            {
                var partnerIds = problem.PartnersOf(s, d);
                var partners = mine.Where(m => partnerIds.Contains(m.Id)).Select(m => m.Var).ToList();
                // Pairwise, not summed: two of the others may be partners of each other (W and its fallback, or W's
                // weekend-with facility and its host). Every pair that isn't partners either way is forbidden once,
                // so with the at-most-one above every provider-day is one facility or one pair.
                foreach (var m in mine.Where(m => m.Id != s && !partnerIds.Contains(m.Id)))
                {
                    var theirs = problem.PartnersOf(m.Id, d);
                    if (theirs.Contains(s)) continue;
                    if (m.Id > s || theirs.Count == 0) model.Add(xs + m.Var <= 1);
                }

                var guard = GuardOf(s);
                if (guard is not null)
                    foreach (var xp in partners) model.Add(xs + xp <= 1).OnlyEnforceIf(guard.Not()); // rule off: ordinary facility

                if (problem.HostOf(s) is { } h && !p.NoBalancing)
                {
                    // A linked facility: a balanced provider covers it only together with the host.
                    var xh = X(p.Id, h, d);
                    var rule = xh is null ? model.Add(xs == 0) : model.Add(xs <= xh);
                    if (guard is not null) rule.OnlyEnforceIf(guard);
                    else continue; // the host's literal already counts the day
                }

                // The day literal for s on its own: x[s] ∧ ¬x[partner] for each partner.
                if (partners.Count == 0) { dayLits.Add(((p.Id, d), xs)); continue; }
                var alone = model.NewBoolVar($"alone_p{p.Id}_f{s}_{d:yyyyMMdd}");
                model.AddImplication(alone, xs);
                foreach (var xp in partners) model.AddImplication(alone, xp.Not());
                model.AddBoolOr([alone, xs.Not(), .. partners]);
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

        foreach (var w in problem.Facilities.Where(f => problem.IsWeekendCovered(f.Id)))
        foreach (var d in days.Where(CalendarRules.IsWeekend))
            AddWeekendCover(problem, model, x, w.Id, d, weekendGuard?.Invoke(w.Id));

        return dayLits.ToLookup(t => t.Key, t => t.Lit);
    }

    /// <summary>
    /// The pairing of weekend-covered facility W with its weekend-with facility F (and fallback B) on weekend day d,
    /// exactly as <see cref="ScheduleProblem.WeekendCoverOn"/> decides it, in linear form. A provider "can cover W"
    /// when they have a variable there (balanced) or are allowed there (no-balancing). With nbW = 1 when a no-balancing
    /// provider covers W, L being F's everyday partner (the facility linked to it, or its host), and bAvail = 1 when B
    /// needs coverage and no no-balancing provider who can't cover W is at B:
    /// <list type="bullet">
    /// <item>"with": for each provider p at F who can cover W: x[p,F] ≤ x[p,W] + nbW + x[p,L] (if p covers L too,
    /// the fallback applies).</item>
    /// <item>a balanced provider at F who can't cover W passes W to B: x[p,F] ≤ nbW + bAvail + x[p,L], so they are
    /// kept off F (alone) only when B can't take W.</item>
    /// <item>"F unavailable" u = 1 when F needs no coverage, otherwise the sum of x[p,F] over the providers who can't
    /// cover W and of x[p,F] ∧ x[p,L] over the others (exactly one provider covers F).</item>
    /// <item>"fallback": for each provider p at B who can cover W: x[p,W] + nbW ≥ x[p,B] + u − 1; a balanced provider
    /// who can't is kept off B when u = 1 (unless nbW).</item>
    /// <item>a balanced provider covers B and W together only when u = 1.</item>
    /// </list>
    /// A balanced provider covering W alone needs no rule of its own: on a paired day one of the rules above already
    /// gives W the partner's provider.
    /// </summary>
    private static void AddWeekendCover(ScheduleProblem problem, CpModel model,
        IReadOnlyDictionary<(int P, int F, DateOnly D), BoolVar> x, int w, DateOnly d, BoolVar? guard)
    {
        // A provider who must work and can cover only W takes it alone: no pairing that day.
        if (!problem.RequiresCoverage(w, d) || problem.MustWorkOnlyAt(w, d)) return;
        BoolVar? X(int p, int f) => x.TryGetValue((p, f, d), out var v) ? v : null;
        void Enforce(Constraint c) { if (guard is not null) c.OnlyEnforceIf(guard); }
        bool CanCoverW(Provider p) => p.NoBalancing ? problem.IsEligible(p.Id, w, d) : X(p.Id, w) is not null;

        var nbAtW = problem.Providers.Where(q => q.NoBalancing).Select(q => X(q.Id, w)).OfType<BoolVar>().ToList();
        var nbW = LinearExpr.Sum(nbAtW);
        LinearExpr NbOrMe(Provider p)
        {
            // nbW + x[p,W], without counting a no-balancing p's own variable twice.
            var terms = nbAtW.ToList();
            if (!p.NoBalancing && X(p.Id, w) is { } xw) terms.Add(xw);
            return LinearExpr.Sum(terms);
        }

        var fallback = problem.WeekendFallbackOf(w) is { } fb && problem.RequiresCoverage(fb, d) ? fb : (int?)null;
        LinearExpr bAvail = fallback is { } bf
            ? 1 - LinearExpr.Sum(problem.Providers.Where(q => q.NoBalancing && !CanCoverW(q))
                .Select(q => X(q.Id, bf)).OfType<BoolVar>())
            : LinearExpr.Constant(0);

        var with = problem.WeekendWithOf(w)!.Value;
        var partner = problem.EverydayPartnerOf(with) is { } l && problem.RequiresCoverage(l, d) ? l : (int?)null;
        LinearExpr unavailable;
        if (problem.RequiresCoverage(with, d))
        {
            var unavailableTerms = new List<BoolVar>();
            foreach (var p in problem.Providers)
            {
                if (X(p.Id, with) is not { } xf) continue;
                var xl = partner is { } li ? X(p.Id, li) : null;
                if (!CanCoverW(p))
                {
                    unavailableTerms.Add(xf);
                    if (!p.NoBalancing)
                        Enforce(xl is null ? model.Add(xf <= nbW + bAvail) : model.Add(xf <= nbW + bAvail + xl));
                    continue;
                }
                Enforce(xl is null ? model.Add(xf <= NbOrMe(p)) : model.Add(xf <= NbOrMe(p) + xl));
                if (xl is null) continue;
                // p covers F and its partner: F is unavailable.
                var u = model.NewBoolVar($"wkboth_p{p.Id}_f{w}_{d:yyyyMMdd}");
                model.AddImplication(u, xf);
                model.AddImplication(u, xl);
                model.AddBoolOr([u, xf.Not(), xl.Not()]);
                unavailableTerms.Add(u);
            }
            unavailable = LinearExpr.Sum(unavailableTerms);
        }
        else unavailable = LinearExpr.Constant(1);

        if (fallback is not { } b) return;
        foreach (var p in problem.Providers)
        {
            if (X(p.Id, b) is not { } xb) continue;
            if (!CanCoverW(p))
            {
                // A no-balancing provider at B who can't cover W leaves W its own provider; a balanced one is kept off.
                if (!p.NoBalancing) Enforce(model.Add(nbW >= xb + unavailable - 1));
                continue;
            }
            Enforce(model.Add(NbOrMe(p) >= xb + unavailable - 1));
            if (!p.NoBalancing && X(p.Id, w) is { } xw)
                Enforce(model.Add(xb + xw <= 1 + unavailable));
        }
    }
}
