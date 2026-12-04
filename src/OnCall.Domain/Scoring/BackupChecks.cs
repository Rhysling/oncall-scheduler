namespace OnCall.Domain.Scoring;

/// <summary>A covered facility-day with an optional backup provider.</summary>
public sealed record BackupSlot(int FacilityId, DateOnly Date, int ProviderId, int? BackupProviderId);

/// <summary>
/// Warnings about backup providers. Backups are entered by hand and never scored or solved; these checks only
/// flag a backup who could not actually step in.
/// </summary>
public static class BackupChecks
{
    public static IReadOnlyList<string> Check(ScheduleProblem problem, IReadOnlyCollection<BackupSlot> slots)
    {
        var names = problem.Providers.ToDictionary(p => p.Id, p => p.Name);
        var facilities = problem.Facilities.ToDictionary(f => f.Id, f => f.Name);
        string P(int id) => names.TryGetValue(id, out var n) ? n : $"provider #{id}";
        string F(int id) => facilities.TryGetValue(id, out var n) ? n : $"facility #{id}";
        var primaryOn = slots.ToLookup(s => (s.ProviderId, s.Date), s => s.FacilityId);

        var warnings = new List<string>();
        foreach (var s in slots.Where(s => s.BackupProviderId is not null).OrderBy(s => s.Date).ThenBy(s => s.FacilityId))
        {
            var b = s.BackupProviderId!.Value;
            var where = $"{F(s.FacilityId)} on {s.Date:ddd yyyy-MM-dd}";
            foreach (var other in primaryOn[(b, s.Date)])
                warnings.Add($"Backup {P(b)} for {where} is also the primary at {F(other)} that day.");
            if (!problem.IsActive(b, s.Date))
                warnings.Add($"Backup {P(b)} for {where} is not active that day.");
            else if (problem.DatePreferenceOf(b, s.Date) == DatePreference.Forbidden)
                warnings.Add($"Backup {P(b)} for {where} is Forbidden that day.");
            if (problem.FacilityPreferenceOf(b, s.FacilityId) == FacilityPreference.Cannot)
                warnings.Add($"Backup {P(b)} for {where} cannot cover {F(s.FacilityId)}.");
        }
        return warnings;
    }
}
