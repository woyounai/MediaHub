# AGENTS.md — 项目维护约定 / Contributor instructions

## 范围与文档 / Scope and documentation

- 中文：本文件适用于整个仓库。修改前阅读本文件及 `DESIGN.md`，以当前实现为准核实行为。
  English: These instructions apply to the entire repository. Read this file and `DESIGN.md` before editing, and verify behavior against the current implementation.
- 中文：`README.md` 为中文安装与使用说明，`README.en.md` 为对应英文版。README 只保留用户操作内容；开发约定放本文件，架构、取舍和行为变更放 `DESIGN.md`。
  English: `README.md` contains Chinese installation and usage instructions; `README.en.md` is the matching English version. Keep READMEs focused on user operations, contributor rules here, and architecture, tradeoffs and behavior changes in `DESIGN.md`.
- 中文：两个 README 的步骤和限制必须一致。本文件与 DESIGN 的新增、修改内容采用中英对照；功能变更同时更新相关说明。
  English: Keep steps and limitations aligned across both READMEs. Add or revise paired Chinese and English content in this file and DESIGN; update relevant documentation with behavior changes.

## 技术与入口 / Stack and entry points

- 中文：项目使用 C#、.NET 10、ASP.NET Core、Windows Forms 托盘、SQLite、WinFsp，前端为原生 HTML/JavaScript。Windows 是构建和运行目标。
  English: The project uses C#, .NET 10, ASP.NET Core, a Windows Forms tray, SQLite and WinFsp, with plain HTML/JavaScript on the frontend. Windows is the build and runtime target.
- 中文：主要入口为 `src/MediaHub/Program.cs`；具体职责见 `DESIGN.md`。保持现有技术栈和命名，避免无关重构。
  English: The main entry point is `src/MediaHub/Program.cs`; see `DESIGN.md` for module responsibilities. Follow the existing stack and naming, and avoid unrelated refactoring.

## 必须保持的行为 / Required behavior

- 中文：主程序清单保持 `asInvoker`，构建启动脚本不自动提升整个程序。SMB 写操作通过 `Elevation.RunAsync` 临时提权；读取、索引、播放和普通启动项不要求主程序拥有管理员权限。
  English: Keep the main manifest at `asInvoker`; the build/start script must not elevate the whole app. SMB mutations use `Elevation.RunAsync` temporarily. Reads, indexing, playback and normal startup registration must not require an elevated main process.
- 中文：启动项使用当前用户 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `MediaHub` 值，直接启动 EXE 并传入 `--background`。不创建新计划任务；保留旧任务迁移删除逻辑，权限不足时仅提权执行删除。
  English: Startup uses the current user's `MediaHub` value in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, launching the EXE directly with `--background`. Do not create new scheduled tasks. Retain migration that deletes the old task, elevating only that deletion when required.
- 中文：临时提权命令由服务端生成，不能增加接收任意脚本或命令的 HTTP 接口。保留命名管道 ACL、客户端进程身份检查、取消授权和错误回传。
  English: Generate privileged commands on the server; do not expose an HTTP endpoint accepting arbitrary scripts or commands. Preserve named-pipe ACLs, client process validation, consent cancellation and error reporting.
- 中文：索引和分类不复制、不移动原文件；WinFsp 只读映射原文件，不生成硬链接或符号链接。真实文件名修改及文件操作可以改变原文件，移除索引则必须保留原文件。
  English: Indexing and categorization must not copy or move originals. WinFsp provides a read-only projection without hard links or symlinks. Actual filename edits and file operations may change originals; index removal must preserve them.
- 中文：SMB 与 WinFsp 两层权限保持同步，验证账户及 SID，保留失败恢复；不能只修改界面状态。撤销共享仅针对 MediaHub 管理的共享。
  English: Keep SMB and WinFsp permissions synchronized, validate accounts and SIDs, and preserve recovery on failure. Do not update only UI state. Share removal must target MediaHub-managed shares.
- 中文：文件操作复用 `PathGuard`；保留 API Key 校验和串流票据有效期。不要记录密钥或将其加入仓库。
  English: Reuse `PathGuard` for file operations. Preserve API key checks and stream-ticket expiry. Do not log keys or commit them.
- 中文：DLNA 在服务器端扫描局域网；保持多网卡、重复探测、共享并发扫描任务和接口禁用缓存。普通网页无法直接发送 SSDP UDP 组播，不应把 HTTP 探测伪装为完整 DLNA 扫描。
  English: DLNA discovery runs on the server LAN. Preserve multiple-interface probes, retries, shared concurrent discovery and uncached responses. Ordinary web pages cannot send SSDP UDP multicast; do not present HTTP probing as full DLNA discovery.
- 中文：界面文本变化同步更新 `wwwroot/i18n.js`，检查手机布局与电脑布局。
  English: Update `wwwroot/i18n.js` with UI text changes, and check both mobile and desktop layouts.
- 中文：每次修改网页前端（HTML、CSS 或 JavaScript）后，必须重新运行 `scripts/build-and-run.ps1` 发布并重启 MediaHub，确保 `artifacts/verified` 内的网页资源与源码一致。仅刷新浏览器不能代替重新发布。
  English: After every web frontend change (HTML, CSS or JavaScript), rerun `scripts/build-and-run.ps1` to publish and restart MediaHub so web assets under `artifacts/verified` match the source. Refreshing the browser alone does not replace republishing.
- 中文：当前 StyleKit 风格为 glassmorphism。使用深夜色光斑背景、白色 5%–14% 玻璃面板、40px blur 与 saturate(180%)、三层玻璃阴影和至少 16px 圆角；香槟金是唯一强调色。保持键盘焦点、键盘可操作、减少动态效果和现有断点。应用 StyleKit 时读取指定语言完整 design.md 并遵循 Implementation Contract。
  English: The current StyleKit is glassmorphism. Use a glowing night background, white glass panels at 5%–14% opacity, 40px blur with saturate(180%), the three-layer glass shadow and radii of at least 16px. Champagne is the sole accent. Preserve keyboard focus and operation, reduced motion and existing breakpoints. Read the full design.md in the requested locale and follow its Implementation Contract when applying StyleKit.

## 构建与验证 / Build and validation

中文：安装 .NET 10 SDK 和 WinFsp Developer 文件。默认引用 `WinFsp/bin/winfsp-msil.dll`；自定义位置使用 `-p:WinFspAssemblyPath=完整DLL路径`。不能用空类型或删除 WinFsp 功能掩盖依赖错误。

English: Install the .NET 10 SDK and WinFsp Developer files. The default reference is `WinFsp/bin/winfsp-msil.dll`; override it with `-p:WinFspAssemblyPath=FULL_DLL_PATH`. Do not hide dependency failures with stub types or by removing WinFsp functionality.

```powershell
dotnet build src/MediaHub/MediaHub.csproj --nologo
dotnet publish src/MediaHub/MediaHub.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o artifacts/publish
```

- 中文：按改动范围验证。仅文档变更检查路径、链接和中英一致性即可；无需重启应用。源码变更至少构建，发布相关变更使用工作流对应参数验证。
  English: Validate according to scope. Documentation-only changes require path, link and bilingual consistency checks, without restarting the app. Build code changes; use workflow-equivalent publish parameters for release changes.
- 中文：权限和启动行为要在普通权限进程中验证，不能只在管理员环境测试。检查 `/api/config`、`/api/vfs/status`，并验证 UAC 成功、失败结果回传及迁移后任务删除。
  English: Test privilege and startup behavior in a normal process, rather than only as administrator. Check `/api/config` and `/api/vfs/status`, UAC success/error reporting, and deletion of migrated tasks.
- 中文：`scripts/smoke-test.ps1` 会写入测试目录索引，必须使用指定测试目录。DLNA 模拟响应不能代替真实手机、电视测试；未重启电脑验证时不要声称登录启动已完整验证。
  English: `scripts/smoke-test.ps1` writes indexes for its test directory; use a designated test directory. Simulated DLNA responses do not replace real phone/TV tests. Do not claim full sign-in startup verification without testing a restart or sign-in.
- 中文：GitHub 构建必须在编译前安装并检查 WinFsp .NET 程序集。`artifacts/`、`bin/`、`obj/` 为输出目录，不提交生成物；不覆盖用户已有修改。
  English: GitHub builds must install and check the WinFsp .NET assembly before compilation. Treat `artifacts/`, `bin/` and `obj/` as output directories, do not commit generated files, and preserve existing user changes.
- 中文：每次发布编译前清理目标包目录，确保产物只包含本次构建结果。清理前核对路径确实位于仓库 `artifacts/` 下，不清理其他目录。
  English: Clear the target package directory before each publish build so the output contains only the current build. Verify the path is within the repository's `artifacts/` directory and do not clean unrelated directories.

## 本次约定变更 / Current convention changes

- 中文：从“主程序始终管理员运行”改为“普通主程序 + 按操作临时提权”；从登录计划任务改为普通启动项，并删除旧任务。
  English: Replace an always-elevated main app with a normal main app and per-operation elevation. Replace scheduled sign-in tasks with a normal startup entry and remove the old task.
- 中文：README 拆为中英文安装与使用说明，维护约定和设计信息集中到 AGENTS 与 DESIGN。后续行为变更应维护这套文档分工。
  English: Split READMEs into Chinese and English installation/usage guides, and move contributor and design information into AGENTS and DESIGN. Preserve this documentation structure for future behavior changes.
