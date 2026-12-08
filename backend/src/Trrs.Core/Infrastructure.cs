namespace Trrs.Core;

/// <summary>Simulated gateway / bank. Answers transaction status queries (TSQ) with delays,
/// timeouts and transient failure codes, as configured by the data generator.</summary>
public sealed class MockGateway
{
    private readonly IReadOnlyDictionary<string, GatewayTruth> _truth;
    private readonly Random _rng;
    public double TimeoutRate { get; set; }
    public long Queries { get; private set; }
    public long Timeouts { get; private set; }

    /// <summary>Scales every partner delay: 2.0 means the partner takes twice as long to know (or settle a transient failure).</summary>
    public double DelayFactor { get; }

    private readonly double[] _timeoutFactor = { 1, 1, 1, 1 }, _delayFactor = { 1, 1, 1, 1 };
    public long[] QueriesByChannel { get; } = new long[4];
    public long[] TimeoutsByChannel { get; } = new long[4];

    public MockGateway(IReadOnlyDictionary<string, GatewayTruth> truth, int seed, double timeoutRate, double delayFactor = 1.0,
                       IReadOnlyDictionary<string, double>? timeoutFactors = null, IReadOnlyDictionary<string, double>? delayFactors = null)
    {
        _truth = truth; _rng = new Random(seed); TimeoutRate = timeoutRate; DelayFactor = delayFactor <= 0 ? 1 : delayFactor;
        foreach (var ch in Enum.GetValues<Channel>())
        {
            if (timeoutFactors?.TryGetValue(ch.ToString(), out var tf) == true && tf >= 0) _timeoutFactor[(int)ch] = tf;
            if (delayFactors?.TryGetValue(ch.ToString(), out var df) == true && df > 0) _delayFactor[(int)ch] = df;
        }
    }

    private DateTime Scale(DateTime t, DateTime created, Channel ch)
    {
        double f = DelayFactor * _delayFactor[(int)ch];
        return f == 1 || t == DateTime.MaxValue ? t : created.AddTicks((long)((t - created).Ticks * f));
    }

    public PartnerStatus Query(string reference, DateTime now)
    {
        Queries++;
        bool known = _truth.TryGetValue(reference, out var t);
        int ch = known ? (int)t!.Channel : 0;
        QueriesByChannel[ch]++;
        if (_rng.NextDouble() < TimeoutRate * (known ? _timeoutFactor[ch] : 1)) { Timeouts++; TimeoutsByChannel[ch]++; return PartnerStatus.Timeout; }
        if (!known) return PartnerStatus.None;
        if (t!.NeverConfirmed) return PartnerStatus.Pending;
        var knownAt = Scale(t.KnownAt, t.CreatedAt, t.Channel);
        if (now < knownAt)
            return t.TransientFailedUntil is not null && now < Scale(t.TransientFailedUntil.Value, t.CreatedAt, t.Channel) ? PartnerStatus.Failed : PartnerStatus.Pending;
        return t.Final;
    }
}

/// <summary>Customer ledger with idempotent postings: a posting key can take effect only once.</summary>
public sealed class Ledger
{
    private readonly HashSet<string> _applied = new();
    public Dictionary<long, int> ReversalEffects { get; } = new();
    public long DuplicateAttemptsBlocked { get; private set; }

    public bool Reverse(Transaction t)
    {
        string key = "REV:" + t.IdempotencyKey;
        if (!_applied.Add(key)) { DuplicateAttemptsBlocked++; return false; }
        ReversalEffects[t.Id] = ReversalEffects.GetValueOrDefault(t.Id) + 1;
        return true;
    }
    public bool HasReversal(Transaction t) => _applied.Contains("REV:" + t.IdempotencyKey);
}

public sealed class AuditLog
{
    public List<AuditEntry> Entries { get; } = new();
    public void Write(DateTime at, string actor, string action, long? txId, string detail) =>
        Entries.Add(new AuditEntry(at, actor, action, txId, detail));
}
