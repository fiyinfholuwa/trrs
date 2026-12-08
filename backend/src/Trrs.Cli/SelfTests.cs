using Trrs.Core;

/// <summary>Unit-level self-tests of the rules, the ledger and reconciliation. Run with: dotnet run -- selftest</summary>
static class SelfTests
{
    static int _pass, _fail, _n;
    static void Check(string name, bool ok)
    {
        _n++;
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"{_n,2}. {(ok ? "PASS" : "FAIL")}  {name}");
    }

    public static int Run()
    {
        var s = new EngineSettings();
        var eng = new RuleEngine(RuleCatalogue.Default(), s);
        var t0 = new DateTime(2026, 3, 2, 10, 0, 0);
        Transaction P() => new() { Id = 1, Reference = "NIP1", IdempotencyKey = "k1", AmountKobo = 100, CreatedAt = t0, Status = TxStatus.Pending, Debited = true };
        string? Fire(Transaction t, DateTime now, bool rev = false) => eng.FirstMatch(eng.Facts(t, now, rev))?.Code;

        // Recovery rules R1-R4
        var t = P(); Check("Pending 4 minutes: no rule fires", Fire(t, t0.AddMinutes(4)) is null);
        Check("Pending 5 minutes: R1 re-query", Fire(t, t0.AddMinutes(5)) == "R1");
        t.LastPartnerStatus = PartnerStatus.Success; Check("Partner answered SUCCESS: R2", Fire(t, t0.AddMinutes(6)) == "R2");
        t = P(); t.LastPartnerStatus = PartnerStatus.Failed; t.ConsecutiveFailed = 1; t.FirstFailedAt = t0.AddMinutes(5); t.LastFailedAt = t0.AddMinutes(5); t.RequeryCount = 1; t.LastRequeryAt = t0.AddMinutes(5);
        Check("One FAILED answer: R3 does not fire", Fire(t, t0.AddMinutes(6)) != "R3");
        t.ConsecutiveFailed = 2; t.LastRequeryAt = t0.AddMinutes(25); t.LastFailedAt = t0.AddMinutes(25);
        Check("Two FAILED answers 20 minutes apart: R3 reverses", Fire(t, t0.AddMinutes(25)) == "R3");
        var tt = P(); tt.LastPartnerStatus = PartnerStatus.Failed; tt.ConsecutiveFailed = 2; tt.FirstFailedAt = t0.AddMinutes(5); tt.LastFailedAt = t0.AddMinutes(15); tt.LastRequeryAt = t0.AddMinutes(35);
        Check("Two FAILED answers 10 minutes apart, then a timeout: R3 does not fire", Fire(tt, t0.AddMinutes(35)) != "R3");
        Check("Two FAILED answers, reversal already exists: R3 does not fire", Fire(t, t0.AddMinutes(25), rev: true) != "R3");
        t = P(); t.RequeryCount = 3; t.LastRequeryAt = t0.AddMinutes(35); t.LastPartnerStatus = PartnerStatus.Pending; t.DetectedAt = t0.AddMinutes(5);
        Check("Budget used, under one interval since last query: no rule fires", Fire(t, t0.AddMinutes(40)) is null);
        Check("Budget used, interval elapsed, no final answer: R4 escalates", Fire(t, t0.AddMinutes(80)) == "R4");
        t = P(); t.DetectedAt = t0; t.RequeryCount = 1; t.LastRequeryAt = t0.AddMinutes(1430);
        Check("Open for more than 24 hours: R4 escalates", Fire(t, t0.AddMinutes(1441)) == "R4");

        // Idempotent ledger
        var ledger = new Ledger(); var tx = P();
        Check("First reversal is applied", ledger.Reverse(tx));
        Check("Second reversal with the same key is rejected (one effect only)", !ledger.Reverse(tx) && ledger.ReversalEffects[1] == 1);

        // Reconciliation R5-R8
        var q = new ExceptionQueue(); var recon = new ReconciliationService(q, new AuditLog(), true);
        var a = new Transaction { Id = 1, Reference = "NIP1", Status = TxStatus.Success, AmountKobo = 100 };
        var b = new Transaction { Id = 2, Reference = "NIP2", Status = TxStatus.Success, AmountKobo = 100 };
        var c = new Transaction { Id = 3, Reference = "NIP3", Status = TxStatus.Success, AmountKobo = 100 };
        var d = new Transaction { Id = 4, Reference = "NIP4", Status = TxStatus.Reversed, AmountKobo = 100 };
        var parts = new List<PartnerRecord> {
            new() { Reference = "'nip1 ", AmountKobo = 100, Status = PartnerStatus.Success },
            new() { Reference = "NIP2", AmountKobo = 150, Status = PartnerStatus.Success },
            new() { Reference = "NIP9", AmountKobo = 100, Status = PartnerStatus.Success } };
        var sum = recon.Run(new DateOnly(2026, 3, 2), new[] { a, b, c, d }, parts, t0);
        Check("Partner reference \" 'nip1 \" matches internal NIP1 after normalisation (R5)", a.Reconciled);
        Check("Amount differs: mismatch exception, transaction blocked (R8)", b.Blocked && sum.Mismatched == 1);
        Check("Internal SUCCESS absent from partner file: flagged missing (R6)", c.MissingAtPartner && sum.Missing == 1);
        Check("Internal REVERSED absent from partner file: consistent (R5a)", d.Reconciled && sum.MatchedAbsent == 1);
        Check("Partner record with no internal match: orphan exception (R7)", sum.Orphans == 1 && q.Cases.Any(x => x.RuleCode == "R7"));

        // Gateway fees and tolerance (net settlement)
        var card = GatewayProfile.Distinct().First(g => g.Channel == "Card");
        long gross = 1_234_567;   // ₦12,345.67
        long expected = card.ExpectedSettlement(gross), reported = card.ReportedSettlement(gross);
        Check("Card fee: 1.5% of ₦12,345.67 = ₦185.19 deducted", gross - expected == 18_519);
        Check("Partner rounds its fee to the naira: report differs by less than 50 kobo", Math.Abs(reported - expected) <= 50 && reported != expected);
        Check("Fee cap applies: ₦1,000,000 card payment pays at most ₦2,000", card.Fee(100_000_000) == 200_000);
        var cardTx = new Transaction { Id = 5, Reference = "CRD1", Channel = Channel.Card, Status = TxStatus.Success, AmountKobo = gross };
        var cardRec = new List<PartnerRecord> { new() { Reference = "CRD1", AmountKobo = reported, Status = PartnerStatus.Success } };
        var exact = new ReconciliationService(new ExceptionQueue(), new AuditLog(), true, x => card.ExpectedSettlement(x.AmountKobo), 0);
        Check("Fee-aware, zero tolerance: rounding difference is flagged as a mismatch", exact.Run(new DateOnly(2026, 3, 2), new[] { cardTx }, cardRec, t0).Mismatched == 1);
        cardTx = new Transaction { Id = 5, Reference = "CRD1", Channel = Channel.Card, Status = TxStatus.Success, AmountKobo = gross };
        var tolerant = new ReconciliationService(new ExceptionQueue(), new AuditLog(), true, x => card.ExpectedSettlement(x.AmountKobo), 100);
        Check("Fee-aware, ₦1 tolerance: net settlement matches (R5)", tolerant.Run(new DateOnly(2026, 3, 2), new[] { cardTx }, cardRec, t0).Matched == 1);
        cardTx = new Transaction { Id = 5, Reference = "CRD1", Channel = Channel.Card, Status = TxStatus.Success, AmountKobo = gross };
        var unaware = new ReconciliationService(new ExceptionQueue(), new AuditLog(), true, null, 100);
        Check("Fee-unaware matching: net settlement is flagged as a mismatch", unaware.Run(new DateOnly(2026, 3, 2), new[] { cardTx }, cardRec, t0).Mismatched == 1);

        // Rule validation (administrator edits)
        var bad = new Rule { Code = "R9", Action = "REVERSE", Conditions = { new Condition { Fact = "nonsense", Op = "eq", Value = System.Text.Json.JsonDocument.Parse("true").RootElement } } };
        Check("Rule with an unknown fact is rejected on save", RuleCatalogue.Validate(bad).Count > 0);

        Console.WriteLine($"Self-tests: {_pass} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }
}
