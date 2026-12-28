using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace TarkovUpdateHelper;

public partial class Form1 : Form
{
    private static readonly Color C_Bg = Color.FromArgb(13, 15, 16);
    private static readonly Color C_Panel = Color.FromArgb(22, 25, 26);
    private static readonly Color C_Input = Color.FromArgb(12, 14, 15);
    private static readonly Color C_Gold = Color.FromArgb(222, 196, 128);
    private static readonly Color C_Text = Color.FromArgb(240, 237, 222);
    private static readonly Color C_Muted = Color.FromArgb(167, 155, 123);
    internal static readonly string UiFamily = PickFontFamily("Bahnschrift", "Segoe UI", "Arial");
    private const int RetryMaxWaitMs = 15 * 60 * 1000;
    private string? pendingStaleUrlReminder;

    private static string PickFontFamily(params string[] names)
    {
        foreach (var name in names)
        {
            try { using var _ = new FontFamily(name); return name; } catch { }
        }
        return SystemFonts.DefaultFont.FontFamily.Name;
    }

    private readonly TextBox logsBox = new();
    private readonly TextBox outputBox = new();
    private readonly TextBox urlBox = new();
    private readonly DataGridView nodesGrid = new();
    private readonly Button scanButton = new();
    private readonly Button testButton = new();
    private readonly Button downloadButton = new();
    private readonly Button shardTestButton = new();
    private readonly Button cacheButton = new();
    private readonly Button cancelButton = new();
    private readonly NumericUpDown leaveChunksNum = new();
    private readonly NumericUpDown concurrencyNum = new();
    private readonly CheckBox autoBestCheck = new();
    private readonly CheckBox useProxyCheck = new();
    private readonly Dictionary<string, double> hostSpeedMbps = new(StringComparer.OrdinalIgnoreCase);
    private string? lastDownloadedUpdate;
    private string? launcherTempFolder;
    private string? logCacheFileName;
    private readonly TarkovProgressBar progress = new();
    private readonly Label status = new();
    private readonly Label version = new();
    private readonly Label gameBadge = new();
    private readonly Label proxyLabel = new();
    private CancellationTokenSource? downloadCts;
    private volatile bool cancelRequested;
    private System.Windows.Forms.Timer? stagingCleanupTimer;
    private string? stagingCleanupFile;
    private string? stagingCleanupLogPath;
    private long stagingCleanupLogOffset;
    private DateTime stagingCleanupDeadline;
    private static HttpClient CreateHttpClient(bool useProxy)
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            UseProxy = useProxy
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public Form1()
    {
        InitializeComponent();
        BuildUi();
        logsBox.Text = string.Empty;
        outputBox.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TarkovUpdateHelper", "Staging");
        ReloadLogs();
        Shown += (_, _) =>
        {
            // 等 Shown 事件处理完、消息循环跑起来后再弹窗，避免模态窗被窗体显示过程干扰。
            BeginInvoke(new Action(() =>
            {
                // 新用户首次打开只弹新手教程，不弹 URL 过期提醒（状态栏/版本行里仍有提示）。
                if (IsTutorialPending())
                {
                    pendingStaleUrlReminder = null;
                    ShowTutorial();
                    return;
                }
                if (pendingStaleUrlReminder is { } staleMsg)
                {
                    pendingStaleUrlReminder = null;
                    MessageBox.Show(this, staleMsg, "未获取到最新 URL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }));
        };
        FormClosed += (_, _) => StopStagingCleanup();
    }

    private void BuildUi()
    {
        Text = "Tarkov Update Helper";
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(940, 680);
        ClientSize = new Size(1080, 780);
        Font = new Font(UiFamily, 9F);
        BackColor = C_Bg;
        ForeColor = C_Text;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(22, 14, 22, 14),
            ColumnCount = 1,
            RowCount = 8,
            BackColor = C_Bg
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        Controls.Add(root);

        var header = new Panel { Dock = DockStyle.Fill, BackColor = C_Bg };
        var heading = new Label
        {
            Text = "TARKOV UPDATE HELPER",
            Font = new Font(UiFamily, 19F, FontStyle.Bold),
            ForeColor = C_Gold,
            Dock = DockStyle.Top,
            Height = 38,
            TextAlign = ContentAlignment.MiddleLeft
        };
        var subtitle = new Label
        {
            Text = "本地更新辅助 · 官方 CDN 多线程下载 · 缓存写入",
            Font = new Font(UiFamily, 8.5F),
            ForeColor = C_Muted,
            Dock = DockStyle.Bottom,
            Height = 20,
            TextAlign = ContentAlignment.MiddleLeft
        };
        gameBadge.Text = "当前目标：未识别";
        gameBadge.Font = new Font(UiFamily, 12F, FontStyle.Bold);
        gameBadge.ForeColor = C_Gold;
        gameBadge.Dock = DockStyle.Right;
        gameBadge.Width = 320;
        gameBadge.TextAlign = ContentAlignment.MiddleRight;
        header.Controls.Add(heading);
        header.Controls.Add(subtitle);
        header.Controls.Add(gameBadge);
        root.Controls.Add(header, 0, 0);

        var logsRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, BackColor = C_Bg };
        logsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        logsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        logsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        logsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        logsRow.Controls.Add(MakeLabel("启动器日志目录"), 0, 0);
        StyleTextBox(logsBox);
        logsRow.Controls.Add(logsBox, 1, 0);
        var logsBrowse = new Button { Text = "选择目录", Dock = DockStyle.Fill };
        StyleButton(logsBrowse, false);
        logsBrowse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = Directory.Exists(logsBox.Text) ? logsBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) };
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                logsBox.Text = dialog.SelectedPath;
                ScanLogs();
            }
        };
        logsRow.Controls.Add(logsBrowse, 2, 0);
        scanButton.Text = "重新读取";
        scanButton.Click += (_, _) => ReloadLogs();
        StyleButton(scanButton, false);
        logsRow.Controls.Add(scanButton, 3, 0);
        root.Controls.Add(logsRow, 0, 1);

        var urlPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = C_Bg };
        urlPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        urlPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        urlPanel.Controls.Add(MakeLabel("官方补丁 URL"), 0, 0);
        StyleTextBox(urlBox);
        urlBox.ReadOnly = true;
        urlPanel.Controls.Add(urlBox, 1, 0);
        root.Controls.Add(urlPanel, 0, 2);

        var details = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = C_Bg };
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));
        details.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        details.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        version.Text = "版本：等待读取日志";
        version.ForeColor = C_Muted;
        version.Dock = DockStyle.Fill;
        version.TextAlign = ContentAlignment.MiddleLeft;
        details.Controls.Add(version, 0, 0);
        proxyLabel.Text = "代理：检测中…";
        proxyLabel.ForeColor = C_Muted;
        proxyLabel.Dock = DockStyle.Fill;
        proxyLabel.TextAlign = ContentAlignment.MiddleRight;
        details.Controls.Add(proxyLabel, 1, 0);
        var outRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, BackColor = C_Bg };
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        outRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        outRow.Controls.Add(MakeLabel("暂存目录"), 0, 0);
        StyleTextBox(outputBox);
        outRow.Controls.Add(outputBox, 1, 0);
        var browse = new Button { Text = "选择目录", Dock = DockStyle.Fill };
        StyleButton(browse, false);
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = Directory.Exists(outputBox.Text) ? outputBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
            if (dialog.ShowDialog(this) == DialogResult.OK) outputBox.Text = dialog.SelectedPath;
        };
        outRow.Controls.Add(browse, 2, 0);
        details.Controls.Add(outRow, 0, 1);
        details.SetColumnSpan(outRow, 2);
        root.Controls.Add(details, 0, 3);

        nodesGrid.Dock = DockStyle.Fill;
        nodesGrid.AllowUserToAddRows = false;
        nodesGrid.AllowUserToDeleteRows = false;
        nodesGrid.RowHeadersVisible = false;
        nodesGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        nodesGrid.MultiSelect = false;
        nodesGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        nodesGrid.BackgroundColor = C_Panel;
        nodesGrid.GridColor = Color.FromArgb(44, 47, 46);
        nodesGrid.BorderStyle = BorderStyle.FixedSingle;
        nodesGrid.EnableHeadersVisualStyles = false;
        nodesGrid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(30, 34, 35);
        nodesGrid.ColumnHeadersDefaultCellStyle.ForeColor = C_Gold;
        nodesGrid.ColumnHeadersDefaultCellStyle.Font = new Font(UiFamily, 9F, FontStyle.Bold);
        nodesGrid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(30, 34, 35);
        nodesGrid.ColumnHeadersHeight = 30;
        nodesGrid.DefaultCellStyle.BackColor = C_Panel;
        nodesGrid.DefaultCellStyle.ForeColor = C_Text;
        nodesGrid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(70, 62, 38);
        nodesGrid.DefaultCellStyle.SelectionForeColor = C_Gold;
        nodesGrid.RowTemplate.Height = 28;
        nodesGrid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Use", HeaderText = "", FillWeight = 8, SortMode = DataGridViewColumnSortMode.NotSortable });
        nodesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Host", HeaderText = "日志中发现的 CDN 主机", ReadOnly = true, FillWeight = 48 });
        nodesGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Probe", HeaderText = "下载速度（同并发 · 预热后实测）", ReadOnly = true, FillWeight = 44 });
        nodesGrid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (nodesGrid.IsCurrentCellDirty) nodesGrid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        nodesGrid.CellValueChanged += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || nodesGrid.Columns[e.ColumnIndex].Name != "Use") return;
            SyncHeaderCheck();
        };
        nodesGrid.CellPainting += (_, e) =>
        {
            if (e.RowIndex != -1 || e.ColumnIndex < 0 || nodesGrid.Columns[e.ColumnIndex].Name != "Use") return;
            if (e.Graphics is null) return;
            e.PaintBackground(e.ClipBounds, true);
            const int size = 16;
            var box = new Rectangle(e.CellBounds.X + (e.CellBounds.Width - size) / 2, e.CellBounds.Y + (e.CellBounds.Height - size) / 2, size, size);
            ControlPaint.DrawCheckBox(e.Graphics, box, AllRowsChecked() ? (ButtonState.Checked | ButtonState.Flat) : ButtonState.Flat);
            e.Handled = true;
        };
        nodesGrid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.ColumnIndex < 0 || nodesGrid.Columns[e.ColumnIndex].Name != "Use") return;
            var target = !AllRowsChecked();
            nodesGrid.EndEdit();
            foreach (var row in nodesGrid.Rows.Cast<DataGridViewRow>()) row.Cells["Use"].Value = target;
            nodesGrid.Invalidate();
        };
        root.Controls.Add(nodesGrid, 0, 4);

        var settings = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, BackColor = C_Bg };
        settings.Controls.Add(new Label { Text = "下载设置", AutoSize = true, ForeColor = C_Muted, Margin = new Padding(0, 12, 8, 0) });
        autoBestCheck.Text = "自动选最快";
        autoBestCheck.AutoSize = true;
        autoBestCheck.ForeColor = C_Muted;
        autoBestCheck.BackColor = C_Bg;
        autoBestCheck.Checked = true;
        autoBestCheck.Margin = new Padding(0, 11, 20, 0);
        settings.Controls.Add(autoBestCheck);
        settings.Controls.Add(new Label { Text = "并发数", AutoSize = true, ForeColor = C_Muted, Margin = new Padding(0, 12, 4, 0) });
        concurrencyNum.Minimum = 1; concurrencyNum.Maximum = 64; concurrencyNum.Value = 16; concurrencyNum.Width = 56;
        concurrencyNum.BackColor = C_Input;
        concurrencyNum.ForeColor = C_Text;
        concurrencyNum.Margin = new Padding(0, 8, 4, 4);
        settings.Controls.Add(concurrencyNum);
        settings.Controls.Add(new Label { Text = "留块数", AutoSize = true, ForeColor = C_Muted, Margin = new Padding(16, 12, 4, 0) });
        leaveChunksNum.Minimum = 1; leaveChunksNum.Maximum = CacheWriter.MaxLeaveChunks; leaveChunksNum.Value = 5; leaveChunksNum.Width = 56;
        leaveChunksNum.BackColor = C_Input;
        leaveChunksNum.ForeColor = C_Text;
        leaveChunksNum.Margin = new Padding(0, 8, 4, 4);
        settings.Controls.Add(leaveChunksNum);
        useProxyCheck.Text = "使用系统代理";
        useProxyCheck.AutoSize = true;
        useProxyCheck.ForeColor = C_Muted;
        useProxyCheck.BackColor = C_Bg;
        useProxyCheck.Checked = false;
        useProxyCheck.Margin = new Padding(20, 11, 2, 0);
        useProxyCheck.CheckedChanged += (_, _) => UpdateProxyStatus();
        settings.Controls.Add(useProxyCheck);
        root.Controls.Add(settings, 0, 5);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, BackColor = C_Bg };
        testButton.Text = "测速所选节点";
        testButton.Width = 130;
        testButton.Click += async (_, _) => await ProbeNodesAsync();
        StyleButton(testButton, false);
        actions.Controls.Add(testButton);
        shardTestButton.Text = "小流量分片验证";
        shardTestButton.Width = 130;
        shardTestButton.Click += async (_, _) => await DownloadAsync(testOnly: true);
        StyleButton(shardTestButton, false);
        actions.Controls.Add(shardTestButton);
        downloadButton.Text = "加速下载到暂存区";
        downloadButton.Width = 160;
        downloadButton.Click += async (_, _) =>
        {
            if (downloadCts is not null) downloadCts.Cancel();
            else await DownloadAsync();
        };
        StyleButton(downloadButton, true);
        downloadButton.Margin = new Padding(24, 6, 8, 4);
        actions.Controls.Add(downloadButton);
        cancelButton.Text = "取消";
        cancelButton.Width = 56;
        cancelButton.Visible = false;
        cancelButton.Click += (_, _) => { if (downloadCts is not null) { cancelRequested = true; downloadCts.Cancel(); } };
        StyleButton(cancelButton, false);
        actions.Controls.Add(cancelButton);
        cacheButton.Text = "写入启动器缓存";
        cacheButton.Width = 130;
        cacheButton.Click += async (_, _) => await WriteCacheAsync();
        StyleButton(cacheButton, false);
        cacheButton.Margin = new Padding(24, 6, 8, 4);
        actions.Controls.Add(cacheButton);
        var settingsButton = new Button { Text = "CDN 记录", Width = 90 };
        StyleButton(settingsButton, false);
        settingsButton.Margin = new Padding(24, 6, 8, 4);
        settingsButton.Click += (_, _) =>
        {
            try
            {
                if (!File.Exists(CdnRegistry.FilePath)) CdnRegistry.Merge(Array.Empty<string>());
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(CdnRegistry.FilePath) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "CDN 记录"); }
        };
        actions.Controls.Add(settingsButton);
        var tutorialButton = new Button { Text = "使用教程", Width = 90 };
        StyleButton(tutorialButton, false);
        tutorialButton.Margin = new Padding(24, 6, 8, 4);
        tutorialButton.Click += (_, _) => ShowTutorial();
        actions.Controls.Add(tutorialButton);
        root.Controls.Add(actions, 0, 6);

        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, BackColor = C_Bg };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
        progress.Dock = DockStyle.Fill;
        progress.Minimum = 0;
        progress.Maximum = 1000;
        progress.Margin = new Padding(3, 10, 8, 10);
        bottom.Controls.Add(progress, 0, 0);
        status.Text = "就绪";
        status.Dock = DockStyle.Fill;
        status.TextAlign = ContentAlignment.MiddleRight;
        status.ForeColor = C_Gold;
        bottom.Controls.Add(status, 1, 0);
        root.Controls.Add(bottom, 0, 7);
    }

    private static Label MakeLabel(string text) => new()
    {
        Text = text,
        Dock = DockStyle.Fill,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = C_Muted
    };

    private static void StyleTextBox(TextBox box)
    {
        box.Dock = DockStyle.Fill;
        box.Margin = new Padding(3, 8, 6, 8);
        box.BorderStyle = BorderStyle.FixedSingle;
        box.BackColor = C_Input;
        box.ForeColor = C_Text;
    }

    private static void StyleButton(Button button, bool primary)
    {
        button.Height = 32;
        button.Margin = new Padding(4, 6, 8, 4);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = primary ? Color.FromArgb(206, 180, 110) : Color.FromArgb(86, 82, 62);
        button.BackColor = primary ? Color.FromArgb(206, 180, 110) : Color.FromArgb(28, 32, 33);
        button.ForeColor = primary ? Color.FromArgb(16, 18, 18) : Color.FromArgb(232, 226, 200);
        button.Cursor = Cursors.Hand;
    }

    private void ScanLogs()
    {
        try
        {
            var folder = logsBox.Text.Trim();
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
            var latest = Directory.EnumerateFiles(folder, "BSG_Launcher_*.log")
                .Select(p => new FileInfo(p)).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
                ?? throw new FileNotFoundException("找不到 BSG_Launcher_*.log");
            string text;
            using (var stream = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
                text = reader.ReadToEnd();
            var tempDirMatch = Regex.Match(text, "\"tempFolder\"\\s*:\\s*\"(?<p>(?:[^\"\\\\]|\\\\.)*)\"");
            launcherTempFolder = tempDirMatch.Success ? Regex.Unescape(tempDirMatch.Groups["p"].Value) : null;
            var cacheMatches = Regex.Matches(text, @"(?<n>(?:eft|arena)_live_[0-9.]+-[0-9.]+(?:\.[0-9a-f]+)?\.bsgu\.mcd)");
            logCacheFileName = cacheMatches.Count > 0 ? cacheMatches[cacheMatches.Count - 1].Groups["n"].Value : null;
            // 优先取最后一条 "Multichannel download of …"（当前真正在下的那个补丁）；
            // 同一份更新里第二个小补丁只有 "The file … has a size" 行，会被误当“最后一条”，所以只在没有前者时才退回它。
            var multiMatches = Regex.Matches(text,
                @"Multichannel download of\s+(?<path>/(?:eft|arena)/client/live/(?:updates|distribs)/[^\s]+)",
                RegexOptions.IgnoreCase);
            Match? pathMatch = null;
            if (multiMatches.Count > 0)
            {
                pathMatch = multiMatches.Cast<Match>().LastOrDefault(m => m.Groups["path"].Value.Contains(".update", StringComparison.OrdinalIgnoreCase));
            }
            if (pathMatch is null)
            {
                var fileMatches = Regex.Matches(text,
                    @"The file\s+(?<path>/(?:eft|arena)/client/live/(?:updates|distribs)/[^\s]+)",
                    RegexOptions.IgnoreCase);
                pathMatch = fileMatches.Cast<Match>().LastOrDefault(m => m.Groups["path"].Value.Contains(".update", StringComparison.OrdinalIgnoreCase));
            }
            if (pathMatch is null) throw new InvalidDataException("最新日志里没有找到更新路径。请让启动器检查更新后点“重新读取”。");

            var path = pathMatch.Groups["path"].Value.TrimEnd('.', ',', ')');
            var pathTime = TryGetLineTime(text, pathMatch.Index);
            if (pathTime is not null && DateTime.Now - pathTime.Value > TimeSpan.FromDays(1))
            {
                urlBox.Text = string.Empty;
                gameBadge.Text = "当前目标：未识别";
                gameBadge.ForeColor = C_Gold;
                Text = "Tarkov Update Helper";
                version.Text = $"版本：未获取到最新 URL（日志里的更新记录是 {pathTime.Value:yyyy-MM-dd HH:mm}，已超过 1 天）";
                status.Text = "未获取到最新 URL：日志里的更新记录已超过 1 天，请先在启动器里点「更新」";
                var staleMsg = "启动器日志里最近一次更新记录已经超过 1 天，官方补丁 URL 可能已过期，已清空。\n\n请先在 BSG 启动器里点一下「更新」（让它写入新的更新链接），再点「重新读取」。";
                if (Visible)
                {
                    MessageBox.Show(this, staleMsg, "未获取到最新 URL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    // 构造期间窗口还没显示，弹窗会随窗体显示被关掉；等 Shown 再弹。
                    pendingStaleUrlReminder = staleMsg;
                }
                return;
            }
            var sectionStart = text.LastIndexOf("Starting launcher", pathMatch.Index, StringComparison.OrdinalIgnoreCase);
            var updateSection = sectionStart >= 0 ? text[sectionStart..] : text;
            var hostMatches = Regex.Matches(updateSection,
                @"(?:Channel\s+(?:\[SPARE\])?|Failed to get the file size for\s+)(?<host>[A-Za-z0-9.-]+\.eft-store\.com)",
                RegexOptions.IgnoreCase);
            var hosts = hostMatches.Cast<Match>().Select(m => m.Groups["host"].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (hosts.Count == 0) throw new InvalidDataException("日志里找到更新路径，但没有 CDN 主机记录。请先让启动器开始更新，再重新读取。");
            var allLogHosts = Regex.Matches(text, @"[A-Za-z0-9.-]+\.eft-store\.com", RegexOptions.IgnoreCase)
                .Cast<Match>().Select(m => m.Value.ToLowerInvariant()).Distinct().ToList();
            var knownHosts = CdnRegistry.Merge(allLogHosts.Concat(hosts));
            var mainHost = hosts[0];
            urlBox.Text = $"https://{mainHost}{path}";
            var versionMatch = Regex.Match(path, @"/(?:updates|distribs)/(?<from>[0-9.]+)-(?<to>[0-9.]+)_");
            var gameMatch = Regex.Match(path, @"^/(?<game>eft|arena)/");
            var gameName = gameMatch.Success && gameMatch.Groups["game"].Value.Equals("arena", StringComparison.OrdinalIgnoreCase) ? "EFT: Arena" : "EFT";
            gameBadge.Text = $"当前目标：{gameName}";
            gameBadge.ForeColor = gameName == "EFT: Arena" ? Color.FromArgb(120, 205, 235) : C_Gold;
            Text = $"Tarkov Update Helper — {gameName}";
            version.Text = versionMatch.Success
                ? $"版本：{versionMatch.Groups["from"].Value} → {versionMatch.Groups["to"].Value}（{gameName}）    来源：{Path.GetFileName(latest.FullName)}"
                : $"更新资源：{Path.GetFileName(latest.FullName)}";

            nodesGrid.Rows.Clear();
            foreach (var host in knownHosts)
            {
                nodesGrid.Rows.Add(true, host, "未测试");
            }
            SyncHeaderCheck();
            status.Text = $"已读取 {hosts.Count} 个节点 · 累计记录 {knownHosts.Count} 个";
            UpdateProxyStatus();
            UpdateDownloadButton();
        }
        catch (Exception ex)
        {
            status.Text = "读取失败";
            MessageBox.Show(this, ex.Message, "读取启动器日志", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static DateTime? TryGetLineTime(string text, int index)
    {
        try
        {
            var lineStart = index <= 0 ? 0 : text.LastIndexOf('\n', index - 1) + 1;
            var head = text.Substring(lineStart, Math.Min(40, text.Length - lineStart));
            var m = Regex.Match(head, @"^(?<ts>\d{4}\.\d{2}\.\d{2} \d{2}:\d{2}:\d{2})");
            if (m.Success && DateTime.TryParseExact(m.Groups["ts"].Value, "yyyy.MM.dd HH:mm:ss",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var ts))
                return ts;
        }
        catch { }
        return null;
    }

    private List<string> SelectedHosts() => nodesGrid.Rows.Cast<DataGridViewRow>()
        .Where(r => Convert.ToBoolean(r.Cells["Use"].Value ?? false))
        .Select(r => Convert.ToString(r.Cells["Host"].Value) ?? "")
        .Where(h => h.Length > 0).ToList();

    private List<string> AllHosts() => nodesGrid.Rows.Cast<DataGridViewRow>()
        .Select(r => Convert.ToString(r.Cells["Host"].Value) ?? "")
        .Where(h => h.Length > 0).ToList();

    private bool UseSystemProxy() => useProxyCheck.Checked;

    private async Task ProbeNodesAsync()
    {
        if (downloadCts is not null) return;
        if (!Uri.TryCreate(urlBox.Text, UriKind.Absolute, out var baseUri)) return;
        using var http = CreateHttpClient(UseSystemProxy());
        var hosts = SelectedHosts();
        if (hosts.Count == 0) hosts = AllHosts();
        if (hosts.Count == 0) { status.Text = "请勾选要测速的节点"; return; }
        var conns = Math.Clamp((int)concurrencyNum.Value, 1, 16);
        testButton.Enabled = false;
        status.Text = $"正在测试下载速度（每节点 {conns} 连接 × 5 秒，含 2 秒预热）…";
        hostSpeedMbps.Clear();
        try
        {
            foreach (var host in hosts)
            {
                var row = FindNodeRow(host);
                if (row is null) continue;
                row.Cells["Probe"].Value = "测速中…";
                try
                {
                    var uri = new UriBuilder(baseUri) { Host = host }.Uri;
                    const int chunkBytes = 4 * 1024 * 1024;
                    const int warmupMs = 2000;
                    const int windowMs = 5000;
                    long received = 0;
                    long totalBytes = 0;
                    int next = -1;
                    string? denied = null;
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    using var window = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    window.CancelAfter(windowMs);
                    var tasks = Enumerable.Range(0, conns).Select(async _ =>
                    {
                        var buffer = new byte[64 * 1024];
                        while (!window.IsCancellationRequested)
                        {
                            var idx = Interlocked.Increment(ref next);
                            var from = (long)idx * chunkBytes;
                            if (totalBytes > 0 && from >= totalBytes) break;
                            try
                            {
                                using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                                req.Headers.Range = new RangeHeaderValue(from, from + chunkBytes - 1);
                                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, window.Token);
                                if (res.StatusCode != HttpStatusCode.PartialContent || res.Content.Headers.ContentRange?.Length is not long len)
                                {
                                    denied = $"{(int)res.StatusCode} · 不支持测速";
                                    return;
                                }
                                totalBytes = len;
                                await using var stream = await res.Content.ReadAsStreamAsync(window.Token);
                                while (true)
                                {
                                    var read = await stream.ReadAsync(buffer, window.Token);
                                    if (read <= 0) break;
                                    if (sw.ElapsedMilliseconds >= warmupMs) Interlocked.Add(ref received, read);
                                }
                            }
                            catch (OperationCanceledException) { break; }
                            catch { break; }
                        }
                    }).ToArray();
                    await Task.WhenAll(tasks);
                    sw.Stop();
                    if (denied is not null) { row.Cells["Probe"].Value = denied; continue; }
                    if (received == 0) throw new IOException("没有收到数据");
                    var measuredSeconds = Math.Max(0.5, sw.Elapsed.TotalSeconds - warmupMs / 1000d);
                    var mbps = received / 1048576d / measuredSeconds;
                    hostSpeedMbps[host] = mbps;
                    row.Cells["Probe"].Value = $"{mbps:N1} MB/s · {conns} 连接 · {FormatBytes(totalBytes)}";
                }
                catch (OperationCanceledException) { row.Cells["Probe"].Value = "测速超时"; }
                catch (Exception ex) { row.Cells["Probe"].Value = $"失败 · {ex.GetBaseException().Message}"; }
            }
            if (autoBestCheck.Checked && hostSpeedMbps.Count > 0)
            {
                var best = hostSpeedMbps.OrderByDescending(kv => kv.Value).First();
                nodesGrid.EndEdit();
                foreach (var row in nodesGrid.Rows.Cast<DataGridViewRow>())
                {
                    var hostName = Convert.ToString(row.Cells["Host"].Value) ?? "";
                    row.Cells["Use"].Value = hostName.Equals(best.Key, StringComparison.OrdinalIgnoreCase);
                }
                status.Text = $"已自动选择最快节点：{best.Key}（{best.Value:N1} MB/s）";
            }
            else status.Text = "节点测速完成";
        }
        catch (Exception ex) { status.Text = "测速遇到错误"; MessageBox.Show(this, ex.Message); }
        finally { testButton.Enabled = true; }
    }

    private string proxyStatusText = "代理：检测中…";

    private void UpdateProxyStatus()
    {
        try
        {
            if (!UseSystemProxy())
                proxyStatusText = "代理：直连";
            else
            {
                var probe = Uri.TryCreate(urlBox.Text, UriKind.Absolute, out var u) ? u : new Uri("https://www.escapefromtarkov.com/");
                var proxy = HttpClient.DefaultProxy;
                var p = proxy.GetProxy(probe);
                proxyStatusText = (p is null || proxy.IsBypassed(probe) || string.IsNullOrEmpty(p.AbsoluteUri))
                    ? "代理：直连（未检测到系统代理）"
                    : $"代理：{p.Host}{(p.IsDefaultPort ? "" : ":" + p.Port)}";
            }
        }
        catch { proxyStatusText = "代理：检测失败"; }
        proxyLabel.Text = proxyStatusText;
        _ = UpdateExitInfoAsync();
    }

    private async Task UpdateExitInfoAsync()
    {
        string? info = null;
        var urls = new[] { "https://api.ip.sb/geoip", "https://ipinfo.io/json" };
        foreach (var url in urls)
        {
            try
            {
                using var http = CreateHttpClient(UseSystemProxy());
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "TarkovUpdateHelper/1.0");
                using var res = await http.SendAsync(req, cts.Token);
                if (!res.IsSuccessStatusCode) continue;
                using var doc = System.Text.Json.JsonDocument.Parse(await res.Content.ReadAsStringAsync(cts.Token));
                var r = doc.RootElement;
                string Get(string n) => r.TryGetProperty(n, out var e) && e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() ?? "" : "";
                var ip = Get("ip");
                var country = Get("country");
                var city = Get("city");
                if (ip.Length > 0) { info = $"{ip} {country} {city}".Trim(); break; }
            }
            catch { }
        }
        if (info is not null) proxyLabel.Text = $"{proxyStatusText} · 出口：{info}";
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1L << 30) return $"{bytes / (double)(1L << 30):N2} GB";
        if (bytes >= 1L << 20) return $"{bytes / (double)(1L << 20):N1} MB";
        if (bytes >= 1L << 10) return $"{bytes / 1024d:N1} KB";
        return $"{bytes} B";
    }

    private DataGridViewRow? FindNodeRow(string host) =>
        nodesGrid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r =>
            string.Equals(Convert.ToString(r.Cells["Host"].Value), host, StringComparison.OrdinalIgnoreCase));

    private async Task DownloadAsync(bool testOnly = false)
    {
        if (downloadCts is not null) return;
        if (!Uri.TryCreate(urlBox.Text, UriKind.Absolute, out var baseUri)) { status.Text = "没有可用的更新 URL"; return; }
        using var http = CreateHttpClient(UseSystemProxy());
        var hosts = SelectedHosts();
        if (hosts.Count == 0) { status.Text = "请先勾选 CDN 节点"; return; }
        var folder = outputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder)) { status.Text = "请指定暂存目录"; return; }

        cancelRequested = false;
        downloadCts = new CancellationTokenSource();
        string? testPartialPath = null;
        downloadButton.Text = "暂停下载";
        cancelButton.Visible = true;
        shardTestButton.Enabled = false;
        testButton.Enabled = false;
        progress.Value = 0;
        int progressOn = 0;
        try
        {
            Directory.CreateDirectory(folder);
            var fileName = Path.GetFileName(baseUri.AbsolutePath);
            var finalPath = Path.Combine(folder, fileName);
            var partialPath = testOnly
                ? Path.Combine(folder, $".tarkov-range-test-{Guid.NewGuid():N}.partial")
                : finalPath + ".partial";
            if (testOnly) testPartialPath = partialPath;
            long? totalLength = null;
            var usableHosts = new List<string>();
            progressOn = 1;
            status.Text = "正在探测节点…";
            foreach (var host in hosts)
            {
                try
                {
                    var probeUri = new UriBuilder(baseUri) { Host = host }.Uri;
                    using var probeReq = new HttpRequestMessage(HttpMethod.Get, probeUri);
                    probeReq.Headers.Range = new RangeHeaderValue(0, 0);
                    using var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(downloadCts.Token);
                    probeTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                    using var probeRes = await http.SendAsync(probeReq, HttpCompletionOption.ResponseHeadersRead, probeTimeout.Token);
                    if (probeRes.StatusCode != HttpStatusCode.PartialContent || probeRes.Content.Headers.ContentRange?.Length is not long length) continue;
                    if (totalLength is not null && totalLength != length) continue;
                    totalLength = length;
                    usableHosts.Add(host);
                }
                catch (OperationCanceledException) when (downloadCts.IsCancellationRequested) { throw; }
                catch { /* 该节点超时或失败，换下一个 */ }
            }
            if (usableHosts.Count == 0 || totalLength is null) throw new IOException("所选节点都没有返回有效的分段响应。");
            var total = totalLength.Value;
            const int chunkSize = 4 * 1024 * 1024;
            const int copyBufferSize = 256 * 1024;
            const long launcherChunk = 5242880;
            var launcherChunks = (total + launcherChunk - 1) / launcherChunk;
            var leaveCount = testOnly ? 0 : Math.Clamp((int)leaveChunksNum.Value, 1, (int)Math.Max(1, launcherChunks - 1));
            // 小流量验证只下前 3 个 4 MiB 分块（最多 12 MiB），不要把整包拉下来。
            var downloadEnd = testOnly
                ? Math.Min(total, 3L * chunkSize)
                : Math.Min(total, (launcherChunks - leaveCount) * launcherChunk);
            var chunkCount = (int)((downloadEnd + chunkSize - 1) / chunkSize);
            var transferLength = downloadEnd;
            var fileLength = testOnly ? downloadEnd : total;

            var doneSet = new HashSet<int>();
            var resume = false;
            if (!testOnly && File.Exists(partialPath) && new FileInfo(partialPath).Length == total)
            {
                var st = DownloadState.Load(partialPath);
                if (st is not null && st.Total == total && st.End == downloadEnd && st.ChunkSize == chunkSize)
                {
                    resume = true;
                    doneSet = st.Done;
                }
            }
            long resumeDoneBytes = 0;
            if (resume)
            {
                foreach (var i in doneSet)
                {
                    if (i < 0 || i >= chunkCount) continue;
                    resumeDoneBytes += Math.Min(chunkSize, downloadEnd - (long)i * chunkSize);
                }
            }
            await using (var fs = new FileStream(partialPath, resume ? FileMode.Open : FileMode.Create, FileAccess.Write, FileShare.ReadWrite, 1, FileOptions.Asynchronous | FileOptions.RandomAccess))
                fs.SetLength(fileLength);
            if (!testOnly && !resume) DownloadState.Reset(partialPath, total, downloadEnd, chunkSize);

            long completed = resumeDoneBytes;
            var pending = new ConcurrentQueue<int>();
            for (var i = 0; i < chunkCount; i++)
                if (!doneSet.Contains(i)) pending.Enqueue(i);
            var failures = new ConcurrentQueue<string>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var readIdle = TimeSpan.FromSeconds(30);
            long lastUiMs = 0;
            int retrying = 0;
            void UpdateUi()
            {
                if (Volatile.Read(ref progressOn) == 0) return;
                var ms = sw.ElapsedMilliseconds;
                var prev = Interlocked.Read(ref lastUiMs);
                if (ms - prev < 200) return;
                if (Interlocked.CompareExchange(ref lastUiMs, ms, prev) != prev) return;
                var done = Interlocked.Read(ref completed);
                var seconds = Math.Max(0.001, sw.Elapsed.TotalSeconds);
                var speed = Math.Max(0, done - resumeDoneBytes) / 1048576d / seconds;
                var eta = speed > 0.05 ? TimeSpan.FromSeconds(Math.Max(0, transferLength - done) / 1048576d / speed) : TimeSpan.Zero;
                var retryNote = Volatile.Read(ref retrying) > 0 ? " · 连接中断，自动重试中…" : "";
                try
                {
                    BeginInvoke(() =>
                    {
                        if (Volatile.Read(ref progressOn) == 0) return;
                        progress.Value = (int)Math.Clamp(done * 1000 / transferLength, 0, 1000);
                        status.Text = $"{done / 1048576d:N0} / {transferLength / 1048576d:N0} MiB · {speed:N1} MB/s · 剩余 {eta:hh\\:mm\\:ss}{retryNote}";
                    });
                }
                catch (InvalidOperationException) { }
            }
            var concurrency = Math.Clamp((int)concurrencyNum.Value, 1, 64);
            var workerCount = Math.Min(concurrency, pending.Count);
            var workers = Enumerable.Range(0, workerCount).Select(async _ =>
            {
                var buffer = ArrayPool<byte>.Shared.Rent(copyBufferSize);
                var mem = buffer.AsMemory(0, copyBufferSize);
                try
                {
                    while (true)
                    {
                        downloadCts.Token.ThrowIfCancellationRequested();
                        if (!pending.TryDequeue(out var index)) break;
                        var start = (long)index * chunkSize;
                        var end = Math.Min(downloadEnd - 1, start + chunkSize - 1);
                        var expected = end - start + 1;
                        var ok = false;
                        var hostOffset = index % usableHosts.Count;
                        var attempt = 0;
                        var retryWaitMs = 0;
                        while (!ok)
                        {
                            downloadCts.Token.ThrowIfCancellationRequested();
                            for (var hostTry = 0; hostTry < usableHosts.Count && !ok; hostTry++)
                            {
                                var host = usableHosts[(hostOffset + attempt + hostTry) % usableHosts.Count];
                                long written = 0;
                                try
                                {
                                    var uri = new UriBuilder(baseUri) { Host = host }.Uri;
                                    using var req = new HttpRequestMessage(HttpMethod.Get, uri);
                                    req.Headers.Range = new RangeHeaderValue(start, end);
                                    using var chunkTimeout = CancellationTokenSource.CreateLinkedTokenSource(downloadCts.Token);
                                    chunkTimeout.CancelAfter(TimeSpan.FromMinutes(10));
                                    using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, chunkTimeout.Token);
                                    if (res.StatusCode != HttpStatusCode.PartialContent) throw new IOException($"HTTP {(int)res.StatusCode}");
                                    await using var stream = await res.Content.ReadAsStreamAsync(chunkTimeout.Token);
                                    await using var write = new FileStream(partialPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1, FileOptions.Asynchronous | FileOptions.RandomAccess);
                                    write.Position = start;
                                    while (true)
                                    {
                                        var read = await ReadWithIdleTimeoutAsync(stream, mem, readIdle, chunkTimeout.Token);
                                        if (read <= 0) break;
                                        await write.WriteAsync(mem[..read], chunkTimeout.Token);
                                        written += read;
                                        Interlocked.Add(ref completed, read);
                                        UpdateUi();
                                    }
                                    if (written != expected) throw new IOException($"分段长度不符：{written}");
                                    if (!testOnly) DownloadState.AppendChunk(partialPath, index);
                                    ok = true;
                                }
                                catch (OperationCanceledException) when (downloadCts.IsCancellationRequested)
                                {
                                    if (written > 0) Interlocked.Add(ref completed, -written);
                                    throw;
                                }
                                catch (Exception ex)
                                {
                                    if (written > 0) Interlocked.Add(ref completed, -written);
                                    failures.Enqueue($"{host}: {ex.GetBaseException().Message}");
                                }
                            }
                            if (ok) break;
                            attempt++;
                            var delayMs = (int)Math.Min(15000, 1000 * Math.Pow(2, Math.Min(attempt, 4)));
                            retryWaitMs += delayMs;
                            if (retryWaitMs > RetryMaxWaitMs)
                                throw new IOException($"第 {index + 1}/{chunkCount} 段重试超过 {(RetryMaxWaitMs >= 60000 ? $"{RetryMaxWaitMs / 60000} 分钟" : $"{RetryMaxWaitMs / 1000} 秒")}仍失败（{failures.LastOrDefault()}）。已下载进度已保留，可点「继续下载」重试。");
                            Interlocked.Increment(ref retrying);
                            UpdateUi();
                            try { await Task.Delay(delayMs, downloadCts.Token); }
                            catch (OperationCanceledException) { Interlocked.Decrement(ref retrying); throw; }
                            Interlocked.Decrement(ref retrying);
                            UpdateUi();
                        }
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }).ToArray();
            try
            {
                await Task.WhenAll(workers);
            }
            catch (OperationCanceledException)
            {
                Volatile.Write(ref progressOn, 0);
                if (cancelRequested)
                {
                    try { if (File.Exists(partialPath)) File.Delete(partialPath); } catch { }
                    DownloadState.Delete(partialPath);
                    status.Text = "已取消，已下载内容已删除";
                }
                else
                {
                    status.Text = $"已暂停 · 已下 {Interlocked.Read(ref completed) / 1048576d:N0} / {transferLength / 1048576d:N0} MiB，点「继续下载」接着下";
                }
                return;
            }
            sw.Stop();
            Volatile.Write(ref progressOn, 0);
            progress.Value = 1000;
            if (testOnly)
            {
                var info = new FileInfo(partialPath);
                if (info.Length != transferLength) throw new IOException($"分片验证文件长度不符：{info.Length} / {transferLength}");
                using var stream = File.OpenRead(partialPath);
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
                status.Text = $"分片验证通过 · {chunkCount} 段 · SHA-256 {hash[..12]}…";
                MessageBox.Show(this, $"分片下载验证通过。\n\n分片数：{chunkCount}\n字节数：{transferLength:N0}\nSHA-256：{hash}\n\n测试临时文件会自动清理。", "分片验证通过", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                File.Move(partialPath, finalPath, true);
                DownloadState.Delete(partialPath);
                lastDownloadedUpdate = finalPath;
                status.Text = "下载完成，已保存到暂存目录";
                var skipNote = leaveCount > 0 ? $"\n\n已按设置跳过最后 {leaveCount} 个启动器分块，留给启动器补下。" : "";
                MessageBox.Show(this, $"下载完成：\n{finalPath}{skipNote}\n\n下一步：保持启动器处于暂停状态（不要关闭它），点击“写入启动器缓存”。", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }
        catch (OperationCanceledException) { Volatile.Write(ref progressOn, 0); status.Text = "已取消"; }
        catch (Exception ex)
        {
            Volatile.Write(ref progressOn, 0);
            status.Text = "下载失败";
            MessageBox.Show(this, ex.Message + "\n\n已下载的进度会保留在 .partial 中，可点「继续下载」重试。\n如果刚才遇到 403/429（被限流）或频繁断线，可以先把「并发数」调小（例如 8）再试。", "下载失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (testPartialPath is not null)
            {
                try { if (File.Exists(testPartialPath)) File.Delete(testPartialPath); }
                catch (IOException) { status.Text = "分片测试结束，临时文件清理失败"; }
            }
            downloadCts?.Dispose();
            downloadCts = null;
            cancelRequested = false;
            cancelButton.Visible = false;
            shardTestButton.Enabled = true;
            testButton.Enabled = true;
            downloadButton.Enabled = true;
            UpdateDownloadButton();
        }
    }

    private static async Task<int> ReadWithIdleTimeoutAsync(Stream stream, Memory<byte> buffer, TimeSpan idle, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var readTask = stream.ReadAsync(buffer, ct).AsTask();
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delayTask = Task.Delay(idle, delayCts.Token);
        var done = await Task.WhenAny(readTask, delayTask);
        if (done == readTask)
        {
            delayCts.Cancel();
            return await readTask;
        }
        ct.ThrowIfCancellationRequested();
        throw new TimeoutException($"连接超过 {idle.TotalSeconds:N0} 秒没有收到数据");
    }

    private (long Done, long End)? TryGetResumeInfo()
    {
        try
        {
            if (!Uri.TryCreate(urlBox.Text, UriKind.Absolute, out var uri)) return null;
            var dir = outputBox.Text.Trim();
            if (dir.Length == 0) return null;
            var partial = Path.Combine(dir, Path.GetFileName(uri.AbsolutePath) + ".partial");
            if (!File.Exists(partial)) return null;
            var st = DownloadState.Load(partial);
            if (st is null || new FileInfo(partial).Length != st.Total) return null;
            return (st.DoneBytes, st.End);
        }
        catch { return null; }
    }

    private void UpdateDownloadButton()
    {
        if (downloadCts is not null) return;
        var info = TryGetResumeInfo();
        downloadButton.Text = info is null
            ? "加速下载到暂存区"
            : $"继续下载（{info.Value.Done * 100 / Math.Max(1, info.Value.End)}%）";
    }

    private bool AllRowsChecked() =>
        nodesGrid.Rows.Count > 0 && nodesGrid.Rows.Cast<DataGridViewRow>().All(r => Convert.ToBoolean(r.Cells["Use"].Value ?? false));

    private void SyncHeaderCheck()
    {
        var i = nodesGrid.Columns["Use"]?.Index ?? -1;
        if (i >= 0) nodesGrid.InvalidateColumn(i);
    }

    private static string TutorialShownFlagPath => Path.Combine(CdnRegistry.Folder, "tutorial_seen.txt");

    private static bool IsTutorialPending() => !File.Exists(TutorialShownFlagPath);

    private void ShowTutorial()
    {
        using var tutorial = new TutorialForm();
        tutorial.ShowDialog(this);
        try
        {
            Directory.CreateDirectory(CdnRegistry.Folder);
            File.WriteAllText(TutorialShownFlagPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        }
        catch { }
    }

    private void ReloadLogs()
    {
        if (string.IsNullOrWhiteSpace(logsBox.Text) || !Directory.Exists(logsBox.Text))
        {
            var found = FindLauncherLogsDir();
            if (found is null)
            {
                status.Text = "未找到启动器日志目录，请点「选择目录」手动指定";
                return;
            }
            logsBox.Text = found;
        }
        ScanLogs();
    }

    private static string? FindLauncherLogsDir()
    {
        var candidates = new List<string>();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var root in new[] { local, roaming })
        {
            try
            {
                candidates.Add(Path.Combine(root, "Battlestate Games", "BsgLauncher", "Logs"));
                if (Directory.Exists(root))
                {
                    foreach (var dir in Directory.EnumerateDirectories(root, "*BsgLauncher*", SearchOption.TopDirectoryOnly))
                        candidates.Add(Path.Combine(dir, "Logs"));
                    var bs = Path.Combine(root, "Battlestate Games");
                    if (Directory.Exists(bs))
                        foreach (var dir in Directory.EnumerateDirectories(bs, "*", SearchOption.TopDirectoryOnly))
                            candidates.Add(Path.Combine(dir, "Logs"));
                }
            }
            catch { }
        }
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                var d = drive.Name.TrimEnd('\\');
                candidates.Add(Path.Combine(d, "Battlestate Games", "BsgLauncher", "Logs"));
                candidates.Add(Path.Combine(d, "BsgLauncher", "Logs"));
            }
        }
        catch { }
        foreach (var c in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (Directory.Exists(c) && Directory.EnumerateFiles(c, "BSG_Launcher_*.log").Any()) return c;
            }
            catch { }
        }
        return null;
    }

    private async Task WriteCacheAsync()
    {
        var updatePath = lastDownloadedUpdate;
        if (string.IsNullOrWhiteSpace(updatePath) && Uri.TryCreate(urlBox.Text, UriKind.Absolute, out var stagedUri))
        {
            var stagedDir = outputBox.Text.Trim();
            var staged = stagedDir.Length > 0 ? Path.Combine(stagedDir, Path.GetFileName(stagedUri.AbsolutePath)) : null;
            if (staged is not null && File.Exists(staged)) updatePath = staged;
        }
        if (string.IsNullOrWhiteSpace(updatePath) || !File.Exists(updatePath))
        {
            status.Text = "没有已完成的更新文件";
            MessageBox.Show(this, "请先完成一次完整下载（不是小流量验证），再写入启动器缓存。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(launcherTempFolder) || !Directory.Exists(launcherTempFolder))
        {
            MessageBox.Show(this, "没有从日志中读到启动器 Temp 目录，请先点“重新读取”。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!Uri.TryCreate(urlBox.Text, UriKind.Absolute, out var updateUri) || !Regex.IsMatch(updateUri.AbsolutePath, @"/updates/[0-9.]+-[0-9.]+_"))
        {
            MessageBox.Show(this, "当前链接不是“旧版本-新版本.update”形式的更新补丁，无法套用缓存格式。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        cacheButton.Enabled = false;
        downloadButton.Enabled = false;
        try
        {
            // 正常流程是“启动器开着但已暂停”。如果现有 .mcd 2 秒内刚被启动器写过，说明它还在下载，先拦住，免得覆盖后被它继续改写。
            var existingCache = CacheWriter.FindCacheFile(launcherTempFolder, updateUri.AbsolutePath);
            if (existingCache is not null)
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(existingCache);
                if (age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(2))
                {
                    status.Text = "启动器还在写入缓存";
                    MessageBox.Show(this, "启动器的缓存文件刚被写入（2 秒内），看起来它还在下载。\n\n请先在启动器里点「暂停」（保持启动器开着），等 2 秒后再点「写入启动器缓存」。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            status.Text = "正在写入缓存文件…";
            var leave = (int)leaveChunksNum.Value;
            var result = await Task.Run(() => CacheWriter.Write(updatePath, launcherTempFolder, updateUri.AbsolutePath, leave, logCacheFileName));
            lastDownloadedUpdate = updatePath;
            status.Text = $"缓存文件已写入 · 已标记 {result.Marked}/{result.ChunkCount} 块，留 {result.Left} 块给启动器";
            var head = result.CreatedNew ? "启动器缓存已被清空，已按格式重新生成缓存文件" : "已生成缓存文件";
            MessageBox.Show(this, $"{head}：\n{result.CachePath}\n\n已标记 {result.Marked}/{result.ChunkCount} 个分块；最后 {result.Left} 块留给启动器补下（位图全满时启动器会卡在等待中）。\n请保持启动器处于暂停状态（不要关闭它），在启动器里点继续/箭头。\n如果启动器没识别，可删除该缓存文件后重新开始更新。\n\n安装完成后（启动器日志出现 successfully installed / does not need update）会自动删除暂存的 .update。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Information);
            ArmStagingCleanup(updatePath);
        }
        catch (FileNotFoundException ex) when (ex.FileName is null)
        {
            status.Text = "未找到启动器缓存";
            MessageBox.Show(this, "Temp 里没有找到本轮启动器生成的缓存文件。\n请先在启动器里点更新，等它开始下载后点暂停，并且不要关闭启动器，再重试。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            status.Text = "写入缓存失败";
            MessageBox.Show(this, ex.Message + "\n\n请确认启动器里的下载已经暂停，并且 Temp 目录里的缓存文件没有被占用。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            cacheButton.Enabled = true;
            downloadButton.Enabled = true;
        }
    }

    // ---- 安装完成后自动清理暂存的 .update ----
    // 写缓存成功后开始盯启动器日志：只扫「挂上之后追加」的内容，看到安装完成的标志就删掉暂存 .update。
    private void ArmStagingCleanup(string updatePath)
    {
        StopStagingCleanup();
        stagingCleanupFile = updatePath;
        stagingCleanupLogPath = null;
        stagingCleanupLogOffset = 0;
        stagingCleanupDeadline = DateTime.UtcNow.AddHours(2);
        var timer = new System.Windows.Forms.Timer { Interval = 3000 };
        timer.Tick += (_, _) => CheckStagingCleanup();
        stagingCleanupTimer = timer;
        timer.Start();
    }

    private void StopStagingCleanup()
    {
        if (stagingCleanupTimer is not null)
        {
            stagingCleanupTimer.Stop();
            stagingCleanupTimer.Dispose();
            stagingCleanupTimer = null;
        }
        stagingCleanupFile = null;
    }

    private void CheckStagingCleanup()
    {
        try
        {
            var file = stagingCleanupFile;
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) { StopStagingCleanup(); return; }
            if (DateTime.UtcNow > stagingCleanupDeadline) { StopStagingCleanup(); return; }
            var folder = logsBox.Text.Trim();
            if (!Directory.Exists(folder)) return;
            var latest = new DirectoryInfo(folder).GetFiles("BSG_Launcher_*.log")
                .OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
            if (latest is null) return;
            if (stagingCleanupLogPath is null)
            {
                // 第一次：从当前日志末尾开始，避免把以前留下的「安装成功」当成这一次
                stagingCleanupLogPath = latest.FullName;
                stagingCleanupLogOffset = latest.Length;
                return;
            }
            if (!string.Equals(stagingCleanupLogPath, latest.FullName, StringComparison.OrdinalIgnoreCase))
            {
                // 换了日志文件（跨天）：新文件从头读
                stagingCleanupLogPath = latest.FullName;
                stagingCleanupLogOffset = 0;
            }
            if (latest.Length <= stagingCleanupLogOffset) return;
            string text;
            long newOffset;
            using (var fs = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                fs.Seek(stagingCleanupLogOffset, SeekOrigin.Begin);
                text = sr.ReadToEnd();
                newOffset = fs.Length;
            }
            stagingCleanupLogOffset = newOffset;
            if (!IsInstallFinished(text)) return;
            try
            {
                File.Delete(file);
                var partial = file + ".partial";
                if (File.Exists(partial)) File.Delete(partial);
                DownloadState.Delete(partial);
            }
            catch (IOException) { return; }              // 被占用：下一个 tick 再试
            catch (UnauthorizedAccessException) { return; }
            StopStagingCleanup();
            status.Text = "检测到安装完成，已自动清理暂存 .update";
        }
        catch { }
    }

    private static bool IsInstallFinished(string text) =>
        text.Contains("successfully installed", StringComparison.OrdinalIgnoreCase)
        || text.Contains("does not need update", StringComparison.OrdinalIgnoreCase)
        || text.Contains("-> ReadyToGame", StringComparison.Ordinal);
}
