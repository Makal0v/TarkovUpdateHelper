# Tarkov Update Helper

解决《逃离塔科夫》官方启动器（BSG Launcher）下载更新慢 / 卡在「Failed to download（错误 0）」的本地辅助工具：
从启动器日志读取官方更新链接，用多节点把 `.update` 补丁下载到本地，再按启动器自己的缓存格式写进它的临时目录，
让启动器只补下最后几块、然后照常校验与安装。

支持《逃离塔科夫》(EFT) 与《逃离塔科夫：竞技场》(EFT: Arena)——两者在同一个 BSG 启动器里，工具按日志自动识别当前是哪一个。

- 只读取官方 CDN 的原始数据并写入官方启动器自己的缓存格式；不修改游戏客户端、不注入、不绕过启动器校验。
- 不打包任何官方字体 / 图片 / 二进制资源，界面只用系统字体。
- 与 Battlestate Games 无关。使用风险自负，请遵守游戏服务条款。

## 工作原理

1. **读日志**（`%LocalAppData%\Battlestate Games\BsgLauncher\Logs\BSG_Launcher_<日期>.log` 里最新的那份）
   - 从 `Settings loaded` 行取 `tempFolder` 字段（JSON 字符串里的双反斜杠要还原）。
   - 取最后一次出现的 `/(eft|arena)/client/live/updates/<旧版本>-<新版本>_<hash>/Client.*.update` 相对路径。
     优先取最后一条 `Multichannel download of …` 行（当前真正在下的补丁）；没有时才退回 `The file …` 行——同一更新里第二个小补丁只有 `The file … has a size` 行，避免被误选。
   - 该路径所在日志行的时间距现在**超过 1 天**时，视为过期：清空「官方补丁 URL」、版本行和状态栏写「未获取到最新 URL」、目标改回未识别，并弹窗提醒先在启动器里点「更新」再重新读取（新手首次打开只弹新手教程，不弹这个提醒；状态栏/版本行仍有提示）。
   - 新增：支持 `eft` 与 `arena` 两个游戏（版本行会显示 `EFT` 或 `EFT: Arena`）。
   - 在最后一次 `Starting launcher` 之后的内容里找 `Channel xxx.eft-store.com` / `Failed to get the file size for host xxx.eft-store.com` 作为 CDN 主机。
   - 从日志里出现过的 `(eft|arena)_live_<旧版本>-<新版本>.<hash>.bsgu.mcd` 取最后一个文件名，留作启动器清空缓存后重建 `.mcd` 时用（见下）。
   - 把整份日志里出现过的 `*.eft-store.com` 主机并入 `%LocalAppData%\TarkovUpdateHelper\cdn_hosts.tsv`，下次启动也能选。
2. **测速 / 下载**：
   - 「测速所选节点」：每个节点用与下载相同的连接数（取「并发数」，最多 16 个连接）、2 秒预热 + 3 秒实测，给出接近实际下载的速度值。
   - 下载：默认 16 并发、4 MiB 一块、各块轮换勾选的节点，失败自动换下一个节点；
     流式边读边写（256 KiB 池化缓冲）。读数据 **30 秒没有数据**就判该次尝试超时；
     所有节点都失败时按 2→4→8→15 秒退避重试（状态栏显示「连接中断，自动重试中…」），同一分块累计等待超过约 15 分钟就放弃并弹「下载失败」（已下进度保留在 `.partial`，可点「继续下载」）。
   - 按「留块数」跳过末尾 N 个 5 MiB 启动器分块（默认 5），这部分留给启动器自己补下。
   - **暂停 / 继续**：已完成的分块记在 `<partial>.state` 里；暂停后（甚至关掉工具重开）按钮变成「继续下载（NN%）」，接着下不重来。
3. **写缓存**：
   - 写之前先看现有 `.mcd` 的修改时间：若 2 秒内刚被启动器写过（说明它还在下载、没暂停），工具会弹窗让你先在启动器里点「暂停」，不会硬覆盖。
   - 启动器开着时它已经在 Temp 里生成了 `(eft|arena)_live_<from>-<to>.*.bsgu.mcd`：工具复制 `.update` 负载 + 改写尾部（41 字节头 + 位图，尾部长度随分块数变化）生成新的 `.mcd`，旧文件改名成 `.bak` 留在 Temp。
   - **如果 Temp 里已经没有 `.mcd`**（启动器启动时会把旧缓存删掉）：工具用日志里取到的缓存文件名，按已知格式**直接新建一份 `.mcd`**（不产生 `.bak`），弹窗会提示「启动器缓存已被清空，已按格式重新生成缓存文件」。
4. **让启动器接手**：在启动器里点继续（或重启后点更新），它会认出已下分块、补下最后几块（默认约 25 MB），然后进入「检查游戏文件完整性」并正常安装。

### `.bsgu.mcd` 缓存格式（实测）

文件长度 = `.update` 负载长度 + 尾部；尾部 = 41 字节头 + 位图，位图长度 = ceil(分块数/8)，所以尾部长度随分块数变化（EFT 1954 块 = 286 字节、EFT: Arena 1370 块 = 213 字节、31 块小补丁 = 45 字节）：

| 偏移 | 长度 | 内容 |
| --- | --- | --- |
| 0..27 | 28 | ASCII 魔数 `MULTICHANNEL_DOWNLOADER_FILE` |
| 28..31 | 4 | 0（含义未知） |
| 32..35 | 4 | int32 小端 = 1 |
| 36 | 1 | 0（标志） |
| 37..40 | 4 | int32 小端 = 分块大小，实测 5242880（5 MiB） |
| 41..(41+位图长-1) | ceil(分块数/8) | 分块完成位图：第 i 块的 bit 在 byte `41 + i/8`，bit 号 `i%8`（LSB 优先） |

### 关键坑

- **位图不能全满**：0 块待下时启动器会卡在 `1954 chunks already downloaded, 0 left to download` + `Waiting for the lack of need of new channels`，界面停在「等待中 / 正在计算时间」。
  所以至少留 1 块未置位。留 5 块已经完整实测通过（启动器补下 24.83 MB → 校验）；留 1 块尚未端到端实测，默认取已验证的 5 块。
- **启动器每次启动都会删 Temp 里的缓存**（`.bsgu.mcd`、`.bak`、`.bsgu` 全删，进度归零、不能跨重启续传）。
  所以流程分两种：
  - 启动器一直开着（暂停/下载中）：**更新 → 暂停 → 工具写入启动器缓存 → 启动器点继续**。
  - 启动器关过 / 重开过：**重开启动器 → 工具点「写入启动器缓存」（会自动重建 `.mcd`）→ 启动器点「更新」**，它会直接认出 1949/1954，只补最后 5 块然后校验（不用再等它从头下到可以暂停）。
  - 「暂停 → 关启动器 → 写缓存 → 重开」不行：重开即删；重开后按上一条做即可。
- 下载完成后启动器会把 `.bsgu.mcd` 变成 `.bsgu`（去掉尾部），然后做一致性校验。

## 使用步骤

**情况 A：启动器开着（最常见）**

1. 打开 BSG 启动器点更新，等它开始下载后点**暂停**，并且**不要关闭启动器**。
2. 运行 `TarkovUpdateHelper.exe`。默认会读取日志、显示版本、补丁 URL、CDN 节点列表和当前出口 IP。
3. 「测速所选节点」（可选）→「加速下载到暂存区」。实测 10 GB 约 3–5 分钟（35–53 MB/s）。中途可「暂停下载」/「继续下载」。
4. 下载完成后点「写入启动器缓存」，看到成功提示。
5. 回启动器点继续 / 箭头，等它补下最后几块、校验、安装。期间别关启动器。

**情况 B：启动器被关过 / 重启过**

1. 打开 BSG 启动器（显示「更新」即可，不用等它下载）。
2. 运行工具，直接点「写入启动器缓存」——Temp 里缓存已被启动器清空时，工具会按格式重新生成一份 `.mcd`。
3. 在启动器里点「更新」：它会认这份缓存，只补最后 5 块、校验、安装。

## 界面说明

- **窗口标题 / 顶部右侧**：显示当前目标游戏（`Tarkov Update Helper — EFT` 或 `Tarkov Update Helper — EFT: Arena`），顶部右侧大号「当前目标：EFT / EFT: Arena」（竞技场为青色，本体为金色）；版本行括号里也标游戏名。
- **启动器日志目录**：初始为空，启动时自动查找（`%LocalAppData%`、`%AppData%` 以及各固定盘符下的 `Battlestate Games\BsgLauncher\Logs`，含有 `BSG_Launcher_*.log` 即采用）并填入、解析；找不到会提示点「选择目录」手动指定（选完自动解析）。「重新读取」会重新查找/解析。
- **官方补丁 URL**：初始为空，从日志里自动解析填入：`https://<主机><日志里的相对路径>`（只读）；日志里的更新记录超过 1 天时会清空并弹窗提醒（「未获取到最新 URL」；新手首次打开只弹教程，不弹这个提醒）。
- **版本**：从路径解析出的 `旧版本 → 新版本`，后面标注游戏（`EFT` / `EFT: Arena`）。
- **代理 / 出口**：显示代理检测结果以及实际出口 `IP 国家 城市`（请求 api.ip.sb，失败回退 ipinfo.io）。
- **暂存目录**：默认 `%LocalAppData%\TarkovUpdateHelper\Staging`，下载好的 `.update` 放这里。
- **节点列表**：日志 / 历史记录里的 CDN 主机，**默认全部勾选**；「用」列表头有一个勾选框，点它可全选 / 全不选，与各行勾选状态双向同步；「下载速度」列显示测速结果（如 `41.3 MB/s · 16 连接 · 9.54 GB`）或错误（`403 · 不支持测速`）。
- **下载设置**（节点表下方一行）：
  - **自动选最快**：默认勾选。测速结束时只勾选最快的那个节点（取消勾选则保留原来的勾选）。
  - **并发数**：同时下载的连接数，1–64，默认 16。
  - **留块数**：留给启动器自己下载的 5 MiB 分块数，1–200，默认 5（0 已被证实会让启动器卡住，不允许）。
  - **使用系统代理**：默认不勾 = 直连；勾上则走 Windows 系统代理（对驱动/路由层加速器无效）。
- **操作行**：`测速所选节点`、`小流量分片验证`（最多 3×4 MiB，校验长度与 SHA-256 后清理）、`加速下载到暂存区`（下载中变「暂停下载」；暂停后变「继续下载（NN%）」；旁边「取消」只在下载中显示，取消会删掉 `.partial` 和 `.state`）、`写入启动器缓存`、`CDN 记录`、`使用教程`（打开教程小窗；**首次打开工具时会自动弹出一次**，之后只在点这个按钮时弹出，标记文件 `%LocalAppData%\TarkovUpdateHelper\tutorial_seen.txt`）。
- **状态栏**：下载时显示 `x / y MiB · z MB/s · 剩余 hh:mm:ss`；断线重试时追加「连接中断，自动重试中…」。

## 命令行

```
TarkovUpdateHelper.exe --write-cache <updatePath> <tempFolder> <urlPath> [leave] [cacheFileNameHint]
TarkovUpdateHelper.exe --unmark-last <mcdPath> <leaveLast>
```

- `--write-cache`：与界面「写入启动器缓存」相同，结果写到 `<updatePath 所在目录>\cache_write_result.txt`。`leave` 默认 5。
  传了 `cacheFileNameHint`（如 `eft_live_1.3.5.1.49322-1.4.0.0.49581.55587a7d90be003ee8846bce013c77b8f589ae38.bsgu.mcd`）且 Temp 里没有 `.mcd` 时，会按格式新建。
- `--unmark-last`：直接修改已生成的 `.mcd` 尾部，让最后 N 块变成未完成（用于修复）。
- 不带参数时启动 GUI。

## 数据位置

- `%LocalAppData%\TarkovUpdateHelper\cdn_hosts.tsv`：累计 CDN 主机记录（可手工编辑）。
- `%LocalAppData%\TarkovUpdateHelper\tutorial_seen.txt`：教程已弹出过的标记（删掉它会再次首次弹出教程）。
- `%LocalAppData%\TarkovUpdateHelper\Staging\`：默认暂存目录；下载中是 `<name>.update.partial` + `<name>.update.partial.state`（分块进度），完成后变成 `<name>.update`。
- 启动器 Temp 下的 `(eft|arena)_live_<from>-<to>.*.bsgu.mcd`：启动器自己的缓存；工具写入后旧文件变成 `.bak`（如果是工具新建的则没有 `.bak`；`.bak` 成功后保留在 Temp，可手动删除）。

## 构建

需要 Windows x64 和 .NET SDK 9，在 `TarkovUpdateHelper` 目录下执行：

```powershell
dotnet build TarkovUpdateHelper.csproj -c Release
pwsh ./release.ps1 -Version v21
```

`release.ps1` 在 `dist/` 下生成三个包并打印 SHA-256：

| 文件 | 说明 |
| --- | --- |
| `TarkovUpdateHelper-win64-<Version>.zip` | 自包含单文件 exe（IL 裁剪，约 25 MB；无需安装 .NET 运行时），另含 `LICENSE`、`README.md` |
| `TarkovUpdateHelper-win64-<Version>-lite.zip` | 框架依赖版（需 .NET 9 Desktop Runtime，约 0.2 MB），另含 `LICENSE`、`README.md` |
| `TarkovUpdateHelper-source.zip` | 源码包（不含 bin/obj/.vs） |

`-Version v21` 会同时写进 exe 的版本元数据（`FileVersion 1.0.21.0`、`ProductVersion v21`、版权 `MIT License`）；非 `vNN` 写法时为 `1.0.0` / `dev`。

## 项目文件说明

| 文件 | 说明 |
| --- | --- |
| `TarkovUpdateHelper.csproj` | .NET 9 WinForms 工程（`net9.0-windows`，开启 Nullable / ImplicitUsings）；含产品名、`Copyright = MIT License`、描述与默认版本 `1.0.0`（发布时由 `release.ps1` 覆盖）。 |
| `Program.cs` | 入口。无参数启动 GUI；`--write-cache <updatePath> <tempFolder> <urlPath> [leave] [cacheFileNameHint]` 走命令行写缓存（结果写到 `<updatePath 目录>\cache_write_result.txt`）；`--unmark-last <mcdPath> <n>` 修改已有 `.mcd` 的位图。 |
| `Form1.cs` | 主窗口（约 1,000 行）：`BuildUi` 用代码搭界面；`ScanLogs` 解析启动器日志（路径 / 主机 / 版本 / 目标游戏 / 缓存文件名 / tempFolder）；`ProbeNodesAsync` 测速；`DownloadAsync` 下载（多线程分块、流式写入、暂停/续传、读超时与断线重试、进度与 ETA）；`WriteCacheAsync` 写缓存（调用 `CacheWriter`）；`UpdateProxyStatus` / `UpdateExitInfoAsync` 代理与出口 IP；`FindLauncherLogsDir` / `ReloadLogs` 日志目录自动查找；`SyncHeaderCheck` / `AllRowsChecked` 表头全选联动；教程弹窗控制；点「取消」会删除 `.partial` 与 `.state`。 |
| `Form1.Designer.cs` | WinForms 设计器骨架（只有 `InitializeComponent`，实际控件都在 `Form1.BuildUi` 用代码创建）。 |
| `CacheWriter.cs` | `.bsgu.mcd` 缓存格式核心：`Write`（拷贝 `.update` 负载 + 生成尾部并替换，带 `.bak` 备份/回滚，无 `.mcd` 时按名字提示自动重建）、`PatchBitmap`、`ReadFooter`/`FindMagic`（在文件尾部 `TailProbe = 4096` 字节窗口内查找魔数并得到实际尾部长度，兼容 EFT 286 / Arena 213 等可变尾部长度；缓存名前缀按 URL 里的 `eft|arena` 取 `{game}_live_<from>-<to>.`）。CLI 与 GUI 共用。 |
| `DownloadState.cs` | 断点续传状态 `<partial>.state`：头行记录 `total/end/chunk`，之后每完成一块追加一行分块序号；同时提供 `DoneBytes` 计算。 |
| `CdnRegistry.cs` | `%LocalAppData%\TarkovUpdateHelper\cdn_hosts.tsv` 的读取、合并与保存（日志里见过的 CDN 主机持久记录）。 |
| `TarkovProgressBar.cs` | 自绘金色进度条控件（`TarkovProgressBar`）。 |
| `TutorialForm.cs` | 「使用教程」小窗（深色模态，客户区 560×380 / 外框约 576×419，无滚动条，右下「知道了」，Enter/Esc 关闭）。 |
| `README.md` | 本说明。 |
| `LICENSE` | MIT 许可证。 |
| `release.ps1` | 发布脚本：`pwsh ./release.ps1 -Version v21` → 在 `dist/` 生成自包含单文件 zip（IL 裁剪：`PublishTrimmed=true` + `TrimMode=partial` + `_SuppressWinFormsTrimError=true`）、lite（框架依赖）zip、源码 zip（两个二进制包里附带 `LICENSE`、`README.md`），把 `-Version` 写进程序集版本（`v21` → `1.0.21.0`），并打印 SHA-256。 |
| `.gitignore` | 忽略 `.vs/ bin/ obj/ dist/ work/ *.user`。 |

运行时文件（不在仓库里）：

- 启动器日志（只读输入）：`%LocalAppData%\Battlestate Games\BsgLauncher\Logs\BSG_Launcher_<日期>.log`；`FindLauncherLogsDir` 会在 `%LocalAppData%`、`%AppData%`、各固定盘符的 `Battlestate Games\BsgLauncher\Logs` 里找含 `BSG_Launcher_*.log` 的最新一份。
- `%LocalAppData%\TarkovUpdateHelper\cdn_hosts.tsv`：CDN 主机累计记录。
- `%LocalAppData%\TarkovUpdateHelper\tutorial_seen.txt`：教程已弹过的标记。
- `%LocalAppData%\TarkovUpdateHelper\Staging\`：默认暂存目录（`.update.partial` / `.partial.state` / 完成后的 `.update`）。
- 启动器 Temp：`*_live_<from>-<to>.<hash>.bsgu.mcd`（工具写入后的缓存；旧文件 `.bak`）。写缓存时会临时产生 `.mcd.new`（拷贝完改名）；下载完成后启动器会把 `.mcd` 变成 `.bsgu`（去尾部）再做校验。
- CLI 写缓存的结果文件：`<updatePath 所在目录>\cache_write_result.txt`。
- 不进仓库的构建产物：`bin/`、`obj/`、`dist/`（含 `dist/work`）、`TarkovUpdateHelper.csproj.user`。
- 发布包 / 源码包由 `release.ps1` 生成在 `dist/`，二进制产物不入库。
- 仓库里目前没有自动化测试工程（验证靠合成文件 CLI 测试与 UI 自动化脚本，未入库）。

## 已知限制

- 只支持 `updates/<from>-<to>_...` 形式的增量补丁；整包 / 其他类型更新不走缓存写入。
- EFT: Arena 的更新可能是连续两个补丁（例如 0.6.3.0 → 0.7.0.0，再 0.7.0.0 → 0.7.0.0.49595）；工具按日志里最后一个 `.update` 处理：大补丁下完并写完缓存后，启动器会自动接着下后面的小补丁。
- 尾部长度按分块数变化（41 + ceil(分块数/8)），已用 EFT（286）和 EFT: Arena（213）实测；若启动器以后改格式，工具会在尾部找不到格式标记并报错，而不是写坏缓存。
- 「写入启动器缓存」在本次运行没下载过时，会自动取暂存目录里与 URL 同名的 `.update`；它不校验该文件的大小/哈希，请确认它是同一次更新的完整下载。
- **启动器重启会让 `.mcd` 被删、进度归零**（启动器自身行为）；工具只能在它之后重建 `.mcd`、让它在点「更新」时认账，没法让启动器保留旧缓存。
- **依赖未公开的 `.bsgu.mcd` 格式**：缓存格式来自对实战更新（1.3.5.1 → 1.4.0.0，启动器 15.2.0.4748；Arena 0.6.3.0 → 0.7.0.0）的实测，是非官方工具，BSG 以后改动启动器可能失效（格式变动时工具会报「缓存文件尾部格式标记不匹配」而不是写坏缓存）。
  若启动器不认缓存，删掉 Temp 里生成的 `.mcd` 重新开始更新即可。
- **已端到端验证（EFT）**（2026-12-28，v18 全量包，1.3.5.1.49322 → 1.4.0.0.49581）：启动器点更新 → 暂停 → 工具下载 10.2 GB 到暂存 → 写入启动器缓存（已标记 1949/1954，旧缓存留 `.bak`）→ 启动器点继续补 5 块（24.83 MB）→ `ConsistencyChecking` → `InstallingUpdate` → `ReadyToGame`、`Version 1.4.0.0.49581 does not need update`，游戏 exe 版本 1.4.0.49581。
- **已端到端验证（EFT: Arena）**（2026-12-28，**v21 裁剪版**，0.6.3.0.49246 → 0.7.0.0.49595）：工具下载 6.69 GB 写缓存（1365/1370）→ 启动器补 5 块（24.12 MB）→ 自动下 154 MB 小补丁 → 两次安装 `successfully installed` → `CI checking successful in 2s` → `ReadyToGame`、`Version 0.7.0.0.49595 does not need update`。
- 未端到端验证：留 1 块（默认 5 块已验证）；真断网下的自动重连（仅代码逻辑）；EFT: Arena 的 `.mcd` 自动重建（合成测试通过，未走完整启动器流程）。
- **全量包做了 IL 裁剪**（`PublishTrimmed` + `TrimMode=partial`，用 `_SuppressWinFormsTrimError` 放开 WinForms 的官方限制）：自包含单文件 50 MB → 约 25 MB。已测启动、读日志、CLI 写缓存、`小流量分片验证`、下载/暂停/取消；WinForms 裁剪属官方「不推荐」路径，如遇异常可改用 lite 包或从源码不自裁剪构建。

## 使用注意与风险

- **非官方工具**：与 Battlestate Games / BattlEye 无关；使用风险自负，请遵守游戏服务条款。
  技术上是「只读启动器日志 + 从官方 CDN 下载 + 写启动器自己的下载缓存（`.mcd`）」，不修改游戏文件、不注入进程、不读写游戏内存、不绕过校验；
  但 BattlEye / BSG 的判定规则不公开，**不能保证零误判或零风险**。
- **建议用法**：不要在游戏运行时使用本工具；不要以管理员身份运行（没必要）；保持「暂停 → 写缓存 → 继续」的节奏，不要在启动器正在写该缓存时强行替换。
- **截图 / 求助前打码**：界面会显示当前出口 `IP 国家 城市`（来自 `api.ip.sb`，失败回退 `ipinfo.io`），发 issue 或截图时请先打码。
- **别公开贴原始启动器日志**：`BSG_Launcher_*.log` 的 `Settings loaded` 一行包含 `login` 以及 `at` / `rt` 等令牌字段（较新的日志里已被写成 `*AT*` / `*RT*`，但不保证所有版本都脱敏）。求助时只贴报错文字，或先把日志打码。
- **校验和与 SmartScreen**：自包含 exe 未签名，Windows SmartScreen / 杀软可能提示「未知发布者」；请核对发布页给出的 SHA-256，或自行从源码构建（`release.ps1`）。
- **被限流（403/429）**：把「并发数」调小（如 8）再试；个别节点（如 `cdn-14.eft-store.com`）会返回 403，会被自动跳过。
- **断线重连**：自动按 2→4→8→15 秒退避重试，同一分块累计超过约 15 分钟就放弃并弹「下载失败」；已下进度保留在 `.partial`，可点「继续下载」。
- **暂存 `.update` 要和当前 `.mcd` 对得上**：替换已有缓存前会比对 `.update` 长度与缓存负载长度，不一致会拒绝写入并提示删掉 Temp 里的 `.mcd` 重新开始更新。
- **启动器不认缓存时**：删掉 Temp 里那个 `.mcd` 后重新在启动器里点更新即可（工具不会改客户端文件）。

## 许可证

MIT，见 [LICENSE](LICENSE)。
