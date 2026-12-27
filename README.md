# Tarkov Update Helper

解决《逃离塔科夫》官方启动器（BSG Launcher）下载更新慢 / 卡在「Failed to download（错误 0）」的本地辅助工具：
读启动器日志拿到官方更新链接，多节点并发把 `.update` 补丁下到本地，再按启动器自己的缓存格式写进它的 Temp 目录，让启动器只补下最后几块、照常校验并安装。

支持《逃离塔科夫》(EFT) 与《逃离塔科夫：竞技场》(EFT: Arena)，工具按日志自动识别当前是哪一个。

- 只读取官方 CDN 的原始数据并写入官方启动器自己的缓存格式；**不修改游戏客户端、不注入、不绕过启动器校验**。
- 不打包任何官方字体 / 图片 / 二进制资源，界面只用系统字体。
- 与 Battlestate Games 无关；使用风险自负，请遵守游戏服务条款。

## 特性

- 自动读最新启动器日志：日志目录、补丁 URL、版本、目标游戏、CDN 节点一键填好；日志过期（>1 天）会清空并提示
- 多节点并发下载：默认 16 并发、4 MiB 分块、流式写入；暂停/续传（`.partial.state`）、断线自动换节点退避重试（单块最长等 15 分钟）
- 测速与「自动选最快」：与下载同并发测速，默认勾选最快节点
- 写启动器缓存：按 `.bsgu.mcd` 格式写负载 + 位图（默认留最后 5 块给启动器补），旧缓存自动 `.bak` 备份；启动器清过缓存时按日志里的文件名自动重建
- 写缓存前会检测缓存是否 2 秒内刚被启动器写过（还在下载）→ 提示先点暂停，不硬覆盖
- 「小流量分片验证」：只下前 3 个 4 MiB 分块并校验 SHA-256，验证完清理
- 首次打开弹使用教程；界面显示代理/出口 IP、目标游戏徽标
- 支持命令行写缓存（`--write-cache` / `--unmark-last`）

## 使用步骤

**情况 A：启动器开着（最常见）**

1. 启动器里点「更新」，等它开始下载后点**暂停**，且**不要关闭启动器**。
2. 运行 `TarkovUpdateHelper.exe`（自动读日志填好 URL 与节点）。
3. （可选）「测速所选节点」→「加速下载到暂存区」（10 GB 约 3–5 分钟）。中途可暂停/继续/取消。
4. 下载完成后点「写入启动器缓存」。
5. 回启动器点继续 / ⤓，等它补最后几块 → 校验 → 安装。期间别关启动器。

**情况 B：启动器被关过 / 重启过**

1. 打开启动器（显示「更新」即可，不用等下载）。
2. 运行工具直接点「写入启动器缓存」——Temp 缓存已被启动器清空时，会按格式重建 `.mcd`。
3. 启动器点「更新」：会认出缓存，补最后 5 块 → 校验 → 安装。

## 下载 / 构建

发布包由 `release.ps1` 生成在 `dist/`（需要 Windows x64 + .NET SDK 9）：

```powershell
dotnet build TarkovUpdateHelper.csproj -c Release
pwsh ./release.ps1 -Version v21
```

| 文件 | 说明 |
| --- | --- |
| `TarkovUpdateHelper-win64-<Version>.exe` | 自包含单文件 exe（IL 裁剪，约 25 MB；无需 .NET 运行时），直接下载即用 |
| `TarkovUpdateHelper-win64-<Version>-lite.zip` | 框架依赖版（约 0.1 MB，需要 .NET 9 Desktop Runtime；内含 4 个程序文件 + `README.md`） |
| `TarkovUpdateHelper-source.zip` | 源码包（含 `docs/`、`LICENSE`、`README.md`、`release.ps1`；仅本地构建用，不上传 Release） |

`-Version vNN` 会写进 exe 版本元数据（`FileVersion 1.0.NN.0`、`ProductVersion vNN`、版权 `MIT License`）。

## 命令行

```
TarkovUpdateHelper.exe --write-cache <updatePath> <tempFolder> <urlPath> [leave] [cacheFileNameHint]
TarkovUpdateHelper.exe --unmark-last <mcdPath> <leaveLast>
```

`--write-cache` 与界面「写入启动器缓存」相同（结果写到 `<updatePath 目录>\cache_write_result.txt`，`leave` 默认 5）；`--unmark-last` 把最后 N 块改成未完成；不带参数启动 GUI。

## 数据位置

- `%LocalAppData%\TarkovUpdateHelper\cdn_hosts.tsv`：CDN 主机记录；`tutorial_seen.txt`：教程已弹过的标记
- `%LocalAppData%\TarkovUpdateHelper\Staging\`：默认暂存目录（`.update.partial` + `.partial.state` → `.update`）
- 启动器 Temp：`(eft|arena)_live_<from>-<to>.*.bsgu.mcd`（工具写入后旧文件变 `.bak`，成功后保留可手动删）

## 验证状态与已知限制

- **已端到端验证**（2026-12-28）：EFT 1.3.5.1.49322 → 1.4.0.0.49581（v18 全量包）；EFT: Arena 0.6.3.0.49246 → 0.7.0.0.49595（**v21 裁剪版**）——均为真实启动器：下载 → 写缓存 → 补 5 块 → 校验 → 安装 → ReadyToGame。
- 未端到端验证：留 1 块（默认 5 块已验证）、真断网重连（仅代码逻辑）、Arena 的 `.mcd` 自动重建（合成测试通过）。
- 只支持 `updates/<from>-<to>_...` 形式的增量补丁；Arena 可能是连续两个补丁，工具按日志里最后一个 `.update` 处理。
- **位图不能全满**：留块数至少 1（默认 5，0 会让启动器卡在「等待中」）。
- **启动器每次启动都会删 Temp 里的缓存**（进度归零）：重启后按「情况 B」重建即可；下载完成后启动器会把 `.mcd` 变 `.bsgu` 再校验。
- **依赖未公开的 `.bsgu.mcd` 格式**（非官方工具，BSG 改版可能失效；找不到格式标记会报错而不是写坏缓存）。启动器不认缓存时删掉 Temp 里的 `.mcd` 重新更新即可。
- **全量包做了 IL 裁剪**（`PublishTrimmed` + `TrimMode=partial`，用 `_SuppressWinFormsTrimError` 放开 WinForms 官方限制）：50 MB → 约 25 MB；属官方「不推荐」路径，如遇异常请用 lite 包或源码自建。
- 「写入启动器缓存」若本次没下载过，会取暂存目录里与 URL 同名的 `.update`，不校验其大小/哈希。

## 注意事项

- **非官方工具**：与 Battlestate Games / BattlEye 无关，不能保证零风险；不要在游戏运行时使用，不要用管理员运行。
- **别公开原始日志 / 截图**：日志 `Settings loaded` 行含 `login` / `at` / `rt`（较新版本已写成 `*AT*`/`*RT*`，不保证全版本脱敏）；界面会显示出口 `IP 国家 城市`。求助/截图前请打码。
- **未签名 exe**：SmartScreen/杀软可能提示「未知发布者」，请核对发布页 SHA-256 或自行从源码构建。
- **被限流（403/429）**：把并发数调小（如 8）；个别节点（如 `cdn-14`）403 会被自动跳过。
- **暂存 `.update` 要与 `.mcd` 的负载长度一致**：不一致会拒绝写入并提示删 Temp 里的 `.mcd` 重新更新。

## 更多

实现细节见 [docs/INTERNALS.md](docs/INTERNALS.md)（日志解析规则、`.bsgu.mcd` 格式表、关键坑、界面逐项说明、项目文件职责）。

## 许可证

MIT，见 [LICENSE](LICENSE)。
