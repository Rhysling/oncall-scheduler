using System.Globalization;
using System.Text;
using OnCall.Domain;

namespace OnCall.Api;

public sealed record CsvError(int Line, string Message);

/// <summary>A parsed row and the line of the file it came from.</summary>
public sealed record HistoryRow(int Line, Assignment Assignment);

/// <summary>
/// Parses history CSV: a header row naming the columns date, facility and provider (any order, any case), then
/// one row per covered facility-day. Facilities are matched by code or name, providers by short name or name, ignoring
/// case. Dates are yyyy-MM-dd or M/d/yyyy, in the current month or earlier. Quoted fields ("Smith, Jane") are
/// supported. Then <see cref="Check"/> compares the rows with the history already recorded. A provider at more than
/// one facility on a day (other than a facility and the one covered with it) is a warning, not an error: history
/// records what happened, so nothing else is checked: no rules, no preferences.
/// </summary>
public static class HistoryCsv
{
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy"];

    /// <param name="lastDay">The last day history can be for: the end of the current month.</param>
    public static (List<HistoryRow> Rows, List<CsvError> Errors) Parse(
        string text, IReadOnlyList<(int Id, string Name, string ShortName)> providers,
        IReadOnlyList<(int Id, string Name, string Code)> facilities, DateOnly lastDay)
    {
        var providerIndex = Index(providers);
        var facilityIndex = Index(facilities);
        var rows = new List<HistoryRow>();
        var errors = new List<CsvError>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        var headerIndex = Array.FindIndex(lines, l => !string.IsNullOrWhiteSpace(l));
        if (headerIndex < 0) return (rows, [new CsvError(1, "The file is empty.")]);
        var header = Fields(lines[headerIndex]).Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Column(string name) => header.IndexOf(name);
        var (dateCol, facilityCol, providerCol) = (Column("date"), Column("facility"), Column("provider"));
        if (dateCol < 0 || facilityCol < 0 || providerCol < 0)
            return (rows, [new CsvError(headerIndex + 1, "The first row must name the columns: date, facility, provider.")]);

        var seen = new Dictionary<(int FacilityId, DateOnly Date), (int ProviderId, int Line)>();
        for (var i = headerIndex + 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var lineNo = i + 1;
            var f = Fields(lines[i]);
            string Field(int col) => col < f.Count ? f[col].Trim() : "";

            var problems = new List<string>();
            if (!DateOnly.TryParseExact(Field(dateCol), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                problems.Add($"'{Field(dateCol)}' is not a date (use yyyy-MM-dd)");
            else if (date > lastDay)
                problems.Add($"{date:yyyy-MM-dd} is after the current month; history can only be imported for the current month or earlier");
            var facilityId = Find(facilityIndex, "facility", "code", Field(facilityCol), problems);
            var providerId = Find(providerIndex, "provider", "short name", Field(providerCol), problems);
            if (problems.Count > 0)
            {
                errors.Add(new CsvError(lineNo, string.Join("; ", problems) + "."));
                continue;
            }

            if (seen.TryGetValue((facilityId, date), out var earlier))
            {
                if (earlier.ProviderId != providerId)
                    errors.Add(new CsvError(lineNo, $"{Field(facilityCol)} on {date:yyyy-MM-dd} already has a different provider (line {earlier.Line})."));
                continue; // an exact duplicate is harmless
            }
            seen[(facilityId, date)] = (providerId, lineNo);
            rows.Add(new HistoryRow(lineNo, new Assignment(facilityId, date, providerId)));
        }
        return (rows, errors);
    }

    /// <summary>
    /// Checks parsed rows against the record: a month with a published schedule can't take history; a facility-day
    /// already in history must have the same provider (a matching row is skipped on import). Warnings: with history
    /// and the file together, a provider at more than one facility on a day, other than a facility and the one covered
    /// with it. That is unusual but can happen, so it is imported as it was.
    /// </summary>
    /// <param name="history">The history already recorded in the months the rows are for.</param>
    /// <param name="publishedMonths">Months whose schedule of record is published.</param>
    /// <param name="hostOf">Linked facility → the facility it is covered with.</param>
    public static (List<CsvError> Errors, List<CsvError> Warnings) Check(
        IReadOnlyList<HistoryRow> rows, IReadOnlyList<Assignment> history, IReadOnlySet<(int Year, int Month)> publishedMonths,
        IReadOnlyDictionary<int, int> hostOf, IReadOnlyDictionary<int, string> providerName, IReadOnlyDictionary<int, string> facilityCode)
    {
        var errors = new List<CsvError>();
        foreach (var month in rows.GroupBy(r => (r.Assignment.Date.Year, r.Assignment.Date.Month)).Where(g => publishedMonths.Contains(g.Key)))
            errors.Add(new CsvError(month.Min(r => r.Line),
                $"{month.Key.Year}-{month.Key.Month:00} has a published schedule ({month.Count()} row{(month.Count() == 1 ? "" : "s")}). " +
                "Move that schedule to history first, or leave the month out of the file."));

        var recorded = history.ToDictionary(a => (a.FacilityId, a.Date), a => a.ProviderId);
        var newRows = new List<HistoryRow>();
        foreach (var row in rows)
        {
            var a = row.Assignment;
            if (!recorded.TryGetValue((a.FacilityId, a.Date), out var existing)) newRows.Add(row);
            else if (existing != a.ProviderId)
                errors.Add(new CsvError(row.Line,
                    $"{facilityCode[a.FacilityId]} on {a.Date:yyyy-MM-dd} is already recorded in history with {providerName[existing]}."));
        }

        // A provider at two facilities on the same day, unless one is covered with the other: a warning.
        var warnings = new List<CsvError>();
        bool Together(IReadOnlyList<int> fs) => fs.Count == 2 && fs.Any(f => hostOf.TryGetValue(f, out var h) && fs.Contains(h));
        var lineOf = newRows.ToDictionary(r => (r.Assignment.FacilityId, r.Assignment.Date), r => r.Line);
        var all = history.Concat(newRows.Select(r => r.Assignment));
        foreach (var day in all.GroupBy(a => (a.ProviderId, a.Date)))
        {
            var facilities = day.Select(a => a.FacilityId).ToList();
            if (facilities.Count < 2 || Together(facilities)) continue;
            var lines = facilities.Where(f => lineOf.ContainsKey((f, day.Key.Date))).Select(f => lineOf[(f, day.Key.Date)]).ToList();
            if (lines.Count == 0) continue; // already so in history: not this file's doing
            var inHistory = facilities.Count - lines.Count;
            warnings.Add(new CsvError(lines.Min(),
                $"{providerName[day.Key.ProviderId]} covers {facilities.Count} facilities on {day.Key.Date:yyyy-MM-dd} " +
                $"({string.Join(", ", facilities.Select(f => facilityCode[f]))}" + (inHistory > 0 ? $"; {inHistory} already in history)." : ").")));
        }
        return (errors, warnings.OrderBy(w => w.Line).ToList());
    }

    /// <summary>
    /// Short identifier (provider short name, facility code) or name → id, ignoring case. Null marks a value that is
    /// one entity's short identifier and another's name.
    /// </summary>
    private static Dictionary<string, int?> Index(IEnumerable<(int Id, string Name, string Short)> entities)
    {
        var index = new Dictionary<string, int?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name, shortId) in entities)
        foreach (var key in new[] { shortId, name })
            index[key] = index.TryGetValue(key, out var existing) && existing != id ? null : id;
        return index;
    }

    /// <param name="what">What the short identifier is called: "code" or "short name".</param>
    private static int Find(Dictionary<string, int?> index, string kind, string what, string value, List<string> problems)
    {
        if (!index.TryGetValue(value, out var id)) problems.Add($"no {kind} with the {what} or name '{value}'");
        else if (id is null) problems.Add($"'{value}' is one {kind}'s {what} and another's name; use the other one");
        return id ?? 0;
    }

    /// <summary>Splits one CSV line, honoring double-quoted fields and "" escapes.</summary>
    private static List<string> Fields(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else current.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(current.ToString()); current.Clear(); }
            else current.Append(c);
        }
        fields.Add(current.ToString());
        return fields;
    }
}
