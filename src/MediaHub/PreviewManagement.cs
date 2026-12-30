sealed partial class VideoPreview
{
    readonly Dictionary<Job, Priority> held = new();
    readonly HashSet<Job> forced = new();
    readonly Dictionary<Job, string> outcomes = new();
    bool manuallyPaused;
    int frames;

    public static void Map(WebApplication app)
    {
        var api = app.MapGroup("/api/previews");
        api.MapGet("", (VideoPreview service, HttpContext context, string? filter, string? search, int? page) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return service.Snapshot(filter, search, page ?? 1);
        });
        api.MapPost("/{action}", (string action, VideoPreview service) => service.ControlQueue(action));
        api.MapPost("/{id:long}/{kind}/{action}", (long id, string kind, string action, VideoPreview service) =>
            service.Control(id, kind, action));
    }

    IResult ControlQueue(string action)
    {
        lock (gate)
        {
            switch (action)
            {
                case "pause":
                    manuallyPaused = true;
                    decoder?.Cancel();
                    break;
                case "resume":
                    manuallyPaused = false;
                    if (wake.CurrentCount == 0) wake.Release();
                    break;
                case "retry":
                    foreach (var job in outcomes.Where(pair => pair.Value != "ready").Select(pair => pair.Key).ToArray())
                        if (running != job && !held.ContainsKey(job)) Rebuild(job, Priority.Indexed);
                    break;
                default: return Results.BadRequest();
            }
            return Results.Ok(new { ok = true });
        }
    }

    void Rebuild(Job job, Priority priority)
    {
        outcomes.Remove(job);
        forced.Add(job);
        Enqueue(job, priority);
    }

    IResult Control(long id, string kind, string action)
    {
        if (id <= 0 || kind is not ("cover" or "sheet")) return Results.BadRequest();
        var path = db.GetVideoPath(id);
        if (path == null || !MediaFormats.IsVideoExtension(path)) return Results.NotFound();
        var job = new Job(id, kind == "sheet");
        lock (gate)
        {
            switch (action)
            {
                case "pause" when running == job:
                    held[job] = current;
                    decoder?.Cancel();
                    break;
                case "pause" when waiting.Remove(job, out var priority):
                    held[job] = priority;
                    break;
                case "resume" when held.Remove(job, out var saved):
                    Enqueue(job, saved);
                    break;
                case "retry" when outcomes.TryGetValue(job, out var result) && result != "ready":
                case "regenerate":
                    if (running == job || held.ContainsKey(job)) return Results.Conflict();
                    Rebuild(job, Priority.Click);
                    break;
                default: return Results.Conflict();
            }
            return Results.Ok(new { ok = true });
        }
    }

    sealed record Row(long Id, string Name, string Kind, string State, string? Reason, int Position, int Frames, bool Forced);

    IResult Snapshot(string? filter, string? search, int page)
    {
        // Only read indexed metadata. Never open source videos or run decoders during polling.
        var catalog = new Dictionary<long, string>();
        using (var c = db.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT Id,Name,Path FROM Items WHERE IsDirectory=0 ORDER BY Id";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                if (MediaFormats.IsVideoExtension(reader.GetString(2))) catalog.Add(reader.GetInt64(0), reader.GetString(1));
        }

        Job? active;
        bool paused, yielding;
        int completedFrames;
        Dictionary<Job, string> results;
        HashSet<Job> suspended, rebuilding;
        var positions = new Dictionary<Job, int>();
        lock (gate)
        {
            active = running;
            completedFrames = frames;
            paused = manuallyPaused;
            yielding = busy != 0 || Environment.TickCount64 < resumeAt;
            results = new(outcomes);
            suspended = new(held.Keys);
            rebuilding = new(forced);
            for (int i = 0; i < queues.Length; i++)
                foreach (var job in queues[i])
                    if (waiting.TryGetValue(job, out var priority) && (int)priority == i && catalog.ContainsKey(job.Id))
                        positions.TryAdd(job, positions.Count + 1);
        }

        var counts = new Dictionary<string,int> { ["ready"]=0, ["failed"]=0, ["queued"]=0, ["running"]=0, ["paused"]=0, ["pending"]=0 };
        var rows = new List<Row>();
        Row? currentRow = null;
        foreach (var (id, name) in catalog)
        {
            for (int k = 0; k < 2; k++)
            {
                var job = new Job(id, k == 1);
                results.TryGetValue(job, out var result);
                int position = positions.GetValueOrDefault(job);
                var state = suspended.Contains(job) ? "paused" : job == active ? "running" :
                    position > 0 ? "queued" : result == null ? "pending" : result == "ready" ? "ready" : "failed";
                counts[state]++;
                var row = new Row(id, name, job.Sheet ? "sheet" : "cover", state, state == "failed" ? result : null,
                    position, job == active ? completedFrames : 0, rebuilding.Contains(job));
                if (state == "running") currentRow = row;
                if (filter is not (null or "" or "all") && filter != state) continue;
                if (!string.IsNullOrWhiteSpace(search) && !name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                rows.Add(row);
            }
        }
        const int limit = 30;
        int pages = Math.Max(1, (rows.Count + limit - 1) / limit);
        page = Math.Clamp(page, 1, pages);
        var items = rows.OrderBy(x => x.State switch { "running"=>0,"queued"=>1,"paused"=>2,"failed"=>3,"pending"=>4,_=>5 })
            .ThenBy(x => x.Position).Skip((page - 1) * limit).Take(limit).ToArray();
        return Results.Ok(new { paused, yielding, active = currentRow, counts, total = catalog.Count * 2,
            cache = cache.Usage(), items, page, pages });
    }
}
