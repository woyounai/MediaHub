# MediaHub

[中文](README.md)

## Installation

### Windows package

1. Install [WinFsp](https://winfsp.dev/rel/) on the Windows server. Phones, TVs and other clients do not need it.
2. Download the `MediaHub-win-x64` build artifact from GitHub Actions and extract the entire archive to a permanent directory. This build includes the .NET runtime.
3. Double-click `MediaHub.exe` to run with normal permissions. The first launch opens the web interface; afterward, double-click the tray icon to open it.
4. Open `http://127.0.0.1:8765/`. If prompted for a key, read `%LOCALAPPDATA%\MediaHub\api.key` on the server.
5. On a phone or another computer, open `http://SERVER-IP:8765/` and enter the same API key. Use the top-right button to switch between Chinese and English.

### Install from source

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
2. Install WinFsp with its Developer files selected.
3. Run this command from the repository root:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build-and-run.ps1
   ```

The script stops the previous process, publishes to `artifacts/verified` and starts the app in the background. Exit an older elevated instance through its tray menu first. This build requires the .NET 10 ASP.NET Core and Windows Desktop runtimes; the SDK includes them.

## Usage

### Appearance

- Animated backgrounds are on by default for all four themes. To keep your theme with a static background, open **Theme**, turn off **Animated background** and click **Apply**. **Reset to default** turns animation back on. Backgrounds stay still when the system requests reduced motion.
- You can also switch themes at the top right of Downloads and Transcodes. Midnight Cinema uses wide task cards. Obsidian puts filters on the left on wide screens. Nebula places cards side by side when space allows. Amber Theater uses ticket dividers and segmented progress bars.
- In the library's card view, Midnight Cinema uses wide covers. Obsidian puts file details beside each cover. Nebula uses inset covers and moves categories to the top on desktop. Amber Theater centers the heading and uses ticket-style cards.
- Click **Theme** next to the language button at the top right (the palette icon on narrow screens). Select Midnight Cinema, Obsidian, Nebula or Amber Theater to preview it. Click **Apply** to save, or click **Cancel** or press Esc to discard the preview. To restore Midnight Cinema, click **Reset to default** and then **Apply**.
- The library, downloads, transcodes and preview tasks share the theme in the same browser on the same site. Choose the desktop player's theater separately in playback settings.

### Download center

- Open Downloads to add HTTP, HTTPS, FTP or magnet URLs, or upload a `.torrent` file up to 8 MB. Portable engines are included in the complete package; Motrix, Node.js, Docker and FFmpeg installation is unnecessary. Source startup downloads pinned versions and verifies SHA-256 checksums.
- Choose a real server folder. Each task creates a separate `MediaHub-TASK-ID` subfolder. Pause, resume, retry or remove tasks; removing cancels the task and keeps downloaded files. This initial BT integration downloads all files and stops when finished, without seeding.
- Enable automatic indexing to add completed files to the library and the existing SMB share. Incomplete, failed and cancelled temporary folders are excluded from automatic indexing. Failed indexing can be retried from the task.
- Tasks support priority, sorting by time/priority/name/speed/progress, bulk pause/resume/remove/priority changes, JSON import/export, task details and connection status. Per-task HTTP/HTTPS/SOCKS5 proxies and User-Agent/custom headers/Cookies are supported. Global settings provide a speed limit, a server-local-time schedule and a global proxy. Source URLs, proxies and headers are stored in the MediaHub database; protect its data directory.
- Download settings control concurrent tasks (1–8), connections per file (1–16), HLS segments (1–32), aria2 speed limits and scheduled limits. Queued tasks are admitted by priority. File connections depend on range support and file size; BT connections depend on peers. Speed limits do not cover HLS FFmpeg compatibility transfers.
- Completed files can be downloaded to the device running the current browser. “Open file” and “Open server folder” are shown only in a browser on the server itself. Remote browsers can inspect/copy the server path or download files to the client; webpages cannot launch arbitrary local programs on client devices.
- Direct downloads and BT retain checkpoint files. Unfinished tasks appear paused after an app restart; choose Resume to continue. Standard on-demand MPEG-TS HLS/m3u8 supports parallel AES-128 segment downloads, key rotation and cached resumption, with FFmpeg remuxing to MP4 without transcoding. Complete segments are reused for an identical playlist; changed playlists or addresses trigger a fresh download. Complex playlists such as live, fMP4, byte ranges or separate audio tracks use sequential compatibility mode and restart on resume. BT imports require selecting the torrent again; DRM, manual Key/IV, BT file selection and Motrix plugins are unsupported. SOCKS5 is unavailable in HLS FFmpeg compatibility mode. Select HLS manually for URLs without an m3u8 extension.
- Some codecs cannot be muxed into MP4; failures appear on the task. Live playlists finish only when the source ends; this version has no stop-and-save recording action.
- Status, progress and filter components are adapted from Motrix. Other screens are provided by MediaHub; this is not the complete Motrix Web UI.

### Index and manage files

The library opens in Midnight Cinema card view. Switch to List if preferred. Your browser remembers the view. Expand File and batch actions to upload or manage files.

The server generates covers and timestamped 16-frame sheets after indexing and fills gaps at startup. Select a video to prioritize its sheet. Open the sheet and choose Actual size to pan. Playback and file operations can delay pending previews. Short clips may repeat frames. Missing duration information or decoding errors can prevent a sheet.

Previews persist across restarts in `%LOCALAPPDATA%\MediaHub\Previews` under the server user account. Changes to path, size or modification time trigger regeneration. After removing an index entry, old images are deleted during background cleanup. Protect this folder because it contains frames from your videos.

- Choose Browse server files and index files or folders. Folder indexing can be recursive. Indexing does not copy or move originals.
- Upload files copies client files into the current server directory. Use the file browser to index files already on the server.
- Use each row's Actions menu to edit names, descriptions and categories, or download, copy and move files.
- Editing the actual filename renames the original. Display names and descriptions update catalogue metadata only.
- Select multiple rows to change categories or remove indexes. Removing an index keeps the original; recycling an original file affects that file.
- Add directories under Folder watches for automatic updates. Choose Sync for a manual scan.

### Transcode center and MKV merging

1. Select one video and 1–16 SRT, VTT, ASS or SSA subtitles in the library. Click “Merge into MKV”. Names do not need to match. Each subtitle becomes a selectable track.
2. The default copies audio and video without quality loss. Choose “Transcode to H.264” to change the video codec. This takes longer and may reduce quality. Audio keeps its original codec.
3. Click “Add to queue”. You can close the page once submission is confirmed. Keep MediaHub running on the server. The video folder must be writable and have enough free space.
4. The new MKV is saved beside the video and added to the library. Name conflicts get a numeric suffix. Originals are kept. Incompatible audio or embedded subtitles can prevent merging.

Click “View transcode progress” after submission or open “Transcode center” under “Administration”.

- Jobs run one at a time in submission order. Queued and processing jobs allow reading and playback but prevent writing, moving, renaming or deleting their video and subtitles. Shared sources stay locked until the last job finishes.
- The page refreshes every second with queue position, progress, processing speed and estimated time left. When duration is unknown, only processed time and available speed information are shown.
- Cancel queued or running jobs before the output is being saved. Retry a failed or canceled job to start a new attempt from the beginning. The previous record is kept. Removing a history record keeps all files.
- After MediaHub restarts, queued jobs resume. Interrupted jobs are marked failed. Check the video folder before retrying.

### SMB sharing

1. Open SMB sharing on the server web interface and create one share. The default name is `mediahub`.
2. Under Share users and permissions, add existing Windows accounts, select Allow read or Deny access, then apply to SMB and WinFsp.
3. Accept the administrator prompt on the server desktop. Only creating or removing shares and changing share permissions require elevation; the main app continues running with normal permissions.
4. Connect clients to `\\SERVER-IP\mediahub` with `SERVER-NAME\username` and that account's Windows password, not a Windows Hello PIN.
5. Reconnect after permission changes. The share is read-only, and the app's Windows account must be able to read the original files.

To create a dedicated share account, run `net user mediahub * /add` in an administrator terminal, set its password, then grant access in the web interface.

### Preview tasks

Open Administration → Preview tasks. Search by title or filter by state. Covers and 16-frame sheets count separately. Check queue positions, current frame progress, disk usage and estimated memory usage. Disk totals include old images awaiting cleanup and refresh at most once every five seconds.

- Pause queue stops decoding. Resume queue restarts scheduling. Resume individually paused tasks separately. Interrupted sheets start over. Closing the page leaves tasks running. Restarting the server clears manual pauses.
- Retry a failed item or all failures. Regenerate prioritizes the selected cover or sheet and keeps the old image until the replacement succeeds. Refresh an open library to see new images.

### Playback

- Use the cover play button or Play locally to open the theater player. Desktop browsers open a dark auditorium in a new tab with the video on the cinema screen and the toolbar hidden by default. Allow new tabs for MediaHub if blocked. Phones, touch devices and narrow windows keep the in-page player. During playback the top and bottom bars hide after about three seconds of inactivity. Move the pointer, tap or use the keyboard to reveal them. Escape closes settings first, then the player.
- On desktop, open Settings → Theater style to switch between Starlight, Art Deco, Aurora and Pure black without interrupting playback. The browser remembers your choice. Pure black hides the backdrop and disables ambient light.
- Open Settings to select available MKV audio and subtitle tracks, download an M3U or copy the stream URL for an external player. Stream URLs expire after 12 hours.
- Remote DLNA playback scans for receivers and sends playback to the selected device. Discovery runs on the server. Receivers must be on the server LAN, have DLNA reception enabled and be able to reach the server port.
- Playback reads original files without transcoding. Format support depends on the player or TV.

### Startup, exit and settings

- Choose Start with Windows to register a normal startup entry for the current user. Manage it in Windows Startup apps; it runs in the background after sign-in. Migration removes the old scheduled task and may require one administrator prompt.
- Set startup again after moving the app directory. SMB and startup controls are hidden on mobile.
- Double-click the tray icon to open the web interface. Choose Exit MediaHub from the tray menu to stop the app and unmount the virtual filesystem. Share configuration is retained; reconnect after restarting the app.
- Change the connection key in API Key management. Other devices must reconnect with the new key.
- The default HTTP port is `8765`; the mount directory is `C:\ProgramData\MediaHub\Share`. To override them, set these variables before starting:

  ```powershell
  $env:MEDIAHUB_PORT = '8766'
  $env:MEDIAHUB_VFS_MOUNT = 'C:\MediaHubMount'
  .\MediaHub.exe
  ```

  A custom mount directory must be empty, and the app account must be able to manage its parent directory. Reconfigure the share after changing the mount directory.

### Backups and connection problems

- Stop the app before backing up `%LOCALAPPDATA%\MediaHub`. Back up original files separately.
- If the web interface is unreachable, confirm the app is running and allow its TCP port through Windows Firewall, normally `8765`.
- If SMB is unreachable, confirm WinFsp is installed, the app is running and File and printer sharing is allowed on the Windows private network. Check the account password and web permissions, clear old connections and reconnect.
- If DLNA finds no receivers, enable reception, check that the server and receiver share a LAN, allow discovery through the firewall and scan again.
- Use a trusted LAN. Do not forward SMB or management ports to the public internet.
