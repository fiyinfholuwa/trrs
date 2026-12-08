namespace Trrs.Core;

/// <summary>Carries out the action chosen by the rule engine (recovery service + exception queue).</summary>
public sealed class RecoveryService
{
    private readonly MockGateway _gw; private readonly Ledger _ledger; private readonly AuditLog _audit;
    private readonly ExceptionQueue _queue; private readonly Random _rng; private readonly double _lostAckRate;

    public RecoveryService(MockGateway gw, Ledger ledger, AuditLog audit, ExceptionQueue queue, int seed, double lostAckRate)
    { _gw = gw; _ledger = ledger; _audit = audit; _queue = queue; _rng = new Random(seed + 7); _lostAckRate = lostAckRate; }

    /// <summary>Every state-changing action, with its idempotency key, for the recovery_actions table.</summary>
    public List<RecoveryAction> Actions { get; } = new();

    public void Execute(Rule rule, Transaction t, DateTime now)
    {
        t.DetectedAt ??= now;
        switch (rule.Action)
        {
            case "REQUERY":
                var st = _gw.Query(t.Reference, now);
                t.RequeryCount++; t.LastRequeryAt = now;
                if (st == PartnerStatus.Timeout) { _audit.Write(now, "system", "TSQ_TIMEOUT", t.Id, rule.Code); return; }
                if (st == PartnerStatus.Failed) { t.ConsecutiveFailed++; t.FirstFailedAt ??= now; t.LastFailedAt = now; }
                else { t.ConsecutiveFailed = 0; t.FirstFailedAt = null; t.LastFailedAt = null; }
                t.LastPartnerStatus = st;
                _audit.Write(now, "system", "TSQ", t.Id, $"{rule.Code} partner={st}");
                break;
            case "MARK_SUCCESS":
                t.Status = TxStatus.Success; t.MissingAtPartner = false;
                Actions.Add(new(t.Id, "MARK_SUCCESS", rule.Code, "OK:" + t.IdempotencyKey, now));
                Resolve(t, now, rule.Code, "MARK_SUCCESS");
                break;
            case "REVERSE":
                _ledger.Reverse(t);
                // Simulate a lost acknowledgement: the worker retries the same posting.
                if (_rng.NextDouble() < _lostAckRate) _ledger.Reverse(t);
                Actions.Add(new(t.Id, "REVERSE", rule.Code, "REV:" + t.IdempotencyKey, now));
                t.Status = TxStatus.Reversed; t.Debited = false; t.MissingAtPartner = false;
                Resolve(t, now, rule.Code, "REVERSE");
                break;
            case "ESCALATE_UNKNOWN":
                t.Escalated = true;
                _queue.Raise(t.Id, null, ExceptionType.UnknownStatus, Priority.Medium, rule.Code, now,
                    $"requeries={t.RequeryCount}; last={t.LastPartnerStatus}");
                _audit.Write(now, "system", "ESCALATE", t.Id, rule.Code);
                break;
        }
    }

    private void Resolve(Transaction t, DateTime now, string code, string action)
    {
        t.ResolvedAt = now; t.ResolvedBy = code;
        _audit.Write(now, "system", action, t.Id, code);
    }
}

public sealed record RecoveryAction(long TransactionId, string Action, string RuleCode, string IdempotencyKey, DateTime At);

public sealed class ExceptionQueue
{
    public List<ExceptionCase> Cases { get; } = new();
    public void Raise(long? txId, string? partnerRef, ExceptionType type, Priority p, string code, DateTime at, string evidence) =>
        Cases.Add(new ExceptionCase { Id = Cases.Count + 1, TransactionId = txId, PartnerReference = partnerRef,
                                      Type = type, Priority = p, RuleCode = code, RaisedAt = at, Evidence = evidence });
}

public sealed class ReconciliationSummary
{
    public DateOnly SettlementDate { get; init; }
    public int Total, Matched, MatchedAbsent, Mismatched, Missing, Orphans, PendingExcluded, CarriedForward;
    public HashSet<long> FlaggedInternal { get; } = new();
    public HashSet<long> CheckedInternal { get; } = new();
    public Dictionary<long, TxStatus> StatusAtRecon { get; } = new();
    public List<PartnerRecord> UnmatchedPartner { get; } = new();

    /// <summary>Merges one business day's reconciliation into this running total.</summary>
    public void Add(ReconciliationSummary d)
    {
        Total += d.Total; Matched += d.Matched; MatchedAbsent += d.MatchedAbsent; Mismatched += d.Mismatched; Missing += d.Missing;
        Orphans += d.Orphans; PendingExcluded += d.PendingExcluded; CarriedForward += d.CarriedForward;
        FlaggedInternal.UnionWith(d.FlaggedInternal); CheckedInternal.UnionWith(d.CheckedInternal);
        foreach (var (k, v) in d.StatusAtRecon) StatusAtRecon[k] = v;
        UnmatchedPartner.AddRange(d.UnmatchedPartner);
    }
}

/// <summary>Hash-map reconciliation of internal ledger against a partner settlement file (rules R5-R8).</summary>
public sealed class ReconciliationService
{
    private readonly ExceptionQueue _queue; private readonly AuditLog _audit; private readonly bool _normalise;
    private readonly Func<Transaction, long> _expected; private readonly long _tolerance;
    public ReconciliationService(ExceptionQueue q, AuditLog a, bool normalise, Func<Transaction, long>? expectedAmount = null, long toleranceKobo = 0)
    { _queue = q; _audit = a; _normalise = normalise; _expected = expectedAmount ?? (t => t.AmountKobo); _tolerance = Math.Max(0, toleranceKobo); }

    public string Key(string reference) =>
        _normalise ? reference.Trim().TrimStart('\'').Trim().ToUpperInvariant() : reference;

    public ReconciliationSummary Run(DateOnly date, IEnumerable<Transaction> internalTx, IEnumerable<PartnerRecord> partner, DateTime now)
    {
        var s = new ReconciliationSummary { SettlementDate = date };
        var map = new Dictionary<string, PartnerRecord>();
        foreach (var p in partner) map[Key(p.Reference)] = p;

        foreach (var t in internalTx)
        {
            if (t.Status == TxStatus.Pending) { s.PendingExcluded++; continue; }
            s.Total++; s.CheckedInternal.Add(t.Id); s.StatusAtRecon[t.Id] = t.Status;
            string k = Key(t.Reference);
            if (map.Remove(k, out var p))
            {
                bool statusAgrees = (t.Status == TxStatus.Success) == (p.Status == PartnerStatus.Success);
                if (Math.Abs(p.AmountKobo - _expected(t)) <= _tolerance && statusAgrees)
                { t.Reconciled = true; s.Matched++; _audit.Write(now, "system", "RECONCILED", t.Id, "R5"); }
                else
                {
                    s.Mismatched++; s.FlaggedInternal.Add(t.Id); t.Blocked = true;
                    _queue.Raise(t.Id, p.Reference, ExceptionType.Mismatch, Priority.High, "R8", now,
                        $"internal={t.Status}/{t.AmountKobo} (expected {_expected(t)}); partner={p.Status}/{p.AmountKobo}");
                }
            }
            else if (t.Status == TxStatus.Success)
            {
                s.Missing++; s.FlaggedInternal.Add(t.Id);
                t.MissingAtPartner = true; t.RequeryCount = 0; t.LastRequeryAt = null;
                t.LastPartnerStatus = PartnerStatus.None; t.ConsecutiveFailed = 0; t.FirstFailedAt = null; t.LastFailedAt = null;
                t.DetectedAt = now;
                _audit.Write(now, "system", "MISSING_AT_PARTNER", t.Id, "R6");
            }
            else { s.MatchedAbsent++; t.Reconciled = true; } // FAILED/REVERSED and absent: consistent
        }
        // Partner records whose internal twin is still pending are carried forward, not treated as orphans.
        var pendingKeys = internalTx.Where(t => t.Status == TxStatus.Pending).Select(t => Key(t.Reference)).ToHashSet();
        foreach (var p in map.Values)
        {
            if (pendingKeys.Contains(Key(p.Reference))) { s.CarriedForward++; continue; }
            s.Orphans++; s.UnmatchedPartner.Add(p);
            _queue.Raise(null, p.Reference, ExceptionType.Orphan, Priority.High, "R7", now, $"partner={p.Status}/{p.AmountKobo}");
        }
        return s;
    }
}
