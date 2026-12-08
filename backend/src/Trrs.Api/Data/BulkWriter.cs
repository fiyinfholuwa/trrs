using System.Globalization;
using System.Text;
using MySqlConnector;

namespace Trrs.Api.Data;

/// <summary>Writes large row sets. Uses LOAD DATA LOCAL INFILE from an in-memory stream when the server allows it
/// (fastest), otherwise falls back to multi-row INSERT statements. Mode is set by Trrs:BulkMode = auto | loaddata | insert.</summary>
public sealed class BulkWriter
{
    private readonly Db _db; private readonly ILogger<BulkWriter> _log; private readonly string _mode;
    private bool? _loadDataWorks;
    public BulkWriter(Db db, ILogger<BulkWriter> log, IConfiguration cfg)
    { _db = db; _log = log; _mode = (cfg["Trrs:BulkMode"] ?? "auto").ToLowerInvariant(); }

    public string LastMethod { get; private set; } = "";

    public async Task WriteAsync(string table, string[] columns, IEnumerable<object?[]> rows, Action<long>? progress = null, int chunk = 50_000)
    {
        long written = 0;
        foreach (var batch in rows.Chunk(chunk))
        {
            await WriteChunk(table, columns, batch);
            written += batch.Length;
            progress?.Invoke(written);
        }
    }

    private async Task WriteChunk(string table, string[] columns, object?[][] rows)
    {
        if (_mode != "insert" && _loadDataWorks != false)
        {
            try
            {
                await LoadData(table, columns, rows);
                _loadDataWorks = true; LastMethod = "LOAD DATA LOCAL INFILE";
                return;
            }
            catch (Exception ex) when (_mode == "auto" && _loadDataWorks is null)
            {
                _loadDataWorks = false;
                _log.LogWarning("LOAD DATA LOCAL INFILE is not available ({Msg}); using multi-row INSERT instead. " +
                                "Run SET GLOBAL local_infile = 1 on the server for faster loading.", ex.Message);
            }
        }
        await Insert(table, columns, rows);
        LastMethod = "multi-row INSERT";
    }

    private async Task LoadData(string table, string[] columns, object?[][] rows)
    {
        var csb = new MySqlConnectionStringBuilder(_db.ConnectionString) { AllowLoadLocalInfile = true };
        await using var c = new MySqlConnection(csb.ConnectionString);
        await c.OpenAsync();
        var sb = new StringBuilder(rows.Length * 120);
        foreach (var row in rows)
        {
            for (int i = 0; i < row.Length; i++)
            {
                if (i > 0) sb.Append('\t');
                sb.Append(Tsv(row[i]));
            }
            sb.Append('\n');
        }
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(sb.ToString()));
        var loader = new MySqlBulkLoader(c)
        {
            TableName = table, Local = true, SourceStream = ms, FieldTerminator = "\t", LineTerminator = "\n",
            CharacterSet = "utf8mb4", NumberOfLinesToSkip = 0, EscapeCharacter = '\\'
        };
        loader.Columns.AddRange(columns);
        await loader.LoadAsync();
    }

    private async Task Insert(string table, string[] columns, object?[][] rows)
    {
        await using var c = await _db.OpenAsync();
        await using var tx = await c.BeginTransactionAsync();
        string head = $"INSERT INTO {table} ({string.Join(",", columns)}) VALUES ";
        foreach (var part in rows.Chunk(1000))
        {
            var sb = new StringBuilder(head, part.Length * 140);
            for (int r = 0; r < part.Length; r++)
            {
                if (r > 0) sb.Append(',');
                sb.Append('(');
                for (int i = 0; i < part[r].Length; i++) { if (i > 0) sb.Append(','); sb.Append(Sql(part[r][i])); }
                sb.Append(')');
            }
            await using var cmd = new MySqlCommand(sb.ToString(), c, tx);
            await cmd.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    private static string Tsv(object? v) => v switch
    {
        null => "\\N",
        bool b => b ? "1" : "0",
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString()!.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n")
    };

    private static string Sql(object? v) => v switch
    {
        null => "NULL",
        bool b => b ? "1" : "0",
        DateTime d => "'" + d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "'",
        DateOnly d => "'" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "'",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => "'" + MySqlHelper.EscapeString(v.ToString()!) + "'"
    };
}
