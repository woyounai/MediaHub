using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.StaticFiles;

static class DlnaService
{
    record Device(string Id, string Name, Uri Control, string Service);
    record Ticket(string Path, DateTime Expires);
    record PlaylistEntry(string VideoToken, string VideoName, string SubtitleToken, string SubtitleName);
    record PlaylistTicket(PlaylistEntry[] Entries, DateTime Expires);
    public record PlayRequest(string DeviceId, string Path);
    public record LocalPlayRequest(string Path);
    public record SubtitlePlaylistRequest(IReadOnlyList<string>? Paths);
    static readonly ConcurrentDictionary<string, Device> Devices = new();
    static readonly ConcurrentDictionary<string, Ticket> Tickets = new();
    static readonly ConcurrentDictionary<string, PlaylistTicket> SubtitlePlaylists = new();
    static readonly object DiscoveryLock = new();
    static Task? DiscoveryTask;
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(6) };
    public static void Map(WebApplication app, int port)
    {
        app.MapPost("/api/player/prepare", (LocalPlayRequest media, HttpRequest request) =>
        {
            try
            {
                var path = PathGuard.EnsureAllowed(media.Path);
                if (!File.Exists(path)) return Results.NotFound(new { error = "文件不存在。" });
                if (!MediaFormats.TryGetContentType(path, out var mime) || !MediaFormats.IsPlayable(path)) return Results.BadRequest(new { error = "请选择音频或视频文件。" });
                foreach (var old in Tickets) if (old.Value.Expires < DateTime.UtcNow) Tickets.TryRemove(old.Key, out _);
                var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                Tickets[token] = new(path, DateTime.UtcNow.AddHours(12));
                var origin = RequestOrigin(request);
                return Results.Ok(new { url = MediaUrl(origin, token, path), playlist = $"{origin}/player/playlist/{token}", mime });
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });
        app.MapGet("/player/playlist/{token}", (string token, HttpRequest request) =>
        {
            if (!Tickets.TryGetValue(token, out var ticket) || ticket.Expires < DateTime.UtcNow) return Results.NotFound();
            var url = MediaUrl(RequestOrigin(request), token, ticket.Path);
            var name = Path.GetFileName(ticket.Path).Replace("\r", " ").Replace("\n", " ");
            return Results.File(Encoding.UTF8.GetBytes($"#EXTM3U\n#EXTINF:-1,{name}\n{url}\n"), "audio/x-mpegurl", "MediaHub.m3u");
        });
        app.MapPost("/api/player/subtitle-playlist", (SubtitlePlaylistRequest request, HttpRequest http) =>
        {
            try
            {
                var paths = (request.Paths ?? Array.Empty<string>()).Select(PathGuard.EnsureAllowed).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (paths.Length is < 1 or > 100) return Results.BadRequest(new { error = "请选择 1 到 100 个视频或字幕文件。" });
                foreach (var path in paths) if (!File.Exists(path)) return Results.NotFound(new { error = "文件不存在：" + Path.GetFileName(path) });
                var videos = paths.Where(MediaFormats.IsVideo).ToArray();
                var subtitles = paths.Where(MediaFormats.IsSubtitle).ToArray();
                if (videos.Length == 0) return Results.BadRequest(new { error = "所选文件中没有受支持的视频格式。" });
                if (paths.Length != videos.Length + subtitles.Length) return Results.BadRequest(new { error = "仅支持视频与 SRT、VTT、ASS、SSA 或 MicroDVD SUB 字幕。" });
                var matches = new List<(string Video, string Subtitle)>();
                var usedSubtitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var video in videos)
                {
                    var candidates = subtitles.Where(subtitle => SubtitleMatches(video, subtitle)).ToArray();
                    if (candidates.Length == 0)
                    {
                        var directory = Path.GetDirectoryName(video)!;
                        var stem = Path.GetFileNameWithoutExtension(video);
                        candidates = new[] { ".srt", ".vtt", ".ass", ".ssa", ".sub" }
                            .Select(extension => Path.Combine(directory, stem + extension))
                            .Where(File.Exists)
                            .ToArray();
                    }
                    if (candidates.Length == 0) return Results.BadRequest(new { error = $"未找到与视频“{Path.GetFileName(video)}”同名的字幕，请同时勾选对应字幕。" });
                    var exact = candidates.Where(subtitle => Path.GetFileNameWithoutExtension(subtitle).Equals(Path.GetFileNameWithoutExtension(video), StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (exact.Length == 1) candidates = exact;
                    if (candidates.Length != 1) return Results.BadRequest(new { error = $"视频“{Path.GetFileName(video)}”匹配到多个字幕，请只勾选一个字幕。" });
                    var subtitlePath = PathGuard.EnsureAllowed(candidates[0]);
                    if (!MediaFormats.IsSubtitle(subtitlePath) || !IsValidSubtitle(subtitlePath)) return Results.BadRequest(new { error = $"字幕格式无效或内容不正确：{Path.GetFileName(subtitlePath)}" });
                    usedSubtitles.Add(subtitlePath);
                    matches.Add((video, subtitlePath));
                }
                if (subtitles.Any(subtitle => !usedSubtitles.Contains(subtitle))) return Results.BadRequest(new { error = "有字幕未能匹配到所选视频，请检查文件名。" });
                foreach (var expired in Tickets.Where(entry => entry.Value.Expires < DateTime.UtcNow)) Tickets.TryRemove(expired.Key, out _);
                foreach (var expired in SubtitlePlaylists.Where(entry => entry.Value.Expires < DateTime.UtcNow)) SubtitlePlaylists.TryRemove(expired.Key, out _);
                var entries = matches.Select(match =>
                {
                    var videoToken = NewToken();
                    var subtitleToken = NewToken();
                    Tickets[videoToken] = new(match.Video, DateTime.UtcNow.AddHours(12));
                    Tickets[subtitleToken] = new(match.Subtitle, DateTime.UtcNow.AddHours(12));
                    return new PlaylistEntry(videoToken, Path.GetFileName(match.Video), subtitleToken, Path.GetFileName(match.Subtitle));
                }).ToArray();
                var playlistToken = NewToken();
                SubtitlePlaylists[playlistToken] = new(entries, DateTime.UtcNow.AddHours(12));
                var origin = RequestOrigin(http);
                return Results.Ok(new
                {
                    playlist = $"{origin}/player/subtitle-playlist/{playlistToken}",
                    matches = entries.Select(entry => new
                    {
                        video = entry.VideoName,
                        subtitle = entry.SubtitleName,
                        videoUrl = MediaUrl(origin, entry.VideoToken, entry.VideoName),
                        subtitleUrl = $"{origin}/player/subtitle/{entry.SubtitleToken}/{Uri.EscapeDataString(entry.SubtitleName)}"
                    }).ToArray()
                });
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });
        app.MapGet("/player/subtitle-playlist/{token}", (string token, HttpRequest request) =>
        {
            if (!SubtitlePlaylists.TryGetValue(token, out var playlist) || playlist.Expires < DateTime.UtcNow) return Results.NotFound();
            var origin = RequestOrigin(request);
            var lines = new List<string> { "#EXTM3U" };
            foreach (var entry in playlist.Entries)
            {
                var title = entry.VideoName.Replace("\r", " ").Replace("\n", " ");
                var videoUrl = MediaUrl(origin, entry.VideoToken, entry.VideoName);
                var subtitleUrl = $"{origin}/player/subtitle/{entry.SubtitleToken}/{Uri.EscapeDataString(entry.SubtitleName)}";
                lines.Add($"#EXTINF:-1,{title}");
                lines.Add($"#EXTVLCOPT:sub-file={subtitleUrl}");
                lines.Add(videoUrl);
            }
            return Results.File(Encoding.UTF8.GetBytes(string.Join("\n", lines) + "\n"), "audio/x-mpegurl", "MediaHub-with-subtitles.m3u");
        });
        app.MapGet("/player/subtitle/{token}/{fileName}", (string token, string fileName, HttpResponse response) =>
        {
            if (!Tickets.TryGetValue(token, out var ticket) || ticket.Expires < DateTime.UtcNow) return Results.NotFound();
            var path = PathGuard.EnsureAllowed(ticket.Path);
            if (!File.Exists(path) || !MediaFormats.IsSubtitle(path)) return Results.NotFound();
            response.Headers["Cache-Control"] = "no-store";
            return Results.File(path, MediaFormats.SubtitleContentType(path), enableRangeProcessing: true);
        });
        app.MapGet("/api/dlna/devices", async (HttpResponse response) =>
        {
            response.Headers.CacheControl = "no-store";
            try { await Discover(); return Results.Ok(new { devices = Devices.Values.Select(d => new { id = d.Id, name = d.Name }).ToArray() }); }
            catch (Exception ex) { return Results.BadRequest(new { error = "扫描失败：" + ex.Message }); }
        });
        app.MapPost("/api/dlna/play", async (PlayRequest request) =>
        {
            string? token = null;
            try
            {
                if (!Devices.TryGetValue(request.DeviceId, out var device)) return Results.BadRequest(new { error = "请重新扫描并选择设备。" });
                var path = PathGuard.EnsureAllowed(request.Path);
                if (!File.Exists(path)) return Results.NotFound(new { error = "媒体文件不存在。" });
                if (!MediaFormats.TryGetContentType(path, out var mime) || !MediaFormats.IsPlayable(path, true)) return Results.BadRequest(new { error = "请选择视频、音频或图片文件。" });
                using var socket = new UdpClient(AddressFamily.InterNetwork);
                socket.Connect(device.Control.Host, device.Control.Port);
                var address = ((IPEndPoint)socket.Client.LocalEndPoint!).Address;
                foreach (var entry in Tickets) if (entry.Value.Expires < DateTime.UtcNow) Tickets.TryRemove(entry.Key, out _);
                token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                Tickets[token] = new(path, DateTime.UtcNow.AddHours(12));
                var url = MediaUrl($"http://{address}:{port}", token, path);
                XNamespace didl = "urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/", dc = "http://purl.org/dc/elements/1.1/", upnp = "urn:schemas-upnp-org:metadata-1-0/upnp/";
                var metadata = new XElement(didl + "DIDL-Lite", new XElement(didl + "item", new XAttribute("id", "1"), new XAttribute("parentID", "0"), new XAttribute("restricted", "1"), new XElement(dc + "title", Path.GetFileName(path)), new XElement(upnp + "class", mime.StartsWith("audio/") ? "object.item.audioItem.musicTrack" : mime.StartsWith("image/") ? "object.item.imageItem.photo" : "object.item.videoItem"), new XElement(didl + "res", new XAttribute("protocolInfo", $"http-get:*:{mime}:*"), url))).ToString(SaveOptions.DisableFormatting);
                await Soap(device, "SetAVTransportURI", new XElement("CurrentURI", url), new XElement("CurrentURIMetaData", metadata));
                await Soap(device, "Play", new XElement("Speed", "1"));
                return Results.Ok(new { ok = true, device = device.Name });
            }
            catch (Exception ex) { if (token is not null) Tickets.TryRemove(token, out _); return Results.BadRequest(new { error = "设备未接受播放：" + ex.Message }); }
        });
        app.MapGet("/dlna/media/{token}/{fileName}", (string token, string fileName, HttpResponse response) => ServeMedia(token, response));
        app.MapGet("/dlna/media/{token}", (string token, HttpResponse response) => ServeMedia(token, response));
    }
    static string MediaUrl(string origin, string token, string path) =>
        $"{origin.TrimEnd('/')}/dlna/media/{token}/{Uri.EscapeDataString(Path.GetFileName(path))}";
    static string RequestOrigin(HttpRequest request)
    {
        var host = request.Host.Host;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address))
            host = PreferredLanAddress()?.ToString() ?? host;
        var authority = request.Host.Port is int port ? $"{host}:{port}" : host;
        return $"{request.Scheme}://{authority}";
    }
    static IPAddress? PreferredLanAddress()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect(IPAddress.Parse("192.0.2.1"), 9);
            if (socket.LocalEndPoint is IPEndPoint local && !IPAddress.IsLoopback(local.Address) && !local.Address.Equals(IPAddress.Any)) return local.Address;
        }
        catch { }
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .FirstOrDefault(candidate => candidate.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(candidate) && !candidate.Equals(IPAddress.Any) && !candidate.ToString().StartsWith("169.254.", StringComparison.Ordinal));
    }
    static string NewToken() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    static bool SubtitleMatches(string video, string subtitle)
    {
        var videoStem = Path.GetFileNameWithoutExtension(video);
        var subtitleStem = Path.GetFileNameWithoutExtension(subtitle);
        if (subtitleStem.Equals(videoStem, StringComparison.OrdinalIgnoreCase)) return true;
        return subtitleStem.Length > videoStem.Length && subtitleStem.StartsWith(videoStem, StringComparison.OrdinalIgnoreCase) && subtitleStem[videoStem.Length] is '.' or '_' or '-';
    }
    static bool IsValidSubtitle(string path)
    {
        try
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var lines = new List<string>();
            while (lines.Count < 200 && reader.ReadLine() is { } line) lines.Add(line);
            return extension switch
            {
                ".srt" => lines.Any(line => Regex.IsMatch(line, @"^\s*\d{1,2}:\d{2}:\d{2}[,.]\d{3}\s+-->\s+\d{1,2}:\d{2}:\d{2}[,.]\d{3}")),
                ".vtt" => lines.FirstOrDefault(line => !string.IsNullOrWhiteSpace(line))?.TrimStart('\uFEFF').StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase) == true && lines.Any(line => Regex.IsMatch(line, @"(?:\d{2}:)?\d{2}:\d{2}\.\d{3}\s+-->\s+(?:\d{2}:)?\d{2}:\d{2}\.\d{3}")),
                ".ass" or ".ssa" => lines.Any(line => line.Trim().Equals("[Script Info]", StringComparison.OrdinalIgnoreCase)) && lines.Any(line => line.Trim().Equals("[Events]", StringComparison.OrdinalIgnoreCase)) && lines.Any(line => line.TrimStart().StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase)),
                ".sub" => lines.Any(line => Regex.IsMatch(line, @"^\s*\{\d+\}\{\d+\}")),
                _ => false
            };
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
    static IResult ServeMedia(string token, HttpResponse response)
    {
        if (!Tickets.TryGetValue(token, out var ticket) || ticket.Expires < DateTime.UtcNow) return Results.NotFound();
        var path = PathGuard.EnsureAllowed(ticket.Path);
        if (!File.Exists(path)) return Results.NotFound();
        MediaFormats.TryGetContentType(path, out var mime);
        response.Headers["transferMode.dlna.org"] = "Streaming";
        return Results.File(path, mime ?? "application/octet-stream", enableRangeProcessing: true);
    }
    static Task Discover()
    {
        lock (DiscoveryLock)
        {
            if (DiscoveryTask is null || DiscoveryTask.IsCompleted) DiscoveryTask = DiscoverCore();
            return DiscoveryTask;
        }
    }
    static async Task DiscoverCore()
    {
        var locations = new ConcurrentDictionary<Uri, byte>();
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Distinct().ToArray();
        if (addresses.Length == 0) throw new IOException("没有可用于局域网发现的 IPv4 网卡。");
        var scans = await Task.WhenAll(addresses.Select(address => ScanInterface(address, locations)));
        if (!scans.Any(success => success)) throw new IOException("所有网卡的发现请求均发送失败，请检查网络和防火墙。");
        var found = await Task.WhenAll(locations.Keys.Select(async location =>
        {
            try
            {
                var xml = XDocument.Parse(await Http.GetStringAsync(location));
                var service = xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "service" && e.Elements().Any(x => x.Name.LocalName == "serviceType" && x.Value.Contains(":AVTransport:")));
                if (service is null) return null;
                var type = service.Elements().First(x => x.Name.LocalName == "serviceType").Value;
                var control = new Uri(location, service.Elements().First(x => x.Name.LocalName == "controlURL").Value);
                if (control.Host != location.Host || control.Scheme != "http") return null;
                return new Device(location.ToString(), xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "friendlyName")?.Value ?? location.Host, control, type);
            }
            catch { return null; }
        }));
        Devices.Clear();
        foreach (var device in found) if (device is not null) Devices[device.Id] = device;
    }
    static async Task<bool> ScanInterface(IPAddress address, ConcurrentDictionary<Uri, byte> locations)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(address, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
            udp.Ttl = 2;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            var receive = ReceiveLocations();
            try
            {
                // Repeat probes: receivers may miss the first packet while waking up.
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    foreach (var target in new[] { "urn:schemas-upnp-org:device:MediaRenderer:1", "urn:schemas-upnp-org:service:AVTransport:1" })
                    {
                        var message = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {target}\r\n\r\n");
                        await udp.SendAsync(message, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
                    }
                    if (attempt < 2) await Task.Delay(1000, timeout.Token);
                }
                await receive;
                return true;
            }
            finally
            {
                await timeout.CancelAsync();
                await receive;
            }
            async Task ReceiveLocations()
            {
                try
                {
                    while (true)
                    {
                        var packet = await udp.ReceiveAsync(timeout.Token);
                        var location = Encoding.UTF8.GetString(packet.Buffer).Split("\r\n").FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))?[9..].Trim();
                        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme == "http" && IPAddress.TryParse(uri.Host, out var host) && host.Equals(packet.RemoteEndPoint.Address)) locations.TryAdd(uri, 0);
                    }
                }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
            }
        }
        catch (SocketException) { return false; }
    }
    static async Task Soap(Device device, string action, params XElement[] arguments)
    {
        XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/";
        var body = new XElement(soap + "Envelope", new XAttribute(soap + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"), new XElement(soap + "Body", new XElement(XName.Get(action, device.Service), new XElement("InstanceID", "0"), arguments)));
        using var request = new HttpRequestMessage(HttpMethod.Post, device.Control) { Content = new StringContent(body.ToString(), Encoding.UTF8, "text/xml") };
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{device.Service}#{action}\"");
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode) throw new IOException($"{action} 返回 {(int)response.StatusCode}：{await response.Content.ReadAsStringAsync()}");
    }
}
