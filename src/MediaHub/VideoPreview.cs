using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;

// One decoder at a time. Playback and file operations never wait for the work queue.
sealed partial class VideoPreview(MediaDb db, PreviewCache cache, ILogger<VideoPreview> logger) : BackgroundService
{
    readonly record struct Job(long Id, bool Sheet);
    enum Priority { Click, Visible, Indexed, Sweep }
    readonly object gate = new();
    readonly Dictionary<Job, Priority> waiting = new();
    readonly Queue<Job>[] queues = [new(), new(), new(), new()];
    readonly SemaphoreSlim wake = new(0, 1);
    Job? running;
    Priority current;
    CancellationTokenSource? decoder;
    TaskCompletionSource? released;
    int busy;
    long resumeAt;

    void EnqueueVideo(long id)
    {
        Enqueue(new(id, false), Priority.Indexed);
        Enqueue(new(id, true), Priority.Indexed);
    }

    void Enqueue(Job job, Priority priority)
    {
        lock (gate)
        {
            if (held.ContainsKey(job)) return;
            if (running == job)
            {
                if (priority < current) current = priority;
                return;
            }
            if (waiting.TryGetValue(job, out var previous) && previous <= priority) return;
            waiting[job] = priority;
            queues[(int)priority].Enqueue(job);
            if (priority <= Priority.Visible && current > priority) decoder?.Cancel();
            if (wake.CurrentCount == 0) wake.Release();
        }
    }

    public IResult Get(long id, HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var sheet = context.Request.Query["sheet"] == "1";
        if (cache.Resolve(id) is not { } source) return Results.NotFound();
        if (cache.Read(source, sheet) is { } data)
            return data.Length == 0 ? Results.NoContent() : Results.File(data, "image/jpeg");
        Enqueue(new(id, sheet), sheet ? Priority.Click : Priority.Visible);
        context.Response.Headers.RetryAfter = "1";
        return Results.StatusCode(StatusCodes.Status202Accepted);
    }

    // A short grace period bridges successive Range and WinFsp reads.
    public void NoteRead(int milliseconds = 3000)
    {
        lock (gate)
        {
            resumeAt = Math.Max(resumeAt, Environment.TickCount64 + milliseconds);
            decoder?.Cancel();
        }
    }

    public async Task WithForegroundAsync(Func<Task> action, bool waitForHandles)
    {
        Task? release;
        lock (gate)
        {
            busy++;
            decoder?.Cancel();
            release = released?.Task;
        }
        try
        {
            // Windows may deny a rename/delete until FFmpeg closes its input.
            if (waitForHandles && release != null) await Task.WhenAny(release, Task.Delay(1500));
            await action();
        }
        finally
        {
            lock (gate)
            {
                busy--;
                resumeAt = Math.Max(resumeAt, Environment.TickCount64 + 2000);
            }
        }
    }

    bool Paused => manuallyPaused || busy != 0 || Environment.TickCount64 < resumeAt;

    Job? Take(CancellationTokenSource cts)
    {
        lock (gate)
        {
            if (Paused) return null;
            for (int i = 0; i < queues.Length; i++)
            {
                while (queues[i].TryDequeue(out var job))
                {
                    if (!waiting.TryGetValue(job, out var priority) || (int)priority != i) continue;
                    waiting.Remove(job);
                    running = job;
                    frames = 0;
                    current = priority;
                    decoder = cts;
                    released = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    return job;
                }
            }
            return null;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        db.VideoIndexed += EnqueueVideo;
        try
        {
            long cursor = 0, nextScan = 0;
            while (!stoppingToken.IsCancellationRequested)
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                if (Take(cts) is not { } job)
                {
                    bool scan;
                    lock (gate) scan = !Paused && Environment.TickCount64 >= nextScan;
                    if (scan)
                    {
                        try
                        {
                            var batch = db.PreviewCandidates(cursor);
                            foreach (var row in batch)
                            {
                                cursor = row.Id;
                                if (!MediaFormats.IsVideoExtension(row.Path)) continue;
                                Enqueue(new(row.Id, false), Priority.Sweep);
                                Enqueue(new(row.Id, true), Priority.Sweep);
                            }
                            if (batch.Count != 0) continue;
                            cursor = 0;
                            nextScan = Environment.TickCount64 + 600000;
                            cache.Prune(() =>
                            {
                                lock (gate) return stoppingToken.IsCancellationRequested || Paused || waiting.Count != 0;
                            });
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning("Preview scan failed ({Type})", ex.GetType().Name);
                            nextScan = Environment.TickCount64 + 30000;
                        }
                    }
                    await wake.WaitAsync(500, stoppingToken);
                    continue;
                }
                PreviewCache.Source? source = null;
                bool rebuild;
                lock (gate) rebuild = forced.Contains(job);
                string outcome = "unavailable";
                try
                {
                    source = cache.Resolve(job.Id);
                    if (source == null) continue;
                    bool? cached = cache.Status(source, job.Sheet);
                    if (!rebuild && cached.HasValue)
                    {
                        outcome = cached.Value ? "ready" : "decode";
                        continue;
                    }
                    cts.Token.ThrowIfCancellationRequested();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(job.Sheet ? 90 : 15));
                    var bytes = job.Sheet ? await SheetAsync(source.Path, timeout.Token)
                                          : await CoverAsync(source.Path, timeout.Token);
                    cts.Token.ThrowIfCancellationRequested();
                    if (source != cache.Resolve(job.Id)) continue;
                    if (bytes.Length > 0)
                    {
                        cache.Save(source, job.Sheet, bytes);
                        outcome = "ready";
                    }
                    else
                    {
                        outcome = "decode";
                        if (cached != true) cache.Failed(source, job.Sheet);
                    }
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    outcome = ex is OperationCanceledException ? "timeout" : "decode";
                    if (source != null && !cts.IsCancellationRequested && !rebuild) cache.Failed(source, job.Sheet);
                    logger.LogDebug("Preview {Id} skipped ({Type})", job.Id, ex.GetType().Name);
                }
                finally
                {
                    lock (gate)
                    {
                        running = null;
                        decoder = null;
                        released!.TrySetResult();
                        released = null;
                        if (cts.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
                            Enqueue(job, current);
                        else
                        {
                            outcomes[job] = outcome;
                            forced.Remove(job);
                        }
                    }
                }
            }
        }
        finally { db.VideoIndexed -= EnqueueVideo; }
    }

    async Task<byte[]> SheetAsync(string path, CancellationToken token)
    {
        var (_, duration) = await MatroskaTracks.Probe(path, token);
        if (duration <= 0 || duration >= TimeSpan.MaxValue.TotalSeconds) return [];

        const int width = 480, height = 270;
        using var sheet = new Bitmap(width * 4, height * 4);
        using var canvas = Graphics.FromImage(sheet);
        canvas.Clear(Color.FromArgb(7, 12, 22));
        canvas.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var font = new Font("Consolas", 22, FontStyle.Bold, GraphicsUnit.Pixel);
        using var shade = new SolidBrush(Color.FromArgb(205, 4, 8, 15));
        using var ink = new SolidBrush(Color.FromArgb(255, 226, 166));
        for (int i = 0; i < 16; i++)
        {
            token.ThrowIfCancellationRequested();
            PathGuard.EnsureAllowed(path);
            // Leave room for the final frame on sub-second clips.
            double position = (duration < 1 ? Math.Max(0, duration - 0.04) : duration) * (i + 0.5) / 16;
            var frame = await ExtractAsync(path, token, position);
            // A final seek can land beyond the last decodable frame of a short clip.
            if (frame.Length == 0)
            {
                position = Math.Max(0, position - 0.25);
                frame = await ExtractAsync(path, token, position);
                if (frame.Length == 0) return [];
            }
            using var stream = new MemoryStream(frame);
            using var image = Image.FromStream(stream);
            int x = i % 4 * width, y = i / 4 * height;
            var ratio = Math.Min((width - 4.0) / image.Width, (height - 4.0) / image.Height);
            int w = (int)(image.Width * ratio), h = (int)(image.Height * ratio);
            canvas.DrawImage(image, x + (width - w) / 2, y + (height - h) / 2, w, h);
            var time = TimeSpan.FromSeconds(duration < 32 ? position : Math.Round(position, MidpointRounding.AwayFromZero));
            var label = FormattableString.Invariant($"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}");
            if (duration < 32) label += FormattableString.Invariant($".{time.Milliseconds:000}");
            var size = canvas.MeasureString(label, font);
            canvas.FillRectangle(shade, x + 10, y + height - 42, size.Width + 12, 32);
            canvas.DrawString(label, font, ink, x + 16, y + height - 39);
            lock (gate) frames = i + 1;
        }
        using var output = new MemoryStream();
        sheet.Save(output, ImageFormat.Jpeg);
        return output.ToArray();
    }

    static bool HasPicture(byte[] jpeg)
    {
        if (jpeg.Length == 0) return false;
        using var stream = new MemoryStream(jpeg);
        using var image = new Bitmap(stream);
        // Ignore letterbox bars and isolated bright pixels on an otherwise black frame.
        int lit = 0;
        for (int y = 0; y < 18; y++)
        for (int x = 0; x < 32; x++)
        {
            var pixel = image.GetPixel((2 * x + 1) * image.Width / 64, (2 * y + 1) * image.Height / 36);
            if (pixel.R * 3 + pixel.G * 6 + pixel.B >= 320 && ++lit >= 30) return true;
        }
        return false;
    }

    static async Task<byte[]> CoverAsync(string path, CancellationToken token)
    {
        var opening = await ExtractAsync(path, token);
        if (HasPicture(opening)) return opening;

        var (_, duration) = await MatroskaTracks.Probe(path, token);
        if (duration <= 0) return [];
        foreach (var fraction in new[] { 0.20, 0.50, 0.75 })
        {
            token.ThrowIfCancellationRequested();
            var frame = await ExtractAsync(PathGuard.EnsureAllowed(path), token, duration * fraction, cover: true);
            if (HasPicture(frame)) return frame;
        }
        return [];
    }

    static async Task<byte[]> ExtractAsync(string path, CancellationToken token, double? position = null, bool cover = false)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        // Scale before sampling to bound frame storage, including for 4K sources.
        string filter = position.HasValue && !cover
            ? "scale=480:270:force_original_aspect_ratio=decrease:force_divisible_by=2"
            : "scale=640:360:force_original_aspect_ratio=decrease:force_divisible_by=2" + (position.HasValue ? "" : ",thumbnail=24");
        if (position.HasValue)
        {
            info.ArgumentList.Add("-ss");
            info.ArgumentList.Add(position.Value.ToString("F6", CultureInfo.InvariantCulture));
            // A nearby keyframe is sufficient for covers. Keep accurate seeks for timed sheets.
            if (cover && position.Value >= 10) info.ArgumentList.Add("-noaccurate_seek");
        }
        string[] args = ["-nostdin", "-loglevel", "quiet", "-threads", "1", "-protocol_whitelist", "file",
            "-format_whitelist", MatroskaMerge.VideoFormats, "-i", path, "-map", "0:V:0",
            "-filter_threads", "1", "-vf", filter,
            "-frames:v", "1", "-threads", "1", "-c:v", "mjpeg", "-q:v", "4", "-f", "image2pipe", "pipe:1"];
        foreach (var arg in args) info.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new InvalidOperationException();
        using var abort = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });
        try
        {
            try { process.PriorityClass = ProcessPriorityClass.Idle; }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
            using var output = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(output, token);
            await process.WaitForExitAsync(token);
            return process.ExitCode == 0 ? output.ToArray() : [];
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                await process.WaitForExitAsync();
            }
        }
    }
}
