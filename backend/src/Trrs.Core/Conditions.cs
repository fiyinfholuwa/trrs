using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trrs.Core;

/// <summary>One bucket of the partner-delay distribution: a share of transactions whose outcome
/// becomes known between MinMinutes and MaxMinutes after creation.</summary>
public sealed class DelayBucket
{
    public double Share { get; set; }
    public double MinMinutes { get; set; }
    public double MaxMinutes { get; set; }
}

/// <summary>How one payment gateway (partner) behaves. Fees and settlement habits are fixed in the dataset;
/// the timeout and delay multipliers in <see cref="RuntimeConditions"/> can change per run.</summary>
public sealed class GatewayProfile
{
    public string Channel { get; set; } = "Transfer";      // Transfer | Card | Pos | Wallet
    public string Name { get; set; } = "";
    public string ReferenceField { get; set; } = "";       // what the shared reference is called in this partner's file
    public bool SettlesNet { get; set; }                   // settlement amount = gross - fee
    public double FeePercent { get; set; }                 // 0.015 = 1.5 %
    public long FeeFlatKobo { get; set; }
    public long FeeCapKobo { get; set; }                   // 0 = no cap
    public bool FeeRoundedToNaira { get; set; }            // partner rounds its fee to the nearest naira (source of small differences)
    public double LateSettlementShare { get; set; }        // share of normal successes that arrive in the T+2 file instead of T+1
    public double? ReferenceNoiseRate { get; set; }        // overrides the dataset-wide rate for this partner

    /// <summary>The fee by the agreed tariff, exact to the kobo.</summary>
    public long Fee(long grossKobo)
    {
        long fee = (long)Math.Round(grossKobo * FeePercent) + FeeFlatKobo;
        if (FeeCapKobo > 0) fee = Math.Min(fee, FeeCapKobo);
        return Math.Min(fee, grossKobo);
    }
    /// <summary>What the internal system expects in the partner file.</summary>
    public long ExpectedSettlement(long grossKobo) => SettlesNet ? grossKobo - Fee(grossKobo) : grossKobo;
    /// <summary>What the partner actually reports (its own rounding applied).</summary>
    public long ReportedSettlement(long grossKobo)
    {
        if (!SettlesNet) return grossKobo;
        long fee = Fee(grossKobo);
        if (FeeRoundedToNaira) fee = (long)Math.Round(fee / 100.0, MidpointRounding.AwayFromZero) * 100;
        return grossKobo - Math.Min(fee, grossKobo);
    }

    /// <summary>Four partners that behave identically and charge nothing (the original study set-up).</summary>
    public static List<GatewayProfile> Plain() => new()
    {
        new() { Channel = "Transfer", Name = "NIBSS-NIP", ReferenceField = "Session ID" },
        new() { Channel = "Card", Name = "CardGateway", ReferenceField = "RRN" },
        new() { Channel = "Pos", Name = "PTSP", ReferenceField = "RRN / terminal ref" },
        new() { Channel = "Wallet", Name = "WalletSwitch", ReferenceField = "Gateway reference" },
    };

    /// <summary>Four partners that differ the way Section 2.2.1 and 2.2.4 describe. Illustrative modelling values,
    /// not any company's published tariff: replace them with the real agreements when available.</summary>
    public static List<GatewayProfile> Distinct() => new()
    {
        new() { Channel = "Transfer", Name = "NIBSS-NIP", ReferenceField = "Session ID", SettlesNet = false,
                LateSettlementShare = 0.005, ReferenceNoiseRate = 0.01 },
        new() { Channel = "Card", Name = "Card processor", ReferenceField = "RRN", SettlesNet = true, FeePercent = 0.015,
                FeeCapKobo = 200_000, FeeRoundedToNaira = true, LateSettlementShare = 0.03, ReferenceNoiseRate = 0.02 },
        new() { Channel = "Pos", Name = "POS acquirer (PTSP)", ReferenceField = "RRN / terminal ref", SettlesNet = true, FeePercent = 0.005,
                FeeCapKobo = 100_000, FeeRoundedToNaira = true, LateSettlementShare = 0.02, ReferenceNoiseRate = 0.05 },
        new() { Channel = "Wallet", Name = "Online payment gateway", ReferenceField = "Gateway reference", SettlesNet = true,
                FeePercent = 0.015, FeeFlatKobo = 10_000, FeeCapKobo = 200_000, FeeRoundedToNaira = false,
                LateSettlementShare = 0.01, ReferenceNoiseRate = 0.005 },
    };
}

/// <summary>Conditions fixed when a dataset is generated. Changing any of these needs a new dataset.</summary>
public sealed class DatasetConditions
{
    public int Volume { get; set; } = 100_000;
    public int Seed { get; set; } = 1;
    /// <summary>First business day of the data (yyyy-MM-dd). Empty means the default day, 2026-03-02.</summary>
    public string? BusinessDay { get; set; }
    /// <summary>Number of consecutive business days the transactions are spread over (1-31).</summary>
    public int Days { get; set; } = 1;

    public const int MaxDays = 31;
    public static readonly DateOnly DefaultDay = new(2026, 3, 2);
    public DateOnly StartDay() =>
        string.IsNullOrWhiteSpace(BusinessDay) ? DefaultDay
        : DateOnly.TryParseExact(BusinessDay, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d
        : throw new ArgumentException("businessDay must be a date like 2026-03-02");
    /// <summary>Share of each scenario. Values are normalised to sum to 1; Clean takes any remainder.</summary>
    public Dictionary<string, double> ScenarioMix { get; set; } = new()
    {
        ["Clean"] = 0.83, ["PendingThenSuccess"] = 0.05, ["DebitedFailed"] = 0.05, ["MissingSettledLate"] = 0.015,
        ["MissingActuallyFailed"] = 0.015, ["Mismatch"] = 0.02, ["NeverConfirmed"] = 0.01, ["Orphan"] = 0.01
    };
    /// <summary>Share of PendingThenSuccess transactions that first answer FAILED, then SUCCESS (the false-failure trap).</summary>
    public double TransientFailShare { get; set; } = 0.10;
    /// <summary>Minutes a transient FAILED answer lasts before the partner settles on SUCCESS.</summary>
    public double TransientMinMinutes { get; set; } = 20;
    public double TransientMaxMinutes { get; set; } = 40;
    /// <summary>Share of partner records whose reference has a formatting defect (spaces, apostrophe, lower case).</summary>
    public double ReferenceNoiseRate { get; set; } = 0.02;
    /// <summary>Share of Mismatch cases that are amount differences; the rest are status contradictions.</summary>
    public double MismatchAmountShare { get; set; } = 0.5;
    /// <summary>Relative weight of each channel: Transfer, Card, Pos, Wallet.</summary>
    public double[] ChannelWeights { get; set; } = { 1, 1, 1, 1 };
    public List<DelayBucket> DelayProfile { get; set; } = DelayProfiles.Normal();
    public string DelayProfileName { get; set; } = "normal";
    /// <summary>One entry per channel. Missing channels behave like a plain, fee-free partner.</summary>
    public List<GatewayProfile> Gateways { get; set; } = GatewayProfile.Plain();
}

/// <summary>Conditions applied while a run replays a dataset. They can change on every run.</summary>
public sealed class RuntimeConditions
{
    public int Seed { get; set; } = 1;
    public double TimeoutRate { get; set; } = 0.10;
    public double DuplicateTickRate { get; set; } = 0.05;
    public double LostAckRate { get; set; } = 0.05;
    public int TickMinutes { get; set; } = 5;
    public int HorizonHours { get; set; } = 72;
    public int ReconHourNextDay { get; set; } = 2;
    /// <summary>Multiplies the dataset's partner delays at run time (1 = as generated, 3 = partner three times slower).</summary>
    public double PartnerDelayFactor { get; set; } = 1.0;
    /// <summary>Per-gateway multipliers (keyed by channel) on TimeoutRate and PartnerDelayFactor; 1 when absent.</summary>
    public Dictionary<string, double> GatewayTimeoutFactors { get; set; } = new();
    public Dictionary<string, double> GatewayDelayFactors { get; set; } = new();
}

public static class DelayProfiles
{
    public static List<DelayBucket> Fast() => new()
    { new() { Share = 0.85, MinMinutes = 1, MaxMinutes = 5 }, new() { Share = 0.14, MinMinutes = 5, MaxMinutes = 30 }, new() { Share = 0.01, MinMinutes = 30, MaxMinutes = 120 } };
    public static List<DelayBucket> Normal() => new()
    { new() { Share = 0.60, MinMinutes = 1, MaxMinutes = 10 }, new() { Share = 0.30, MinMinutes = 10, MaxMinutes = 60 },
      new() { Share = 0.08, MinMinutes = 60, MaxMinutes = 360 }, new() { Share = 0.02, MinMinutes = 360, MaxMinutes = 1200 } };
    public static List<DelayBucket> Slow() => new()
    { new() { Share = 0.30, MinMinutes = 5, MaxMinutes = 30 }, new() { Share = 0.40, MinMinutes = 30, MaxMinutes = 180 },
      new() { Share = 0.20, MinMinutes = 180, MaxMinutes = 720 }, new() { Share = 0.10, MinMinutes = 720, MaxMinutes = 2160 } };
    public static List<DelayBucket> VerySlow() => new()
    { new() { Share = 0.10, MinMinutes = 10, MaxMinutes = 60 }, new() { Share = 0.30, MinMinutes = 60, MaxMinutes = 360 },
      new() { Share = 0.40, MinMinutes = 360, MaxMinutes = 1440 }, new() { Share = 0.20, MinMinutes = 1440, MaxMinutes = 3600 } };

    public static List<DelayBucket> ByName(string name) => name switch
    {
        "fast" => Fast(), "slow" => Slow(), "very_slow" => VerySlow(), _ => Normal()
    };
}

/// <summary>A named test profile: dataset conditions plus the runtime and engine settings it is meant to be run with.</summary>
public sealed class TestProfile
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public DatasetConditions Dataset { get; set; } = new();
    public RuntimeConditions Runtime { get; set; } = new();
    public EngineSettings Engine { get; set; } = new();
    public bool BuiltIn { get; set; }
}

public static class BuiltInProfiles
{
    private static Dictionary<string, double> Mix(double pts, double df, double msl, double maf, double mm, double nc, double orp)
    {
        double clean = 1 - (pts + df + msl + maf + mm + nc + orp);
        return new() { ["Clean"] = clean, ["PendingThenSuccess"] = pts, ["DebitedFailed"] = df, ["MissingSettledLate"] = msl,
                       ["MissingActuallyFailed"] = maf, ["Mismatch"] = mm, ["NeverConfirmed"] = nc, ["Orphan"] = orp };
    }

    public static List<TestProfile> All() => new()
    {
        new() { Name = "baseline", BuiltIn = true,
            Description = "Scenario mix of Table 3.9, normal partner delays, 10% status-query timeouts, 2% reference noise.",
            Dataset = new() },
        new() { Name = "clean_day", BuiltIn = true,
            Description = "A good day: 5% anomalies, fast partner answers, 2% timeouts, almost no reference noise.",
            Dataset = new() { ScenarioMix = Mix(0.02, 0.01, 0.005, 0.005, 0.005, 0.0025, 0.0025), ReferenceNoiseRate = 0.002,
                              DelayProfile = DelayProfiles.Fast(), DelayProfileName = "fast" },
            Runtime = new() { TimeoutRate = 0.02 } },
        new() { Name = "unreliable_partner", BuiltIn = true,
            Description = "Partner switch under strain: 35% of status queries time out and answers arrive slowly.",
            Dataset = new() { DelayProfile = DelayProfiles.Slow(), DelayProfileName = "slow" },
            Runtime = new() { TimeoutRate = 0.35 } },
        new() { Name = "partner_outage", BuiltIn = true,
            Description = "Near outage: 60% timeouts with a very slow long tail of answers. Tests escalation behaviour.",
            Dataset = new() { DelayProfile = DelayProfiles.VerySlow(), DelayProfileName = "very_slow" },
            Runtime = new() { TimeoutRate = 0.60 } },
        new() { Name = "high_failure", BuiltIn = true,
            Description = "Many debited-but-failed transfers (15%) and false successes (5%). Tests the reversal path.",
            Dataset = new() { ScenarioMix = Mix(0.05, 0.15, 0.015, 0.05, 0.02, 0.01, 0.01) } },
        new() { Name = "transient_storm", BuiltIn = true,
            Description = "Half of the eventually-successful transactions first answer FAILED. Stresses the reversal guard.",
            Dataset = new() { ScenarioMix = Mix(0.12, 0.05, 0.015, 0.015, 0.02, 0.01, 0.01), TransientFailShare = 0.50 } },
        new() { Name = "dirty_references", BuiltIn = true,
            Description = "15% of partner references carry spaces, apostrophes or lower case. Tests normalisation.",
            Dataset = new() { ReferenceNoiseRate = 0.15 } },
        new() { Name = "high_discrepancy", BuiltIn = true,
            Description = "Fraud-like discrepancy pressure: 8% amount/status mismatches and 4% orphan settlements.",
            Dataset = new() { ScenarioMix = Mix(0.05, 0.05, 0.015, 0.015, 0.08, 0.01, 0.04) } },
        new() { Name = "late_settlement", BuiltIn = true,
            Description = "6% of successful transfers settle a day late, so they are missing from the T+1 file.",
            Dataset = new() { ScenarioMix = Mix(0.05, 0.05, 0.06, 0.015, 0.02, 0.01, 0.01) } },
        new() { Name = "never_confirm", BuiltIn = true,
            Description = "5% of transactions never receive a final answer. Tests the R4 escalation limit.",
            Dataset = new() { ScenarioMix = Mix(0.05, 0.05, 0.015, 0.015, 0.02, 0.05, 0.01) } },
        new() { Name = "multi_gateway", BuiltIn = true,
            Description = "Baseline mix across four gateways that differ in fees (net settlement, rounding), late settlement, reference quality, timeouts and speed.",
            Dataset = new() { Gateways = GatewayProfile.Distinct() },
            Runtime = new()
            {
                GatewayTimeoutFactors = new() { ["Transfer"] = 1.0, ["Card"] = 0.8, ["Pos"] = 2.0, ["Wallet"] = 0.5 },
                GatewayDelayFactors = new() { ["Transfer"] = 1.0, ["Card"] = 1.5, ["Pos"] = 2.0, ["Wallet"] = 0.75 },
            } },
        new() { Name = "stress_1m", BuiltIn = true,
            Description = "Baseline conditions at one million records, for throughput and scale testing.",
            Dataset = new() { Volume = 1_000_000 } },
    };
}

/// <summary>Sets a parameter such as "engine.MaxRequeries" or "runtime.TimeoutRate" by name. Used by sweeps.</summary>
public static class ParameterPath
{
    public static readonly string[] Sweepable =
    {
        "engine.MaxRequeries", "engine.FirstRequeryAfterMinutes", "engine.RequeryIntervalMinutes", "engine.RequeryBackoff",
        "engine.EscalateAfterMinutes", "engine.FailedConfirmations", "engine.FailedConfirmWindowMinutes", "engine.NormaliseReferences", "engine.FeeAwareMatching", "engine.AmountToleranceKobo",
        "runtime.TimeoutRate", "runtime.PartnerDelayFactor", "runtime.DuplicateTickRate", "runtime.LostAckRate", "runtime.Seed", "runtime.TickMinutes"
    };

    public static void Set(EngineSettings engine, RuntimeConditions runtime, string path, JsonElement value)
    {
        var parts = path.Split('.', 2);
        if (parts.Length != 2) throw new ArgumentException($"Unknown parameter '{path}'");
        object target = parts[0] switch
        {
            "engine" => engine, "runtime" => runtime,
            _ => throw new ArgumentException($"Unknown parameter group '{parts[0]}'")
        };
        var prop = target.GetType().GetProperty(parts[1], BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)
                   ?? throw new ArgumentException($"Unknown parameter '{path}'");
        object converted = prop.PropertyType == typeof(int) ? (int)Math.Round(Number(value))
                         : prop.PropertyType == typeof(double) ? Number(value)
                         : prop.PropertyType == typeof(bool) ? Bool(value)
                         : throw new ArgumentException($"Parameter '{path}' cannot be swept");
        prop.SetValue(target, converted);
    }

    private static double Number(JsonElement v) => v.ValueKind == JsonValueKind.String ? double.Parse(v.GetString()!, System.Globalization.CultureInfo.InvariantCulture) : v.GetDouble();
    private static bool Bool(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false,
        JsonValueKind.String => bool.Parse(v.GetString()!), JsonValueKind.Number => v.GetDouble() != 0, _ => false
    };
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() }
    };
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)!;
    public static T Clone<T>(T value) => Read<T>(Write(value));
}
