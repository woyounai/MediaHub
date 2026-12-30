using System.Collections.Concurrent;
using System.Threading.Channels;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using Microsoft.Extensions.Caching.Memory;

sealed class VideoPreview(MediaDb db) : BackgroundService
{
    readonly record struct SheetKey(long Id, string Path, long Size, DateTime Modified);
    readonly Channel<SheetKey> queue = Channel.CreateBounded<SheetKey>(new BoundedChannelOptions(8) { SingleReader = true });
    readonly ConcurrentDictionary<SheetKey, long> pending = new();
    readonly MemoryCache sheets = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });

    IResult RequestSheet(SheetKey key, HttpContext context)
    {
        if (sheets.TryGetValue(key, out byte[]? bytes))
            return bytes is { Length: > 0 } ? Results.File(bytes, "image/jpeg") : Results.NoContent();

        // Polls also renew interest, so abandoned selections expire without a separate cancel API.
        long now = Environment.TickCount64;
        if (pending.TryAdd(key, now))
        {
            if (!queue.Writer.TryWrite(key)) pending.TryRemove(key, out _);
        }
        else if (pending.TryGetValue(key, out var last)) pending.TryUpdate(key, now, last);
        context.Response.Headers.RetryAfter = "1";
        return Results.StatusCode(StatusCodes.Status202Accepted);
    }

    bool Wanted(SheetKey key) => pending.TryGetValue(key, out var last) && Environment.TickCount64 - last < 5000;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var key in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (!Wanted(key) || sheets.TryGetValue(key, out _) || db.GetVideoPath(key.Id) != key.Path) continue;
                var file = new FileInfo(PathGuard.EnsureAllowed(key.Path));
                if (!file.Exists || file.Length != key.Size || file.LastWriteTimeUtc != key.Modified ||
                    DownloadService.IsIncompletePath(key.Path)) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                var bytes = await SheetAsync(key, timeout.Token);
                if (bytes != null) SaveSheet(key, bytes);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                // A malformed video or failed decoder must not stop the host.
                SaveSheet(key, []);
            }
            finally { pending.TryRemove(key, out _); }
        }
    }

    void SaveSheet(SheetKey key, byte[] bytes) =>
        sheets.Set(key, bytes, new MemoryCacheEntryOptions()
            .SetSize(bytes.Length + 512).SetAbsoluteExpiration(TimeSpan.FromMinutes(bytes.Length == 0 ? 1 : 30)));

    static readonly SemaphoreSlim Slots = new(2);
    static readonly MemoryCache Cache = new(new MemoryCacheOptions { SizeLimit = 32 * 1024 * 1024 });

    public async Task<IResult> GetAsync(long id, HttpContext context, CancellationToken stopping)
    {
        context.Response.Headers.CacheControl = "no-store";
        var path = db.GetVideoPath(id);
        if (path is null) return Results.NotFound();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
        try
        {
            var file = new FileInfo(PathGuard.EnsureAllowed(path));
            if (!file.Exists || !MediaFormats.IsVideo(file.FullName) || DownloadService.IsIncompletePath(file.FullName))
                return Results.NotFound();

            if (context.Request.Query["sheet"] == "1")
                return RequestSheet(new(id, file.FullName, file.Length, file.LastWriteTimeUtc), context);
            var key = (file.FullName, file.Length, file.LastWriteTimeUtc);
            if (!Cache.TryGetValue(key, out byte[]? jpeg))
            {
                await Slots.WaitAsync(timeout.Token);
                try
                {
                    if (!Cache.TryGetValue(key, out jpeg))
                    {
                        timeout.CancelAfter(TimeSpan.FromSeconds(12));
                        jpeg = await ExtractAsync(PathGuard.EnsureAllowed(path), timeout.Token);
                        Cache.Set(key, jpeg, new MemoryCacheEntryOptions()
                            .SetSize(jpeg.Length + 512)
                            .SetAbsoluteExpiration(TimeSpan.FromMinutes(jpeg.Length == 0 ? 1 : 30)));
                    }
                }
                finally { Slots.Release(); }
            }
            return jpeg is { Length: > 0 } ? Results.File(jpeg, "image/jpeg") : Results.NoContent();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            return Results.NoContent();
        }
    }

    async Task<byte[]?> SheetAsync(SheetKey key, CancellationToken token)
    {
        string path = key.Path;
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
            if (!Wanted(key)) return null;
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
        }
        using var output = new MemoryStream();
        sheet.Save(output, ImageFormat.Jpeg);
        return output.ToArray();
    }

    static async Task<byte[]> ExtractAsync(string path, CancellationToken token, double? position = null)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        // Scale before sampling to bound frame storage, including for 4K sources.
        string filter = position.HasValue
            ? "scale=480:270:force_original_aspect_ratio=decrease:force_divisible_by=2"
            : "scale=640:360:force_original_aspect_ratio=decrease:force_divisible_by=2,thumbnail=24";
        if (position.HasValue)
        {
            info.ArgumentList.Add("-ss");
            info.ArgumentList.Add(position.Value.ToString("F6", CultureInfo.InvariantCulture));
        }
        string[] args = ["-nostdin", "-loglevel", "quiet", "-threads", position.HasValue ? "1" : "2", "-protocol_whitelist", "file",
            "-format_whitelist", MatroskaMerge.VideoFormats, "-i", path, "-map", "0:V:0",
            "-filter_threads", "1", "-vf", filter,
            "-frames:v", "1", "-threads", "1", "-c:v", "mjpeg", "-q:v", "4", "-f", "image2pipe", "pipe:1"];
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException();
        try
        {
            if (position.HasValue)
            {
                try { process.PriorityClass = ProcessPriorityClass.Idle; }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
            using var output = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(output, token);
            await process.WaitForExitAsync(token);
            return process.ExitCode == 0 ? output.ToArray() : [];
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
