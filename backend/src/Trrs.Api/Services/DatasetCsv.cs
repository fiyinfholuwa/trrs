using System.Globalization;
using System.Text;
using Trrs.Core;

namespace Trrs.Api.Services;

/// <summary>CSV format for labelled datasets: two files, one for the internal ledger (transactions) and one for the
/// partner settlement file. Used to download samples and to import datasets prepared outside TRRS.</summary>
public static class DatasetCsv
{
    public static readonly string[] TxHeader =
    { "id", "reference", "idempotency_key", "channel", "amount_kobo", "status", "debited", "created_at",
      "truth_scenario", "truth_final", "truth_known_at", "truth_never_confirmed", "truth_transient_until" };
    public static readonly string[] PrHeader =
    { "id", "partner", "reference", "amount_kobo", "status", "settlement_date", "late_delivery", "truth_tx_id" };

    static readonly string[] TxRequired = { "id", "reference", "channel", "amount_kobo", "status", "created_at", "truth_scenario", "truth_final" };
    static readonly string[] PrRequired = { "id", "partner", "reference", "amount_kobo", "status" };

    const string Dt = "yyyy-MM-dd HH:mm:ss";
    const int MaxErrors = 12;

    // ---------------- writing ----------------

    public static byte[] WriteTransactions(Dataset d)
    {
        var sb = new StringBuilder().AppendJoin(',', TxHeader).Append('\n');
        foreach (var t in d.Transactions)
        {
            var g = d.Truth[t.Reference];
            sb.Append(t.Id).Append(',').Append(Esc(t.Reference)).Append(',').Append(t.IdempotencyKey).Append(',')
              .Append(t.Channel).Append(',').Append(t.AmountKobo).Append(',').Append(t.Status).Append(',')
              .Append(t.Debited ? "true" : "false").Append(',').Append(t.CreatedAt.ToString(Dt, CultureInfo.InvariantCulture)).Append(',')
              .Append(t.TruthScenario).Append(',').Append(g.NeverConfirmed ? "Pending" : g.Final.ToString()).Append(',')
              .Append(g.NeverConfirmed ? "" : g.KnownAt.ToString(Dt, CultureInfo.InvariantCulture)).Append(',')
              .Append(g.NeverConfirmed ? "true" : "false").Append(',')
              .Append(g.TransientFailedUntil?.ToString(Dt, CultureInfo.InvariantCulture) ?? "").Append('\n');
        }
        return Utf8(sb);
    }

    public static byte[] WritePartner(Dataset d)
    {
        var sb = new StringBuilder().AppendJoin(',', PrHeader).Append('\n');
        foreach (var p in d.Partner.OrderBy(p => p.Id))
            sb.Append(p.Id).Append(',').Append(Esc(p.Partner)).Append(',').Append(Esc(p.Reference)).Append(',')
              .Append(p.AmountKobo).Append(',').Append(p.Status).Append(',')
              .Append(p.SettlementDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
              .Append(p.LateDelivery ? "true" : "false").Append(',').Append(p.TruthTxId?.ToString() ?? "").Append('\n');
        return Utf8(sb);
    }

    static byte[] Utf8(StringBuilder sb) => Encoding.UTF8.GetBytes(sb.ToString());
    static string Esc(string s) => s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 || s != s.Trim() ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    // ---------------- reading ----------------

    /// <summary>Parses both files into a dataset. Throws ArgumentException listing the first problems found.</summary>
    public static Dataset Read(Stream transactions, Stream partner)
    {
        var d = new Dataset();
        var errors = new List<string>();
        var ids = new HashSet<long>();
        var txDay = new Dictionary<long, DateOnly>();

        foreach (var (row, line) in Rows(transactions, "transactions", TxRequired, errors))
        {
            if (errors.Count >= MaxErrors) break;
            string where = $"transactions line {line}";
            try
            {
                long id = Long(row, "id");
                if (id <= 0 || id > int.MaxValue) throw new FormatException("id must be a positive whole number");
                if (!ids.Add(id)) throw new FormatException($"id {id} appears more than once");
                string reference = Str(row, "reference");
                if (reference.Length is 0 or > 40) throw new FormatException("reference must be 1–40 characters");
                if (d.Truth.ContainsKey(reference)) throw new FormatException($"reference {reference} appears more than once");
                var created = Date(row, "created_at") ?? throw new FormatException("created_at is empty");
                if (created.Year < 2000 || created.Year > 2100) throw new FormatException("created_at must be a real date (year 2000–2100)");
                var channel = En<Channel>(row, "channel");
                bool never = Bool(row, "truth_never_confirmed") ?? false;
                var final = En<PartnerStatus>(row, "truth_final");
                string key = Opt(row, "idempotency_key") ?? Guid.NewGuid().ToString("N");
                if (key.Length != 32) throw new FormatException("idempotency_key must be 32 characters (or leave it empty)");
                long amount = Long(row, "amount_kobo");
                if (amount <= 0) throw new FormatException("amount_kobo must be positive");

                var t = new Transaction
                {
                    Id = id, Reference = reference, IdempotencyKey = key, Channel = channel, AmountKobo = amount,
                    Status = En<TxStatus>(row, "status"), Debited = Bool(row, "debited") ?? true, CreatedAt = created,
                    TruthScenario = En<Scenario>(row, "truth_scenario")
                };
                d.Transactions.Add(t);
                txDay[id] = DateOnly.FromDateTime(created);
                d.Truth[reference] = new GatewayTruth
                {
                    Final = never ? PartnerStatus.Pending : final, NeverConfirmed = never,
                    KnownAt = never ? DateTime.MaxValue : Date(row, "truth_known_at") ?? created,
                    TransientFailedUntil = Date(row, "truth_transient_until"), CreatedAt = created, Channel = channel
                };
            }
            catch (FormatException ex) { errors.Add($"{where}: {ex.Message}"); }
        }

        var pids = new HashSet<long>();
        foreach (var (row, line) in Rows(partner, "partner", PrRequired, errors))
        {
            if (errors.Count >= MaxErrors) break;
            try
            {
                long id = Long(row, "id");
                if (id <= 0 || id > int.MaxValue) throw new FormatException("id must be a positive whole number");
                if (!pids.Add(id)) throw new FormatException($"id {id} appears more than once");
                string reference = Str(row, "reference");
                if (reference.Length is 0 or > 48) throw new FormatException("reference must be 1–48 characters");
                string? txId = Opt(row, "truth_tx_id");
                long? truthTx = txId is null ? null : long.TryParse(txId, out var v) ? v : throw new FormatException("truth_tx_id must be a transaction id or empty");
                if (truthTx is { } tid && !ids.Contains(tid)) throw new FormatException($"truth_tx_id {tid} is not an id in the transactions file");
                var settle = Opt(row, "settlement_date") is { } s
                    ? DateOnly.TryParse(s, CultureInfo.InvariantCulture, out var sd) ? sd : throw new FormatException("settlement_date must be yyyy-MM-dd")
                    : truthTx is { } lt ? txDay[lt] : DateOnly.MinValue; // orphan without a date: first business day, set below
                d.Partner.Add(new PartnerRecord
                {
                    Id = id, Partner = Str(row, "partner"), Reference = reference, AmountKobo = Long(row, "amount_kobo"),
                    Status = En<PartnerStatus>(row, "status"), SettlementDate = settle, LateDelivery = Bool(row, "late_delivery") ?? false,
                    TruthTxId = truthTx
                });
            }
            catch (FormatException ex) { errors.Add($"partner line {line}: {ex.Message}"); }
        }

        if (errors.Count == 0 && d.Transactions.Count == 0) errors.Add("the transactions file has no rows");
        if (errors.Count == 0 && d.Transactions.Count > 2_000_000) errors.Add("at most 2,000,000 transactions can be imported");
        if (errors.Count == 0)
        {
            var first = txDay.Values.Min(); var last = txDay.Values.Max();
            int span = last.DayNumber - first.DayNumber + 1;
            if (span > DatasetConditions.MaxDays)
                errors.Add($"transactions run from {first:yyyy-MM-dd} to {last:yyyy-MM-dd} ({span} days); one dataset can cover at most {DatasetConditions.MaxDays} days. Split the data into several uploads.");
            d.Day = first;
        }
        if (errors.Count > 0)
            throw new ArgumentException("The files could not be imported:\n" + string.Join("\n", errors.Take(MaxErrors)) +
                                        (errors.Count >= MaxErrors ? "\n(stopped after the first problems)" : ""));
        d.Transactions.Sort((a, b) => a.Id.CompareTo(b.Id));
        // Orphans uploaded without a settlement date belong to the first business day.
        for (int i = 0; i < d.Partner.Count; i++)
            if (d.Partner[i].SettlementDate == DateOnly.MinValue)
            {
                var p = d.Partner[i];
                d.Partner[i] = new PartnerRecord { Id = p.Id, Partner = p.Partner, Reference = p.Reference, AmountKobo = p.AmountKobo, Status = p.Status,
                    SettlementDate = d.Day, LateDelivery = p.LateDelivery, TruthTxId = p.TruthTxId };
            }
        d.Partner.Sort((a, b) => a.Id.CompareTo(b.Id));
        return d;
    }

    /// <summary>Number of calendar days from the first to the last transaction.</summary>
    public static int DaySpan(Dataset d)
    {
        if (d.Transactions.Count == 0) return 1;
        var days = d.Transactions.Select(t => DateOnly.FromDateTime(t.CreatedAt).DayNumber);
        return days.Max() - days.Min() + 1;
    }

    /// <summary>Yields each data row as column → value, with its 1-based line number.</summary>
    static IEnumerable<(Dictionary<string, string> row, int line)> Rows(Stream s, string file, string[] required, List<string> errors)
    {
        using var reader = new StreamReader(s, Encoding.UTF8, true);
        string? headerLine = reader.ReadLine();
        if (headerLine is null) { errors.Add($"{file} file is empty"); yield break; }
        var header = Split(headerLine).Select(h => h.Trim().ToLowerInvariant()).ToArray();
        var missing = required.Where(r => !header.Contains(r)).ToList();
        if (missing.Count > 0) { errors.Add($"{file} file is missing column(s): {string.Join(", ", missing)}"); yield break; }
        int line = 1;
        string? l;
        while ((l = reader.ReadLine()) is not null)
        {
            line++;
            if (string.IsNullOrWhiteSpace(l)) continue;
            var cells = Split(l);
            if (cells.Count != header.Length) { errors.Add($"{file} line {line}: expected {header.Length} values, found {cells.Count}"); if (errors.Count >= MaxErrors) yield break; continue; }
            var row = new Dictionary<string, string>(header.Length);
            for (int i = 0; i < header.Length; i++) row[header[i]] = cells[i];
            yield return (row, line);
        }
    }

    /// <summary>Splits one CSV line; supports "quoted, values" and "" escapes.</summary>
    static List<string> Split(string line)
    {
        var cells = new List<string>(); var sb = new StringBuilder(); bool q = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (q)
            {
                if (c == '"') { if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else q = false; }
                else sb.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        cells.Add(sb.ToString());
        return cells;
    }

    static string? Opt(Dictionary<string, string> r, string k) => r.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
    static string Str(Dictionary<string, string> r, string k) => Opt(r, k) ?? throw new FormatException($"{k} is empty");
    static long Long(Dictionary<string, string> r, string k) =>
        long.TryParse(Str(r, k).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : throw new FormatException($"{k} must be a whole number");
    static bool? Bool(Dictionary<string, string> r, string k) => Opt(r, k)?.Trim().ToLowerInvariant() switch
    {
        null => null, "1" or "true" or "yes" => true, "0" or "false" or "no" => false,
        _ => throw new FormatException($"{k} must be true/false or 1/0")
    };
    static DateTime? Date(Dictionary<string, string> r, string k) => Opt(r, k) is { } s
        ? DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var v) ? v : throw new FormatException($"{k} must be a date-time like 2026-03-02 14:05:00")
        : null;
    static T En<T>(Dictionary<string, string> r, string k) where T : struct, Enum =>
        Enum.TryParse<T>(Str(r, k).Trim(), true, out var v) && Enum.IsDefined(v) ? v
            : throw new FormatException($"{k} must be one of {string.Join(", ", Enum.GetNames<T>())}");
}
