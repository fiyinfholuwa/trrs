using System.Data.Common;
using System.Globalization;
using System.Reflection;
using System.Text;
using MySqlConnector;
using Trrs.Core;

namespace Trrs.Api.Data;

/// <summary>Thin ADO.NET helper over MySqlConnector. Parameters are passed as anonymous objects: new { id = 5 } binds @id.</summary>
public sealed class Db
{
    public string ConnectionString { get; }
    public Db(IConfiguration cfg)
    {
        var cs = cfg.GetConnectionString("Trrs") ?? throw new InvalidOperationException("ConnectionStrings:Trrs is not set");
        var b = new MySqlConnectionStringBuilder(cs) { AllowUserVariables = true, DefaultCommandTimeout = 600 };
        ConnectionString = b.ConnectionString;
    }

    public async Task<MySqlConnection> OpenAsync()
    {
        var c = new MySqlConnection(ConnectionString);
        await c.OpenAsync();
        return c;
    }

    public static MySqlCommand Cmd(MySqlConnection c, string sql, object? p = null, MySqlTransaction? tx = null)
    {
        var cmd = new MySqlCommand(sql, c, tx);
        if (p is not null)
            foreach (var prop in p.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                cmd.Parameters.AddWithValue("@" + prop.Name, prop.GetValue(p) ?? DBNull.Value);
        return cmd;
    }

    public async Task<int> ExecAsync(string sql, object? p = null)
    {
        await using var c = await OpenAsync();
        await using var cmd = Cmd(c, sql, p);
        return await cmd.ExecuteNonQueryAsync();
    }

    public async Task<long> InsertAsync(string sql, object? p = null)
    {
        await using var c = await OpenAsync();
        await using var cmd = Cmd(c, sql, p);
        await cmd.ExecuteNonQueryAsync();
        return cmd.LastInsertedId;
    }

    public async Task<T?> ScalarAsync<T>(string sql, object? p = null)
    {
        await using var c = await OpenAsync();
        await using var cmd = Cmd(c, sql, p);
        var v = await cmd.ExecuteScalarAsync();
        if (v is null || v is DBNull) return default;
        return (T)Convert.ChangeType(v, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture);
    }

    /// <summary>Runs a query and returns each row as a dictionary with camelCase keys, ready to serialise.</summary>
    public async Task<List<Dictionary<string, object?>>> RowsAsync(string sql, object? p = null)
    {
        await using var c = await OpenAsync();
        await using var cmd = Cmd(c, sql, p);
        await using var r = await cmd.ExecuteReaderAsync();
        return await ReadRows(r);
    }

    public async Task<Dictionary<string, object?>?> RowAsync(string sql, object? p = null) =>
        (await RowsAsync(sql, p)).FirstOrDefault();

    public static async Task<List<Dictionary<string, object?>>> ReadRows(DbDataReader r)
    {
        var list = new List<Dictionary<string, object?>>();
        var names = Enumerable.Range(0, r.FieldCount).Select(i => Camel(r.GetName(i))).ToArray();
        // MySQL reports JSON columns as JSON; MariaDB stores them as LONGTEXT, so also match the underlying column name
        // (which survives aliases such as profile_json AS profile) against the JSON columns declared in schema.sql.
        var schema = r.CanGetColumnSchema() ? r.GetColumnSchema() : null;
        var jsonCols = Enumerable.Range(0, r.FieldCount).Select(i =>
            r.GetDataTypeName(i).Equals("JSON", StringComparison.OrdinalIgnoreCase) ||
            (schema?[i].BaseColumnName is { Length: > 0 } b && JsonColumns.Contains(b))).ToArray();
        while (await r.ReadAsync())
        {
            var row = new Dictionary<string, object?>(r.FieldCount);
            for (int i = 0; i < r.FieldCount; i++)
            {
                object? v = r.IsDBNull(i) ? null : r.GetValue(i);
                if (v is not null && jsonCols[i]) v = System.Text.Json.JsonDocument.Parse(v.ToString()!).RootElement.Clone();
                row[names[i]] = v;
            }
            list.Add(row);
        }
        return list;
    }

    /// <summary>Names of the columns declared JSON in schema.sql.</summary>
    static readonly HashSet<string> JsonColumns = LoadJsonColumns();
    static HashSet<string> LoadJsonColumns()
    {
        using var st = typeof(Db).Assembly.GetManifestResourceStream("schema.sql");
        if (st is null) return new(StringComparer.OrdinalIgnoreCase);
        var sql = new StreamReader(st).ReadToEnd();
        return System.Text.RegularExpressions.Regex.Matches(sql, @"^\s*(\w+)\s+JSON\b", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public static string Camel(string snake)
    {
        var parts = snake.Split('_');
        var sb = new StringBuilder(parts[0]);
        foreach (var p in parts.Skip(1)) if (p.Length > 0) sb.Append(char.ToUpperInvariant(p[0])).Append(p[1..]);
        return sb.ToString();
    }
}

/// <summary>Whether the schema has been set up, and the last database error if it has not.</summary>
public static class DbStatus
{
    public static volatile bool Ready;
    public static volatile string? LastError;
    public static string Host = "";
}

/// <summary>Creates the schema and seed data on start-up.</summary>
public static class SchemaInitializer
{
    /// <summary>Runs the set-up in the background and retries until the database is reachable, so the API still starts
    /// (and /api/health explains the problem) when the database is down or misconfigured.</summary>
    public static void StartWithRetry(Db db, ILogger log, IConfiguration cfg, CancellationToken stop) => _ = Task.Run(async () =>
    {
        try { var b = new MySqlConnector.MySqlConnectionStringBuilder(db.ConnectionString); DbStatus.Host = $"{b.Server}:{b.Port}"; } catch { }
        var wait = TimeSpan.FromSeconds(5);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await RunAsync(db, log, cfg);
                DbStatus.Ready = true; DbStatus.LastError = null;
                log.LogInformation("Database ready");
                return;
            }
            catch (Exception ex)
            {
                DbStatus.LastError = Describe(ex);
                log.LogError("Database set-up failed, retrying in {Seconds} s: {Error}", wait.TotalSeconds, DbStatus.LastError);
            }
            try { await Task.Delay(wait, stop); } catch (OperationCanceledException) { return; }
            wait = TimeSpan.FromSeconds(Math.Min(60, wait.TotalSeconds * 2));
        }
    });

    /// <summary>Readable reason for a connection failure, including the inner cause (DNS, refused, access denied).</summary>
    public static string Describe(Exception ex)
    {
        var host = DbStatus.Host;
        var msg = ex.Message;
        for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException) msg += " → " + inner.Message;
        return string.IsNullOrEmpty(host) ? msg : $"{msg} (server '{host}')";
    }

    public static async Task RunAsync(Db db, ILogger log, IConfiguration cfg)
    {
        string sql;
        using (var s = typeof(SchemaInitializer).Assembly.GetManifestResourceStream("schema.sql")!)
        using (var rd = new StreamReader(s)) sql = await rd.ReadToEndAsync();

        await using var c = await db.OpenAsync();
        foreach (var stmt in System.Text.RegularExpressions.Regex.Split(sql.Replace("\r", ""), @"^;;[ \t]*$", System.Text.RegularExpressions.RegexOptions.Multiline))
        {
            var text = string.Join('\n', stmt.Split('\n').Where(l => !l.TrimStart().StartsWith("--"))).Trim();
            if (text.Length == 0) continue;
            await using var cmd = Db.Cmd(c, text);
            await cmd.ExecuteNonQueryAsync();
        }

        // Rules R1-R4
        if (await db.ScalarAsync<long>("SELECT COUNT(*) FROM rules") == 0)
        {
            foreach (var r in RuleCatalogue.Default()) await InsertRule(db, r, "system");
            log.LogInformation("Seeded default rules R1-R4");
        }
        if (await db.ScalarAsync<long>("SELECT COUNT(*) FROM engine_settings") == 0)
            await db.ExecAsync("INSERT INTO engine_settings (id, settings_json, updated_by) VALUES (1, @j, 'system')", new { j = Json.Write(new EngineSettings()) });

        // Built-in profiles are refreshed on every start so new ones appear after an upgrade.
        foreach (var p in BuiltInProfiles.All())
            await db.ExecAsync("""
                INSERT INTO test_profiles (name, description, profile_json, is_builtin) VALUES (@name, @desc, @json, 1)
                ON DUPLICATE KEY UPDATE description = VALUES(description), profile_json = VALUES(profile_json)
                """, new { name = p.Name, desc = p.Description, json = Json.Write(p) });

        // First admin account, from configuration.
        if (await db.ScalarAsync<long>("SELECT COUNT(*) FROM users") == 0)
        {
            var user = cfg["Trrs:SeedAdmin:Username"] ?? "admin";
            var pass = cfg["Trrs:SeedAdmin:Password"];
            if (string.IsNullOrWhiteSpace(pass))
                log.LogWarning("No users exist and Trrs:SeedAdmin:Password is not set, so no admin account was created.");
            else
            {
                await db.ExecAsync("INSERT INTO users (username, full_name, role, password_hash) VALUES (@u, 'Administrator', 'admin', @h)",
                    new { u = user, h = Services.PasswordHasher.Hash(pass) });
                log.LogInformation("Created admin account '{User}'. Change its password after first sign-in.", user);
            }
        }
        // Clean up jobs left running by a previous process.
        await db.ExecAsync("UPDATE jobs SET status='failed', message='Interrupted by restart', finished_at=NOW() WHERE status IN ('queued','running')");
        await db.ExecAsync("UPDATE experiment_runs SET status='failed', error='Interrupted by restart' WHERE status IN ('queued','running')");
        await db.ExecAsync("UPDATE sweeps SET status='failed' WHERE status IN ('queued','running')");
        await db.ExecAsync("UPDATE datasets SET status='failed', error='Interrupted by restart' WHERE status IN ('queued','generating')");
    }

    public static Task InsertRule(Db db, Rule r, string by) => db.ExecAsync("""
        INSERT INTO rules (code, name, priority, conditions_json, action, is_active, updated_by)
        VALUES (@code, @name, @priority, @cond, @action, @active, @by)
        """, new { code = r.Code, name = r.Name, priority = r.Priority, cond = System.Text.Json.JsonSerializer.Serialize(r.Conditions),
                   action = r.Action, active = r.IsActive, by });
}
