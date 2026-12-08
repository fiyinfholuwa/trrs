namespace Trrs.Core;

public enum Channel { Transfer, Card, Pos, Wallet }
public enum TxStatus { Pending, Success, Failed, Reversed }
public enum PartnerStatus { None, Pending, Success, Failed, Timeout }

/// <summary>Ground-truth scenario attached by the data generator. The engine never reads it;
/// it is used only by the evaluator to score decisions.</summary>
public enum Scenario
{
    Clean,
    PendingThenSuccess,
    DebitedFailed,
    MissingSettledLate,
    MissingActuallyFailed,
    Mismatch,
    NeverConfirmed,
    Orphan
}

public enum ExceptionType { UnknownStatus, Mismatch, Orphan }
public enum Priority { Medium, High }

public sealed class Transaction
{
    public long Id { get; init; }
    public string Reference { get; init; } = "";
    public string IdempotencyKey { get; init; } = "";
    public Channel Channel { get; init; }
    public long AmountKobo { get; set; }
    public TxStatus Status { get; set; }
    public bool Debited { get; set; }
    public DateTime CreatedAt { get; init; }

    // Working state used by the rules
    public int RequeryCount { get; set; }
    public DateTime? LastRequeryAt { get; set; }
    public PartnerStatus LastPartnerStatus { get; set; } = PartnerStatus.None;
    public int ConsecutiveFailed { get; set; }
    public DateTime? FirstFailedAt { get; set; }
    public DateTime? LastFailedAt { get; set; }
    public bool MissingAtPartner { get; set; }   // set by reconciliation (R6)
    public bool Reconciled { get; set; }
    public bool Escalated { get; set; }
    public bool Blocked { get; set; }
    public DateTime? DetectedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolvedBy { get; set; }

    /// <summary>True while the scheduler should keep working on the transaction.</summary>
    public bool IsOpen => !Escalated && !Blocked && ResolvedAt is null &&
                          (Status == TxStatus.Pending || MissingAtPartner);

    // Ground truth (evaluator only)
    public Scenario TruthScenario { get; init; }

    /// <summary>A fresh copy with the working state cleared, so one stored dataset can be replayed under many parameter sets.</summary>
    public Transaction FreshCopy() => new()
    {
        Id = Id, Reference = Reference, IdempotencyKey = IdempotencyKey, Channel = Channel, AmountKobo = AmountKobo,
        Status = Status, Debited = Debited, CreatedAt = CreatedAt, TruthScenario = TruthScenario
    };
}

/// <summary>What the partner really knows about a reference, and from when. Used only by the mock gateway.</summary>
public sealed class GatewayTruth
{
    public PartnerStatus Final { get; init; }
    public DateTime KnownAt { get; init; }
    public bool NeverConfirmed { get; init; }
    public DateTime? TransientFailedUntil { get; init; } // answers FAILED before this time, then the final status
    public DateTime CreatedAt { get; init; }              // when the transaction was made (delays are measured from here)
    public Channel Channel { get; init; }                  // which gateway answers for this reference
}

public sealed class PartnerRecord
{
    public string Partner { get; init; } = "";
    public string Reference { get; init; } = "";
    public long AmountKobo { get; init; }
    public PartnerStatus Status { get; init; }
    public DateOnly SettlementDate { get; init; }
    // Ground truth (evaluator only): id of the internal transaction, or null for a true orphan.
    public long? TruthTxId { get; init; }
    public long Id { get; init; }
    public bool LateDelivery { get; init; } // delivered in the T+2 file
}

public sealed class ExceptionCase
{
    public long Id { get; init; }
    public long? TransactionId { get; init; }
    public string? PartnerReference { get; init; }
    public ExceptionType Type { get; init; }
    public Priority Priority { get; init; }
    public string RuleCode { get; init; } = "";
    public DateTime RaisedAt { get; init; }
    public string Evidence { get; init; } = "";
}

public sealed record AuditEntry(DateTime At, string Actor, string Action, long? TransactionId, string Detail);
