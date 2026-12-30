using System.Collections.Concurrent;
using System.Text.Json;

sealed class TranscodeService(MediaDb db, ILogger<TranscodeService> logger) : BackgroundService
{
    record Job(Guid Id, MatroskaMerge.Request Input, DateTime Created, string Status = "queued",
        double Seconds = 0, double Speed = 0, double Duration = 0, string? Output = null,
        string? Error = null, DateTime? Finished = null)
    {
        public string Temporary() => Path.Combine(Path.GetDirectoryName(Input.Paths![0])!, $".mediahub-{Id:N}.mkv.partial");
    }

    readonly object gate = new();
    readonly Dictionary<Guid, Job> jobs = new();
    readonly Queue<Guid> queue = new();
    readonly SemaphoreSlim signal = new(0);
    CancellationTokenSource? running;
    static readonly ConcurrentDictionary<Guid, List<FileStream>> Sources = new();

    public static void EnsureUnlocked(string path)
    {
        if (Sources.Values.Any(files => files.Any(f => PathGuard.IsSameOrChild(f.Name, path))))
            throw new IOException("转码任务已锁定源文件，请等待完成或取消任务。");
    }

    static void Acquire(Job job)
    {
        var handles = new List<FileStream>();
        try
        {
            foreach (var path in job.Input.Paths!)
                handles.Add(File.Open(PathGuard.EnsureAllowed(path), FileMode.Open, FileAccess.Read, FileShare.Read));
            Sources[job.Id] = handles;
        }
        catch
        {
            foreach (var handle in handles) handle.Dispose();
            throw;
        }
    }

    static void Release(Guid id)
    {
        if (Sources.TryRemove(id, out var handles))
            foreach (var handle in handles) handle.Dispose();
    }

    void Save(Job job)
    {
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO TranscodeTasks(Id,Data) VALUES($id,$data) ON CONFLICT(Id) DO UPDATE SET Data=$data";
        cmd.Parameters.AddWithValue("$id", job.Id.ToString());
        cmd.Parameters.AddWithValue("$data", JsonSerializer.Serialize(job));
        cmd.ExecuteNonQuery();
        jobs[job.Id] = job;
    }

    void Enqueue(Job job)
    {
        Acquire(job);
        try { Save(job); }
        catch { Release(job.Id); throw; }
        queue.Enqueue(job.Id);
        signal.Release();
    }

    public override Task StartAsync(CancellationToken token)
    {
        using var connection = db.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS TranscodeTasks(Id TEXT PRIMARY KEY, Data TEXT NOT NULL)";
        cmd.ExecuteNonQuery();
        cmd.CommandText = "SELECT Data FROM TranscodeTasks ORDER BY rowid";
        var history = new List<Job>();
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) history.Add(JsonSerializer.Deserialize<Job>(reader.GetString(0))!);
        foreach (var job in history)
        {
            jobs[job.Id] = job;
            if (job.Status == "queued")
            {
                try { Enqueue(job with { Input = MatroskaMerge.Validate(job.Input) }); }
                catch (Exception ex) { Finish(job, "failed", ex.Message); }
            }
            else if (job.Status is "running" or "canceling" or "finishing")
            {
                try { File.Delete(PathGuard.EnsureAllowed(job.Temporary())); } catch { }
                Finish(job, job.Status == "canceling" ? "canceled" : "failed",
                    job.Status == "canceling" ? null : "服务已中断，请检查输出目录后重试。");
            }
        }
        return base.StartAsync(token);
    }

    void Finish(Job job, string status, string? error = null)
    {
        var final = job with { Status = status, Finished = DateTime.UtcNow, Error = error, Speed = 0 };
        try { Save(final); }
        catch (Exception ex)
        {
            jobs[job.Id] = final;
            logger.LogError(ex, "Could not persist transcode result {Id}", job.Id);
        }
        finally { Release(job.Id); }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await signal.WaitAsync(stoppingToken);
                Job job;
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                lock (gate)
                {
                    var id = queue.Dequeue();
                    // A canceled queued job may already have been removed from history.
                    if (!jobs.TryGetValue(id, out var queued) || queued.Status != "queued") continue;
                    job = queued with { Status = "running" };
                    try { Save(job); }
                    catch (Exception ex) { Finish(job, "failed", ex.Message); continue; }
                    running = cts;
                }
                void Progress(double seconds, double speed, double duration)
                {
                    lock (gate)
                        jobs[job.Id] = jobs[job.Id] with { Seconds = seconds, Speed = speed, Duration = duration };
                }
                void FinalizeOutput()
                {
                    lock (gate)
                    {
                        cts.Token.ThrowIfCancellationRequested();
                        Save(jobs[job.Id] with { Status = "finishing" });
                    }
                }
                try
                {
                    var result = await MatroskaMerge.RunAsync(job.Input, db, job.Temporary(), Progress, FinalizeOutput, cts.Token);
                    lock (gate) Finish(jobs[job.Id] with { Output = result.Path }, "completed",
                        result.Indexed ? null : "文件已保存，请手动索引或刷新共享。");
                }
                catch (Exception ex)
                {
                    lock (gate)
                    {
                        var current = jobs[job.Id];
                        if (current.Status == "canceling") Finish(current, "canceled");
                        else Finish(current, "failed", stoppingToken.IsCancellationRequested
                            ? "服务已中断，请检查输出目录后重试。" : ex.Message);
                    }
                }
                finally { lock (gate) running = null; }
            }
        }
        finally { foreach (var id in Sources.Keys) Release(id); }
    }

    IResult Submit(MatroskaMerge.Request request)
    {
        try
        {
            var job = new Job(Guid.NewGuid(), MatroskaMerge.Validate(request), DateTime.UtcNow);
            lock (gate) Enqueue(job);
            return Results.Accepted("/api/transcodes", job);
        }
        catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
    }

    IResult Action(Guid id, string action)
    {
        lock (gate)
        {
            if (!jobs.TryGetValue(id, out var job)) return Results.NotFound(new { error = "转码任务不存在。" });
            try
            {
                switch (action, job.Status)
                {
                    case ("cancel", "queued"):
                        Save(job with { Status = "canceled", Finished = DateTime.UtcNow });
                        Release(job.Id);
                        break;
                    case ("cancel", "running"):
                        Save(job with { Status = "canceling" });
                        running!.Cancel();
                        break;
                    case ("retry", "failed" or "canceled"):
                        return Submit(job.Input);
                    case ("remove", "failed" or "canceled" or "completed"):
                        using (var connection = db.Open())
                        using (var cmd = connection.CreateCommand())
                        {
                            cmd.CommandText = "DELETE FROM TranscodeTasks WHERE Id=$id";
                            cmd.Parameters.AddWithValue("$id", id.ToString());
                            cmd.ExecuteNonQuery();
                        }
                        jobs.Remove(id);
                        break;
                    default: return Results.Conflict(new { error = "当前任务状态不支持此操作。" });
                }
                return Results.Ok(new { ok = true });
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        }
    }

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/files/merge-mkv", (MatroskaMerge.Request request, TranscodeService service) => service.Submit(request));
        app.MapGet("/api/transcodes", (TranscodeService service, HttpResponse response) =>
        {
            response.Headers.CacheControl = "no-store";
            lock (service.gate) return Results.Ok(service.jobs.Values.OrderBy(j => j.Created).ToArray());
        });
        app.MapPost("/api/transcodes/{id:guid}/{action}", (Guid id, string action, TranscodeService service) => service.Action(id, action));
    }
}
