using System.Diagnostics;
using System.Text.Json;
using System.Collections.Concurrent;

static class MatroskaTracks
{
    internal record Track(int Index, string Type, string Codec, string? Language, string? Title, int Channels, bool Default);
    record Output(string Path, DateTime Expires, int? Subtitle);
    static readonly ConcurrentDictionary<string, Output> Outputs = new();

    static string Tool(string name) => Path.Combine(AppContext.BaseDirectory, "tools", name + ".exe");
    static Process Start(string tool, params string[] args)
    {
        var info = new ProcessStartInfo(Tool(tool)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException("无法启动媒体工具。");
    }
    internal static async Task<(Track[] Tracks, double Duration)> Probe(string path, CancellationToken ct)
    {
        using var process = Start("ffprobe", "-v", "error", "-protocol_whitelist", "file", "-format_whitelist", MatroskaMerge.VideoFormats, "-show_streams", "-show_entries", "format=duration", "-of", "json", path);
        var output = process.StandardOutput.ReadToEndAsync(ct);
        var errors = process.StandardError.ReadToEndAsync(ct);
        try { await process.WaitForExitAsync(ct); }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        var json = await output; await errors;
        if (process.ExitCode != 0) throw new IOException("无法解析视频轨道。");
        using var doc = JsonDocument.Parse(json);
        double duration = 0;
        if (doc.RootElement.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var seconds))
            double.TryParse(seconds.GetString(), System.Globalization.CultureInfo.InvariantCulture, out duration);
        var tracks = doc.RootElement.GetProperty("streams").EnumerateArray().Select(s =>
        {
            string? Tag(string key) => s.TryGetProperty("tags", out var tags) && tags.TryGetProperty(key, out var v) ? v.GetString() : null;
            return new Track(s.GetProperty("index").GetInt32(), s.GetProperty("codec_type").GetString() ?? "",
                s.TryGetProperty("codec_name", out var c) ? c.GetString() ?? "" : "", Tag("language"), Tag("title"),
                s.TryGetProperty("channels", out var ch) ? ch.GetInt32() : 0,
                s.TryGetProperty("disposition", out var d) && d.TryGetProperty("default", out var def) && def.GetInt32() == 1);
        }).ToArray();
        return (tracks, double.IsFinite(duration) && duration > 0 ? duration : 0);
    }
    public record Request(string Path, int? Audio, int? Subtitle);
    public static void Map(WebApplication app)
    {
        app.MapPost("/api/player/mkv/tracks", async (Request request, CancellationToken ct) =>
        {
            try
            {
                var path = PathGuard.EnsureAllowed(request.Path);
                if (!File.Exists(path) || !Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase)) return Results.BadRequest(new { error = "请选择 MKV 文件。" });
                var (tracks, _) = await Probe(path, ct);
                return Results.Ok(tracks.Where(t => t.Type is "video" or "audio" or "subtitle"));
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });
        app.MapPost("/api/player/mkv/prepare", async (Request request, HttpRequest http, CancellationToken ct) =>
        {
            string? directory = null;
            try
            {
                var path = PathGuard.EnsureAllowed(request.Path);
                if (!File.Exists(path) || !Path.GetExtension(path).Equals(".mkv", StringComparison.OrdinalIgnoreCase)) return Results.BadRequest(new { error = "请选择 MKV 文件。" });
                var (tracks, _) = await Probe(path, ct);
                var video = tracks.FirstOrDefault(t => t.Type == "video") ?? throw new IOException("未找到视频轨道。");
                if (request.Audio is int a && !tracks.Any(t => t.Index == a && t.Type == "audio")) throw new IOException("音轨无效。");
                var sub = request.Subtitle is int s ? tracks.FirstOrDefault(t => t.Index == s && t.Type == "subtitle") ?? throw new IOException("字幕轨无效。") : null;
                if (sub is not null && sub.Codec is not ("subrip" or "ass" or "ssa" or "webvtt" or "mov_text" or "text"))
                    throw new IOException("此字幕为图像字幕，网页暂不支持。");
                foreach (var entry in Outputs) if (entry.Value.Expires < DateTime.UtcNow) Outputs.TryRemove(entry.Key, out _);
                var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                var audio = request.Audio ?? tracks.FirstOrDefault(t => t.Type == "audio" && t.Default)?.Index ?? tracks.FirstOrDefault(t => t.Type == "audio")?.Index;
                Outputs[token] = new(path, DateTime.UtcNow.AddHours(12), sub?.Index);
                return Results.Ok(new { video = $"/player/mkv/{token}/video.mkv", subtitle = sub is null ? null : $"/player/mkv/{token}/sub.vtt" });
            }
            catch (Exception ex)
            {
                if (directory is not null) try { Directory.Delete(directory, true); } catch { }
                return Results.BadRequest(new { error = ex.Message });
            }
        });
        app.MapGet("/player/mkv/{token}/{file}", async (string token, string file, HttpContext context) =>
        {
            if (!Outputs.TryGetValue(token, out var entry) || entry.Expires < DateTime.UtcNow || file is not ("video.mkv" or "sub.vtt")) { context.Response.StatusCode = 404; return; }
            var path = PathGuard.EnsureAllowed(entry.Path);
            if (!File.Exists(path) || (file == "sub.vtt" && entry.Subtitle is null)) { context.Response.StatusCode = 404; return; }
            if (file == "video.mkv")
            {
                await Results.File(path, "video/x-matroska", enableRangeProcessing: true).ExecuteAsync(context);
                return;
            }
            var args = new List<string> { "-v", "error", "-nostdin", "-i", path, "-map", $"0:{entry.Subtitle}", "-c:s", "webvtt", "-f", "webvtt", "pipe:1" };
            context.Response.ContentType = "text/vtt; charset=utf-8";
            context.Response.Headers.CacheControl = "no-store";
            using var process = Start("ffmpeg", args.ToArray());
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                await process.StandardOutput.BaseStream.CopyToAsync(context.Response.Body, context.RequestAborted);
                await process.WaitForExitAsync(context.RequestAborted);
                await errors;
                if (process.ExitCode != 0 && !context.Response.HasStarted) context.Response.StatusCode = 422;
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            finally { if (!process.HasExited) process.Kill(true); }
        });
    }
}
