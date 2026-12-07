using System.Security.Cryptography;
using System.Text;
using OnCall.Domain;

namespace OnCall.Data;

/// <summary>
/// A fingerprint of the history a month is solved against: the earlier months' assignments (each month's schedule of
/// record, or its latest draft) and the history start date, as <see cref="ProblemLoader"/> loads them. Equal
/// fingerprints mean the solver saw the same history. Statuses, ids and pins are not part of it, so publishing the
/// draft that was used, or moving a published month to history, changes nothing.
/// </summary>
public static class HistoryBasis
{
    public static string Of(ScheduleProblem problem)
    {
        var text = new StringBuilder();
        text.Append("start=").Append(problem.HistoryStartsOn?.ToString("yyyy-MM-dd") ?? "-").Append('\n');
        foreach (var a in problem.History.OrderBy(a => a.Date).ThenBy(a => a.FacilityId).ThenBy(a => a.ProviderId))
            text.Append(a.Date.ToString("yyyy-MM-dd")).Append(',').Append(a.FacilityId).Append(',').Append(a.ProviderId).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
