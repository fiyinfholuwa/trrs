using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trrs.Core;

/// <summary>One condition of a rule: fact OPERATOR value. All conditions of a rule are ANDed.
/// A value written as "$Name" is read from the engine settings when the engine is built,
/// so a threshold can be tuned without editing the rule.</summary>
public sealed class Condition
{
    [JsonPropertyName("fact")] public string Fact { get; set; } = "";
    [JsonPropertyName("op")] public string Op { get; set; } = "eq";
    [JsonPropertyName("value")] public JsonElement Value { get; set; }
}

/// <summary>A rule as stored in the `rules` table: code, priority, JSON conditions and an action.</summary>
public sealed class Rule
{
    [JsonPropertyName("code")] public string Code { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("priority")] public int Priority { get; set; }
    [JsonPropertyName("conditions")] public List<Condition> Conditions { get; set; } = new();
    [JsonPropertyName("action")] public string Action { get; set; } = "";
    [JsonPropertyName("isActive")] public bool IsActive { get; set; } = true;
}

/// <summary>Configurable thresholds an administrator may change without a release.</summary>
public sealed class EngineSettings
{
    public int MaxRequeries { get; set; } = 3;
    public int FirstRequeryAfterMinutes { get; set; } = 5;
    public int RequeryIntervalMinutes { get; set; } = 10;
    public double RequeryBackoff { get; set; } = 2.0;
    public int EscalateAfterMinutes { get; set; } = 1440;
    public int FailedConfirmations { get; set; } = 2;      // FAILED answers needed before reversal
    public int FailedConfirmWindowMinutes { get; set; } = 15;
    public bool NormaliseReferences { get; set; } = true;
    /// <summary>Compare the partner amount with the gross amount minus the gateway's agreed fee (for gateways that settle net).</summary>
    public bool FeeAwareMatching { get; set; } = true;
    /// <summary>Largest amount difference (kobo) still accepted as a match, e.g. for fee rounding.</summary>
    public int AmountToleranceKobo { get; set; } = 0;

    /// <summary>The window only applies when more than one FAILED answer is required.</summary>
    [JsonIgnore] public int EffectiveConfirmWindowMinutes => FailedConfirmations > 1 ? FailedConfirmWindowMinutes : 0;
}

public static class RuleCatalogue
{
    public static readonly string[] Facts =
    {
        "is_open", "status", "debited", "age_minutes", "requery_count", "requery_due", "partner_status",
        "consecutive_failed", "minutes_since_first_failed", "reversal_exists", "requery_exhausted_or_stale"
    };
    public static readonly string[] Actions = { "REQUERY", "MARK_SUCCESS", "REVERSE", "ESCALATE_UNKNOWN" };
    public static readonly string[] Operators = { "eq", "neq", "gt", "gte", "lt", "lte" };

    /// <summary>Default rule set R1-R4 (transaction level). R5-R8 are applied by the reconciliation service.</summary>
    public const string DefaultJson = """
    [
      { "code": "R2", "name": "Confirm success", "priority": 20, "action": "MARK_SUCCESS", "isActive": true,
        "conditions": [ { "fact": "is_open", "op": "eq", "value": true },
                        { "fact": "partner_status", "op": "eq", "value": "Success" } ] },
      { "code": "R3", "name": "Reverse confirmed failure", "priority": 30, "action": "REVERSE", "isActive": true,
        "conditions": [ { "fact": "is_open", "op": "eq", "value": true },
                        { "fact": "debited", "op": "eq", "value": true },
                        { "fact": "partner_status", "op": "eq", "value": "Failed" },
                        { "fact": "reversal_exists", "op": "eq", "value": false },
                        { "fact": "consecutive_failed", "op": "gte", "value": "$FailedConfirmations" },
                        { "fact": "minutes_since_first_failed", "op": "gte", "value": "$EffectiveConfirmWindowMinutes" } ] },
      { "code": "R4", "name": "Escalate unknown", "priority": 40, "action": "ESCALATE_UNKNOWN", "isActive": true,
        "conditions": [ { "fact": "is_open", "op": "eq", "value": true },
                        { "fact": "requery_exhausted_or_stale", "op": "eq", "value": true } ] },
      { "code": "R1", "name": "Re-query status", "priority": 50, "action": "REQUERY", "isActive": true,
        "conditions": [ { "fact": "is_open", "op": "eq", "value": true },
                        { "fact": "age_minutes", "op": "gte", "value": "$FirstRequeryAfterMinutes" },
                        { "fact": "requery_count", "op": "lt", "value": "$MaxRequeries" },
                        { "fact": "requery_due", "op": "eq", "value": true } ] }
    ]
    """;

    public static List<Rule> Parse(string json) => JsonSerializer.Deserialize<List<Rule>>(json) ?? new();
    public static List<Rule> Default() => Parse(DefaultJson);

    /// <summary>Returns a list of problems; an empty list means the rule can be saved.</summary>
    public static List<string> Validate(Rule r)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(r.Code)) errors.Add("code is required");
        if (!Actions.Contains(r.Action)) errors.Add($"action must be one of {string.Join(", ", Actions)}");
        if (r.Conditions.Count == 0) errors.Add("at least one condition is required");
        foreach (var c in r.Conditions)
        {
            if (!Facts.Contains(c.Fact)) errors.Add($"unknown fact '{c.Fact}'");
            if (!Operators.Contains(c.Op)) errors.Add($"unknown operator '{c.Op}'");
            if (c.Value.ValueKind == JsonValueKind.String && c.Value.GetString()!.StartsWith('$') &&
                typeof(EngineSettings).GetProperty(c.Value.GetString()![1..]) is null)
                errors.Add($"unknown setting '{c.Value.GetString()}'");
        }
        return errors;
    }
}

/// <summary>Forward-chaining, first-match rule engine. Facts are derived from the transaction.</summary>
public sealed class RuleEngine
{
    private sealed record Compiled(Rule Rule, (string Fact, string Op, object Value)[] Conditions);

    private readonly List<Compiled> _rules;
    private readonly EngineSettings _s;

    public RuleEngine(IEnumerable<Rule> rules, EngineSettings settings)
    {
        _s = settings;
        _rules = rules.Where(r => r.IsActive).OrderBy(r => r.Priority)
            .Select(r => new Compiled(r, r.Conditions.Select(c => (c.Fact, c.Op, Resolve(c.Value))).ToArray())).ToList();
    }

    public IReadOnlyList<Rule> Rules => _rules.Select(c => c.Rule).ToList();

    private object Resolve(JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Number: return v.GetDouble();
            case JsonValueKind.String:
                var s = v.GetString()!;
                if (!s.StartsWith('$')) return s;
                var prop = typeof(EngineSettings).GetProperty(s[1..]) ?? throw new ArgumentException($"Unknown setting {s}");
                var val = prop.GetValue(_s)!;
                return val is bool b ? b : Convert.ToDouble(val);
            default: return "";
        }
    }

    public Dictionary<string, object> Facts(Transaction t, DateTime now, bool reversalExists)
    {
        double age = (now - t.CreatedAt).TotalMinutes;
        double sinceLast = t.LastRequeryAt is null ? double.MaxValue : (now - t.LastRequeryAt.Value).TotalMinutes;
        double interval = _s.RequeryIntervalMinutes * Math.Pow(_s.RequeryBackoff, Math.Max(0, t.RequeryCount - 1));
        bool partnerFinal = t.LastPartnerStatus is PartnerStatus.Success or PartnerStatus.Failed;
        return new()
        {
            ["is_open"] = t.IsOpen,
            ["status"] = t.Status.ToString(),
            ["debited"] = t.Debited,
            ["age_minutes"] = age,
            ["requery_count"] = (double)t.RequeryCount,
            ["requery_due"] = t.RequeryCount == 0 || sinceLast >= interval,
            ["partner_status"] = t.LastPartnerStatus.ToString(),
            ["consecutive_failed"] = (double)t.ConsecutiveFailed,
            // span between the first and the latest FAILED answer (both are partner answers, not clock time)
            ["minutes_since_first_failed"] = t.FirstFailedAt is null || t.LastFailedAt is null ? 0d : (t.LastFailedAt.Value - t.FirstFailedAt.Value).TotalMinutes,
            ["reversal_exists"] = reversalExists,
            // exhausted = all re-queries used and the last one is at least one interval old, or open longer than the limit
            ["requery_exhausted_or_stale"] =
                (t.RequeryCount >= _s.MaxRequeries && sinceLast >= interval && !partnerFinal) ||
                (t.RequeryCount >= _s.MaxRequeries && t.LastPartnerStatus == PartnerStatus.Failed && sinceLast >= interval) ||
                (t.DetectedAt is not null && (now - t.DetectedAt.Value).TotalMinutes >= _s.EscalateAfterMinutes),
        };
    }

    public Rule? FirstMatch(Dictionary<string, object> facts)
    {
        foreach (var r in _rules)
        {
            bool all = true;
            foreach (var c in r.Conditions) if (!Test(c.Fact, c.Op, c.Value, facts)) { all = false; break; }
            if (all) return r.Rule;
        }
        return null;
    }

    private static bool Test(string fact, string op, object want, Dictionary<string, object> facts)
    {
        if (!facts.TryGetValue(fact, out var v)) return false;
        switch (v)
        {
            case bool b:
                bool w = want is bool wb ? wb : false;
                return op == "eq" ? b == w : b != w;
            case double d:
                double x = want is double wd ? wd : 0;
                return op switch { "eq" => d == x, "neq" => d != x, "gte" => d >= x, "gt" => d > x, "lt" => d < x, "lte" => d <= x, _ => false };
            case string s:
                string y = want as string ?? "";
                return op == "eq" ? s == y : s != y;
            default: return false;
        }
    }
}
