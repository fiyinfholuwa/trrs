using System.Diagnostics;

namespace Trrs.Core;

/// <summary>A generated (or loaded) dataset: one or more business days of transactions, the partner settlement files
/// and the partner's knowledge of every reference.</summary>
public sealed class Dataset
{
    /// <summary>First business day. The simulation itself follows the dates found in the data.</summary>
    public DateOnly Day { get; set; } = DatasetConditions.DefaultDay;
    public List<Transaction> Transactions { get; } = new();
    public List<PartnerRecord> Partner { get; } = new();
    public Dictionary<string, GatewayTruth> Truth { get; } = new();
    /// <summary>Gateway behaviour indexed by channel (Transfer, Card, Pos, Wallet).</summary>
    public GatewayProfile[] Gateways { get; set; } = DataGenerator.GatewayArray(null);

    public IEnumerable<PartnerRecord> SettlementT1 => Partner.Where(p => !p.LateDelivery);
}

/// <summary>Generates a labelled dataset from a set of conditions. Same conditions and seed give the same data.</summary>
public static class DataGenerator
{
    public static Dataset Generate(DatasetConditions c, Action<double>? progress = null)
    {
        var rng = new Random(c.Seed);
        var d = new Dataset { Day = c.StartDay() };
        var dayStart = d.Day.ToDateTime(TimeOnly.MinValue);
        int span = 86_400 * Math.Clamp(c.Days, 1, DatasetConditions.MaxDays);

        var scenarios = BuildScenarioList(c);
        Shuffle(scenarios, rng);
        double[] cw = NormaliseWeights(c.ChannelWeights);
        var delay = NormaliseBuckets(c.DelayProfile);
        d.Gateways = GatewayArray(c.Gateways);

        long id = 0, pid = 0;
        int done = 0, step = Math.Max(1, scenarios.Count / 50);
        foreach (var s in scenarios)
        {
            if (++done % step == 0) progress?.Invoke((double)done / scenarios.Count);
            var ch = PickChannel(rng, cw);
            string reference = Prefix(ch) + RandomDigits(rng, ch == Channel.Transfer ? 27 : 12);
            long amount = Amount(rng, ch);
            var created = dayStart.AddSeconds(rng.Next(0, span));
            var settleDay = DateOnly.FromDateTime(created);

            var gw = d.Gateways[(int)ch];
            if (s == Scenario.Orphan)
            {
                d.Partner.Add(new PartnerRecord { Id = ++pid, Partner = PartnerOf(ch), Reference = reference, AmountKobo = gw.ReportedSettlement(amount),
                    Status = PartnerStatus.Success, SettlementDate = settleDay, TruthTxId = null });
                continue;
            }

            // Some partners deliver part of their normal successes in the T+2 file: these become late settlements.
            var sc = s;
            if (sc == Scenario.Clean && gw.LateSettlementShare > 0 && rng.NextDouble() < gw.LateSettlementShare) sc = Scenario.MissingSettledLate;
            var t = new Transaction { Id = ++id, Reference = reference, IdempotencyKey = Guid.NewGuid().ToString("N"),
                Channel = ch, AmountKobo = amount, CreatedAt = created, TruthScenario = sc, Debited = true };
            double noise = gw.ReferenceNoiseRate ?? c.ReferenceNoiseRate;
            // delta: a genuine amount discrepancy on top of what the partner normally reports
            void Rec(long delta, PartnerStatus st, bool late) =>
                d.Partner.Add(new PartnerRecord { Id = ++pid, Partner = PartnerOf(ch), Reference = Noisy(reference, rng, noise),
                    AmountKobo = gw.ReportedSettlement(amount) + delta, Status = st, SettlementDate = settleDay, TruthTxId = t.Id, LateDelivery = late });

            switch (sc)
            {
                case Scenario.Clean:
                    t.Status = TxStatus.Success; Rec(0, PartnerStatus.Success, false);
                    d.Truth[reference] = new() { CreatedAt = created, Channel = ch, Final = PartnerStatus.Success, KnownAt = created };
                    break;
                case Scenario.PendingThenSuccess:
                {
                    t.Status = TxStatus.Pending;
                    bool transient = rng.NextDouble() < c.TransientFailShare;
                    var known = transient
                        ? created.AddMinutes(c.TransientMinMinutes + rng.NextDouble() * Math.Max(0, c.TransientMaxMinutes - c.TransientMinMinutes))
                        : created.AddMinutes(Delay(rng, delay));
                    d.Truth[reference] = new() { CreatedAt = created, Channel = ch, Final = PartnerStatus.Success, KnownAt = known, TransientFailedUntil = transient ? known : null };
                    Rec(0, PartnerStatus.Success, false);
                    break;
                }
                case Scenario.DebitedFailed:
                    t.Status = TxStatus.Pending;
                    d.Truth[reference] = new() { CreatedAt = created, Channel = ch, Final = PartnerStatus.Failed, KnownAt = created.AddMinutes(Delay(rng, delay)) };
                    break;
                case Scenario.MissingSettledLate:
                    t.Status = TxStatus.Success;
                    d.Truth[reference] = new() { CreatedAt = created, Channel = ch, Final = PartnerStatus.Success, KnownAt = created };
                    Rec(0, PartnerStatus.Success, true);
                    break;
                case Scenario.MissingActuallyFailed:
                    t.Status = TxStatus.Success; // a lost or false success response
                    d.Truth[reference] = new() { CreatedAt = created, Channel = ch, Final = PartnerStatus.Failed, KnownAt = created };
                    break;
                case Scenario.Mismatch:
                    if (rng.NextDouble() < c.MismatchAmountShare)
                    {
                        t.Status = TxStatus.Success;
                        long delta = Math.Max(100, (long)(amount * (0.001 + rng.NextDouble() * 0.05)));
                        Rec(rng.Next(2) == 0 ? delta : -delta, PartnerStatus.Success, false);
                    }
                    else
                    {
                        t.Status = TxStatus.Failed; t.Debited = false; // customer told it failed, but the partner paid
                        Rec(0, PartnerStatus.Success, false);
                    }
                    d.Truth[reference] = new() { CreatedAt = created, Channel = ch, Final = PartnerStatus.Success, KnownAt = created };
                    break;
                case Scenario.NeverConfirmed:
                    t.Status = TxStatus.Pending;
                    d.Truth[reference] = new() { CreatedAt = created, Channel = ch, NeverConfirmed = true, KnownAt = DateTime.MaxValue };
                    break;
            }
            d.Transactions.Add(t);
        }
        Shuffle(d.Partner, rng);
        progress?.Invoke(1);
        return d;
    }

    public static List<Scenario> BuildScenarioList(DatasetConditions c)
    {
        var shares = new Dictionary<Scenario, double>();
        foreach (var (k, v) in c.ScenarioMix)
            if (Enum.TryParse<Scenario>(k, true, out var sc) && v > 0) shares[sc] = v;
        double total = shares.Values.Sum();
        if (total <= 0) { shares[Scenario.Clean] = 1; total = 1; }
        var list = new List<Scenario>(c.Volume);
        foreach (var s in Enum.GetValues<Scenario>())
            if (shares.TryGetValue(s, out var share)) list.AddRange(Enumerable.Repeat(s, (int)Math.Round(c.Volume * share / total)));
        if (list.Count > c.Volume) list.RemoveRange(c.Volume, list.Count - c.Volume);
        while (list.Count < c.Volume) list.Add(Scenario.Clean);
        return list;
    }

    /// <summary>Gateway profiles indexed by channel; channels not listed get a plain, fee-free partner.</summary>
    public static GatewayProfile[] GatewayArray(List<GatewayProfile>? list)
    {
        var plain = GatewayProfile.Plain();
        return Enum.GetValues<Channel>().Select(ch =>
            list?.FirstOrDefault(g => string.Equals(g.Channel, ch.ToString(), StringComparison.OrdinalIgnoreCase))
            ?? plain.First(g => g.Channel == ch.ToString())).ToArray();
    }

    private static double[] NormaliseWeights(double[] w)
    {
        var a = w is { Length: 4 } ? w.Select(x => Math.Max(0, x)).ToArray() : new double[] { 1, 1, 1, 1 };
        double s = a.Sum(); if (s <= 0) { a = new double[] { 1, 1, 1, 1 }; s = 4; }
        return a.Select(x => x / s).ToArray();
    }
    private static List<DelayBucket> NormaliseBuckets(List<DelayBucket> b)
    {
        if (b is null || b.Count == 0) b = DelayProfiles.Normal();
        double s = b.Sum(x => Math.Max(0, x.Share));
        return b.Select(x => new DelayBucket { Share = Math.Max(0, x.Share) / s, MinMinutes = x.MinMinutes, MaxMinutes = Math.Max(x.MinMinutes, x.MaxMinutes) }).ToList();
    }
    private static Channel PickChannel(Random r, double[] w)
    {
        double u = r.NextDouble(), acc = 0;
        for (int i = 0; i < 4; i++) { acc += w[i]; if (u < acc) return (Channel)i; }
        return Channel.Wallet;
    }
    // Minutes until a partner knows the outcome, drawn from the configured delay buckets.
    private static double Delay(Random r, List<DelayBucket> buckets)
    {
        double u = r.NextDouble(), acc = 0;
        foreach (var b in buckets)
        {
            acc += b.Share;
            if (u < acc) return b.MinMinutes + r.NextDouble() * (b.MaxMinutes - b.MinMinutes);
        }
        var last = buckets[^1];
        return last.MinMinutes + r.NextDouble() * (last.MaxMinutes - last.MinMinutes);
    }
    private static long Amount(Random r, Channel ch)
    {
        double mu = ch switch { Channel.Transfer => 10.3, Channel.Card => 9.6, Channel.Pos => 9.2, _ => 8.3 };
        double z = Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
        double naira = Math.Clamp(Math.Exp(mu + 1.1 * z), 50, 5_000_000);
        return (long)Math.Round(naira, 2) * 100;
    }
    private static string Prefix(Channel c) => c switch { Channel.Transfer => "NIP", Channel.Card => "CRD", Channel.Pos => "POS", _ => "WLT" };
    public static string PartnerOf(Channel c) => c switch { Channel.Transfer => "NIBSS-NIP", Channel.Card => "CardGateway", Channel.Pos => "PTSP", _ => "WalletSwitch" };
    private static string RandomDigits(Random r, int n) { var a = new char[n]; for (int i = 0; i < n; i++) a[i] = (char)('0' + r.Next(10)); return new string(a); }
    private static string Noisy(string reference, Random r, double rate)
    {
        if (r.NextDouble() >= rate) return reference;
        return r.Next(3) switch { 0 => reference + "  ", 1 => "'" + reference, _ => reference[..3].ToLowerInvariant() + reference[3..] };
    }
    private static void Shuffle<T>(List<T> list, Random r) { for (int i = list.Count - 1; i > 0; i--) { int j = r.Next(i + 1); (list[i], list[j]) = (list[j], list[i]); } }
}

/// <summary>Replays a dataset over simulated time: the scheduler applies the rules every tick,
/// and nightly reconciliation runs at T+1. Each run works on fresh copies, so the dataset is never changed.</summary>
public sealed class Simulator
{
    public RuntimeConditions Runtime { get; }
    public EngineSettings Settings { get; }
    public Dataset Data { get; }
    public List<Transaction> Transactions { get; }
    public MockGateway Gateway { get; }
    public Ledger Ledger { get; } = new();
    public AuditLog Audit { get; } = new();
    public ExceptionQueue Queue { get; } = new();
    public RecoveryService Recovery { get; private set; } = null!;
    public ReconciliationSummary Recon { get; private set; } = null!;
    public RuleEngine Engine { get; }
    public DateTime ReconAt { get; private set; }
    public long RuleFirings { get; private set; }
    public double EngineMs { get; private set; }
    public double ReconMs { get; private set; }
    public Dictionary<string, long> FiringsByRule { get; } = new();

    public Simulator(Dataset data, RuntimeConditions runtime, EngineSettings settings, IEnumerable<Rule> rules)
    {
        Data = data; Runtime = runtime; Settings = settings;
        Transactions = data.Transactions.Select(t => t.FreshCopy()).ToList();
        Gateway = new MockGateway(data.Truth, runtime.Seed * 31 + 3, runtime.TimeoutRate, runtime.PartnerDelayFactor,
            runtime.GatewayTimeoutFactors, runtime.GatewayDelayFactors);
        Engine = new RuleEngine(rules, settings);
    }

    public void Run(Action<double>? progress = null)
    {
        Recovery = new RecoveryService(Gateway, Ledger, Audit, Queue, Runtime.Seed, Runtime.LostAckRate);
        var gws = Data.Gateways;
        var recon = new ReconciliationService(Queue, Audit, Settings.NormaliseReferences,
            Settings.FeeAwareMatching ? t => gws[(int)t.Channel].ExpectedSettlement(t.AmountKobo) : null, Settings.AmountToleranceKobo);
        var rng = new Random(Runtime.Seed + 99);
        int tick = Math.Clamp(Runtime.TickMinutes, 1, 60);

        // The run covers every business day found in the data; each day is reconciled the next morning
        // against that day's T+1 settlement file.
        var txDays = Transactions.Select(t => DateOnly.FromDateTime(t.CreatedAt));
        var prDays = Data.SettlementT1.Select(p => p.SettlementDate);
        var days = txDays.Concat(prDays).Distinct().Order().ToList();
        if (days.Count == 0) days.Add(Data.Day);
        var start = days[0].ToDateTime(TimeOnly.MinValue);
        var reconAt = days.Select(d => (day: d, at: d.ToDateTime(TimeOnly.MinValue).AddDays(1).AddHours(Math.Clamp(Runtime.ReconHourNextDay, 0, 23)))).ToList();
        ReconAt = reconAt[^1].at;
        var end = days[^1].ToDateTime(TimeOnly.MinValue).AddHours(Math.Max(Runtime.HorizonHours, 26));
        if (end < ReconAt) end = ReconAt;
        int nextRecon = 0;
        var txByDay = Transactions.ToLookup(t => DateOnly.FromDateTime(t.CreatedAt));
        var t1ByDay = Data.SettlementT1.ToLookup(p => p.SettlementDate);
        Recon = new ReconciliationSummary { SettlementDate = days[0] };
        var byCreation = Transactions.OrderBy(t => t.CreatedAt).ToList();
        int next = 0;
        var open = new List<Transaction>();
        bool hasRules = Engine.Rules.Count > 0;
        var sw = new Stopwatch();
        double totalTicks = (end - start).TotalMinutes / tick, ticks = 0;

        for (var now = start; now <= end; now = now.AddMinutes(tick))
        {
            if (++ticks % 24 == 0) progress?.Invoke(ticks / totalTicks);
            while (next < byCreation.Count && byCreation[next].CreatedAt <= now)
            { var nt = byCreation[next]; if (nt.IsOpen) { nt.DetectedAt = now; open.Add(nt); } next++; }

            while (nextRecon < reconAt.Count && now >= reconAt[nextRecon].at)
            {
                var (day, _) = reconAt[nextRecon++];
                var dayTx = txByDay[day].ToList();
                sw.Restart();
                Recon.Add(recon.Run(day, dayTx, t1ByDay[day], now));
                sw.Stop(); ReconMs += sw.Elapsed.TotalMilliseconds;
                open.AddRange(dayTx.Where(t => t.MissingAtPartner && t.IsOpen));  // successes were not open before, so no duplicates
            }

            sw.Restart();
            int passes = rng.NextDouble() < Runtime.DuplicateTickRate ? 2 : 1; // overlapping scheduler workers
            if (!hasRules) passes = 0;  // no rules (manual baseline): nothing can fire, skip the evaluation
            for (int pass = 0; pass < passes; pass++)
                foreach (var t in open)
                {
                    for (int hop = 0; hop < 3 && t.IsOpen; hop++)
                    {
                        var rule = Engine.FirstMatch(Engine.Facts(t, now, Ledger.HasReversal(t)));
                        if (rule is null) break;
                        Fire(rule, t, now);
                        if (rule.Action == "REQUERY")
                        {   // allow an immediate decision on the fresh answer, then stop
                            var follow = Engine.FirstMatch(Engine.Facts(t, now, Ledger.HasReversal(t)));
                            if (follow is not null && follow.Action != "REQUERY") Fire(follow, t, now);
                            break;
                        }
                    }
                }
            open.RemoveAll(t => !t.IsOpen);
            sw.Stop(); EngineMs += sw.Elapsed.TotalMilliseconds;
        }
        progress?.Invoke(1);
    }

    private void Fire(Rule rule, Transaction t, DateTime now)
    {
        Recovery.Execute(rule, t, now); RuleFirings++;
        FiringsByRule[rule.Code] = FiringsByRule.GetValueOrDefault(rule.Code) + 1;
    }
}
