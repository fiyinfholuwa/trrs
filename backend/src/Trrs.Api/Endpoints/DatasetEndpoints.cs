using System.Security.Claims;
using System.Text;
using Trrs.Api.Data;
using Trrs.Api.Services;
using Trrs.Core;

namespace Trrs.Api.Endpoints;

public sealed class CreateDatasetRequest
{
    public string? Name { get; set; }
    public string Profile { get; set; } = "baseline";
    public int? Volume { get; set; }
    public int? Seed { get; set; }
    /// <summary>First business day (yyyy-MM-dd) and how many days the data covers.</summary>
    public string? BusinessDay { get; set; }
    public int? Days { get; set; }
    /// <summary>Full set of dataset conditions; replaces the profile's conditions when given.</summary>
    public DatasetConditions? Conditions { get; set; }
    /// <summary>Default runtime conditions for runs on this dataset; replaces the profile's when given.</summary>
    public RuntimeConditions? Runtime { get; set; }
}

public sealed class SaveProfileRequest
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public DatasetConditions Dataset { get; set; } = new();
    public RuntimeConditions Runtime { get; set; } = new();
    public EngineSettings Engine { get; set; } = new();
}

public static class DatasetEndpoints
{
    public const int MaxVolume = 2_000_000;
    public const int MaxSampleVolume = 10_000;
    public const long MaxUploadBytes = 600L * 1024 * 1024;

    public static void MapDatasetEndpoints(this WebApplication app)
    {
        // ---- Test profiles ----
        var pr = app.MapGroup("/api/profiles");
        pr.MapGet("/", async (Db db) => Results.Ok(await db.RowsAsync("SELECT id, name, description, profile_json AS profile, is_builtin, created_at FROM test_profiles ORDER BY is_builtin DESC, id")));
        pr.MapGet("/{name}", async (string name, Db db) =>
            await db.RowAsync("SELECT id, name, description, profile_json AS profile, is_builtin FROM test_profiles WHERE name=@name", new { name }) is { } r
                ? Results.Ok(r) : Results.NotFound());
        pr.MapPost("/", async (SaveProfileRequest q, Db db) =>
        {
            ValidateProfile(q);
            if (await db.ScalarAsync<long>("SELECT COUNT(*) FROM test_profiles WHERE name=@n", new { n = q.Name }) > 0) throw new ArgumentException("A profile with that name exists");
            var p = new TestProfile { Name = q.Name, Description = q.Description, Dataset = q.Dataset, Runtime = q.Runtime, Engine = q.Engine };
            var id = await db.InsertAsync("INSERT INTO test_profiles (name, description, profile_json) VALUES (@n, @d, @j)", new { n = q.Name, d = q.Description, j = Json.Write(p) });
            return Results.Created($"/api/profiles/{q.Name}", new { id });
        }).RequireAuthorization(Roles.CanRun);
        pr.MapPut("/{name}", async (string name, SaveProfileRequest q, Db db) =>
        {
            q.Name = name; ValidateProfile(q);
            var p = new TestProfile { Name = name, Description = q.Description, Dataset = q.Dataset, Runtime = q.Runtime, Engine = q.Engine };
            int n = await db.ExecAsync("UPDATE test_profiles SET description=@d, profile_json=@j WHERE name=@name AND is_builtin=0", new { d = q.Description, j = Json.Write(p), name });
            return n == 0 ? Results.BadRequest(new { error = "Built-in profiles cannot be changed; save a copy under a new name" }) : Results.NoContent();
        }).RequireAuthorization(Roles.CanRun);
        pr.MapDelete("/{name}", async (string name, Db db) =>
            await db.ExecAsync("DELETE FROM test_profiles WHERE name=@name AND is_builtin=0", new { name }) == 0
                ? Results.BadRequest(new { error = "Built-in profiles cannot be deleted" }) : Results.NoContent()).RequireAuthorization(Roles.CanRun);

        // ---- Datasets ----
        var g = app.MapGroup("/api/datasets");
        g.MapGet("/", async (Db db) => Results.Ok(await db.RowsAsync("""
            SELECT d.id, d.name, d.profile_name, d.volume, d.seed, d.status, d.tx_count, d.partner_count, d.scenario_counts,
                   d.generate_ms, d.write_ms, d.error, d.created_by, d.created_at,
                   JSON_UNQUOTE(JSON_EXTRACT(d.conditions_json, '$.businessDay')) AS business_day,
                   COALESCE(JSON_EXTRACT(d.conditions_json, '$.days'), 1) AS days,
                   (SELECT COUNT(*) FROM experiment_runs r WHERE r.dataset_id = d.id) AS run_count
            FROM datasets d ORDER BY d.id DESC
            """)));
        g.MapGet("/{id:int}", async (int id, Db db) =>
            await db.RowAsync("SELECT * FROM datasets WHERE id=@id", new { id }) is { } r ? Results.Ok(r) : Results.NotFound());

        g.MapPost("/", async (CreateDatasetRequest q, ClaimsPrincipal user, Db db, JobQueue jobs, DatasetService svc) =>
        {
            var json = await db.ScalarAsync<string>("SELECT profile_json FROM test_profiles WHERE name=@n", new { n = q.Profile })
                       ?? throw new ArgumentException($"Unknown profile '{q.Profile}'");
            var profile = Json.Read<TestProfile>(json);
            var c = q.Conditions ?? profile.Dataset;
            if (q.Volume is not null) c.Volume = q.Volume.Value;
            if (q.Seed is not null) c.Seed = q.Seed.Value;
            if (!string.IsNullOrWhiteSpace(q.BusinessDay)) c.BusinessDay = q.BusinessDay;
            if (q.Days is not null) c.Days = q.Days.Value;
            ValidateConditions(c);
            var runtime = q.Runtime ?? profile.Runtime;
            string name = string.IsNullOrWhiteSpace(q.Name)
                ? $"{q.Profile} {c.Volume:N0} · {c.StartDay():yyyy-MM-dd}{(c.Days > 1 ? $" +{c.Days - 1}d" : "")} (seed {c.Seed})" : q.Name.Trim();
            int id = (int)await db.InsertAsync("""
                INSERT INTO datasets (name, profile_name, conditions_json, runtime_json, volume, seed, created_by)
                VALUES (@name, @p, @c, @r, @v, @s, @u)
                """, new { name, p = q.Profile, c = Json.Write(c), r = Json.Write(runtime), v = c.Volume, s = c.Seed, u = user.User() });
            var jobId = await jobs.EnqueueAsync("generate", $"Generate dataset '{name}'", id, user.User(), async ctx =>
            {
                try { await svc.GenerateAsync(id, c, ctx); }
                catch (Exception ex)
                {
                    var msg = ex is OperationCanceledException ? "Stopped by API shutdown; delete this dataset and generate it again" : ex.Message;
                    await db.ExecAsync("UPDATE datasets SET status='failed', error=@e WHERE id=@id", new { e = msg, id });
                    throw;
                }
            });
            return Results.Accepted($"/api/datasets/{id}", new { datasetId = id, jobId });
        }).RequireAuthorization(Roles.CanRun);

        // ---- CSV sample and import ----
        g.MapGet("/sample", async (string? profile, int? volume, int? seed, string? day, int? days, string? file, Db db) =>
        {
            file ??= "transactions";
            if (file is not ("transactions" or "partner")) throw new ArgumentException("file must be transactions or partner");
            profile ??= "baseline";
            var json = await db.ScalarAsync<string>("SELECT profile_json FROM test_profiles WHERE name=@n", new { n = profile })
                       ?? throw new ArgumentException($"Unknown profile '{profile}'");
            var c = Json.Read<TestProfile>(json).Dataset;
            c.Seed = seed ?? 1;
            if (!string.IsNullOrWhiteSpace(day)) c.BusinessDay = day;
            if (days is not null) c.Days = days.Value;
            ValidateConditions(c);
            c.Volume = Math.Clamp(volume ?? 200, 10, MaxSampleVolume); // samples may be smaller than a real dataset
            var d = DataGenerator.Generate(c);
            var bytes = file == "transactions" ? DatasetCsv.WriteTransactions(d) : DatasetCsv.WritePartner(d);
            return Results.File(bytes, "text/csv", $"trrs-sample-{profile}-{c.Volume}-{file}.csv");
        });

        g.MapPost("/upload", async (HttpRequest req, ClaimsPrincipal user, Db db, JobQueue jobs, DatasetService svc) =>
        {
            if (!req.HasFormContentType) throw new ArgumentException("Send the two CSV files as multipart/form-data");
            var form = await req.ReadFormAsync();
            var txFile = form.Files["transactions"] ?? throw new ArgumentException("Choose a transactions CSV file");
            var prFile = form.Files["partner"] ?? throw new ArgumentException("Choose a partner settlement CSV file");
            string profileName = form["profile"].FirstOrDefault() is { Length: > 0 } pn ? pn : "baseline";
            var json = await db.ScalarAsync<string>("SELECT profile_json FROM test_profiles WHERE name=@n", new { n = profileName })
                       ?? throw new ArgumentException($"Unknown profile '{profileName}'");
            var profile = Json.Read<TestProfile>(json);
            // Gateway fees and default runtime conditions: the profile's, unless the form sends its own.
            var gateways = form["gateways"].FirstOrDefault() is { Length: > 0 } gj ? Json.Read<List<GatewayProfile>>(gj) : profile.Dataset.Gateways;
            var runtime = form["runtime"].FirstOrDefault() is { Length: > 0 } rj ? Json.Read<RuntimeConditions>(rj) : profile.Runtime;
            RunEndpoints.ValidateRuntime(runtime);

            Trrs.Core.Dataset data;
            await using (var ts = txFile.OpenReadStream())
            await using (var ps = prFile.OpenReadStream())
                data = DatasetCsv.Read(ts, ps);
            var c = profile.Dataset; c.Seed = 0; c.Gateways = gateways;
            c.BusinessDay = data.Day.ToString("yyyy-MM-dd"); c.Days = DatasetCsv.DaySpan(data);
            ValidateConditions(c);
            c.Volume = data.Transactions.Count; // uploads may hold any number of rows (the CSV reader caps it at 2,000,000)
            data.Gateways = DataGenerator.GatewayArray(gateways);

            string name = form["name"].FirstOrDefault() is { Length: > 0 } n ? n.Trim() : $"Upload {Path.GetFileNameWithoutExtension(txFile.FileName)}";
            if (name.Length > 128) name = name[..128];
            int id = (int)await db.InsertAsync("""
                INSERT INTO datasets (name, profile_name, conditions_json, runtime_json, volume, seed, created_by)
                VALUES (@name, @p, @c, @r, @v, 0, @u)
                """, new { name, p = profileName, c = Json.Write(c), r = Json.Write(runtime), v = c.Volume, u = user.User() });
            var jobId = await jobs.EnqueueAsync("generate", $"Import dataset '{name}'", id, user.User(), async ctx =>
            {
                try { await svc.ImportAsync(id, data, ctx); }
                catch (Exception ex)
                {
                    var msg = ex is OperationCanceledException ? "Stopped by API shutdown; delete this dataset and upload it again" : ex.Message;
                    await db.ExecAsync("UPDATE datasets SET status='failed', error=@e WHERE id=@id", new { e = msg, id });
                    throw;
                }
            });
            return Results.Accepted($"/api/datasets/{id}", new { datasetId = id, jobId, transactions = data.Transactions.Count, partnerRecords = data.Partner.Count,
                                                                businessDay = c.BusinessDay, days = c.Days });
        }).RequireAuthorization(Roles.CanRun).DisableAntiforgery()
          .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxUploadBytes));

        g.MapDelete("/{id:int}", async (int id, ClaimsPrincipal user, JobQueue jobs, DatasetService svc) =>
        {
            var jobId = await jobs.EnqueueAsync("delete", $"Delete dataset {id}", id, user.User(), ctx => svc.DeleteAsync(id, ctx));
            return Results.Accepted(value: new { jobId });
        }).RequireAuthorization(Roles.CanRun);

        g.MapGet("/{id:int}/stats", async (int id, Db db) => Results.Ok(new
        {
            byScenario = await db.RowsAsync("SELECT truth_scenario AS name, COUNT(*) AS count, SUM(amount_kobo) AS amount_kobo FROM transactions WHERE dataset_id=@id GROUP BY truth_scenario ORDER BY count DESC", new { id }),
            byChannel = await db.RowsAsync("SELECT channel AS name, COUNT(*) AS count, SUM(amount_kobo) AS amount_kobo FROM transactions WHERE dataset_id=@id GROUP BY channel", new { id }),
            byStatus = await db.RowsAsync("SELECT status AS name, COUNT(*) AS count, SUM(amount_kobo) AS amount_kobo FROM transactions WHERE dataset_id=@id GROUP BY status", new { id }),
            partner = await db.RowsAsync("SELECT late_delivery, COUNT(*) AS count, SUM(truth_tx_id IS NULL) AS orphans, SUM(reference <> reference_norm) AS noisy_refs FROM partner_records WHERE dataset_id=@id GROUP BY late_delivery", new { id })
        }));

        // ---- Transactions (paged), optionally joined with a run's outcomes ----
        g.MapGet("/{id:int}/transactions", async (int id, int? runId, string? status, string? scenario, string? channel, string? outcome,
                                                  string? q, int? page, int? pageSize, Db db) =>
        {
            int size = Math.Clamp(pageSize ?? 50, 1, 200), pg = Math.Max(1, page ?? 1);
            var where = new StringBuilder("t.dataset_id=@id");
            if (!string.IsNullOrEmpty(status)) where.Append(" AND t.status=@status");
            if (!string.IsNullOrEmpty(scenario)) where.Append(" AND t.truth_scenario=@scenario");
            if (!string.IsNullOrEmpty(channel)) where.Append(" AND t.channel=@channel");
            if (!string.IsNullOrEmpty(q)) where.Append(int.TryParse(q, out _) ? " AND (t.id=@qi OR t.reference LIKE @qp)" : " AND t.reference LIKE @qp");
            bool join = runId is not null;
            if (join && !string.IsNullOrEmpty(outcome))
                where.Append(outcome switch
                {
                    "acted" => " AND o.tx_id IS NOT NULL",
                    "recovered" => " AND o.resolved_by IN ('R2','R3')",
                    "reversed" => " AND o.final_status='Reversed'",
                    "escalated" => " AND o.escalated=1",
                    "blocked" => " AND o.blocked=1",
                    "incorrect" => " AND o.correct=0",
                    "correct" => " AND o.correct=1",
                    _ => throw new ArgumentException("outcome must be acted, recovered, reversed, escalated, blocked, correct or incorrect")
                });
            string from = "FROM transactions t" + (join ? " LEFT JOIN run_tx_outcomes o ON o.run_id=@runId AND o.tx_id=t.id" : "");
            var p = new { id, runId, status, scenario, channel, qi = int.TryParse(q, out var qi) ? qi : 0, qp = (q ?? "") + "%", off = (pg - 1) * size, size };
            long total = await db.ScalarAsync<long>($"SELECT COUNT(*) {from} WHERE {where}", p);
            var rows = await db.RowsAsync($"""
                SELECT t.id, t.reference, t.channel, t.amount_kobo, t.status, t.debited, t.created_at, t.truth_scenario
                  {(join ? ", o.final_status, o.resolved_by, o.requery_count, o.escalated, o.blocked, o.correct, o.detected_at, o.resolved_at, (o.tx_id IS NOT NULL) AS acted" : "")}
                {from} WHERE {where} ORDER BY t.id LIMIT @off, @size
                """, p);
            return Results.Ok(new { total, page = pg, pageSize = size, rows });
        });

        g.MapGet("/{id:int}/transactions/{txId:int}", async (int id, int txId, int? runId, Db db) =>
        {
            var t = await db.RowAsync("SELECT * FROM transactions WHERE dataset_id=@id AND id=@txId", new { id, txId });
            if (t is null) return Results.NotFound();
            string norm = ((string)t["reference"]!).Trim().TrimStart('\'').Trim().ToUpperInvariant();
            var partner = await db.RowsAsync("SELECT * FROM partner_records WHERE dataset_id=@id AND reference_norm=@norm", new { id, norm });
            object? outcome = null, audit = null, actions = null, exceptions = null;
            if (runId is not null)
            {
                outcome = await db.RowAsync("SELECT * FROM run_tx_outcomes WHERE run_id=@runId AND tx_id=@txId", new { runId, txId });
                audit = await db.RowsAsync("SELECT at, actor, action, detail FROM audit_logs WHERE run_id=@runId AND tx_id=@txId ORDER BY id", new { runId, txId });
                actions = await db.RowsAsync("SELECT action, rule_code, idempotency_key, at FROM recovery_actions WHERE run_id=@runId AND tx_id=@txId ORDER BY id", new { runId, txId });
                exceptions = await db.RowsAsync("SELECT * FROM exception_cases WHERE run_id=@runId AND tx_id=@txId", new { runId, txId });
            }
            return Results.Ok(new { transaction = t, partnerRecords = partner, outcome, audit, actions, exceptions });
        });
    }

    static void ValidateConditions(DatasetConditions c)
    {
        c.StartDay(); // throws on a bad date
        if (c.Days < 1 || c.Days > DatasetConditions.MaxDays) throw new ArgumentException($"days must be between 1 and {DatasetConditions.MaxDays}");
        if (c.Volume < 100 || c.Volume > MaxVolume) throw new ArgumentException($"volume must be between 100 and {MaxVolume:N0}");
        if (c.ScenarioMix.Values.Any(v => v < 0)) throw new ArgumentException("scenario shares cannot be negative");
        if (c.ScenarioMix.Keys.Any(k => !Enum.TryParse<Scenario>(k, true, out _))) throw new ArgumentException("unknown scenario in scenarioMix");
        foreach (var (name, v) in new[] { ("transientFailShare", c.TransientFailShare), ("referenceNoiseRate", c.ReferenceNoiseRate), ("mismatchAmountShare", c.MismatchAmountShare) })
            if (v < 0 || v > 1) throw new ArgumentException($"{name} must be between 0 and 1");
        foreach (var gw in c.Gateways ?? new())
        {
            if (!Enum.TryParse<Channel>(gw.Channel, true, out _)) throw new ArgumentException($"gateway channel '{gw.Channel}' must be Transfer, Card, Pos or Wallet");
            if (gw.FeePercent < 0 || gw.FeePercent > 0.5 || gw.FeeFlatKobo < 0 || gw.FeeCapKobo < 0) throw new ArgumentException($"gateway {gw.Name}: fees must be non-negative (percent at most 0.5)");
            if (gw.LateSettlementShare < 0 || gw.LateSettlementShare > 1 || gw.ReferenceNoiseRate is < 0 or > 1) throw new ArgumentException($"gateway {gw.Name}: shares must be between 0 and 1");
        }
        if (c.DelayProfile is { Count: > 0 } && c.DelayProfile.Any(b => b.MinMinutes < 0 || b.MaxMinutes < b.MinMinutes || b.Share < 0))
            throw new ArgumentException("each delay bucket needs share >= 0 and 0 <= minMinutes <= maxMinutes");
    }

    static void ValidateProfile(SaveProfileRequest q)
    {
        if (string.IsNullOrWhiteSpace(q.Name) || q.Name.Length > 64 || !q.Name.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-'))
            throw new ArgumentException("name must be 1-64 letters, digits, '_' or '-'");
        ValidateConditions(q.Dataset);
        RunEndpoints.ValidateRuntime(q.Runtime);
    }
}
