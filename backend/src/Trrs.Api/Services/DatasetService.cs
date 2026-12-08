using System.Diagnostics;
using MySqlConnector;
using Trrs.Api.Data;
using Trrs.Core;

namespace Trrs.Api.Services;

/// <summary>Generates datasets into MySQL and loads them back for replay. The most recently used dataset is
/// kept in memory so a sweep of many runs reads it from the database only once.</summary>
public sealed class DatasetService
{
    private readonly Db _db; private readonly BulkWriter _bulk; private readonly ILogger<DatasetService> _log;
    private readonly object _cacheLock = new();
    private (int id, Dataset data)? _cache;

    public DatasetService(Db db, BulkWriter bulk, ILogger<DatasetService> log) { _db = db; _bulk = bulk; _log = log; }

    static readonly string[] TxCols =
    { "dataset_id", "id", "reference", "idempotency_key", "channel", "amount_kobo", "status", "debited", "created_at",
      "truth_scenario", "truth_final", "truth_known_at", "truth_never_confirmed", "truth_transient_until" };
    static readonly string[] PrCols =
    { "dataset_id", "id", "partner", "reference", "amount_kobo", "status", "settlement_date", "late_delivery", "truth_tx_id" };

    public async Task GenerateAsync(int datasetId, DatasetConditions c, JobContext job)
    {
        await _db.ExecAsync("UPDATE datasets SET status='generating' WHERE id=@datasetId", new { datasetId });
        var sw = Stopwatch.StartNew();
        var d = DataGenerator.Generate(c, p => job.Report(p * 0.2, $"Generating records ({p:P0})"));
        long genMs = sw.ElapsedMilliseconds;
        job.Report(0.2, $"Generated {d.Transactions.Count:N0} transactions and {d.Partner.Count:N0} partner records; writing to MySQL", true);
        await WriteAsync(datasetId, d, genMs, job);
    }

    /// <summary>Stores a dataset that was uploaded as CSV files (already parsed and validated).</summary>
    public async Task ImportAsync(int datasetId, Dataset d, JobContext job)
    {
        await _db.ExecAsync("UPDATE datasets SET status='generating' WHERE id=@datasetId", new { datasetId });
        job.Report(0.2, $"Importing {d.Transactions.Count:N0} transactions and {d.Partner.Count:N0} partner records", true);
        await WriteAsync(datasetId, d, 0, job);
    }

    private async Task WriteAsync(int datasetId, Dataset d, long genMs, JobContext job)
    {
        var sw = Stopwatch.StartNew();
        int total = d.Transactions.Count + d.Partner.Count;
        await _bulk.WriteAsync("transactions", TxCols, d.Transactions.Select(t =>
        {
            var g = d.Truth[t.Reference];
            return new object?[] { datasetId, t.Id, t.Reference, t.IdempotencyKey, t.Channel.ToString(), t.AmountKobo, t.Status.ToString(), t.Debited,
                t.CreatedAt, t.TruthScenario.ToString(), g.NeverConfirmed ? "Pending" : g.Final.ToString(),
                g.NeverConfirmed ? null : g.KnownAt, g.NeverConfirmed, g.TransientFailedUntil };
        }), n => job.Report(0.2 + 0.8 * n / total, $"Writing transactions ({n:N0} of {d.Transactions.Count:N0})"));

        await _bulk.WriteAsync("partner_records", PrCols, d.Partner.Select(p => new object?[]
        { datasetId, p.Id, p.Partner, p.Reference, p.AmountKobo, p.Status.ToString(), p.SettlementDate, p.LateDelivery, p.TruthTxId }),
            n => job.Report(0.2 + 0.8 * (d.Transactions.Count + n) / total, $"Writing partner records ({n:N0} of {d.Partner.Count:N0})"));
        long writeMs = sw.ElapsedMilliseconds;

        var counts = d.Transactions.GroupBy(t => t.TruthScenario.ToString()).ToDictionary(g => g.Key, g => g.Count());
        counts["Orphan"] = d.Partner.Count(p => p.TruthTxId is null);
        await _db.ExecAsync("""
            UPDATE datasets SET status='ready', error=NULL, tx_count=@tx, partner_count=@pr, scenario_counts=@sc, generate_ms=@g, write_ms=@w WHERE id=@id
            """, new { tx = d.Transactions.Count, pr = d.Partner.Count, sc = Json.Write(counts), g = genMs, w = writeMs, id = datasetId });
        job.Report(1, $"Ready: {total:N0} rows written in {writeMs / 1000.0:F1} s using {_bulk.LastMethod}", true);
        d.Partner.Sort((a, b) => a.Id.CompareTo(b.Id)); // same order as a load from MySQL
        lock (_cacheLock) _cache = (datasetId, d);
    }

    public async Task<(Dataset data, long ms, bool cached)> LoadAsync(int datasetId, JobContext? job = null)
    {
        lock (_cacheLock) if (_cache is { } c && c.id == datasetId) return (c.data, 0, true);
        var sw = Stopwatch.StartNew();
        var d = new Dataset();
        var condJson = await _db.ScalarAsync<string>("SELECT conditions_json FROM datasets WHERE id=@datasetId", new { datasetId });
        if (condJson is not null)
        {
            var cond = Json.Read<DatasetConditions>(condJson);
            d.Gateways = DataGenerator.GatewayArray(cond.Gateways);
            d.Day = cond.StartDay();
        }
        await using var conn = await _db.OpenAsync();
        long expected = await _db.ScalarAsync<long>("SELECT tx_count + partner_count FROM datasets WHERE id=@datasetId", new { datasetId });
        long read = 0;
        await using (var cmd = Db.Cmd(conn, """
            SELECT id, reference, idempotency_key, channel, amount_kobo, status, debited, created_at, truth_scenario,
                   truth_final, truth_known_at, truth_never_confirmed, truth_transient_until
            FROM transactions WHERE dataset_id=@datasetId ORDER BY id
            """, new { datasetId }))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                var t = new Transaction
                {
                    Id = r.GetInt32(0), Reference = r.GetString(1), IdempotencyKey = r.GetString(2),
                    Channel = Enum.Parse<Channel>(r.GetString(3)), AmountKobo = r.GetInt64(4), Status = Enum.Parse<TxStatus>(r.GetString(5)),
                    Debited = r.GetBoolean(6), CreatedAt = r.GetDateTime(7), TruthScenario = Enum.Parse<Scenario>(r.GetString(8))
                };
                d.Transactions.Add(t);
                bool never = r.GetBoolean(11);
                d.Truth[t.Reference] = new GatewayTruth
                {
                    Final = Enum.Parse<PartnerStatus>(r.GetString(9)), NeverConfirmed = never,
                    KnownAt = r.IsDBNull(10) ? DateTime.MaxValue : r.GetDateTime(10),
                    TransientFailedUntil = r.IsDBNull(12) ? null : r.GetDateTime(12), CreatedAt = t.CreatedAt, Channel = t.Channel
                };
                if (++read % 50_000 == 0) job?.Report(0.25 * read / Math.Max(1, expected), $"Loading dataset ({read:N0} rows)");
            }
        await using (var cmd = Db.Cmd(conn, """
            SELECT id, partner, reference, amount_kobo, status, settlement_date, late_delivery, truth_tx_id
            FROM partner_records WHERE dataset_id=@datasetId ORDER BY id
            """, new { datasetId }))
        await using (var r = await cmd.ExecuteReaderAsync())
            while (await r.ReadAsync())
            {
                d.Partner.Add(new PartnerRecord
                {
                    Id = r.GetInt32(0), Partner = r.GetString(1), Reference = r.GetString(2), AmountKobo = r.GetInt64(3),
                    Status = Enum.Parse<PartnerStatus>(r.GetString(4)), SettlementDate = DateOnly.FromDateTime(r.GetDateTime(5)),
                    LateDelivery = r.GetBoolean(6), TruthTxId = r.IsDBNull(7) ? null : r.GetInt32(7)
                });
                if (++read % 50_000 == 0) job?.Report(0.25 * read / Math.Max(1, expected), $"Loading dataset ({read:N0} rows)");
            }
        lock (_cacheLock) _cache = (datasetId, d);
        return (d, sw.ElapsedMilliseconds, false);
    }

    public void Evict(int datasetId) { lock (_cacheLock) if (_cache?.id == datasetId) _cache = null; }

    /// <summary>Deletes a dataset and everything produced from it, in chunks so the server stays responsive.</summary>
    public async Task DeleteAsync(int datasetId, JobContext job)
    {
        Evict(datasetId);
        await _db.ExecAsync("UPDATE datasets SET status='deleting' WHERE id=@datasetId", new { datasetId });
        var runs = (await _db.RowsAsync("SELECT id FROM experiment_runs WHERE dataset_id=@datasetId", new { datasetId }))
                   .Select(r => Convert.ToInt32(r["id"])).ToList();
        foreach (var runId in runs) await RunService.DeleteRunDataAsync(_db, runId);
        await _db.ExecAsync("DELETE FROM experiment_runs WHERE dataset_id=@datasetId", new { datasetId });
        foreach (var table in new[] { "transactions", "partner_records" })
        {
            int n;
            do { n = await _db.ExecAsync($"DELETE FROM {table} WHERE dataset_id=@datasetId LIMIT 50000", new { datasetId }); job.Report(0.5, $"Deleting {table}"); }
            while (n > 0);
        }
        await _db.ExecAsync("DELETE FROM datasets WHERE id=@datasetId", new { datasetId });
    }
}
