# DESIGN.md — 设计说明 / Design

## 目标与边界 / Purpose and scope

中文：MediaHub 在 Windows 服务器上管理原文件索引，通过网页操作文件，并通过 WinFsp 将已索引文件按分类映射为一个只读 SMB 共享。索引不是文件副本，虚拟入口不是硬链接或符号链接。支持离线合并 MKV 和可选 H.264 转码。当前不提供独立 Windows 服务或登录前启动。

English: MediaHub manages original-file indexes on a Windows server, provides web file operations, and projects indexed files by category into one read-only SMB share through WinFsp. An index is not a file copy; virtual entries are not hard links or symlinks. Offline MKV merging supports optional H.264 encoding. A standalone Windows service and startup before sign-in are currently outside the implementation.

## 模块 / Modules

| 文件 / File | 职责 / Responsibility |
| --- | --- |
| `src/MediaHub/Program.cs` | 应用入口、API、路径校验、文件操作、SQLite 与监控 / App entry, APIs, path validation, file operations, SQLite and watches |
| `VirtualFileSystem.cs` | WinFsp 挂载、只读节点、原文件读取及安全描述符 / WinFsp mounts, read-only nodes, original-file reads and security descriptors |
| `SmbPublisher.cs` | 索引变更后刷新虚拟命名空间的兼容入口 / Compatibility facade for refreshing the virtual namespace after index changes |
| `SharePermissions.cs` | Windows 账户与 SID、权限配置、SMB 与 WinFsp 同步 / Windows accounts/SIDs, permission configuration and SMB/WinFsp synchronization |
| `Elevation.cs` | 临时管理员进程及命名管道结果回传 / Temporary elevated processes and named-pipe results |
| `StartupService.cs` | 普通启动项、旧计划任务迁移、后台控制台隐藏 / Normal startup entry, legacy task migration and background console hiding |
| `DlnaService.cs` | SSDP 发现、设备描述、SOAP 播放、串流票据与 M3U / SSDP discovery, device descriptions, SOAP playback, stream tickets and M3U |
| `TranscodeService.cs`、`MatroskaMerge.cs` | 后台转码队列、源文件锁、进度与历史 / Background transcoding queue, source locks, progress and history |
| `wwwroot/transcodes.html`、`wwwroot/transcodes.js` | 转码中心界面 / Transcode center UI |
| `MediaFormats.cs` | 扩展名分类、MIME 和可播放格式判断 / Extension categories, MIME types and playable-format checks |
| `ExplorerIndexMenu.cs` | 当前用户资源管理器索引菜单 / Current-user Explorer indexing menu |
| `TrayHost.cs` | 托盘菜单及退出生命周期 / Tray menu and shutdown lifecycle |
| `wwwroot/index.html`、`wwwroot/i18n.js` | 响应式网页与中英翻译 / Responsive web interface and Chinese/English translations |

中文：除首行路径外，表中源码路径均相对于 `src/MediaHub/`。

English: Except for the first row, source paths in this table are relative to `src/MediaHub/`.

## 文件和数据流 / Files and data flow

中文：网页通过带 API Key 的 HTTP API 操作服务器。索引将原文件路径与名称、显示名称、描述、分类等元数据写入 SQLite；分类或索引变化刷新 WinFsp 节点快照。客户端经 SMB 打开虚拟入口时，WinFsp 直接读取对应原文件。不可用原文件会从刷新后的虚拟视图中省略。

English: The web interface calls HTTP APIs with an API key. Indexing stores original paths and metadata such as filenames, display names, descriptions and categories in SQLite. Index/category changes refresh the WinFsp node snapshot. SMB clients opening virtual entries read the corresponding originals through WinFsp. Unavailable originals are omitted from refreshed virtual views.

中文：文件浏览器快速访问磁盘列表独立于当前目录内容保存；进入子目录后仍可切换磁盘，首次进入时会按需读取一次可用磁盘列表。

English: The file browser keeps its quick-access drive list independently of the current directory contents. Drives remain available inside subfolders, and the available-drive list is loaded on demand when needed.

中文：修改显示名称和分类只影响元数据及虚拟视图；修改真实文件名会重命名原文件。上传、移动、复制和回收站删除是原文件操作。移除索引必须同时移除虚拟入口并保留原文件。路径入口使用 `PathGuard` 限制本机磁盘范围并拒绝重解析点。

English: Display-name and category edits affect metadata and the virtual view; actual-filename edits rename originals. Upload, move, copy and recycle operations affect original files. Index removal must remove virtual entries while keeping originals. Path entry points use `PathGuard` to restrict access to local drives and reject reparse points.

## 权限与临时提权 / Permissions and temporary elevation

中文：主程序清单为 `asInvoker`，正常启动不请求管理员权限。文件读写使用程序账户自身权限。SMB 创建、撤销和权限修改调用 `Elevation.RunAsync`，在服务器桌面请求 UAC 授权；主进程及 HTTP 服务不提权。

English: The main manifest uses `asInvoker`, so normal launch does not request administrator rights. File access uses the app account's permissions. SMB creation, removal and permission changes call `Elevation.RunAsync`, requesting UAC consent on the server desktop. The main process and HTTP server remain unelevated.

中文：提权逻辑启动临时 PowerShell，通过随机命名管道接收服务端生成的脚本，再返回 JSON 结果。管道 ACL 限制当前用户和管理员，并核对连接进程 PID。脚本不写入临时文件，也不经 HTTP 接收任意命令。操作结束后临时进程退出；取消授权或执行失败返回调用方。

English: Elevation starts temporary PowerShell, receives a server-generated script through a randomly named pipe and returns a JSON result. Pipe ACLs restrict access to the current user and administrators, and the connecting process PID is checked. Scripts are not written to temporary files or accepted as arbitrary HTTP commands. The temporary process exits after the operation; consent cancellation and execution failures return to the caller.

中文：共享权限配置保存账户、SID 和读取/拒绝状态。SMB ACL 与 WinFsp 安全描述符共同控制访问。权限修改串行执行，先应用 SMB，再保存配置并重新挂载 WinFsp；SMB 应用失败时在同次提权中尝试恢复旧权限。后续挂载失败时尝试恢复配置及两层权限，恢复仍可能失败，不能将其视为跨系统原子事务。

English: Permission configuration stores accounts, SIDs and allow-read/deny states. SMB ACLs and WinFsp security descriptors jointly control access. Permission updates are serialized: apply SMB, save configuration, then remount WinFsp. SMB application failures attempt restoration within the same elevated operation. Later mount failures attempt to restore configuration and both permission layers. Recovery can also fail; this is not a cross-system atomic transaction.

## 启动和生命周期 / Startup and lifecycle

中文：普通启动项写入当前用户 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `MediaHub` 值，内容为带引号的 EXE 绝对路径和 `--background`，不再用冗长的编码 PowerShell 启动命令。后台模式隐藏控制台并保留托盘。应用路径变化后需重新注册；启动命令超过 260 字符会明确报错。

English: Normal startup writes the current user's `MediaHub` value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, containing a quoted absolute EXE path and `--background`, replacing the long encoded PowerShell launch command. Background mode hides the console and retains the tray. Moving the app requires re-registration; startup commands over 260 characters return an explicit error.

中文：设置启动项时检查 `MediaHub-<当前用户SID>` 旧计划任务，存在则临时提权删除；后续注册和删除普通启动项无需提权。程序不会创建新计划任务。用户退出时停止 HTTP 服务并卸载 WinFsp，共享配置保留。

English: Startup configuration checks the legacy `MediaHub-<current-user-SID>` task and temporarily elevates to delete it if present. Subsequent normal startup registration/removal requires no elevation. The app creates no new scheduled tasks. Exiting stops HTTP and unmounts WinFsp while retaining share configuration.

## 播放与设备发现 / Playback and discovery

中文：网页内嵌播放器使用 HTML video 播放浏览器可解码的媒体，并将同目录同名 SRT/WebVTT 作为字幕轨；SRT 在服务端转换为 WebVTT。网页播放器通过文件签名识别 MPEG-TS，即使扩展名误写为 MP4 也会返回正确媒体类型。普通媒体用 Video.js 控制浏览器原生播放；MPEG-TS 由 mpegts.js 在浏览器端解复用到 MSE，不重编码。SRT 转为 WebVTT 并作为字幕轨加载。mpegts.js 静态 TS 播放不支持 seek。播放器依赖 CDN，浏览器须支持 MSE 和媒体编解码器。播放票据随机生成且有效 12 小时，串流支持 HTTP Range，直接读取原文件，不转码。现有外部播放器串流与 M3U 入口继续保留。`r`n`r`n中文：本地播放为原文件生成 12 小时有效的随机票据，返回 HTTP 串流 URL 和 M3U 地址。媒体 URL 在票据后附带经过 URL 编码的原文件名，M3U 同时包含媒体标题；文件名只用于显示，访问仍由随机票据授权。串流支持 HTTP Range，直接读取原文件，不经过 SMB、不转码。DLNA 使用服务器到接收设备的网络地址生成媒体 URL，再发送 AVTransport SOAP 指令。

中文：索引列表可勾选视频与字幕生成带字幕 M3U 播放列表。按不区分大小写的同名及语言后缀匹配字幕；未勾选字幕时会查找视频同目录的同名字幕。支持 SRT、VTT、ASS、SSA 和 MicroDVD SUB，并检查字幕文件结构及可播放视频扩展名。M3U 播放列表使用 VLC 外部字幕扩展；接口同时返回每条视频和字幕的独立短期 URL，供 PotPlayer 手动分别打开视频并加载字幕。两种方式都不改变原文件，URL 由 12 小时随机票据授权。文件浏览器的多选批量索引逐个调用索引接口，不递归索引文件。

English: The embedded web player uses HTML video for browser-decodable media and attaches same-directory, same-basename SRT/WebVTT subtitles as a text track. SRT is converted to WebVTT on the server. The web player detects MPEG-TS by file signature, even when its extension is mislabeled as MP4. Video.js controls native playback for ordinary media. mpegts.js transmuxes MPEG-TS in the browser into MSE without re-encoding. SRT is converted to WebVTT and attached as a subtitle track. Static MPEG-TS playback through mpegts.js does not support seeking. Player dependencies load from CDNs, and the browser must support MSE and the media codecs. Playback tickets are random and valid for 12 hours. Streaming supports HTTP Range and reads originals without transcoding. Existing external-player stream and M3U entry points remain available.`r`n`r`nEnglish: Local playback creates a random ticket valid for 12 hours and returns HTTP stream and M3U URLs. The media URL appends the URL-encoded original filename after the ticket, and M3U includes the media title; the filename is for display while access remains authorized by the random ticket. Streaming supports HTTP Range and reads originals without SMB or transcoding. DLNA derives a media URL from the server's route to the receiver, then sends AVTransport SOAP commands.

English: The index list can select videos and subtitles to create an M3U playlist with captions. Matching ignores case and accepts equal basenames or language suffixes. When no subtitle is selected, the service looks for a same-basename subtitle beside the video. Supported subtitle formats are SRT, VTT, ASS, SSA and MicroDVD SUB. The service checks subtitle structure and supported playable video extensions. The M3U playlist uses VLC's external-subtitle extension. The API also returns separate short-lived video and subtitle URLs for manually opening the video and loading its subtitle in PotPlayer. Both methods keep originals unchanged and use 12-hour random access tickets. File-browser batch indexing calls the index API once per selected file without recursion.

中文：手机与电脑网页调用同一个服务器发现接口。SSDP 从有效 IPv4 组播网卡发送 MediaRenderer 与 AVTransport 探测，每个网卡重复三轮并在六秒窗口接收响应。设备描述读取另有 HTTP 超时，因此接口总耗时可能超过六秒。并发请求共享一次扫描任务，响应设置 `no-store`。

English: Phone and desktop pages call the same server discovery endpoint. SSDP probes MediaRenderer and AVTransport on active multicast-capable IPv4 interfaces, repeating three rounds per interface and receiving replies in a six-second window. Description downloads have a separate HTTP timeout, so total endpoint time can exceed six seconds. Concurrent requests share one scan task, and responses use `no-store`.

中文：LOCATION 必须为 HTTP 数字 IP，且与 SSDP 响应来源一致；控制 URL 必须同主机。扫描结束后以本次发现集合替换设备表。普通网页不具备 SSDP 所需 UDP 组播能力；设备必须对服务器网络可见。

English: LOCATION must use HTTP with a numeric IP matching the SSDP response source; control URLs must stay on the same host. Completed scans replace the device table with the current findings. Ordinary web pages lack the UDP multicast capability required by SSDP; receivers must be reachable from the server network.

## 存储和构建 / Storage and builds

### 下载集成 / Download integration

中文：并发设置保存在用户下载数据目录 settings.json，经 API Key 保护的 settings 接口验证整数范围；统一调度器控制 1–8 个活动任务，多余任务按优先级及创建时间排队。降低限制仅停止发放新空位，不打断活动任务。普通文件的 aria2 split/max-connection-per-server 同步设为 1–16，min-split-size 为 1M；HLS 分片工作数 1–32。任务启动时捕获连接参数，暂停后继续可应用新值。BT 不把 HTTP 连接参数解释为对等节点上限。

English: Concurrency settings persist in settings.json in the user's download data directory. API-key-protected settings endpoints validate integer bounds. One scheduler admits 1–8 active tasks and queues others by priority and creation time; lowering the limit only withholds new slots. Direct-file aria2 split/max-connection-per-server are both 1–16 with min-split-size 1M; HLS workers are 1–32. Tasks capture connection parameters on startup; pausing/resuming applies new values. BT does not interpret HTTP connection settings as peer limits. Global and per-task proxies and custom HTTP headers are passed to aria2; per-task headers and proxies also apply to HLS HTTP requests and FFmpeg compatibility mode when supported. Global and scheduled speed limits apply to aria2 HTTP/BT tasks, not FFmpeg compatibility transfers. Scheduled limits use the server local clock.

中文：HlsParallelDownloader 为有限 MPEG-TS 点播列表并发下载分片，支持 AES-128、显式或序列 IV 和密钥轮换；主列表选择最高码率，遇到独立音轨、fMP4、字节范围或直播等复杂情况退回 FFmpeg 顺序兼容路径。临时分片写完才原子重命名，缓存按播放列表及最终地址的 SHA-256 隔离，恢复不复用变化列表；密钥仅存在内存。网络地址仅允许 HTTP/HTTPS，所有磁盘路径经过 PathGuard；远程清单不能读取本地文件。最终封装仅使用本地生成且仅引用数字文件名的清单，FFmpeg 的此路径只允许 file 协议。缓存目录始终排除索引，封装成功后尽力清理自有缓存文件。

English: HlsParallelDownloader concurrently fetches finite MPEG-TS on-demand playlists, supporting AES-128, explicit or sequence-based IVs and key rotation. Master playlists select the highest bitrate; separate audio, fMP4, byte ranges, live and other complex cases fall back to sequential FFmpeg. Completed segments are atomically renamed; SHA-256 of the playlist and effective URL isolates caches and prevents reuse after playlist changes. Keys remain in memory. Network URIs permit HTTP/HTTPS only; PathGuard checks disk paths, and remote manifests cannot read local files. Remuxing uses only locally generated playlists referencing numeric filenames, with FFmpeg restricted to file protocol on that path. Cache directories are always excluded from indexing and owned cache files are cleaned up after success where possible.

中文：HLS 请求使用兼容浏览器的 User-Agent，避免部分源拒绝 FFmpeg 默认标识。FFmpeg 错误仅在内存保留最多 8192 字符用于归类，页面返回固定的 401、403、404 或超时说明；不记录或返回可能包含签名、Cookie、密钥地址的原始诊断。

English: HLS requests use a browser-compatible User-Agent to accommodate sources rejecting FFmpeg's default identifier. At most 8192 diagnostic characters are held in memory for classification; the UI receives fixed 401, 403, 404 or timeout messages. Raw diagnostics that may contain signatures, cookies or key URLs are neither logged nor returned.

中文：下载中心使用原生 JavaScript 移植 Motrix 2.4.5（提交 e17aed07）的状态、进度和筛选逻辑，保留 MIT 声明，不引入 React、Node.js 或 Electron 运行依赖，也不声称兼容完整 Motrix 内部 RPC 或插件平台。浏览器通过现有 API Key 调用 `/api/downloads`；C# 托管服务维护任务、批量操作和操作白名单，每两秒由页面拉取状态。任务 JSON 存在现有 SQLite 的 DownloadTasks 表中；URL、代理及请求头可能包含凭据，应与数据库一同保护，不写入日志。任务支持优先级队列、排序、批量操作、JSON 导入导出及 aria2 任务详情查询。添加 HTTP/FTP 或 HLS 任务时可编辑实际保存文件名；留空时采用链接文件名，HLS 输出固定为 MP4，文件名末尾会补上 `.mp4`。BT 的该字段仅作为任务名称，种子内文件名仍由种子决定。

English: The download center ports Motrix 2.4.5 (revision e17aed07) status, progress and filter logic to plain JavaScript with MIT attribution. It adds no React, Node.js or Electron runtime dependency and does not claim full Motrix internal RPC or plugin compatibility. Browsers use the existing API key with `/api/downloads`; a C# hosted service owns tasks and allowlisted operations, with two-second UI polling. Task JSON is stored in DownloadTasks in the existing SQLite database. Source URLs may contain credentials; protect them with the database and never log them. HTTP/FTP and HLS tasks accept an editable output filename; leaving it blank uses the URL filename. HLS output is always MP4 and `.mp4` is appended when missing. For BT tasks this field names the task only; torrent payload filenames remain defined by the torrent.

中文：固定版本 aria2（Motrix 分支）和 FFmpeg 作为独立便携进程随包发布，准备脚本下载并校验 SHA-256。aria2 RPC 仅绑定回环地址，随机密钥由服务端生成；Windows Job Object 随主进程结束清理自有子进程。每个任务使用独立真实子目录，不覆盖其他任务文件。重启后未完成任务暂停，用户恢复时重建引擎任务并利用断点文件；HLS 先尝试分片并发，再以 FFmpeg 封装 MP4；远程播放列表只允许必要网络协议，本地清单仅由服务端生成。aria2 支持任务/全局代理、User-Agent、自定义请求头及速度限制；定时速度策略按服务器本地时钟执行。HLS SOCKS5 在 FFmpeg 兼容模式不可用，FFmpeg 兼容传输不受 aria2 限速控制。导入 BT 任务需重新提供种子；BT 选择文件、做种、DRM 和手动密钥未实现。任务导出可能含源链接和 Cookie，应按敏感数据保护。分发工具时保留许可证，并满足各自构建的对应源码分发义务。

English: Pinned aria2 (Motrix fork) and FFmpeg ship as separate portable processes; preparation downloads and SHA-256-verifies them. aria2 RPC binds only to loopback with a server-generated random secret. A Windows Job Object cleans up owned child processes when the main process ends. Each task uses an isolated real subfolder without overwriting other tasks. Unfinished tasks restart paused; user resumption recreates engine tasks using checkpoint files. HLS first attempts parallel segments and then FFmpeg remuxing to MP4; remote playlists allow only necessary network protocols, and local playlists are exclusively server-generated. aria2 supports task/global proxies, User-Agent, custom headers and speed limits; scheduled rate changes use server local time. SOCKS5 is unavailable in HLS FFmpeg compatibility mode, which also bypasses aria2 speed limiting. BT imports require the torrent file again; BT file selection/seeding, DRM and manual keys are not implemented. Task exports may contain source URLs and cookies and must be treated as sensitive. Tool redistribution must preserve licenses and satisfy the corresponding-source obligations for the specific builds.

中文：下载完成时校验引擎输出位于任务目录内，经 PathGuard 验证后逐文件索引。任务未完成、失败或暂停时，Upsert 和递归索引跳过其目录，避免监控提前暴露分片。移除任务会先停止下载，再清除未完成目录标记，保留的有效载荷可手动选择和索引；重启后也不会重新标记已移除任务。索引失败不改变下载完成状态，用户可重试。HLS 完成前保留 `.partial` 输出，成功才重命名；暂停后重启会覆盖此任务自己的临时输出。文件浏览器会标出未完成下载目录，并禁用其文件和目录的直接索引操作。

English: Completion validates engine outputs inside the task folder and through PathGuard before indexing each file. Upsert and recursive indexing skip task folders while incomplete, failed or paused, preventing watchers from exposing segments. Removing a task stops its download before clearing the unfinished-folder marker. Retained payloads can then be selected and indexed manually, and removed tasks are not marked incomplete again after restart. Index failures preserve download completion and can be retried. HLS retains a `.partial` output until success, then renames it; resumption overwrites only that task's temporary output. The file browser marks unfinished download folders and disables direct indexing of their files and directories.

| 项目 / Item | 位置或约定 / Location or convention |
| --- | --- |
| 用户数据 / User data | `%LOCALAPPDATA%\MediaHub`：`mediahub.db`、`api.key`、`share-permissions.json` |
| 上传备用目录 / Upload fallback | 用户文档下的 `MediaHub Inbox` / `MediaHub Inbox` in the user's Documents directory |
| 默认挂载 / Default mount | `C:\ProgramData\MediaHub\Share`，共享子目录 / share subdirectory: `mediahub` |
| 环境变量 / Environment variables | `MEDIAHUB_PORT`、`MEDIAHUB_VFS_MOUNT` |
| 本地发布 / Local publish | `scripts/build-and-run.ps1` → `artifacts/verified` |
| CI 发布 / CI publish | `.github/workflows/build-windows.yml` → self-contained `win-x64` ZIP |

中文：本地脚本在重新发布前删除 `artifacts/verified`；CI 在发布前清理整个工作流专用的 `artifacts/` 目录，避免旧文件进入新压缩包。

English: The local script deletes `artifacts/verified` before republishing. CI clears the workflow-specific `artifacts/` directory before publishing so stale files cannot enter a new archive.

中文：网页静态文件会随发布复制到 `artifacts/verified`。修改前端后需重新运行本地发布脚本并重启应用，否则运行中的网页仍使用上次发布的静态文件。

English: Web assets are copied into `artifacts/verified` during publish. After frontend edits, rerun the local publish script and restart the app, or the running website will continue serving the previous published assets.

## 预览任务管理与独立影厅 / Preview management and standalone theater

中文：PreviewManagement.cs 提供带 API Key 校验的 /api/previews 状态与操作接口。previews.html 按索引文件和预览种类展示任务，每页 30 条，前台约每 1.6 秒轮询。暂停和失败状态仅保留在当前进程中。手动暂停与前台让行分别记录。重新生成跳过缓存检查，成功后才替换旧图。磁盘用量包含 Previews 中所有 JPEG，内存用量取 MemoryCache 估算值。

English: PreviewManagement.cs exposes authenticated status and control routes at /api/previews. previews.html lists 30 tasks per page by indexed file and preview kind and polls about every 1.6 seconds while visible. Pause and failure state are process-local. Manual pauses and foreground deferral are tracked separately. Regeneration bypasses cache checks and replaces existing images only on success. Disk usage includes all JPEGs in Previews. Memory usage is the MemoryCache estimate.

中文：桌面端用新标签页打开 player.html，URL 仅携带索引 ID。auditorium.js 通过认证接口读取文件信息和嵌入程序的 AI 生成影厅背景。服务端仅允许星空、复古和极光三种背景资源。浏览器按需读取所选图片，解码成功后替换背景并将选择保存到 mh_hall。纯黑模式不加载图片，隐藏溢光并让播放器占满窗口。切换风格复用当前视频元素和票据。auditorium.css 按 1671×941 等比放大背景并限制边缘裁切，超出安全裁切范围的窗口用柔化背景补齐。视频按原图内银幕边界定位。播放器按原比例适配银幕，窗口模式下让溢光透过银幕内剩余空间。桌面影厅在视频背后叠加柔和溢光，最多每 330 毫秒从现有视频采样一次，缩小到 16×8 后平滑并模糊。减少动态效果时仅保留静态光晕。宽度不超过 760px、粗指针或不支持悬停的设备沿用媒体库内的弹层。两个入口共用 player.js、player.css、播放票据与前台让行逻辑。

English: Desktop playback opens player.html in a new tab with only the index ID in its URL. auditorium.js retrieves file metadata and the embedded AI-generated backdrops through authenticated routes. The server allows only Starlight, Art Deco and Aurora assets. The browser loads the chosen image on demand, swaps it after decoding and stores the selection in mh_hall. Pure black skips the image, disables ambient light and uses the whole window. Switching styles preserves the video element and stream ticket. auditorium.css scales the 1671×941 image proportionally, limits edge cropping to keep the screen visible and extends a blurred backdrop to the viewport edges. The player follows the screen bounds in the original image. Video fits the screen at its original aspect ratio, with ambient spill visible in unused screen space in windowed mode. The desktop theater layers soft light behind the video, sampling at most once every 330 ms and smoothing and blurring a 16×8 copy. Reduced motion keeps only the static halo. Devices up to 760px wide, with a coarse primary pointer or without hover retain the library dialog. Both use player.js, player.css, stream tickets and foreground deferral.

## 界面风格 / Interface style

中文：动态背景偏好使用 localStorage 的 mh_theme_motion，默认开启，与主题一起预览、套用和同步。仅在开关开启且系统未要求减少动态效果时，themes.css 才创建两个固定定位的背景伪元素，以位移和透明度变化呈现光影。独立播放器不加载这些样式。

English: The background motion preference defaults to on and uses mh_theme_motion in localStorage. It previews, applies and synchronizes with the theme. Only when enabled and reduced motion is off does themes.css create two fixed background pseudo-elements animated with transforms and opacity. The standalone player does not load these styles.

中文：星云夜色的桌面网格顶部对齐，行距为 12px，避免文件较少时将视口剩余高度分配给导航行。

English: The Nebula desktop grid aligns rows to the top with a 12px gap so short libraries leave extra space below the content.

中文：下载与转码中心在 themes.css 后加载 centers.css，复用同一主题设置和原有任务节点。曜石极简在宽度超过 1050px 时将筛选移至左侧，星云夜色使用自适应网格。未知进度保留浏览器原生指示。主题切换不触发任务操作或重新请求队列。

English: Downloads and Transcodes load centers.css after themes.css and share the theme preference and existing task elements. Obsidian puts filters on the left above 1050px. Nebula uses an adaptive grid. Unknown progress retains the native indicator. Changing themes neither triggers task operations nor requests a queue refresh.

中文：themes.css 复用现有导航、文件行和任务控件。曜石极简按卡片区可用宽度调整横向卡片，星云夜色在 761px 及以上将导航横排，琥珀剧院使用居中标题与票根分隔线。卡片布局限定在 .cinema 内，切换主题保留列表视图和文件选择。

English: themes.css reuses the existing navigation, file rows and task controls. Obsidian adapts horizontal tiles to the available grid width. Nebula places navigation across the top from 761px. Amber Theater uses centered headings and ticket dividers. Card rules stay within .cinema so theme changes preserve list view and file selection.

中文：媒体库、下载、转码和预览任务页共用 themes.js 和 themes.css。首次绘制前，脚本从 localStorage 的 mh_theme 读取 midnight、onyx、nebula 或 amber，写入根元素的 data-theme。缺失或无效时使用 midnight。预览仅改变当前页，取消时恢复已保存的选择。套用后通过 storage 事件同步同源标签页，正在预览的页面保留临时效果。桌面播放器独立使用 mh_hall。

English: The library, downloads, transcodes and preview tasks share themes.js and themes.css. Before first paint, the script reads mh_theme from localStorage and sets data-theme on the root element. It accepts midnight, onyx, nebula and amber, defaulting to midnight for missing or invalid values. Previews affect only the current page. Cancel restores the saved choice. Apply synchronizes same-origin tabs through storage events while preserving active previews. The desktop player uses mh_hall independently.

中文：「午夜影院」使用 cinema.css。卡片与列表共享操作，mh_view 保存视图。原生 dialog 承载网页播放器，桌面影厅默认收起上下栏，交互后静置 3 秒再次收起，设置展开或键盘焦点可见时保留控件。播放期间每 4 秒通过带密钥的 /api/player/active 提示后台让行，保留 6 秒余量。串流、文件与索引操作在请求期间暂停预览，WinFsp 读操作延后取帧 3 秒。

中文：VideoPreview.cs 按点击详情、可见封面、新索引、存量补图的次序串行运行，按索引 ID 和类型去重。高优先级请求可取消低优先级任务并将其重新排队。启动后按 ID 每批扫描 64 条，扫描结束 10 分钟后复查。接口未命中返回 202。FFmpeg 使用低优先级单解码线程，封面限时 15 秒，1920×1080 的 4×4 拼图限时 90 秒。ffprobe 读取时长，各格标记取样位置。

中文：PreviewCache.cs 以索引 ID、类型和路径、大小、修改时间的摘要命名 JPEG，写入用户数据目录 Previews 并原子替换。排除该目录的索引，清理过期版本和孤立文件。缓存盘剩余不足 1 GiB 时不写新图，内存缓存上限 32 MiB，成功保留 30 分钟，失败保留 10 分钟。

English: Midnight Cinema uses cinema.css. Cards and lists share actions, and mh_view stores the view. A native dialog hosts playback. Desktop bars start hidden and hide again after three idle seconds unless settings or keyboard focus are visible. During playback the authenticated /api/player/active signal runs every four seconds and defers previews for six seconds. Streaming, file and indexing requests suspend preview work. WinFsp reads defer decoding for three seconds.

English: VideoPreview.cs runs one job at a time, prioritizing selected sheets, visible covers, newly indexed videos and library backfill in that order. It deduplicates by ID and type and requeues preempted work. Startup scans run in batches of 64 by ID and repeat ten minutes after completion. Cache misses return 202. Low-priority FFmpeg uses one decoder thread with a 15-second limit for covers and 90 seconds for 1920×1080 four-by-four sheets. ffprobe provides duration. Labels mark sample positions.

English: PreviewCache.cs names JPEGs by ID, type and a digest of path, size and modification time. It atomically replaces files in the user data Previews folder, excludes it from indexing and prunes obsolete versions and orphan files. New disk writes stop below 1 GiB free space. A 32 MiB memory cache retains successful results for 30 minutes and failures for ten minutes.

中文：卡片和列表按可视范围加载单帧封面。/api/items/{id}/preview 通过 API Key 验证后按索引 ID 查询路径，使用 PathGuard 并排除未完成下载。VideoPreview.cs 仅允许 FFmpeg 读取本地白名单格式，先从片头最多 24 帧中选取 JPEG 封面。若画面缺失或近黑，按时长的 20%、50%、75% 依次尝试，长视频优先使用附近关键帧。均失败时保留格式占位。此策略不影响带时间标记的拼图。响应禁止存储。

English: Cards and lists load single-frame covers near the viewport. After API key validation, /api/items/{id}/preview resolves the indexed path by ID, applies PathGuard and excludes incomplete downloads. VideoPreview.cs restricts FFmpeg to local files and approved formats, selecting a JPEG from up to 24 opening frames. Missing or nearly black covers trigger retries at 20%, 50% and 75% of the duration, allowing nearby keyframes on long videos. If all fail, the format placeholder remains. Timed sheets retain accurate seeking. Responses specify no-store.

中文：媒体库表格使用固定列布局，名称和原始路径单行省略，悬停显示完整内容；选中行后的详情仍显示全文。语言切换按钮置于顶部栏内，使用透明玻璃样式与可见键盘焦点，不再固定悬浮遮挡内容。

English: The library table uses fixed column layout with single-line ellipsis for names and original paths, full hover titles, and complete text in the selected row's details. The language switch sits inside the header with transparent glass styling and visible keyboard focus instead of floating over content.

中文：当前网页遵循 StyleKit `glassmorphism`。背景为深夜色并叠加蓝钢与香槟光斑；主要内容面板使用低透明白玻璃、40px blur 和 saturate(180%)，并叠加外阴影及上下内高光。全站圆角至少 16px，主 CTA 使用香槟金，次要文本用月光蓝。键盘焦点使用香槟描边；尊重 `prefers-reduced-motion`。沿用 1050px、760px、700px 的项目断点并处理窄屏溢出。

English: The web interface follows StyleKit `glassmorphism`. The night background carries moon-steel and champagne light pools. Main panels use low-opacity white glass, 40px blur with saturate(180%), and layered outer and inset highlights. Use radii of at least 16px, champagne for the primary CTA, and moonlight blue for secondary text. Keyboard focus uses a champagne outline, and `prefers-reduced-motion` is respected. Keep the project's 1050px, 760px and 700px breakpoints and prevent narrow-screen overflow.

中文：WinFsp 驱动仍需在服务器安装，self-contained 发布只免除另装 .NET。编译引用 `winfsp-msil.dll`，默认取自 WinFsp 安装目录，支持 `WinFspAssemblyPath` 覆盖。缺失时 MSBuild 明确终止。CI 先安装固定版本的 WinFsp（含 Developer 文件），检查程序集存在，再恢复依赖和发布。

English: The server still needs the WinFsp driver; self-contained publishing only removes the separate .NET runtime requirement. Compilation references `winfsp-msil.dll` from the WinFsp installation by default, with a `WinFspAssemblyPath` override. MSBuild stops explicitly if it is missing. CI first installs a pinned WinFsp version with Developer files, verifies the assembly, then restores dependencies and publishes.

## 近期变更及验证边界 / Recent changes and validation limits

- 中文：多线程管理已验证设置范围和保存、统一队列与排队取消、普通文件多连接、两个 HLS 分片同时请求、AES-128 显式/序列 IV 与密钥轮换、暂停后完整分片缓存复用及 fMP4 顺序兼容模式；本机产物重新发布，桌面/手机设置表单、中英切换和输入范围已检查。
  English: Concurrency management checks covered settings bounds/persistence, the shared queue and queued cancellation, parallel file connections, two simultaneous HLS segment requests, AES-128 explicit/sequence IVs and key rotation, complete-segment cache reuse after pause, and sequential fMP4 compatibility. Local artifacts were republished; desktop/mobile settings, Chinese/English switching and input bounds were checked.

- 中文：下载集成已通过普通权限下的真实本机 HTTP 下载、暂停/恢复、进程重启及断点任务恢复、BT Web Seed、AES-128 加密 HLS 下载与解码验证、自动索引、取消保留文件和未完成目录索引拦截；测试仅写入指定 artifacts/download-tests，完成后移除测试任务及索引并保留原文件。已检查桌面、390px 手机布局、中英切换及网页提交任务，并通过 self-contained win-x64 单文件发布。当前 `/api/vfs/status` 返回未挂载，本轮未验证 SMB 客户端访问或真实外部 BT 群。
  English: Download integration passed real local HTTP transfer, pause/resume, process restart and checkpoint recovery, BT Web Seed, AES-128 HLS transfer and decoded-output verification, automatic indexing, cancellation with payload preservation, and incomplete-folder indexing rejection under normal privileges. Tests write only to the designated artifacts/download-tests directory, then remove test tasks/indexes while keeping files. Desktop, 390px mobile layout, Chinese/English switching and web task submission were checked; self-contained win-x64 single-file publishing passed. The current `/api/vfs/status` reports unmounted; SMB client access and a real external BT swarm were not tested in this run.

- 中文：DLNA 从默认网卡单次探测改为多网卡重复探测；增加共享扫描任务与禁用缓存。已进行延迟模拟响应及去重验证，真实设备首次发现仍需手机和电视复测。
  English: DLNA moved from one default-interface probe to repeated probes on multiple interfaces, with a shared discovery task and disabled response caching. Delayed simulated replies and deduplication were checked; first discovery still needs testing with real phones and TVs.
- 中文：CI 增加 WinFsp 安装与依赖检查，修复 `Fsp`、`FileSystemBase`、`FileSystemHost` 找不到。工作流同参数本地发布已通过，线上构建结果需由 GitHub Actions 确认。
  English: CI now installs and checks WinFsp, addressing missing `Fsp`, `FileSystemBase` and `FileSystemHost` references. Local publishing with workflow-equivalent parameters passed; online results must be confirmed in GitHub Actions.
- 中文：主程序改为普通权限，SMB 操作临时提权；普通启动项替代计划任务。本机已验证普通权限、WinFsp 挂载、提权成功/错误回传、SMB 权限接口及旧任务删除；尚未重启电脑验证登录启动。
  English: The main app now runs unelevated, with temporary elevation for SMB operations; a normal startup entry replaces the scheduled task. Local checks covered normal privileges, WinFsp mounting, elevation success/error reporting, the SMB permissions endpoint and old-task removal. Sign-in startup has not been verified through a computer restart.
- 中文：文档拆分为中文 README、英文 README、中英对照 AGENTS 与 DESIGN；README 只保留安装和使用，变更原因及维护约束移入本文件和 AGENTS。
  English: Documentation is split into Chinese/English READMEs and bilingual AGENTS/DESIGN. READMEs contain installation and usage only; change rationale and maintenance constraints live here and in AGENTS.

## MKV 文件合并 / MKV file merging

中文：MatroskaMerge 通过受 API Key 保护的 POST /api/files/merge-mkv 接收一个视频和 1–16 个文本字幕路径。PathGuard 校验路径，排除未完成下载。ffprobe 和 FFmpeg 限用本地文件协议与指定输入格式。默认复制音视频，可选 libx264 转码视频。保留兼容的内嵌字幕，外部 SRT/VTT 转为 SubRip，ASS/SSA 使用 ASS。

English: MatroskaMerge accepts one video and 1–16 text subtitle paths through the API-key-protected POST /api/files/merge-mkv. PathGuard validates paths and incomplete downloads are excluded. ffprobe and FFmpeg use local files and allowlisted input formats. Audio and video are copied by default with optional libx264 video encoding. Compatible embedded subtitles are retained. External SRT/VTT use SubRip and ASS/SSA use ASS.

中文：TranscodeService 在返回 HTTP 202 前以 FileShare.Read 持有全部源文件并持久化任务。移动、改名、回收操作另行检查源文件及其父目录。单个后台工作线程按提交顺序执行，独立于请求生命周期。FFmpeg 通过 -progress pipe:1 报告处理时长与速度，页面每秒查询受 API Key 保护的 /api/transcodes，结合 ffprobe 时长估算比例和剩余时间。实时数据在内存更新，状态变更写入 SQLite TranscodeTasks。保存前可取消，重试创建独立记录，移除仅删除终态记录。

English: TranscodeService holds all source files with FileShare.Read and persists the job before returning HTTP 202. Move, rename and recycle operations also check source paths and their parent folders. A single background worker processes jobs in submission order independently of HTTP requests. FFmpeg reports elapsed media time and speed via -progress pipe:1. The UI polls the API-key-protected /api/transcodes endpoint every second and uses ffprobe duration to estimate progress and remaining time. Live measurements stay in memory and state transitions persist in SQLite TranscodeTasks. Cancellation is allowed until finalization. Retries create separate records and removal applies only to terminal records.

中文：服务重启后按 SQLite 行序恢复排队任务，重新校验并锁定源文件。已中断的运行或保存任务标为失败，避免自动重复生成文件。取消中的任务标为已取消。重试从头执行，不续写旧的临时文件。

English: On restart, queued jobs are restored in SQLite row order after validation and reacquisition of file locks. Interrupted processing or finalization is marked failed to prevent automatic duplicate outputs. Pending cancellations become canceled. Retries start from scratch.

中文：同目录的 .mediahub-*.mkv.partial 临时文件不进入索引。成功后以不覆盖方式改名，再索引并刷新虚拟视图。索引或刷新失败时保留成品并提示用户。失败或取消时尽力删除临时文件，强制退出可能留下临时文件。

English: The index skips adjacent .mediahub-*.mkv.partial files. On success the server renames without overwriting, indexes the output and refreshes the virtual view. Index or refresh failures preserve the file and notify the user. Failure and cancellation trigger best-effort cleanup. Forced exits may leave partial files.

## MKV 网页轨道 / MKV web tracks

中文：服务端使用 ffprobe 读取 MKV 音轨和字幕信息。网页支持选择音轨和文本字幕，使用 FFmpeg 流复制封装为 MP4，并将文本字幕转换为 WebVTT。封装可能需要额外磁盘空间和时间。图像字幕不可选，浏览器仍须支持原视频和音频编码。临时串流票据有效期为 12 小时。

English: The server uses ffprobe to inspect MKV audio and subtitle tracks. The web player can select audio and text subtitles. FFmpeg copies streams into MP4 and converts text subtitles to WebVTT. Remuxing requires additional disk space and time. Image subtitles are unavailable, and the browser must support the original video and audio codecs. Temporary stream tickets expire after 12 hours.



中文：MKV 默认直接使用原文件和 HTTP Range 播放。音轨切换仅在浏览器暴露多个 audioTracks 时启用。文本字幕按需提取为 WebVTT，通过独立字幕轨加载，图像字幕暂不支持。

English: MKV playback uses the original file with HTTP range requests. Audio switching is enabled when the browser exposes multiple audioTracks. Text subtitles are extracted on demand as WebVTT and loaded as separate tracks. Image subtitles are unsupported.

## 移动布局 / Mobile layout

中文：手机文件浏览器使用横向磁盘栏、双行路径栏和可滚动文件列表。已使用 320px、390px 和 768px 视口检查布局。

English: The mobile file browser uses a horizontal drive bar, a two-row path toolbar and a scrollable file list. Layout was checked at 320px, 390px and 768px viewport widths.
