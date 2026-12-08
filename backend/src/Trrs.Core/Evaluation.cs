namespace Trrs.Core;

/// <summary>The main metrics for one gateway (channel).</summary>
public sealed class GatewayMetrics
{
    public string Gateway { get; set; } = "";
    public int Transactions { get; set; }
    public int Eligible { get; set; }
    public int RecoveredCorrectly { get; set; }
    public double RSR { get; set; }
    public int TP { get; set; } public int FP { get; set; } public int FN { get; set; }
    public double ReconPrecision { get; set; } public double ReconRecall { get; set; } public double ReconF1 { get; set; }
    public int Anomalous { get; set; }
    public int ExceptionsRaised { get; set; }
    public int ExceptionsJustified { get; set; }
    public double ExceptionPrecision { get; set; }
    public int ManualCases { get; set; }
    public double PRMI { get; set; }
    public double MtrtMinutes { get; set; }
    public int WrongReversals { get; set; }
    public long StatusQueries { get; set; }
    public long QueryTimeouts { get; set; }
}

public sealed class RunResult
{
    public int Volume { get; set; }
    public int Transactions { get; set; }
    public int PartnerRecordsT1 { get; set; }
    public Dictionary<string, int> ScenarioCounts { get; set; } = new();
    public Dictionary<string, int> CorrectByScenario { get; set; } = new();
    public int Eligible { get; set; }
    public int RecoveredCorrectly { get; set; }
    public double RSR { get; set; }
    public int WrongReversals { get; set; }
    public int WrongSuccess { get; set; }
    public int EligibleEscalated { get; set; }
    public int TP { get; set; } public int TN { get; set; } public int FP { get; set; } public int FN { get; set; }
    public double ReconAccuracy { get; set; } public double ReconPrecision { get; set; } public double ReconRecall { get; set; } public double ReconF1 { get; set; }
    public int Anomalous { get; set; }
    public int ExceptionsRaised { get; set; }
    public Dictionary<string, int> ExceptionsByType { get; set; } = new();
    public int ExceptionsJustified { get; set; }
    public double ExceptionPrecision { get; set; }
    public int AnomaliesNeedingHuman { get; set; }
    public int AnomaliesRoutedToHuman { get; set; }
    public double PRMI { get; set; }
    /// <summary>Anomalies left open at the end of the horizon without an exception: people must find and handle them too.</summary>
    public int UnresolvedAtEnd { get; set; }
    /// <summary>Exceptions raised plus anomalies left unresolved: the real manual workload.</summary>
    public int ManualCases { get; set; }
    public int ResolvedAutomatically { get; set; }
    public Dictionary<string, double> ExceptionPrecisionByPriority { get; set; } = new();
    public Dictionary<string, int> ExceptionsByPriority { get; set; } = new();
    public Dictionary<string, double> ExceptionPrecisionByType { get; set; } = new();
    /// <summary>Share of the cases that genuinely needed a person that were given High priority.</summary>
    public double JustifiedShareInHigh { get; set; }
    public List<GatewayMetrics> ByGateway { get; set; } = new();
    public double MtrtMinutes { get; set; } public double MedianMinutes { get; set; } public double P95Minutes { get; set; }
    public Dictionary<string, double> MtrtByScenario { get; set; } = new();
    public double MeanTimeToEscalateMinutes { get; set; }
    public long StatusQueries { get; set; } public long QueryTimeouts { get; set; }
    public long RuleFirings { get; set; }
    public int MaxReversalEffectsPerTx { get; set; }
    public long DuplicateReversalAttemptsBlocked { get; set; }
    public int AuditEntries { get; set; }
    public double EngineMs { get; set; } public double ReconMs { get; set; }
    public Dictionary<string, int> Recon { get; set; } = new();
    public Dictionary<string, long> FiringsByRule { get; set; } = new();
    public Dictionary<string, double> RecoveryRateByScenario { get; set; } = new();
    /// <summary>Ids of transactions handled correctly, and of exception cases that were justified (not serialised).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<long> CorrectTx { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public HashSet<long> JustifiedCases { get; } = new();
}

public static class Evaluator
{
    private static readonly HashSet<Scenario> Eligible = new()
    { Scenario.PendingThenSuccess, Scenario.DebitedFailed, Scenario.MissingSettledLate, Scenario.MissingActuallyFailed };

    public static RunResult Score(Simulator sim)
    {
        var t1 = sim.Data.SettlementT1.ToList();
        var r = new RunResult { Transactions = sim.Transactions.Count, PartnerRecordsT1 = t1.Count };
        var gm = Enum.GetValues<Channel>().Select(c => new GatewayMetrics { Gateway = sim.Data.Gateways[(int)c].Name }).ToArray();
        GatewayMetrics G(int ch) => gm[ch];
        var gTimes = Enumerable.Range(0, 4).Select(_ => new List<double>()).ToArray();
        var exByTx = sim.Queue.Cases.Where(e => e.TransactionId is not null).GroupBy(e => e.TransactionId!.Value)
                        .ToDictionary(g => g.Key, g => g.Select(e => e.Type).ToHashSet());
        var orphanRefs = sim.Queue.Cases.Where(e => e.Type == ExceptionType.Orphan).Select(e => e.PartnerReference!).ToList();
        var times = new List<(Scenario s, double m)>();
        var escal = new List<double>();
        var unknownRaised = sim.Queue.Cases.Where(e => e.Type == ExceptionType.UnknownStatus && e.TransactionId is not null)
                        .GroupBy(e => e.TransactionId!.Value).ToDictionary(g => g.Key, g => g.Min(e => e.RaisedAt));
        bool Has(Transaction t, ExceptionType x) => exByTx.TryGetValue(t.Id, out var set) && set.Contains(x);

        foreach (var t in sim.Transactions)
        {
            string key = t.TruthScenario.ToString();
            r.ScenarioCounts[key] = r.ScenarioCounts.GetValueOrDefault(key) + 1;
            bool anyEx = exByTx.ContainsKey(t.Id);
            bool correct = t.TruthScenario switch
            {
                Scenario.Clean => t.Status == TxStatus.Success && t.Reconciled && !anyEx,
                Scenario.PendingThenSuccess or Scenario.MissingSettledLate =>
                    t.Status == TxStatus.Success && t.ResolvedBy == "R2" && !anyEx,
                Scenario.DebitedFailed or Scenario.MissingActuallyFailed =>
                    t.Status == TxStatus.Reversed && t.ResolvedBy == "R3" && !anyEx,
                Scenario.Mismatch => Has(t, ExceptionType.Mismatch),
                Scenario.NeverConfirmed => Has(t, ExceptionType.UnknownStatus),
                _ => false
            };
            if (correct) { r.CorrectByScenario[key] = r.CorrectByScenario.GetValueOrDefault(key) + 1; r.CorrectTx.Add(t.Id); }

            bool truthSuccess = t.TruthScenario is Scenario.Clean or Scenario.PendingThenSuccess or Scenario.MissingSettledLate;
            bool truthFailed = t.TruthScenario is Scenario.DebitedFailed or Scenario.MissingActuallyFailed;
            var g = gm[(int)t.Channel];
            g.Transactions++;
            if (t.TruthScenario != Scenario.Clean) g.Anomalous++;
            if (t.ResolvedBy == "R3" && truthSuccess) { r.WrongReversals++; g.WrongReversals++; }
            if (t.ResolvedBy == "R2" && truthFailed) r.WrongSuccess++;

            if (Eligible.Contains(t.TruthScenario))
            {
                r.Eligible++; g.Eligible++;
                if (correct) { r.RecoveredCorrectly++; g.RecoveredCorrectly++; }
                if (t.Escalated) r.EligibleEscalated++;
            }
            if (t.ResolvedAt is not null && t.DetectedAt is not null)
            {
                times.Add((t.TruthScenario, (t.ResolvedAt.Value - t.DetectedAt.Value).TotalMinutes));
                gTimes[(int)t.Channel].Add((t.ResolvedAt.Value - t.DetectedAt.Value).TotalMinutes);
            }
            if (t.Escalated && t.DetectedAt is not null)
            {
                if (unknownRaised.TryGetValue(t.Id, out var raised)) escal.Add((raised - t.DetectedAt.Value).TotalMinutes);
            }
        }
        int orphanTruth = t1.Count(p => p.TruthTxId is null);
        r.ScenarioCounts["Orphan"] = orphanTruth;
        // An orphan is handled correctly if its reference was raised as an orphan exception.
        var trueOrphanRefs = t1.Where(p => p.TruthTxId is null).Select(p => p.Reference).ToHashSet();
        r.CorrectByScenario["Orphan"] = orphanRefs.Count(x => trueOrphanRefs.Contains(x));

        r.RSR = Pct(r.RecoveredCorrectly, r.Eligible);
        r.Volume = r.Transactions + orphanTruth;
        foreach (var (k, n0) in r.ScenarioCounts) r.RecoveryRateByScenario[k] = Pct(r.CorrectByScenario.GetValueOrDefault(k), n0);

        // Reconciliation confusion matrix against the ground-truth link between records.
        var partnerByTx = t1.Where(p => p.TruthTxId is not null).ToDictionary(p => p.TruthTxId!.Value);
        foreach (var t in sim.Transactions.Where(t => sim.Recon.CheckedInternal.Contains(t.Id)))
        {
            var st = sim.Recon.StatusAtRecon[t.Id];
            bool truthPos = partnerByTx.TryGetValue(t.Id, out var p)
                ? t.TruthScenario == Scenario.Mismatch || (p.Status == PartnerStatus.Success) != (st == TxStatus.Success)
                : st == TxStatus.Success;
            Tally(r, sim.Recon.FlaggedInternal.Contains(t.Id), truthPos);
            TallyG(G((int)t.Channel), sim.Recon.FlaggedInternal.Contains(t.Id), truthPos);
        }
        var pendingIds = sim.Transactions.Where(t => !sim.Recon.CheckedInternal.Contains(t.Id)).Select(t => t.Id).ToHashSet();
        var flaggedPartner = sim.Recon.UnmatchedPartner.ToHashSet();
        foreach (var p in t1)
        {
            if (p.TruthTxId is not null && pendingIds.Contains(p.TruthTxId.Value)) continue; // carried forward
            if (p.TruthTxId is not null && sim.Recon.CheckedInternal.Contains(p.TruthTxId.Value) && !flaggedPartner.Contains(p)) continue; // counted via its internal twin
            Tally(r, flaggedPartner.Contains(p), p.TruthTxId is null);
            TallyG(G(ChannelOfPartner(p.Partner)), flaggedPartner.Contains(p), p.TruthTxId is null);
        }
        int n = r.TP + r.TN + r.FP + r.FN;
        r.ReconAccuracy = Pct(r.TP + r.TN, n);
        r.ReconPrecision = Pct(r.TP, r.TP + r.FP);
        r.ReconRecall = Pct(r.TP, r.TP + r.FN);
        r.ReconF1 = r.ReconPrecision + r.ReconRecall == 0 ? 0 : 2 * r.ReconPrecision * r.ReconRecall / (r.ReconPrecision + r.ReconRecall);

        // Manual effort
        r.Anomalous = sim.Transactions.Count(t => t.TruthScenario != Scenario.Clean) + orphanTruth;
        r.ExceptionsRaised = sim.Queue.Cases.Count;
        foreach (var g in sim.Queue.Cases.GroupBy(e => e.Type)) r.ExceptionsByType[g.Key.ToString()] = g.Count();
        var txById = sim.Transactions.ToDictionary(t => t.Id);
        foreach (var e in sim.Queue.Cases)
        {
            bool ok = e.Type switch
            {
                ExceptionType.Orphan => trueOrphanRefs.Contains(e.PartnerReference!),
                ExceptionType.Mismatch => txById[e.TransactionId!.Value].TruthScenario == Scenario.Mismatch ||
                    (txById[e.TransactionId!.Value].ResolvedBy == "R3" && txById[e.TransactionId!.Value].TruthScenario == Scenario.PendingThenSuccess),
                ExceptionType.UnknownStatus => txById[e.TransactionId!.Value].TruthScenario == Scenario.NeverConfirmed,
                _ => false
            };
            if (ok) r.JustifiedCases.Add(e.Id);
        }
        r.ExceptionsJustified = r.JustifiedCases.Count;
        r.ExceptionPrecision = Pct(r.ExceptionsJustified, r.ExceptionsRaised);
        // Manual workload = exceptions + anomalies still open at the end (no rule settled them, nobody was told).
        r.UnresolvedAtEnd = sim.Transactions.Count(t => t.TruthScenario != Scenario.Clean && t.IsOpen && !exByTx.ContainsKey(t.Id));
        r.ManualCases = r.ExceptionsRaised + r.UnresolvedAtEnd;
        r.ResolvedAutomatically = sim.Transactions.Count(t => t.ResolvedBy is "R2" or "R3");
        r.PRMI = Pct(r.Anomalous - r.ManualCases, r.Anomalous);
        foreach (var grp in sim.Queue.Cases.GroupBy(e => e.Priority))
        {
            r.ExceptionsByPriority[grp.Key.ToString()] = grp.Count();
            r.ExceptionPrecisionByPriority[grp.Key.ToString()] = Pct(grp.Count(e => r.JustifiedCases.Contains(e.Id)), grp.Count());
        }
        foreach (var grp in sim.Queue.Cases.GroupBy(e => e.Type))
            r.ExceptionPrecisionByType[grp.Key.ToString()] = Pct(grp.Count(e => r.JustifiedCases.Contains(e.Id)), grp.Count());
        r.JustifiedShareInHigh = Pct(sim.Queue.Cases.Count(e => e.Priority == Priority.High && r.JustifiedCases.Contains(e.Id)), r.ExceptionsJustified);

        // Per gateway
        var partnerChannelByRef = new Dictionary<string, int>();
        foreach (var p in t1) partnerChannelByRef.TryAdd(p.Reference, ChannelOfPartner(p.Partner));
        foreach (var e in sim.Queue.Cases)
        {
            int ch = e.TransactionId is { } id ? (int)txById[id].Channel
                   : e.PartnerReference is not null && partnerChannelByRef.TryGetValue(e.PartnerReference, out var pc) ? pc : 0;
            gm[ch].ExceptionsRaised++;
            if (r.JustifiedCases.Contains(e.Id)) gm[ch].ExceptionsJustified++;
        }
        foreach (var p in t1.Where(p => p.TruthTxId is null)) gm[ChannelOfPartner(p.Partner)].Anomalous++;
        foreach (var t in sim.Transactions.Where(t => t.TruthScenario != Scenario.Clean && t.IsOpen && !exByTx.ContainsKey(t.Id)))
            gm[(int)t.Channel].ManualCases++;
        for (int ch = 0; ch < 4; ch++)
        {
            var g = gm[ch];
            g.ManualCases += g.ExceptionsRaised;
            g.RSR = Pct(g.RecoveredCorrectly, g.Eligible);
            g.ReconPrecision = Pct(g.TP, g.TP + g.FP); g.ReconRecall = Pct(g.TP, g.TP + g.FN);
            g.ReconF1 = g.ReconPrecision + g.ReconRecall == 0 ? 0 : 2 * g.ReconPrecision * g.ReconRecall / (g.ReconPrecision + g.ReconRecall);
            g.ExceptionPrecision = Pct(g.ExceptionsJustified, g.ExceptionsRaised);
            g.PRMI = Pct(g.Anomalous - g.ManualCases, g.Anomalous);
            g.MtrtMinutes = gTimes[ch].Count > 0 ? gTimes[ch].Average() : 0;
            g.StatusQueries = sim.Gateway.QueriesByChannel[ch]; g.QueryTimeouts = sim.Gateway.TimeoutsByChannel[ch];
        }
        r.ByGateway = gm.ToList();

        if (times.Count > 0)
        {
            var all = times.Select(x => x.m).OrderBy(x => x).ToList();
            r.MtrtMinutes = all.Average(); r.MedianMinutes = all[all.Count / 2]; r.P95Minutes = all[(int)(all.Count * 0.95)];
            foreach (var g in times.GroupBy(x => x.s)) r.MtrtByScenario[g.Key.ToString()] = g.Average(x => x.m);
        }
        r.MeanTimeToEscalateMinutes = escal.Count > 0 ? escal.Average() : 0;
        r.StatusQueries = sim.Gateway.Queries; r.QueryTimeouts = sim.Gateway.Timeouts;
        r.RuleFirings = sim.RuleFirings;
        r.MaxReversalEffectsPerTx = sim.Ledger.ReversalEffects.Count == 0 ? 0 : sim.Ledger.ReversalEffects.Values.Max();
        r.DuplicateReversalAttemptsBlocked = sim.Ledger.DuplicateAttemptsBlocked;
        r.AuditEntries = sim.Audit.Entries.Count;
        r.EngineMs = sim.EngineMs; r.ReconMs = sim.ReconMs;
        r.FiringsByRule = new(sim.FiringsByRule);
        var s = sim.Recon;
        r.Recon = new() { ["checked"] = s.Total, ["matched"] = s.Matched, ["matched_absent"] = s.MatchedAbsent, ["mismatched"] = s.Mismatched,
                          ["missing"] = s.Missing, ["orphans"] = s.Orphans, ["pending_excluded"] = s.PendingExcluded, ["carried_forward"] = s.CarriedForward };
        return r;
    }

    private static void TallyG(GatewayMetrics g, bool flagged, bool truth)
    { if (flagged && truth) g.TP++; else if (flagged) g.FP++; else if (truth) g.FN++; }
    private static readonly string[] PartnerNames = Enum.GetValues<Channel>().Select(DataGenerator.PartnerOf).ToArray();
    private static int ChannelOfPartner(string partner) { int i = Array.IndexOf(PartnerNames, partner); return i < 0 ? 0 : i; }

    private static void Tally(RunResult r, bool flagged, bool truth)
    { if (flagged && truth) r.TP++; else if (flagged) r.FP++; else if (truth) r.FN++; else r.TN++; }
    private static double Pct(int a, int b) => b == 0 ? 0 : 100.0 * a / b;
}
