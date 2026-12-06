using System.Globalization;
using System.Text;
using OnCall.Domain;

namespace OnCall.Api;

public sealed record CsvError(int Line, string Message);

/// <summary>
/// Parses history CSV: a header row naming the columns date, facility and provider (any order, any case), then
/// one row per covered facility-day. Facilities are matched by code or name, providers by short name or name, ignoring
/// case. Dates are yyyy-MM-dd or M/d/yyyy. Quoted fields ("Smith, Jane") are supported. A provider covers one facility
/// a day, or a facility and the one covered with it (<paramref name="hostOf"/>: linked facility → host). History
/// records what happened, so nothing else about linked facilities is checked.
/// </summary>
public static class HistoryCsv
{
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "M/d/yyyy", "MM/dd/yyyy"];

    public static (List<Assignment> Rows, List<CsvError> Errors) Parse(
        string text, IReadOnlyList<(int Id, string Name, string ShortName)> providers,
        IReadOnlyList<(int Id, string Name, string Code)> facilities, IReadOnlyDictionary<int, int>? hostOf = null)
    {
        var providerIndex = Index(providers);
        var facilityIndex = Index(facilities);
        var providerName = providers.ToDictionary(p => p.Id, p => p.Name);
        var rows = new List<Assignment>();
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
            rows.Add(new Assignment(facilityId, date, providerId));
        }

        // A provider can't cover two facilities on the same day, unless one is covered with the other.
        bool Together(IReadOnlyList<Assignment> g) => g.Count == 2 && hostOf is not null
            && g.Any(a => hostOf.TryGetValue(a.FacilityId, out var h) && g.Any(b => b.FacilityId == h));
        foreach (var clash in rows.GroupBy(r => (r.ProviderId, r.Date)).Where(g => g.Count() > 1 && !Together(g.ToList())))
        {
            var name = providerName[clash.Key.ProviderId];
            errors.Add(new CsvError(seen[(clash.First().FacilityId, clash.Key.Date)].Line,
                $"{name} covers {clash.Count()} facilities on {clash.Key.Date:yyyy-MM-dd}."));
        }
        return (rows, errors.OrderBy(e => e.Line).ToList());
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
