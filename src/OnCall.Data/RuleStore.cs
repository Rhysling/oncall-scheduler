using OnCall.Domain;

namespace OnCall.Data;

/// <summary>Ad hoc rules, stored as a type name plus JSON parameters.</summary>
public sealed class RuleStore(Db db)
{
    /// <summary>Adds a rule and returns its new id (the rule's own Id is ignored).</summary>
    public int Add(AdHocRule rule)
    {
        var (type, json) = AdHocRuleJson.ToStored(rule);
        using var s = db.Open();
        return (int)s.Insert("""
            INSERT INTO adhoc_rule (rule_type, params, from_date, to_date, enabled, note)
            VALUES ($type, $params, $from, $to, $enabled, $note)
            """, ("$type", type), ("$params", json), ("$from", rule.From), ("$to", rule.To), ("$enabled", rule.Enabled), ("$note", rule.Note));
    }

    /// <summary>Replaces the rule with the same Id (its type may change).</summary>
    public void Update(AdHocRule rule)
    {
        var (type, json) = AdHocRuleJson.ToStored(rule);
        using var s = db.Open();
        ReferenceStore.RequireOne(s.Execute("""
            UPDATE adhoc_rule SET rule_type = $type, params = $params, from_date = $from, to_date = $to,
                enabled = $enabled, note = $note, updated_at = $at
            WHERE id = $id
            """, ("$id", rule.Id), ("$type", type), ("$params", json), ("$from", rule.From), ("$to", rule.To),
            ("$enabled", rule.Enabled), ("$note", rule.Note), ("$at", Dates.Now())), "rule", rule.Id);
    }

    public void Delete(int id)
    {
        using var s = db.Open();
        ReferenceStore.RequireOne(s.Execute("DELETE FROM adhoc_rule WHERE id = $id", ("$id", id)), "rule", id);
    }

    public List<AdHocRule> All()
    {
        using var s = db.Open();
        return s.Query("SELECT id, rule_type, params, from_date, to_date, enabled, note FROM adhoc_rule ORDER BY id",
            r => AdHocRuleJson.FromStored(r.Text("rule_type"), r.Text("params"), r.Int("id"),
                r.DateOrNull("from_date"), r.DateOrNull("to_date"), r.Bool("enabled"), r.TextOrNull("note")));
    }
}
