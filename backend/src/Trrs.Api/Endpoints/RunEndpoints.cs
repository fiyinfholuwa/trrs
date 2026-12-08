using System.Security.Claims;
using System.Text.Json;
using Trrs.Api.Data;
using Trrs.Api.Services;
using Trrs.Core;

namespace Trrs.Api.Endpoints;

public static class RunEndpoints
{
    const string RunCols = """
        r.id, r.dataset_id, d.name AS dataset_name, d.profile_name, d.volume, r.sweep_id, r.label, r.status, r.rsr, r.recon_f1,
        r.recon_precision, r.recon_recall, r.exception_precision, r.prmi, r.mtrt_minutes, r.wrong_reversals, r.exceptions_raised,
        r.status_queries,
        CAST(JSON_EXTRACT(r.metrics_json, '$.duplicateReversalAttemptsBlocked') AS SIGNED) AS duplicates_blocked,
        CAST(JSON_EXTRACT(r.metrics_json, '$.maxReversalEffectsPerTx') AS SIGNED) AS max_reversal_effects,
        CAST(JSON_EXTRACT(r.metrics_json, '$.eligibleEscalated') AS SIGNED) AS eligible_escalated,
        CAST(JSON_EXTRACT(r.metrics_json, '$.meanTimeToEscalateMinutes') AS DOUBLE) AS mean_time_to_escalate,
        CAST(JSON_EXTRACT(r.metrics_json, '$.manualCases') AS SIGNED) AS manual_cases,
        CAST(JSON_EXTRACT(r.metrics_json, '$.resolvedAutomatically') AS SIGNED) AS resolved_automatically,
        CAST(JSON_EXTRACT(r.metrics_json, '$.exceptionPrecisionByPriority.High') AS DOUBLE) AS high_priority_precision, r.load_ms, r.sim_ms, r.persist_ms, r.persisted, r.error, r.created_by, r.created_at, r.finished_at
        """;

    /// <summary>Metrics the comparison views chart. Each is a column of experiment_runs or a key of metrics_json.</summary>
    public static readonly string[] KeyMetrics =
    { "rsr", "reconF1", "reconPrecision", "reconRecall", "exceptionPrecision", "prmi", "mtrtMinutes", "wrongReversals", "exceptionsRaised", "statusQueries",
      "duplicatesBlocked", "maxReversalEffects", "eligibleEscalated", "meanTimeToEscalate",
      "manualCases", "resolvedAutomatically", "highPriorityPrecision" };

    public static void ValidateRuntime(RuntimeConditions r)
    {
        foreach (var (n, v) in new[] { ("timeoutRate", r.TimeoutRate), ("duplicateTickRate", r.DuplicateTickRate), ("lostAckRate", r.LostAckRate) })
            if (v < 0 || v > 1) throw new ArgumentException($"{n} must be between 0 and 1");
        if (r.PartnerDelayFactor < 0.1 || r.PartnerDelayFactor > 20) throw new ArgumentException("partnerDelayFactor must be between 0.1 and 20");
        if (r.TickMinutes < 1 || r.TickMinutes > 60) throw new ArgumentException("tickMinutes must be between 1 and 60");
        if (r.HorizonHours < 26 || r.HorizonHours > 240) throw new ArgumentException("horizonHours must be between 26 and 240");
    }

    public static void ValidateEngine(EngineSettings e)
    {
        if (e.MaxRequeries < 0 || e.MaxRequeries > 50) throw new ArgumentException("maxRequeries must be between 0 and 50");
        if (e.RequeryIntervalMinutes < 1) throw new ArgumentException("requeryIntervalMinutes must be at least 1");
        if (e.RequeryBackoff < 1 || e.RequeryBackoff > 10) throw new ArgumentException("requeryBackoff must be between 1 and 10");
        if (e.FailedConfirmations < 1 || e.FailedConfirmations > 10) throw new ArgumentException("failedConfirmations must be between 1 and 10");
        if (e.AmountToleranceKobo < 0 || e.AmountToleranceKobo > 10_000_000) throw new ArgumentException("amountToleranceKobo must be between 0 and 10,000,000");
        if (e.FailedConfirmWindowMinutes < 0 || e.EscalateAfterMinutes < 1 || e.FirstRequeryAfterMinutes < 0) throw new ArgumentException("minute settings cannot be negative");
    }

    public static void MapRunEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/runs");

        g.MapGet("/", async (int? datasetId, int? sweepId, int? limit, Db db) => Results.Ok(await db.RowsAsync($"""
            SELECT {RunCols} FROM experiment_runs r JOIN datasets d ON d.id=r.dataset_id
            WHERE (@datasetId IS NULL OR r.dataset_id=@datasetId) AND (@sweepId IS NULL OR r.sweep_id=@sweepId)
            ORDER BY r.id DESC LIMIT @lim
            """, new { datasetId, sweepId, lim = Math.Clamp(limit ?? 100, 1, 1000) })));

        g.MapGet("/{id:int}", async (int id, Db db) =>
        {
            var r = await db.RowAsync($"SELECT {RunCols}, r.engine_json AS engine, r.runtime_json AS runtime, r.rules_json AS rules, r.metrics_json AS metrics, r.sweep_values_json AS sweep_values FROM experiment_runs r JOIN datasets d ON d.id=r.dataset_id WHERE r.id=@id", new { id });
            if (r is null) return Results.NotFound();
            r["reconciliation"] = await db.RowAsync("SELECT * FROM reconciliation_batches WHERE run_id=@id", new { id });
            return Results.Ok(r);
        });

        g.MapPost("/", async (RunRequest q, ClaimsPrincipal user, RunService runs, JobQueue jobs) =>
        {
            var engine = q.Engine ?? await runs.StoredSettingsAsync();
            var runtime = q.Runtime ?? await runs.DatasetRuntimeAsync(q.DatasetId);
            await runs.DatasetRuntimeAsync(q.DatasetId); // checks the dataset is ready
            ValidateEngine(engine); ValidateRuntime(runtime);
            var rules = q.Rules ?? await runs.StoredRulesAsync();
            string label = string.IsNullOrWhiteSpace(q.Label) ? $"Run {DateTime.Now:yyyy-MM-dd HH:mm}" : q.Label.Trim();
            int runId = await runs.CreateRunAsync(q.DatasetId, label, engine, runtime, rules, user.User());
            var jobId = await jobs.EnqueueAsync("run", $"Run '{label}'", runId, user.User(), ctx => runs.ExecuteAsync(runId, q.PersistOutcome, ctx));
            return Results.Accepted($"/api/runs/{runId}", new { runId, jobId });
        }).RequireAuthorization(Roles.CanRun);

        g.MapDelete("/{id:int}", async (int id, Db db) =>
        {
            if (await db.ScalarAsync<string>("SELECT status FROM experiment_runs WHERE id=@id", new { id }) is "running" or "queued")
                throw new ArgumentException("A queued or running run cannot be deleted");
            await RunService.DeleteRunDataAsync(db, id);
            await db.ExecAsync("DELETE FROM experiment_runs WHERE id=@id", new { id });
            return Results.NoContent();
        }).RequireAuthorization(Roles.CanRun);

        // Side-by-side comparison of any runs, e.g. the same parameters on different profiles.
        g.MapGet("/compare", async (string ids, Db db) =>
        {
            var list = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(int.Parse).Distinct().Take(50).ToList();
            if (list.Count == 0) throw new ArgumentException("ids is required, e.g. ?ids=1,2,3");
            var rows = await db.RowsAsync($"""
                SELECT {RunCols}, r.engine_json AS engine, r.runtime_json AS runtime, r.metrics_json AS metrics
                FROM experiment_runs r JOIN datasets d ON d.id=r.dataset_id WHERE r.id IN ({string.Join(",", list)}) ORDER BY r.id
                """);
            return Results.Ok(new { metrics = KeyMetrics, runs = rows });
        });

        // ---- Sweeps ----
        var s = app.MapGroup("/api/sweeps");
        s.MapGet("/", async (Db db) => Results.Ok(await db.RowsAsync("""
            SELECT s.id, s.name, s.dataset_id, s.parameter, s.values_json AS `values`, s.parameter2, s.values2_json AS values2, s.repeats, s.status,
                   s.created_by, s.created_at, COUNT(r.id) AS runs, SUM(r.status='done') AS done
            FROM sweeps s LEFT JOIN experiment_runs r ON r.sweep_id=s.id GROUP BY s.id ORDER BY s.id DESC
            """)));

        s.MapGet("/{id:int}", async (int id, Db db) =>
        {
            var sw = await db.RowAsync("SELECT id, name, dataset_id, parameter, values_json AS `values`, parameter2, values2_json AS values2, repeats, base_json AS base, status, created_by, created_at FROM sweeps WHERE id=@id", new { id });
            if (sw is null) return Results.NotFound();
            var runs = await db.RowsAsync($"SELECT {RunCols}, r.sweep_values_json AS sweep_values FROM experiment_runs r JOIN datasets d ON d.id=r.dataset_id WHERE r.sweep_id=@id ORDER BY r.id", new { id });
            string p1 = (string)sw["parameter"]!; string? p2 = sw["parameter2"] as string;
            // Mean and standard deviation per parameter point across repeats.
            var points = runs.Where(r => (string)r["status"]! == "done").GroupBy(r =>
            {
                var sv = (JsonElement)r["sweepValues"]!;
                return (v1: sv.GetProperty(p1).ToString(), v2: p2 is null ? null : sv.GetProperty(p2).ToString());
            }).Select(grp =>
            {
                var o = new Dictionary<string, object?> { ["value"] = grp.Key.v1, ["value2"] = grp.Key.v2, ["n"] = grp.Count(),
                    ["datasetName"] = grp.First()["datasetName"], ["profileName"] = grp.First()["profileName"] };
                foreach (var m in KeyMetrics)
                {
                    var xs = grp.Select(r => r[m] is null ? double.NaN : Convert.ToDouble(r[m])).Where(x => !double.IsNaN(x)).ToList();
                    double mean = xs.Count == 0 ? 0 : xs.Average();
                    double sd = xs.Count < 2 ? 0 : Math.Sqrt(xs.Sum(x => (x - mean) * (x - mean)) / (xs.Count - 1));
                    o[m] = Math.Round(mean, 4); o[m + "Sd"] = Math.Round(sd, 4);
                }
                return o;
            }).ToList();
            return Results.Ok(new { sweep = sw, metrics = KeyMetrics, points, runs });
        });

        s.MapPost("/", async (SweepRequest q, ClaimsPrincipal user, RunService runs, JobQueue jobs) =>
        {
            if (q.Engine is not null) ValidateEngine(q.Engine);
            if (q.Runtime is not null) ValidateRuntime(q.Runtime);
            var (sweepId, runIds) = await runs.CreateSweepAsync(q, user.User());
            var jobId = await jobs.EnqueueAsync("sweep", $"Sweep {sweepId}: {runIds.Count} runs over {q.Parameter}", sweepId, user.User(),
                ctx => runs.ExecuteSweepAsync(sweepId, runIds, q.PersistOutcome, ctx));
            return Results.Accepted($"/api/sweeps/{sweepId}", new { sweepId, runIds, jobId });
        }).RequireAuthorization(Roles.CanRun);

        // ---- Jobs ----
        app.MapGet("/api/jobs", async (int? limit, Db db) =>
            Results.Ok(await db.RowsAsync("SELECT * FROM jobs ORDER BY created_at DESC LIMIT @l", new { l = Math.Clamp(limit ?? 20, 1, 200) })));
        app.MapGet("/api/jobs/{id}", async (string id, Db db) =>
            await db.RowAsync("SELECT * FROM jobs WHERE id=@id", new { id }) is { } j ? Results.Ok(j) : Results.NotFound());
    }
}
