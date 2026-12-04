// Solver spike: generate a fake month, solve it with CP-SAT, score the result with the Evaluator,
// and check that the two agree.
//
//   dotnet run --project tools/OnCall.SolverSpike -- [--seed 1] [--month 2027-01] [--providers 8] [--facilities 3] [--time 30] [--demo-conflict]
//
// --demo-conflict plants two impossible requests to show the infeasibility explanation:
//   more providers marked Must on the 12th than there are facilities, and the departing provider marked Must
//   after their last day.

using OnCall.Domain;
using OnCall.Domain.Samples;
using OnCall.Domain.Scoring;
using OnCall.Solver;

var seed = IntArg("--seed", 1);
var monthArg = Arg("--month") ?? "2027-01";
var providerCount = IntArg("--providers", 8);
var facilityCount = IntArg("--facilities", 3);
var timeLimit = IntArg("--time", 30);
var year = int.Parse(monthArg[..4]);
var month = int.Parse(monthArg[5..]);

var problem = SampleProblemFactory.Create(seed, year, month, providerCount, facilityCount);
if (args.Contains("--demo-conflict")) problem = PlantConflicts(problem);
Console.WriteLine($"Problem: {problem.FirstDay:MMMM yyyy}, {providerCount} providers, {facilityCount} facilities, seed {seed}");

var result = CpSatScheduler.Solve(problem, new SolverOptions(TimeLimitSeconds: timeLimit));
Console.WriteLine($"Solver:  {result.Status} in {result.WallTime.TotalMilliseconds:N0} ms, objective {result.ObjectiveValue}, bound {result.BestBound}");
foreach (var e in result.Errors) Console.WriteLine($"  error: {e}");
if (result.Conflicts.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine($"No schedule is possible. {result.Conflicts.Count} conflict(s) found:");
    for (var i = 0; i < result.Conflicts.Count; i++)
    {
        var c = result.Conflicts[i];
        Console.WriteLine($"  {i + 1}. {c.Summary}");
        if (c.Items.Count > 1)
            foreach (var item in c.Items) Console.WriteLine($"       - {item.Description}");
    }
    Console.WriteLine($"  Note: {InfeasibilityExplainer.StructuralNote}");
}
if (result.Status is not (SolveStatus.Optimal or SolveStatus.Feasible)) return 1;

var eval = Evaluator.Evaluate(problem, result.Assignments);
var parity = eval.TotalCost == result.ObjectiveValue;
Console.WriteLine($"Scoring: total cost {eval.TotalCost}, {eval.Violations.Count} hard violations, matches solver: {(parity ? "YES" : "NO")}");
Console.WriteLine();

// Grid: one row per day, one column per facility. Marks: ! avoided date, * preferred/must date.
var names = problem.Providers.ToDictionary(p => p.Id, p => p.Name.Replace("Provider ", ""));
var cell = result.Assignments.ToDictionary(a => (a.FacilityId, a.Date), a => a.ProviderId);
Console.WriteLine("Date             " + string.Join("", problem.Facilities.Select(f => f.Name.PadRight(10))));
foreach (var d in problem.Days)
{
    if (d.DayOfWeek == DayOfWeek.Friday) Console.WriteLine();
    Console.Write($"{d:ddd yyyy-MM-dd}   ");
    foreach (var f in problem.Facilities)
    {
        string text;
        if (!problem.RequiresCoverage(f.Id, d)) text = "·";
        else if (cell.TryGetValue((f.Id, d), out var p))
        {
            var pref = problem.DatePreferenceOf(p, d);
            text = names[p] + (pref < 0 ? "!" : pref > 0 ? "*" : "") + $"({problem.FacilityPreferenceOf(p, f.Id)})";
        }
        else text = "--";
        Console.Write(text.PadRight(10));
    }
    Console.WriteLine();
}
Console.WriteLine("  (n) = provider's preference for that facility, 1–5   ! = avoided date   * = preferred/must date   · = closed");
Console.WriteLine();

Console.WriteLine("Cost by rule:");
foreach (var (rule, cost) in eval.CostByRule.OrderByDescending(kv => kv.Value))
    Console.WriteLine($"  {rule,-22}{cost,6}");
Console.WriteLine();

Console.WriteLine("Largest individual costs:");
foreach (var c in eval.Costs.OrderByDescending(c => c.Cost).Take(8))
    Console.WriteLine($"  {c.Cost,4}  {c.Description}");
Console.WriteLine();

// Balancing: each provider's count vs FTE-scaled fair share, per rule (history + this month).
var rules = Balancing.ActiveRules(problem);
var measured = rules.ToDictionary(r => r.Name, r => Balancing.Measure(problem, r, result.Assignments).ToDictionary(x => x.ProviderId));
var counts = result.Assignments.GroupBy(a => a.ProviderId).ToDictionary(g => g.Key, g => g.Count());
Console.WriteLine("Balancing: count / fair share for each rule");
Console.WriteLine($"  {"Provider",-12}{"FTE now",-10}{"This month",-12}" + string.Join("", rules.Select(r => $"{r.What + " (" + r.WindowMonths + " mo)",-24}")));
foreach (var p in problem.Providers)
{
    var fteFirst = problem.FteOn(p.Id, problem.FirstDay);
    var fteLast = problem.FteOn(p.Id, problem.LastDay);
    var fteText = fteFirst == fteLast ? $"{fteFirst}%" : $"{fteFirst}→{fteLast}%";
    Console.Write($"  {p.Name,-12}{fteText,-10}{counts.GetValueOrDefault(p.Id),-12}");
    foreach (var r in rules)
        Console.Write(measured[r.Name].TryGetValue(p.Id, out var row)
            ? $"{row.Count + " / " + Balancing.Days(row.TargetTenths),-24}"
            : $"{"-",-24}");
    Console.WriteLine();
}

foreach (var v in eval.Violations) Console.WriteLine($"VIOLATION {v.Rule}: {v.Description}");
return parity && eval.IsFeasible ? 0 : 2;

static ScheduleProblem PlantConflicts(ScheduleProblem p)
{
    var prefs = p.DatePreferences.ToDictionary(kv => kv.Key, kv => kv.Value);
    // 1. One more Must on the 12th than there are facilities needing coverage that day.
    var twelfth = p.FirstDay.AddDays(11);
    var open = p.Facilities.Count(f => p.RequiresCoverage(f.Id, twelfth));
    foreach (var provider in p.Providers.Where(x => p.IsActive(x.Id, twelfth)).Take(open + 1))
        prefs[(provider.Id, twelfth)] = DatePreference.Must;
    // 2. The departing provider (inactive at month end) must work the last day.
    if (p.Providers.FirstOrDefault(x => !p.IsActive(x.Id, p.LastDay) && p.IsActive(x.Id, p.FirstDay)) is { } leaver)
        prefs[(leaver.Id, p.LastDay)] = DatePreference.Must;

    return new ScheduleProblem
    {
        Year = p.Year, Month = p.Month, Providers = p.Providers, Facilities = p.Facilities,
        DatePreferences = prefs, FacilityPreferences = p.FacilityPreferences, NoCoverageNeeded = p.NoCoverageNeeded,
        FtePeriods = p.FtePeriods, Holidays = p.Holidays, History = p.History, HistoryStartsOn = p.HistoryStartsOn,
        Weights = p.Weights,
    };
}

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

int IntArg(string name, int fallback) => Arg(name) is { } s ? int.Parse(s) : fallback;
