using System.Diagnostics;
using System.Threading.Channels;
using Trrs.Api.Data;

namespace Trrs.Api.Services;

public sealed class JobContext
{
    private readonly Db _db; private readonly Stopwatch _since = Stopwatch.StartNew();
    public string Id { get; }
    public CancellationToken Cancel { get; }
    internal JobContext(Db db, string id, CancellationToken ct) { _db = db; Id = id; Cancel = ct; }

    /// <summary>Records progress (0..1). Writes to the database at most twice a second.</summary>
    public void Report(double progress, string? message = null, bool force = false)
    {
        // Progress points double as cancellation checkpoints: when the API shuts down the job stops here.
        Cancel.ThrowIfCancellationRequested();
        if (!force && _since.ElapsedMilliseconds < 500) return;
        _since.Restart();
        _ = _db.ExecAsync("UPDATE jobs SET progress=@p, message=COALESCE(@m, message) WHERE id=@id",
            new { p = Math.Clamp(progress, 0, 1), m = message, id = Id });
    }
}

/// <summary>Single background worker. Jobs run one at a time, so two million-row datasets never compete for memory.</summary>
public sealed class JobQueue : BackgroundService
{
    private readonly Channel<(string id, Func<JobContext, Task> work)> _channel = Channel.CreateUnbounded<(string, Func<JobContext, Task>)>();
    private readonly Db _db; private readonly ILogger<JobQueue> _log;
    public JobQueue(Db db, ILogger<JobQueue> log) { _db = db; _log = log; }

    private int _pending;
    /// <summary>Jobs queued or running.</summary>
    public int Pending => Volatile.Read(ref _pending);

    public async Task<string> EnqueueAsync(string kind, string title, int? refId, string user, Func<JobContext, Task> work)
    {
        var id = Guid.NewGuid().ToString("N");
        await _db.ExecAsync("INSERT INTO jobs (id, kind, title, ref_id, created_by) VALUES (@id, @kind, @title, @refId, @user)",
            new { id, kind, title, refId, user });
        Interlocked.Increment(ref _pending);
        await _channel.Writer.WriteAsync((id, work));
        return id;
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await foreach (var (id, work) in _channel.Reader.ReadAllAsync(stop))
        {
            var ctx = new JobContext(_db, id, stop);
            await _db.ExecAsync("UPDATE jobs SET status='running' WHERE id=@id", new { id });
            try
            {
                await work(ctx);
                await _db.ExecAsync("UPDATE jobs SET status='done', progress=1, finished_at=NOW() WHERE id=@id", new { id });
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                _log.LogWarning("Job {Id} stopped because the API is shutting down", id);
                await _db.ExecAsync("UPDATE jobs SET status='failed', message='Stopped by API shutdown', finished_at=NOW() WHERE id=@id", new { id });
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Job {Id} failed", id);
                await _db.ExecAsync("UPDATE jobs SET status='failed', message=@m, finished_at=NOW() WHERE id=@id",
                    new { id, m = Trim(ex.Message, 500) });
            }
            finally { Interlocked.Decrement(ref _pending); GC.Collect(); }
        }
    }

    public static string Trim(string s, int n) => s.Length <= n ? s : s[..n];
}

/// <summary>Keeps a sleeping host (such as Render's free plan, which stops a service after ~15 minutes without
/// incoming requests) awake while jobs are queued or running, by calling the API's own public URL.
/// The URL comes from Trrs:PublicUrl, or RENDER_EXTERNAL_URL, which Render sets automatically. Without either it does nothing.</summary>
public sealed class KeepAwake : BackgroundService
{
    private readonly JobQueue _jobs; private readonly ILogger<KeepAwake> _log; private readonly string? _url;
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    public KeepAwake(JobQueue jobs, IConfiguration cfg, ILogger<KeepAwake> log)
    {
        _jobs = jobs; _log = log;
        var baseUrl = cfg["Trrs:PublicUrl"] is { Length: > 0 } own ? own : Environment.GetEnvironmentVariable("RENDER_EXTERNAL_URL");
        _url = string.IsNullOrWhiteSpace(baseUrl) ? null : baseUrl.TrimEnd('/') + "/api/health";
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (_url is null) return;
        _log.LogInformation("Keep-awake is on: {Url} is called every {Minutes} min while jobs are running", _url, Every.TotalMinutes);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var timer = new PeriodicTimer(Every);
        while (await timer.WaitForNextTickAsync(stop))
        {
            if (_jobs.Pending == 0) continue;
            try { using var _ = await http.GetAsync(_url, stop); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _log.LogWarning("Keep-awake call failed: {Message}", ex.Message); }
        }
    }
}
