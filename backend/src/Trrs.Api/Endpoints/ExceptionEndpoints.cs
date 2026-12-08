using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Trrs.Api.Data;
using Trrs.Api.Services;
using Trrs.Core;

namespace Trrs.Api.Endpoints;

public sealed record ResolveRequest(string Resolution, string? Note);
public sealed record SaveRuleRequest(string? Name, int Priority, List<Condition> Conditions, string Action, bool IsActive);

public static class ExceptionEndpoints
{
    public static readonly string[] Resolutions = { "ConfirmedSuccess", "ManualReversal", "PartnerCorrected", "Refunded", "NoActionNeeded", "WrittenOff" };

    public static void MapExceptionEndpoints(this WebApplication app)
    {
        app.MapGet("/api/runs/{runId:int}/exceptions", async (int runId, string? type, string? status, string? priority, bool? justified,
                                                               int? page, int? pageSize, Db db) =>
        {
            int size = Math.Clamp(pageSize ?? 50, 1, 200), pg = Math.Max(1, page ?? 1);
            var w = new StringBuilder("e.run_id=@runId");
            if (!string.IsNullOrEmpty(type)) w.Append(" AND e.type=@type");
            if (!string.IsNullOrEmpty(status)) w.Append(" AND e.status=@status");
            if (!string.IsNullOrEmpty(priority)) w.Append(" AND e.priority=@priority");
            if (justified is not null) w.Append(" AND e.justified=@justified");
            var p = new { runId, type, status, priority, justified, off = (pg - 1) * size, size };
            long total = await db.ScalarAsync<long>($"SELECT COUNT(*) FROM exception_cases e WHERE {w}", p);
            var rows = await db.RowsAsync($"""
                SELECT e.*, t.reference, t.amount_kobo, t.channel, t.truth_scenario
                FROM exception_cases e
                JOIN experiment_runs r ON r.id = e.run_id
                LEFT JOIN transactions t ON t.dataset_id = r.dataset_id AND t.id = e.tx_id
                WHERE {w} ORDER BY e.priority DESC, e.id LIMIT @off, @size
                """, p);
            return Results.Ok(new { total, page = pg, pageSize = size, rows });
        });

        app.MapGet("/api/runs/{runId:int}/exceptions/summary", async (int runId, Db db) => Results.Ok(await db.RowsAsync("""
            SELECT type, priority, status, COUNT(*) AS count, SUM(justified) AS justified FROM exception_cases WHERE run_id=@runId
            GROUP BY type, priority, status ORDER BY type, priority
            """, new { runId })));

        app.MapPost("/api/exceptions/{id:long}/resolve", async (long id, ResolveRequest q, ClaimsPrincipal user, Db db) =>
        {
            if (!Resolutions.Contains(q.Resolution)) throw new ArgumentException($"resolution must be one of {string.Join(", ", Resolutions)}");
            var e = await db.RowAsync("SELECT run_id, tx_id, status FROM exception_cases WHERE id=@id", new { id });
            if (e is null) return Results.NotFound();
            if ((string)e["status"]! == "Resolved") throw new ArgumentException("This case is already resolved");
            await db.ExecAsync("""
                UPDATE exception_cases SET status='Resolved', resolution=@r, resolution_note=@n, resolved_by=@u, resolved_at=NOW() WHERE id=@id
                """, new { r = q.Resolution, n = q.Note is null ? null : JobQueue.Trim(q.Note, 512), u = user.User(), id });
            await db.ExecAsync("INSERT INTO audit_logs (run_id, at, actor, action, tx_id, detail) VALUES (@run, NOW(), @u, 'EXCEPTION_RESOLVED', @tx, @d)",
                new { run = e["runId"], u = user.User(), tx = e["txId"], d = JobQueue.Trim($"case {id}: {q.Resolution}" + (q.Note is null ? "" : $" - {q.Note}"), 255) });
            return Results.NoContent();
        }).RequireAuthorization(Roles.CanRun);
    }
}

public static class RuleEndpoints
{
    public static void MapRuleEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/rules");
        g.MapGet("/", async (RunService runs, Db db) => Results.Ok(await db.RowsAsync(
            "SELECT id, code, name, priority, conditions_json AS conditions, action, is_active, updated_at, updated_by FROM rules ORDER BY priority")));

        g.MapPost("/validate", (Rule r) => Results.Ok(new { errors = RuleCatalogue.Validate(r) }));

        g.MapPost("/", async (Rule r, ClaimsPrincipal user, Db db) =>
        {
            Check(r);
            if (await db.ScalarAsync<long>("SELECT COUNT(*) FROM rules WHERE code=@c", new { c = r.Code }) > 0) throw new ArgumentException("A rule with that code exists");
            await SchemaInitializer.InsertRule(db, r, user.User());
            await Audit(db, user, "RULE_CREATED", r);
            return Results.Created($"/api/rules/{r.Code}", null);
        }).RequireAuthorization(Roles.CanAdmin);

        g.MapPut("/{code}", async (string code, SaveRuleRequest q, ClaimsPrincipal user, Db db) =>
        {
            var r = new Rule { Code = code, Name = q.Name ?? code, Priority = q.Priority, Conditions = q.Conditions, Action = q.Action, IsActive = q.IsActive };
            Check(r);
            int n = await db.ExecAsync("""
                UPDATE rules SET name=@name, priority=@priority, conditions_json=@cond, action=@action, is_active=@active, updated_by=@by WHERE code=@code
                """, new { name = r.Name, priority = r.Priority, cond = JsonSerializer.Serialize(r.Conditions), action = r.Action, active = r.IsActive, by = user.User(), code });
            if (n == 0) return Results.NotFound();
            await Audit(db, user, "RULE_UPDATED", r);
            return Results.NoContent();
        }).RequireAuthorization(Roles.CanAdmin);

        g.MapDelete("/{code}", async (string code, ClaimsPrincipal user, Db db) =>
        {
            int n = await db.ExecAsync("DELETE FROM rules WHERE code=@code", new { code });
            if (n > 0) await db.ExecAsync("INSERT INTO audit_logs (at, actor, action, detail) VALUES (NOW(), @u, 'RULE_DELETED', @code)", new { u = user.User(), code });
            return n == 0 ? Results.NotFound() : Results.NoContent();
        }).RequireAuthorization(Roles.CanAdmin);

        g.MapPost("/reset", async (ClaimsPrincipal user, Db db) =>
        {
            await db.ExecAsync("DELETE FROM rules");
            foreach (var r in RuleCatalogue.Default()) await SchemaInitializer.InsertRule(db, r, user.User());
            await db.ExecAsync("INSERT INTO audit_logs (at, actor, action, detail) VALUES (NOW(), @u, 'RULES_RESET', 'default R1-R4')", new { u = user.User() });
            return Results.NoContent();
        }).RequireAuthorization(Roles.CanAdmin);

        app.MapGet("/api/settings", async (RunService runs) => Results.Ok(await runs.StoredSettingsAsync()));
        app.MapPut("/api/settings", async (EngineSettings s, ClaimsPrincipal user, Db db) =>
        {
            RunEndpoints.ValidateEngine(s);
            await db.ExecAsync("UPDATE engine_settings SET settings_json=@j, updated_by=@u WHERE id=1", new { j = Json.Write(s), u = user.User() });
            await db.ExecAsync("INSERT INTO audit_logs (at, actor, action, detail) VALUES (NOW(), @u, 'SETTINGS_UPDATED', @d)",
                new { u = user.User(), d = JobQueue.Trim(Json.Write(s), 255) });
            return Results.NoContent();
        }).RequireAuthorization(Roles.CanAdmin);
    }

    static void Check(Rule r)
    {
        var errs = RuleCatalogue.Validate(r);
        if (errs.Count > 0) throw new ArgumentException(string.Join("; ", errs));
    }
    static Task Audit(Db db, ClaimsPrincipal user, string action, Rule r) =>
        db.ExecAsync("INSERT INTO audit_logs (at, actor, action, detail) VALUES (NOW(), @u, @a, @d)",
            new { u = user.User(), a = action, d = JobQueue.Trim($"{r.Code} p{r.Priority} {r.Action} active={r.IsActive}", 255) });
}

public static class DashboardEndpoints
{
    public static void MapDashboardEndpoints(this WebApplication app)
    {
        app.MapGet("/api/dashboard", async (Db db) =>
        {
            var latest = await db.RowAsync("""
                SELECT r.id, r.label, r.dataset_id, d.name AS dataset_name, d.profile_name, d.volume, r.rsr, r.recon_f1, r.recon_precision, r.recon_recall,
                       r.exception_precision, r.prmi, r.mtrt_minutes, r.wrong_reversals, r.exceptions_raised, r.status_queries, r.sim_ms, r.persisted,
                       CAST(JSON_EXTRACT(r.metrics_json, '$.manualCases') AS SIGNED) AS manual_cases,
                       r.metrics_json AS metrics, r.finished_at
                FROM experiment_runs r JOIN datasets d ON d.id=r.dataset_id WHERE r.status='done' ORDER BY r.persisted DESC, r.id DESC LIMIT 1
                """);
            object? queue = null;
            if (latest is not null && Convert.ToBoolean(latest["persisted"]))
                queue = await db.RowsAsync("SELECT type, priority, SUM(status='Open') AS open, SUM(status='Resolved') AS resolved FROM exception_cases WHERE run_id=@id GROUP BY type, priority",
                    new { id = latest["id"] });
            return Results.Ok(new
            {
                counts = await db.RowAsync("""
                    SELECT (SELECT COUNT(*) FROM datasets WHERE status='ready') AS datasets,
                           (SELECT COALESCE(SUM(tx_count + partner_count),0) FROM datasets WHERE status='ready') AS records,
                           (SELECT COUNT(*) FROM experiment_runs WHERE status='done') AS runs,
                           (SELECT COUNT(*) FROM sweeps) AS sweeps,
                           (SELECT COUNT(*) FROM jobs WHERE status IN ('queued','running')) AS active_jobs
                    """),
                latestRun = latest,
                exceptionQueue = queue,
                recentRuns = await db.RowsAsync("""
                    SELECT r.id, r.label, d.profile_name, d.volume, r.rsr, r.recon_f1, r.prmi, r.mtrt_minutes, r.wrong_reversals, r.finished_at
                    FROM experiment_runs r JOIN datasets d ON d.id=r.dataset_id WHERE r.status='done' ORDER BY r.id DESC LIMIT 12
                    """),
                activeJobs = await db.RowsAsync("SELECT * FROM jobs WHERE status IN ('queued','running') ORDER BY created_at")
            });
        });
    }
}
