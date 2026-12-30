using System.Diagnostics;

static class MatroskaMerge
{
    public record Request(string[]? Paths, bool Transcode);
    // Exclude playlist and script demuxers even when disguised as a video.
    internal const string VideoFormats = "mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,avi,asf,mpegts,mpeg,mpegvideo,flv,ogg,rm,mxf";
    public static bool IsTemporary(string path) =>
        Path.GetFileName(path).StartsWith(".mediahub-", StringComparison.OrdinalIgnoreCase) &&
        path.EndsWith(".mkv.partial", StringComparison.OrdinalIgnoreCase);

    public static Request Validate(Request request)
    {
        const string selection = "请勾选一个视频和 1–16 个 SRT、VTT、ASS 或 SSA 字幕。";
        if (request.Paths is not { Length: >= 2 and <= 17 } inputs)
            throw new ArgumentException(selection);
        if (inputs.Any(p => string.IsNullOrEmpty(p) || !Path.IsPathFullyQualified(p) || p.AsSpan(2).Contains(':')))
            throw new ArgumentException(selection);
        var paths = inputs.Select(PathGuard.EnsureAllowed).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var videos = paths.Where(MediaFormats.IsVideo).ToArray();
        var subs = paths.Where(p => Path.GetExtension(p).ToLowerInvariant() is ".srt" or ".vtt" or ".ass" or ".ssa").ToArray();
        if (videos.Length != 1 || subs.Length + 1 != inputs.Length)
            throw new ArgumentException(selection);
        if (paths.Any(p => !File.Exists(p) || DownloadService.IsIncompletePath(p)))
            throw new ArgumentException("文件不存在或下载尚未完成。");
        if (subs.Any(p => !DlnaService.IsValidSubtitle(p)))
            throw new ArgumentException("字幕格式无效或内容不正确。");

        return new Request([videos[0], .. subs], request.Transcode);
    }

    public static async Task<(string Path, bool Indexed)> RunAsync(Request request, MediaDb db,
        string temporary, Action<double, double, double> progress, Action finalize, CancellationToken ct)
    {
        var video = request.Paths![0];
        var subs = request.Paths[1..];
        var moved = false;
        try
        {
            var (tracks, duration) = await MatroskaTracks.Probe(video, ct);
            var embedded = tracks.Where(t => t.Type == "subtitle").ToArray();
            // Attachments such as ASS fonts have headers but no packets.
            var abortOn = tracks.Any(t => t.Type == "attachment") ? "empty_output" : "empty_output_stream";
            var args = new List<string> { "-nostdin", "-n", "-v", "error", "-xerror", "-abort_on", abortOn,
                "-protocol_whitelist", "file", "-format_whitelist", VideoFormats, "-i", video };
            foreach (var sub in subs)
            {
                var format = Path.GetExtension(sub).ToLowerInvariant() switch { ".srt" => "srt", ".vtt" => "webvtt", _ => "ass" };
                args.AddRange(["-protocol_whitelist", "file", "-f", format, "-i", sub]);
            }
            args.AddRange(["-map", "0:V", "-map", "0:a?", "-map", "0:s?", "-map", "0:t?", "-c", "copy"]);
            if (request.Transcode) args.AddRange(["-c:v", "libx264", "-preset", "fast", "-crf", "20"]);
            for (int i = 0; i < embedded.Length; i++)
                if (embedded[i].Codec is "mov_text" or "text" or "webvtt")
                    args.AddRange([$"-c:s:{i}", "srt"]);
            for (int i = 0; i < subs.Length; i++)
            {
                var index = embedded.Length + i;
                var codec = Path.GetExtension(subs[i]).ToLowerInvariant() is ".ass" or ".ssa" ? "ass" : "srt";
                args.AddRange(["-map", $"{i + 1}:s:0", $"-c:s:{index}", codec,
                    $"-metadata:s:s:{index}", $"title={Path.GetFileName(subs[i])}"]);
            }
            PathGuard.EnsureAllowed(temporary);
            args.AddRange(["-f", "matroska", temporary]);
            await EncodeAsync(args, (time, speed) => progress(time, speed, duration), ct);
            ct.ThrowIfCancellationRequested();
            finalize();
            var output = PathGuard.EnsureAllowed(PathGuard.UniquePath(Path.ChangeExtension(video, ".mkv")));
            File.Move(PathGuard.EnsureAllowed(temporary), output);
            moved = true;
            try
            {
                FileIndexer.Index(output, db, false);
                await SmbPublisher.PublishAsync(db);
                return (output, true);
            }
            catch (Exception ex)
            {
                db.Log("mkv-index-error", output, ex.Message);
                return (output, false);
            }
        }
        finally
        {
            if (!moved) try { File.Delete(PathGuard.EnsureAllowed(temporary)); } catch { }
        }
    }

    static async Task EncodeAsync(List<string> args, Action<double, double> report, CancellationToken ct)
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        info.ArgumentList.Add("-progress");
        info.ArgumentList.Add("pipe:1");
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var job = new DownloadProcessJob();
        using var process = Process.Start(info) ?? throw new IOException("无法启动媒体工具。");
        job.Add(process);
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try
        {
            double seconds = 0, speed = 0;
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out var micros))
                    seconds = Math.Max(0, micros / 1_000_000d);
                if (line.StartsWith("speed="))
                    double.TryParse(line[6..].TrimEnd('x'), System.Globalization.CultureInfo.InvariantCulture, out speed);
                if (line.StartsWith("progress=")) report(seconds, double.IsFinite(speed) ? speed : 0);
            }
            await process.WaitForExitAsync(ct);
        }
        finally
        {
            if (!process.HasExited) process.Kill(true);
            await process.WaitForExitAsync();
            await drain;
        }
        if (process.ExitCode != 0)
            throw new IOException("合并失败，请检查媒体编码、字幕内容、写入权限和剩余空间。");
    }
}
