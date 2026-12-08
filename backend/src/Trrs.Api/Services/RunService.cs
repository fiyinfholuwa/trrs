using System.Diagnostics;
using System.Text.Json;
using Trrs.Api.Data;
using Trrs.Core;

namespace Trrs.Api.Services;

public sealed class RunRequest
{
    public int DatasetId { get; set; }
    public string? Label { get; set; }
    /// <summary>Engine thresholds for this run. Omit to use the stored engine settings.</summary>
    public EngineSettings? Engine { get; set; }
    /// <summary>Gateway and scheduler conditions. Omit to use the dataset's profile defaults.</summary>
    public RuntimeConditions? Runtime { get; set; }
    /// <summary>Rules to use. Omit to use the active rules stored in the rules table.</summary>
    public List<Rule>? Rules { get; set; }
    /// <summary>Write per-transaction outcomes, exceptions, actions and audit entries to MySQL so they can be browsed.</summary>
    public bool PersistOutcome { get; set; } = true;
}

public sealed class SweepRequest
{
    public string? Name { get; set; }
    public int? DatasetId { get; set; }
    /// <summary>A sweepable parameter path (see /api/meta), or "dataset" to compare several datasets.</summary>
    public string Parameter { get; set; } = "";
    public List<JsonElement> Values { get; set; } = new();
    /// <summary>Optional second parameter for a grid sweep.</summary>
    public string? Parameter2 { get; set; }
    public List<JsonElement>? Values2 { get; set; }
    /// <summary>Number of repetitions per point; repetition i uses runtime seed + i.</summary>
    public int Repeats { get; set; } = 1;
    public EngineSettings? Engine { get; set; }
    public RuntimeConditions? Runtime { get; set; }
    public bool PersistOutcome { get; set; }
}

public sealed class RunService
{
    private readonly Db _db; private readonly DatasetService _datasets; private readonly BulkWriter _bulk; private readonly ILogger<RunService> _log;
    public RunService(Db db, DatasetService datasets, BulkWriter bulk, ILogger<RunService> log) { _db = db; _datasets = datasets; _bulk = bulk; _log = log; }

    public async Task<EngineSettings> StoredSettingsAsync() =>
        Json.Read<EngineSettings>(await _db.ScalarAsync<string>("SELECT settings_json FROM engine_settings WHERE id=1") ?? "{}");

    public async Task<List<Rule>> StoredRulesAsync()
    {
        var rows = await _db.RowsAsync("SELECT code, name, priority, conditions_json, action, is_active FROM rules ORDER BY priority");
        return rows.Select(r => new Rule
        {
            Code = (string)r["code"]!, Name = (string)r["name"]!, Priority = Convert.ToInt32(r["priority"]),
            Conditions = JsonSerializer.Deserialize<List<Condition>>(((JsonElement)r["conditionsJson"]!).GetRawText())!,
            Action = (string)r["action"]!, IsActive = Convert.ToBoolean(r["isActive"])
        }).ToList();
    }

    public async Task<RuntimeConditions> DatasetRuntimeAsync(int datasetId)
    {
        var json = await _db.ScalarAsync<string>("SELECT runtime_json FROM datasets WHERE id=@datasetId AND status='ready'", new { datasetId })
                   ?? throw new ArgumentException($"Dataset {datasetId} does not exist or is not ready");
        return Json.Read<RuntimeConditions>(json);
    }

    public async Task<int> CreateRunAsync(int datasetId, string label, EngineSettings engine, RuntimeConditions runtime, List<Rule> rules,
                                          string user, int? sweepId = null, object? sweepValues = null)
    {
        foreach (var r in rules)
        {
            var errs = RuleCatalogue.Validate(r);
            if (errs.Count > 0) throw new ArgumentException($"Rule {r.Code}: {string.Join("; ", errs)}");
        }
        return (int)await _db.InsertAsync("""
            INSERT INTO experiment_runs (dataset_id, sweep_id, label, engine_json, runtime_json, rules_json, sweep_values_json, created_by)
            VALUES (@datasetId, @sweepId, @label, @engine, @runtime, @rules, @sv, @user)
            """, new { datasetId, sweepId, label, engine = Json.Write(engine), runtime = Json.Write(runtime),
                       rules = JsonSerializer.Serialize(rules), sv = sweepValues is null ? null : Json.Write(sweepValues), user });
    }

    /// <summary>Loads the dataset, replays it under the run's parameters, scores it and stores the metrics.</summary>
    public async Task<RunResult> ExecuteAsync(int runId, bool persist, JobContext job, double p0 = 0, double span = 1)
    {
        var row = await _db.RowAsync("SELECT dataset_id, engine_json, runtime_json, rules_json FROM experiment_runs WHERE id=@runId", new { runId })
                  ?? throw new ArgumentException($"Run {runId} not found");
        int datasetId = Convert.ToInt32(row["datasetId"]);
        var engine = Json.Read<EngineSettings>(((JsonElement)row["engineJson"]!).GetRawText());
        var runtime = Json.Read<RuntimeConditions>(((JsonElement)row["runtimeJson"]!).GetRawText());
        var rules = JsonSerializer.Deserialize<List<Rule>>(((JsonElement)row["rulesJson"]!).GetRawText())!;
        await _db.ExecAsync("UPDATE experiment_runs SET status='running' WHERE id=@runId", new { runId });
        try
        {
            var (data, loadMs, cached) = await _datasets.LoadAsync(datasetId, job);
            job.Report(p0 + span * 0.25, cached ? "Dataset in memory; simulating" : $"Loaded dataset in {loadMs / 1000.0:F1} s; simulating", true);

            var sw = Stopwatch.StartNew();
            var sim = new Simulator(data, runtime, engine, rules);
            sim.Run(p => job.Report(p0 + span * (0.25 + 0.5 * p), $"Simulating 72 h of scheduler ticks ({p:P0})"));
            var result = Evaluator.Score(sim);
            long simMs = sw.ElapsedMilliseconds;

            long persistMs = 0;
            if (persist)
            {
                sw.Restart();
                job.Report(p0 + span * 0.8, "Writing outcomes, exceptions and audit trail to MySQL", true);
                await PersistAsync(runId, sim, result, job, p0 + span * 0.8, span * 0.2);
                persistMs = sw.ElapsedMilliseconds;
            }

            await _db.ExecAsync("""
                UPDATE experiment_runs SET status='done', error=NULL, metrics_json=@m, rsr=@rsr, recon_f1=@f1, recon_precision=@p, recon_recall=@r,
                  exception_precision=@ep, prmi=@prmi, mtrt_minutes=@mtrt, wrong_reversals=@wr, exceptions_raised=@ex, status_queries=@q,
                  load_ms=@load, sim_ms=@sim, persist_ms=@pm, persisted=@persisted, finished_at=NOW()
                WHERE id=@runId
                """, new { m = Json.Write(result), rsr = result.RSR, f1 = result.ReconF1, p = result.ReconPrecision, r = result.ReconRecall,
                           ep = result.ExceptionPrecision, prmi = result.PRMI, mtrt = result.MtrtMinutes, wr = result.WrongReversals,
                           ex = result.ExceptionsRaised, q = result.StatusQueries, load = loadMs, sim = simMs, pm = persistMs, persisted = persist, runId });
            return result;
        }
        catch (Exception ex)
        {
            await _db.ExecAsync("UPDATE experiment_runs SET status='failed', error=@e, finished_at=NOW() WHERE id=@runId", new { e = ex.Message, runId });
            throw;
        }
    }

    private async Task PersistAsync(int runId, Simulator sim, RunResult result, JobContext job, double p0, double span)
    {
        await DeleteRunDataAsync(_db, runId);
        bool Touched(Transaction t) => t.DetectedAt is not null || t.Blocked || t.Escalated || t.MissingAtPartner || !t.Reconciled;
        var touched = sim.Transactions.Where(Touched).ToList();
        var touchedIds = touched.Select(t => t.Id).ToHashSet();

        await _bulk.WriteAsync("run_tx_outcomes",
            new[] { "run_id", "tx_id", "final_status", "resolved_by", "requery_count", "last_partner", "escalated", "blocked", "reconciled",
                    "missing_at_partner", "detected_at", "resolved_at", "correct" },
            touched.Select(t => new object?[] { runId, t.Id, t.Status.ToString(), t.ResolvedBy, t.RequeryCount, t.LastPartnerStatus.ToString(),
                t.Escalated, t.Blocked, t.Reconciled, t.MissingAtPartner, t.DetectedAt, t.ResolvedAt, result.CorrectTx.Contains(t.Id) }));
        job.Report(p0 + span * 0.25, $"Saved {touched.Count:N0} transaction outcomes", true);

        await _bulk.WriteAsync("exception_cases",
            new[] { "run_id", "tx_id", "partner_reference", "type", "priority", "rule_code", "raised_at", "evidence", "justified" },
            sim.Queue.Cases.Select(e => new object?[] { runId, e.TransactionId, e.PartnerReference?.Trim(), e.Type.ToString(), e.Priority.ToString(),
                e.RuleCode, e.RaisedAt, JobQueue.Trim(e.Evidence, 255), result.JustifiedCases.Contains(e.Id) }));
        job.Report(p0 + span * 0.45, $"Saved {sim.Queue.Cases.Count:N0} exception cases", true);

        await _bulk.WriteAsync("recovery_actions",
            new[] { "run_id", "tx_id", "action", "rule_code", "idempotency_key", "at" },
            sim.Recovery.Actions.Select(a => new object?[] { runId, a.TransactionId, a.Action, a.RuleCode, a.IdempotencyKey, a.At }));

        var audit = sim.Audit.Entries.Where(a => a.TransactionId is null || touchedIds.Contains(a.TransactionId.Value)).ToList();
        await _bulk.WriteAsync("audit_logs",
            new[] { "run_id", "at", "actor", "action", "tx_id", "detail" },
            audit.Select(a => new object?[] { runId, a.At, a.Actor, a.Action, a.TransactionId, JobQueue.Trim(a.Detail, 255) }),
            n => job.Report(p0 + span * (0.6 + 0.4 * n / Math.Max(1, audit.Count)), $"Saving audit trail ({n:N0} of {audit.Count:N0})"));

        var s = sim.Recon;
        await _db.ExecAsync("""
            INSERT INTO reconciliation_batches (run_id, settlement_date, checked, matched, matched_absent, mismatched, missing, orphans,
              pending_excluded, carried_forward, duration_ms, run_at)
            VALUES (@runId, @d, @c, @m, @ma, @mm, @mi, @o, @pe, @cf, @ms, @at)
            """, new { runId, d = s.SettlementDate.ToDateTime(TimeOnly.MinValue), c = s.Total, m = s.Matched, ma = s.MatchedAbsent, mm = s.Mismatched,
                       mi = s.Missing, o = s.Orphans, pe = s.PendingExcluded, cf = s.CarriedForward, ms = sim.ReconMs, at = sim.ReconAt });
    }

    public static async Task DeleteRunDataAsync(Db db, int runId)
    {
        foreach (var table in new[] { "run_tx_outcomes", "exception_cases", "recovery_actions", "audit_logs", "reconciliation_batches" })
        {
            int n;
            do n = await db.ExecAsync($"DELETE FROM {table} WHERE run_id=@runId LIMIT 50000", new { runId });
            while (n > 0);
        }
    }

    /// <summary>Creates one run per parameter point (times repeats) and returns their ids in order.</summary>
    public async Task<(int sweepId, List<int> runIds)> CreateSweepAsync(SweepRequest q, string user)
    {
        if (q.Values.Count == 0) throw new ArgumentException("values must contain at least one value");
        bool byDataset = q.Parameter == "dataset";
        if (!byDataset && !ParameterPath.Sweepable.Contains(q.Parameter)) throw new ArgumentException($"'{q.Parameter}' cannot be swept");
        if (q.Parameter2 is not null && !ParameterPath.Sweepable.Contains(q.Parameter2)) throw new ArgumentException($"'{q.Parameter2}' cannot be swept");
        if (!byDataset && q.DatasetId is null) throw new ArgumentException("datasetId is required");
        int repeats = Math.Clamp(q.Repeats, 1, 20);
        var values2 = q.Parameter2 is null ? new List<JsonElement?> { null } : (q.Values2 ?? new()).Select(v => (JsonElement?)v).ToList();
        if (values2.Count == 0) throw new ArgumentException("values2 must contain at least one value");
        int points = q.Values.Count * values2.Count * repeats;
        if (points > 200) throw new ArgumentException($"A sweep is limited to 200 runs; this one would create {points}");

        var engineBase = q.Engine ?? await StoredSettingsAsync();
        var rules = await StoredRulesAsync();
        string name = q.Name ?? $"Sweep {q.Parameter}" + (q.Parameter2 is null ? "" : $" x {q.Parameter2}");
        int sweepId = (int)await _db.InsertAsync("""
            INSERT INTO sweeps (name, dataset_id, parameter, values_json, parameter2, values2_json, repeats, base_json, created_by)
            VALUES (@name, @ds, @p, @v, @p2, @v2, @rep, @base, @user)
            """, new { name, ds = q.DatasetId, p = q.Parameter, v = JsonSerializer.Serialize(q.Values), p2 = q.Parameter2,
                       v2 = q.Values2 is null ? null : JsonSerializer.Serialize(q.Values2), rep = repeats,
                       @base = Json.Write(new { engine = engineBase, runtime = q.Runtime }), user });

        var ids = new List<int>();
        foreach (var v in q.Values)
            foreach (var v2 in values2)
                for (int rep = 0; rep < repeats; rep++)
                {
                    int datasetId = byDataset ? (int)Math.Round(v.ValueKind == JsonValueKind.String ? double.Parse(v.GetString()!) : v.GetDouble()) : q.DatasetId!.Value;
                    var engine = Json.Clone(engineBase);
                    var runtime = Json.Clone(q.Runtime ?? await DatasetRuntimeAsync(datasetId));
                    if (!byDataset) ParameterPath.Set(engine, runtime, q.Parameter, v);
                    if (q.Parameter2 is not null) ParameterPath.Set(engine, runtime, q.Parameter2, v2!.Value);
                    bool seedSwept = q.Parameter == "runtime.Seed" || q.Parameter2 == "runtime.Seed";
                    if (!seedSwept) runtime.Seed += rep;
                    string label = $"{(byDataset ? "dataset" : Short(q.Parameter))}={v}" + (v2 is null ? "" : $", {Short(q.Parameter2!)}={v2}") + (repeats > 1 ? $" #{rep + 1}" : "");
                    var sv = new Dictionary<string, object?> { [q.Parameter] = v, ["repeat"] = rep + 1 };
                    if (q.Parameter2 is not null) sv[q.Parameter2] = v2;
                    ids.Add(await CreateRunAsync(datasetId, label, engine, runtime, rules, user, sweepId, sv));
                }
        return (sweepId, ids);
    }

    public async Task ExecuteSweepAsync(int sweepId, List<int> runIds, bool persist, JobContext job)
    {
        await _db.ExecAsync("UPDATE sweeps SET status='running' WHERE id=@sweepId", new { sweepId });
        try
        {
            // Group by dataset so each dataset is loaded from MySQL once.
            var order = new List<(int run, int ds)>();
            foreach (var id in runIds) order.Add((id, await _db.ScalarAsync<int>("SELECT dataset_id FROM experiment_runs WHERE id=@id", new { id })));
            int i = 0;
            foreach (var (run, _) in order.OrderBy(x => x.ds).ThenBy(x => x.run))
            {
                job.Report((double)i / runIds.Count, $"Run {i + 1} of {runIds.Count}", true);
                try { await ExecuteAsync(run, persist, job, (double)i / runIds.Count, 1.0 / runIds.Count); }
                catch (Exception ex) { _log.LogWarning(ex, "Sweep {Sweep}: run {Run} failed", sweepId, run); }
                i++;
            }
            await _db.ExecAsync("UPDATE sweeps SET status='done' WHERE id=@sweepId", new { sweepId });
            job.Report(1, $"Finished {runIds.Count} runs", true);
        }
        catch
        {
            await _db.ExecAsync("UPDATE sweeps SET status='failed' WHERE id=@sweepId", new { sweepId });
            throw;
        }
    }

    private static string Short(string path) => path.Contains('.') ? path[(path.IndexOf('.') + 1)..] : path;
}
