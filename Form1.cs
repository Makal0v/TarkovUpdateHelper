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
    internal sealed record PatchEntry(string UrlPath, string Game, string FromVersion, string ToVersion, string FileName);

    private readonly Dictionary<string, double> hostSpeedMbps = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PatchEntry> patchQueue = new();
    private int activePatchIndex;
    private string? primaryHost;
    private string? lastLogFileName;
    private string? launcherTempFolder;
    private string? logCacheFileName;
    private readonly TarkovProgressBar progress = new();
    private readonly Label status = new();
    private readonly Label version = new();
    private readonly Label gameBadge = new();
    private readonly Label proxyLabel = new();
    private CancellationTokenSource? downloadCts;
    private CancellationTokenSource? probeCts;
    private volatile bool cancelRequested;
    private System.Windows.Forms.Timer? monitorTimer;
    private string? monitorCleanupFile;
    private string? monitorActiveUrlPath;
    private PatchEntry? monitorNextPatch;
    private bool monitorNextNotified;
    private bool monitorCleanupDone;
    private bool monitorCleanupPending;
    private string? monitorActiveGame;
    private string? monitorActiveFromTo;
    private string? monitorLogPath;
    private long monitorLogOffset;
    private DateTime monitorDeadline;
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
        FormClosed += (_, _) =>
        {
            StopMonitor();
            probeCts?.Cancel();
        };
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
            if (downloadCts is not null || probeCts is not null) return;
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
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 320));
        details.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        details.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        version.Text = "版本：等待读取日志";
        version.ForeColor = C_Muted;
        version.Dock = DockStyle.Fill;
        version.AutoEllipsis = true;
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
            if (downloadCts is not null) return;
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
        testButton.Click += async (_, _) =>
        {
            if (probeCts is not null)
            {
                testButton.Enabled = false;
                testButton.Text = "正在中断…";
                probeCts.Cancel();
            }
            else
            {
                await ProbeNodesAsync();
            }
        };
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
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));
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
            // 仅在最后一次 "Starting launcher" 之后查找当前会话更新（无该标记则退回全文）。
            var lastStart = text.LastIndexOf("Starting launcher", StringComparison.OrdinalIgnoreCase);
            var activeText = lastStart >= 0 ? text[lastStart..] : text;
            var multiMatches = Regex.Matches(activeText,
                @"Multichannel download of\s+(?<path>/(?:eft|arena)/client/live/(?:updates|distribs)/[^\s]+)",
                RegexOptions.IgnoreCase);
            Match? pathMatch = null;
            if (multiMatches.Count > 0)
            {
                pathMatch = multiMatches.Cast<Match>().LastOrDefault(m => m.Groups["path"].Value.Contains(".update", StringComparison.OrdinalIgnoreCase));
            }
            if (pathMatch is null)
            {
                var fileMatches = Regex.Matches(activeText,
                    @"The file\s+(?<path>/(?:eft|arena)/client/live/(?:updates|distribs)/[^\s]+)",
                    RegexOptions.IgnoreCase);
                pathMatch = fileMatches.Cast<Match>().LastOrDefault(m => m.Groups["path"].Value.Contains(".update", StringComparison.OrdinalIgnoreCase));
            }
            if (pathMatch is null) throw new InvalidDataException("最新日志里没有找到更新路径。请让启动器检查更新后点“重新读取”。");

            var path = pathMatch.Groups["path"].Value.TrimEnd('.', ',', ')');
            var pathTime = TryGetLineTime(activeText, pathMatch.Index);
            if (pathTime is not null && DateTime.Now - pathTime.Value > TimeSpan.FromDays(1))
            {
                patchQueue.Clear();
                activePatchIndex = 0;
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
            var updateSection = activeText;
            var targetMatch = Regex.Matches(updateSection, @"Found updates from version\s+[0-9.]+\s+to\s+(?<to>[0-9.]+)", RegexOptions.IgnoreCase)
                .Cast<Match>().LastOrDefault();
            var advertisedTarget = targetMatch?.Groups["to"].Value;
            var hostMatches = Regex.Matches(updateSection,
                @"(?:Channel\s+(?:\[SPARE\])?|Failed to get the file size for\s+)(?<host>[A-Za-z0-9.-]+\.eft-store\.com)",
                RegexOptions.IgnoreCase);
            var hosts = hostMatches.Cast<Match>().Select(m => m.Groups["host"].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (hosts.Count == 0) throw new InvalidDataException("日志里找到更新路径，但没有 CDN 主机记录。请先让启动器开始更新，再重新读取。");
            var allLogHosts = Regex.Matches(text, @"[A-Za-z0-9.-]+\.eft-store\.com", RegexOptions.IgnoreCase)
                .Cast<Match>().Select(m => m.Value.ToLowerInvariant()).Distinct().ToList();
            var knownHosts = CdnRegistry.Merge(allLogHosts.Concat(hosts));
            primaryHost = hosts[0];
            lastLogFileName = Path.GetFileName(latest.FullName);
            patchQueue.Clear();
            activePatchIndex = 0;
            patchQueue.AddRange(BuildPatchChain(updateSection, path, advertisedTarget));
            if (patchQueue.Count == 0)
            {
                var gm = Regex.Match(path, @"^/(?<game>eft|arena)/", RegexOptions.IgnoreCase);
                var g = gm.Success ? gm.Groups["game"].Value.ToLowerInvariant() : "eft";
                patchQueue.Add(new PatchEntry(path, g, "", "", Path.GetFileName(path)));
            }
            ApplyActivePatchUi();

            nodesGrid.Rows.Clear();
            foreach (var host in knownHosts)
            {
                nodesGrid.Rows.Add(true, host, "未测试");
            }
            SyncHeaderCheck();
            var chainNote = patchQueue.Count > 1 ? $" · 检测到 {patchQueue.Count} 段串联补丁" : "";
            status.Text = $"已读取 {hosts.Count} 个节点 · 累计记录 {knownHosts.Count} 个{chainNote}";
            UpdateProxyStatus();
            UpdateDownloadButton();
        }
        catch (Exception ex)
        {
            status.Text = "读取失败";
            MessageBox.Show(this, ex.Message, "读取启动器日志", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static PatchEntry? ParsePatchEntry(string rawPath)
    {
        var clean = rawPath.TrimEnd('.', ',', ')');
        if (!clean.Contains(".update", StringComparison.OrdinalIgnoreCase)) return null;
        var gm = Regex.Match(clean, @"^/(?<game>eft|arena)/client/live/updates/(?<from>[0-9.]+)-(?<to>[0-9.]+)_", RegexOptions.IgnoreCase);
        if (!gm.Success) return null;
        return new PatchEntry(
            clean,
            gm.Groups["game"].Value.ToLowerInvariant(),
            gm.Groups["from"].Value,
            gm.Groups["to"].Value,
            Path.GetFileName(clean));
    }

    internal static List<PatchEntry> BuildPatchChain(string updateSection, string activeUrlPath, string? targetVersion = null)
    {
        var active = ParsePatchEntry(activeUrlPath);
        if (active is null) return new List<PatchEntry>();

        // 仅在当前启动器会话、同游戏、updates/ 下收集候选补丁，按精确 URL 路径去重。
        var candidates = new Dictionary<string, PatchEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [active.UrlPath] = active
        };
        var allMatches = Regex.Matches(updateSection,
            @"/(?:eft|arena)/client/live/updates/[0-9.]+-[0-9.]+_[^\s""'()]+\.update",
            RegexOptions.IgnoreCase);
        foreach (Match m in allMatches)
        {
            var entry = ParsePatchEntry(m.Value);
            if (entry is null) continue;
            if (!string.Equals(entry.Game, active.Game, StringComparison.OrdinalIgnoreCase)) continue;
            candidates.TryAdd(entry.UrlPath, entry);
        }

        // 从当前补丁的 ToVersion 向后串联；到达启动器声明的目标版本即停，或存在歧义分叉时停止而不猜测。
        var chain = new List<PatchEntry> { active };
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { active.UrlPath };
        var current = active;
        while (true)
        {
            if (!string.IsNullOrEmpty(targetVersion) &&
                string.Equals(current.ToVersion, targetVersion, StringComparison.OrdinalIgnoreCase))
                break;
            var nexts = candidates.Values
                .Where(c => !visited.Contains(c.UrlPath)
                    && string.Equals(c.FromVersion, current.ToVersion, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (nexts.Count != 1) break;
            current = nexts[0];
            chain.Add(current);
            visited.Add(current.UrlPath);
        }
        return chain;
    }

    private PatchEntry? CurrentPatch() =>
        activePatchIndex >= 0 && activePatchIndex < patchQueue.Count ? patchQueue[activePatchIndex] : null;

    private PatchEntry? NextPatch() =>
        activePatchIndex >= 0 && activePatchIndex + 1 < patchQueue.Count ? patchQueue[activePatchIndex + 1] : null;

    private void ApplyActivePatchUi()
    {
        var cur = CurrentPatch();
        if (cur is null || string.IsNullOrEmpty(primaryHost)) return;
        urlBox.Text = $"https://{primaryHost}{cur.UrlPath}";
        var gameName = string.Equals(cur.Game, "arena", StringComparison.OrdinalIgnoreCase) ? "EFT: Arena" : "EFT";
        gameBadge.Text = $"当前目标：{gameName}";
        gameBadge.ForeColor = gameName == "EFT: Arena" ? Color.FromArgb(120, 205, 235) : C_Gold;
        Text = $"Tarkov Update Helper — {gameName}";
        var src = string.IsNullOrEmpty(lastLogFileName) ? "" : $"    来源：{lastLogFileName}";
        if (patchQueue.Count > 1)
        {
            var last = patchQueue[^1];
            var curRange = cur.FromVersion.Length > 0 ? $"{cur.FromVersion} → {cur.ToVersion}" : cur.FileName;
            var totalEnd = last.ToVersion.Length > 0 ? $" · 总至 {last.ToVersion}" : "";
            var logName = string.IsNullOrEmpty(lastLogFileName) ? "" : $"  ·  {lastLogFileName}";
            version.Text = $"第 {activePatchIndex + 1}/{patchQueue.Count} 段：{curRange}（{gameName}{totalEnd}）{logName}";
        }
        else if (cur.FromVersion.Length > 0)
        {
            version.Text = $"版本：{cur.FromVersion} → {cur.ToVersion}（{gameName}）{src}";
        }
        else
        {
            version.Text = $"更新资源：{lastLogFileName}";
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
        if (downloadCts is not null || probeCts is not null) return;
        if (!Uri.TryCreate(urlBox.Text, UriKind.Absolute, out var baseUri)) return;
        using var http = CreateHttpClient(UseSystemProxy());
        var hosts = SelectedHosts();
        if (hosts.Count == 0) hosts = AllHosts();
        if (hosts.Count == 0) { status.Text = "请勾选要测速的节点"; return; }
        var conns = Math.Clamp((int)concurrencyNum.Value, 1, 16);
        probeCts = new CancellationTokenSource();
        var stopToken = probeCts.Token;
        var completedCount = 0;
        var interrupted = false;
        testButton.Text = "暂停测速";
        testButton.Enabled = true;
        downloadButton.Enabled = false;
        shardTestButton.Enabled = false;
        scanButton.Enabled = false;
        status.Text = $"正在测试下载速度（0/{hosts.Count}，每节点 {conns} 连接 × 5 秒，含 2 秒预热）…";
        hostSpeedMbps.Clear();
        try
        {
            for (var i = 0; i < hosts.Count; i++)
            {
                var host = hosts[i];
                if (stopToken.IsCancellationRequested)
                {
                    interrupted = true;
                    break;
                }
                var row = FindNodeRow(host);
                if (row is null) continue;
                row.Cells["Probe"].Value = "测速中…";
                status.Text = $"正在测速 {i + 1}/{hosts.Count}：{host}…";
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
                    using var window = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, stopToken);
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
                    if (stopToken.IsCancellationRequested)
                    {
                        row.Cells["Probe"].Value = "已中断";
                        interrupted = true;
                        break;
                    }
                    if (denied is not null) { row.Cells["Probe"].Value = denied; completedCount++; continue; }
                    if (received == 0) throw new IOException("没有收到数据");
                    var measuredSeconds = Math.Max(0.5, sw.Elapsed.TotalSeconds - warmupMs / 1000d);
                    var mbps = received / 1048576d / measuredSeconds;
                    hostSpeedMbps[host] = mbps;
                    row.Cells["Probe"].Value = $"{mbps:N1} MB/s · {conns} 连接 · {FormatBytes(totalBytes)}";
                    completedCount++;
                }
                catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
                {
                    row.Cells["Probe"].Value = "已中断";
                    interrupted = true;
                    break;
                }
                catch (OperationCanceledException) { row.Cells["Probe"].Value = "测速超时"; completedCount++; }
                catch (Exception ex) { row.Cells["Probe"].Value = $"失败 · {ex.GetBaseException().Message}"; completedCount++; }
            }
            if (interrupted || stopToken.IsCancellationRequested)
            {
                status.Text = $"测速已中断（已完成 {completedCount}/{hosts.Count}）";
            }
            else if (autoBestCheck.Checked && hostSpeedMbps.Count > 0)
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
        finally
        {
            probeCts?.Dispose();
            probeCts = null;
            testButton.Text = "测速所选节点";
            testButton.Enabled = true;
            downloadButton.Enabled = true;
            shardTestButton.Enabled = true;
            scanButton.Enabled = true;
        }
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
        if (downloadCts is not null || probeCts is not null) return;
        if (!Uri.TryCreate(urlBox.Text, UriKind.Absolute, out var currentUri)) { status.Text = "没有可用的更新 URL"; return; }
        using var http = CreateHttpClient(UseSystemProxy());
        var hosts = SelectedHosts();
        if (hosts.Count == 0) { status.Text = "请先勾选 CDN 节点"; return; }
        var folder = outputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder)) { status.Text = "请指定暂存目录"; return; }

        // 冻结本次下载队列、暂存目录、并发数与留块数，防止运行期间被改写。
        var frozenQueue = testOnly
            ? new List<Uri> { currentUri }
            : (patchQueue.Count > activePatchIndex
                ? patchQueue.Skip(activePatchIndex).Select(p => new UriBuilder(currentUri) { Path = p.UrlPath }.Uri).ToList()
                : new List<Uri> { currentUri });
        var frozenConcurrency = Math.Clamp((int)concurrencyNum.Value, 1, 64);
        var frozenLeave = (int)leaveChunksNum.Value;

        cancelRequested = false;
        downloadCts = new CancellationTokenSource();
        string? testPartialPath = null;
        downloadButton.Text = "暂停下载";
        cancelButton.Visible = true;
        shardTestButton.Enabled = false;
        testButton.Enabled = false;
        cacheButton.Enabled = false;
        scanButton.Enabled = false;
        outputBox.Enabled = false;
        leaveChunksNum.Enabled = false;
        progress.Value = 0;
        int progressOn = 0;
        try
        {
            Directory.CreateDirectory(folder);
            var summaryLines = new List<string>();
            var reusedCount = 0;
            var downloadedCount = 0;

            for (var qIdx = 0; qIdx < frozenQueue.Count; qIdx++)
            {
                var itemUri = frozenQueue[qIdx];
                var itemPrefix = frozenQueue.Count > 1 ? $"[{qIdx + 1}/{frozenQueue.Count}] " : "";
                var fileName = Path.GetFileName(itemUri.AbsolutePath);
                var finalPath = Path.Combine(folder, fileName);
                var partialPath = testOnly
                    ? Path.Combine(folder, $".tarkov-range-test-{Guid.NewGuid():N}.partial")
                    : finalPath + ".partial";
                if (testOnly) testPartialPath = partialPath;

                long? totalLength = null;
                var usableHosts = new List<string>();
                progressOn = 1;
                status.Text = $"{itemPrefix}正在探测节点…";
                foreach (var host in hosts)
                {
                    try
                    {
                        var probeUri = new UriBuilder(itemUri) { Host = host }.Uri;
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
                if (usableHosts.Count == 0 || totalLength is null) throw new IOException($"{itemPrefix}所选节点都没有返回有效的分段响应。");
                var total = totalLength.Value;
                const int chunkSize = 4 * 1024 * 1024;
                const int copyBufferSize = 256 * 1024;
                const long launcherChunk = 5242880;
                var launcherChunks = (total + launcherChunk - 1) / launcherChunk;
                var leaveCount = testOnly ? 0 : Math.Clamp(frozenLeave, 1, (int)Math.Max(1, launcherChunks - 1));
                // 小流量验证只下前 3 个 4 MiB 分块（最多 12 MiB），不要把整包拉下来。
                var downloadEnd = testOnly
                    ? Math.Min(total, 3L * chunkSize)
                    : Math.Min(total, (launcherChunks - leaveCount) * launcherChunk);

                // 仅当 .update.meta 与当前补丁路径、总长度、已下载范围及留块数全部匹配时才安全复用。
                if (!testOnly && StagedPatchMetaStore.CanReuse(finalPath, itemUri.AbsolutePath, total, downloadEnd, leaveCount))
                {
                    Volatile.Write(ref progressOn, 0);
                    reusedCount++;
                    summaryLines.Add($"• {fileName}（复用已有暂存，留 {leaveCount} 块）");
                    status.Text = $"{itemPrefix}已复用暂存：{fileName}";
                    continue;
                }

                var chunkCount = (int)((downloadEnd + chunkSize - 1) / chunkSize);
                var transferLength = downloadEnd;
                var fileLength = testOnly ? downloadEnd : total;

                var doneSet = new HashSet<int>();
                var resume = false;
                if (!testOnly && File.Exists(partialPath) && new FileInfo(partialPath).Length == total)
                {
                    var st = DownloadState.Load(partialPath);
                    // 仅当 .state 中记录的 UrlPath 与当前补丁完全一致时续传，防止同名不同补丁混用进度。
                    var urlMatch = st?.UrlPath is not null && string.Equals(st.UrlPath, itemUri.AbsolutePath, StringComparison.OrdinalIgnoreCase);
                    if (st is not null && urlMatch && st.Total == total && st.End == downloadEnd && st.ChunkSize == chunkSize)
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
                if (!testOnly && !resume) DownloadState.Reset(partialPath, total, downloadEnd, chunkSize, itemUri.AbsolutePath);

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
                            progress.Value = (int)Math.Clamp(done * 1000 / Math.Max(1, transferLength), 0, 1000);
                            status.Text = $"{itemPrefix}{done / 1048576d:N0} / {transferLength / 1048576d:N0} MiB · {speed:N1} MB/s · 剩余 {eta:hh\\:mm\\:ss}{retryNote}";
                        });
                    }
                    catch (InvalidOperationException) { }
                }
                var workerCount = Math.Min(frozenConcurrency, pending.Count);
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
                                        var uri = new UriBuilder(itemUri) { Host = host }.Uri;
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
                                    throw new IOException($"{itemPrefix}第 {index + 1}/{chunkCount} 段重试超过 {(RetryMaxWaitMs >= 60000 ? $"{RetryMaxWaitMs / 60000} 分钟" : $"{RetryMaxWaitMs / 1000} 秒")}仍失败（{failures.LastOrDefault()}）。已下载进度已保留，可点「继续下载」重试。");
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
                        status.Text = frozenQueue.Count > 1
                            ? $"{itemPrefix}已取消（已完成段已保留）"
                            : "已取消，已下载内容已删除";
                    }
                    else
                    {
                        status.Text = $"{itemPrefix}已暂停 · 已下 {Interlocked.Read(ref completed) / 1048576d:N0} / {transferLength / 1048576d:N0} MiB，点「继续下载」接着下";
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
                    return;
                }
                File.Move(partialPath, finalPath, true);
                DownloadState.Delete(partialPath);
                StagedPatchMetaStore.Save(finalPath, new StagedPatchMeta(itemUri.AbsolutePath, total, downloadEnd, leaveCount));
                downloadedCount++;
                summaryLines.Add($"• {fileName}（已完成预下载，留 {leaveCount} 块）");
            }

            if (frozenQueue.Count == 1)
            {
                status.Text = reusedCount > 0 ? "已有匹配暂存，可直接写入缓存" : "下载完成，已保存到暂存目录";
                var skipNote = frozenLeave > 0 ? $"\n\n已按设置跳过最后 {frozenLeave} 个启动器分块，留给启动器补下。" : "";
                MessageBox.Show(this, $"已就绪：\n{Path.Combine(folder, Path.GetFileName(frozenQueue[0].AbsolutePath))}{skipNote}\n\n下一步：保持启动器处于暂停状态（不要关闭它），点击“写入启动器缓存”。", "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                status.Text = $"队列就绪：{frozenQueue.Count} 段（新下 {downloadedCount}，复用 {reusedCount}）";
                var body = string.Join("\n", summaryLines);
                MessageBox.Show(this, $"已准备好 {frozenQueue.Count} 段串联补丁（新下载 {downloadedCount} 段，复用 {reusedCount} 段）：\n{body}\n\n下一步：\n1. 保持启动器处于当前段的暂停状态（不要关闭启动器），点击「写入启动器缓存」写入第 1 段；\n2. 回启动器点继续；工具会自动监听日志，当启动器进入下一段补丁时会弹窗提醒你暂停并一键切换写入。", "串联补丁预下载完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            cacheButton.Enabled = true;
            scanButton.Enabled = true;
            outputBox.Enabled = true;
            leaveChunksNum.Enabled = true;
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
            if (st.UrlPath is null || !string.Equals(st.UrlPath, uri.AbsolutePath, StringComparison.OrdinalIgnoreCase)) return null;
            return (st.DoneBytes, st.End);
        }
        catch { return null; }
    }

    private void UpdateDownloadButton()
    {
        if (downloadCts is not null) return;
        var info = TryGetResumeInfo();
        if (info is not null)
        {
            downloadButton.Text = $"继续下载（{info.Value.Done * 100 / Math.Max(1, info.Value.End)}%）";
            return;
        }
        var remaining = patchQueue.Count - activePatchIndex;
        downloadButton.Text = remaining > 1
            ? $"预下载队列（{remaining} 段）"
            : "加速下载到暂存区";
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
        if (downloadCts is not null || probeCts is not null) return;
        if (!Uri.TryCreate(urlBox.Text, UriKind.Absolute, out var updateUri) || !Regex.IsMatch(updateUri.AbsolutePath, @"/updates/[0-9.]+-[0-9.]+_"))
        {
            MessageBox.Show(this, "当前链接不是“旧版本-新版本.update”形式的更新补丁，无法套用缓存格式。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var stagedDir = outputBox.Text.Trim();
        var updatePath = stagedDir.Length > 0 ? Path.Combine(stagedDir, Path.GetFileName(updateUri.AbsolutePath)) : string.Empty;
        if (string.IsNullOrWhiteSpace(updatePath) || !File.Exists(updatePath))
        {
            status.Text = "没有已完成的更新文件";
            MessageBox.Show(this, "未在暂存目录找到当前补丁对应的已完成 .update 文件。\n请先完成下载（不是小流量验证），再写入启动器缓存。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(launcherTempFolder) || !Directory.Exists(launcherTempFolder))
        {
            MessageBox.Show(this, "没有从日志中读到启动器 Temp 目录，请先点“重新读取”。", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        cacheButton.Enabled = false;
        downloadButton.Enabled = false;
        scanButton.Enabled = false;
        testButton.Enabled = false;
        shardTestButton.Enabled = false;
        outputBox.Enabled = false;
        leaveChunksNum.Enabled = false;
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
            var leave = (int)leaveChunksNum.Value;
            var metaError = StagedPatchMetaStore.ValidateForWrite(updatePath, updateUri.AbsolutePath, leave);
            if (metaError is not null)
            {
                status.Text = "暂存与当前设置不匹配";
                MessageBox.Show(this, metaError, "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            status.Text = "正在写入缓存文件…";
            var hint = activePatchIndex == 0 ? logCacheFileName : null;
            var result = await Task.Run(() => CacheWriter.Write(updatePath, launcherTempFolder, updateUri.AbsolutePath, leave, hint));
            var next = NextPatch();
            // 弹窗前先挂上监听，避免用户在弹窗停留期间启动器已完成或进入下一段而漏掉日志偏移。
            ArmMonitor(updatePath, updateUri.AbsolutePath, next);
            status.Text = next is null
                ? $"缓存已写入 · {result.Marked}/{result.ChunkCount} 块（留 {result.Left} 块）"
                : $"已写第 {activePatchIndex + 1}/{patchQueue.Count} 段 · 等待后续补丁交接";
            var head = result.CreatedNew ? "启动器缓存已被清空，已按格式重新生成缓存文件" : "已生成缓存文件";
            var nextNote = next is null
                ? "\n\n安装完成后（启动器日志出现 successfully installed / does not need update）会自动删除暂存的 .update。"
                : $"\n\n检测到后续串联补丁：{next.FromVersion} → {next.ToVersion}\n本段完成并进入下一段时，工具会自动清理本段暂存并弹窗提醒你暂停启动器、写入下一段。";
            MessageBox.Show(this, $"{head}：\n{result.CachePath}\n\n已标记 {result.Marked}/{result.ChunkCount} 个分块；最后 {result.Left} 块留给启动器补下（位图全满时启动器会卡在等待中）。\n请保持启动器处于暂停状态（不要关闭它），在启动器里点继续/箭头。\n如果启动器没识别，可删除该缓存文件后重新开始更新。{nextNote}", "写入启动器缓存", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            scanButton.Enabled = true;
            testButton.Enabled = true;
            shardTestButton.Enabled = true;
            outputBox.Enabled = true;
            leaveChunksNum.Enabled = true;
        }
    }

    // ---- 安装完成后自动清理 + 串联补丁逐段交接提醒 ----
    // 清理状态与交接提醒状态分离：即使本段暂存已被删除，只要仍有后续补丁未交接，监听就会继续。
    private void ArmMonitor(string updatePath, string activeUrlPath, PatchEntry? nextPatch)
    {
        StopMonitor();
        monitorCleanupFile = updatePath;
        monitorActiveUrlPath = activeUrlPath;
        var parsedActive = ParsePatchEntry(activeUrlPath);
        monitorActiveGame = parsedActive?.Game;
        monitorActiveFromTo = parsedActive is null ? null : $"{parsedActive.FromVersion}-{parsedActive.ToVersion}";
        monitorNextPatch = nextPatch;
        monitorNextNotified = false;
        monitorCleanupDone = !File.Exists(updatePath);
        monitorCleanupPending = false;
        monitorDeadline = DateTime.UtcNow.AddHours(2);
        monitorLogPath = null;
        monitorLogOffset = 0;

        // 立刻记录当前日志末尾偏移，避免错过挂上后前 3 秒内追加的记录。
        try
        {
            var folder = logsBox.Text.Trim();
            if (Directory.Exists(folder))
            {
                var latest = new DirectoryInfo(folder).GetFiles("BSG_Launcher_*.log")
                    .OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
                if (latest is not null)
                {
                    monitorLogPath = latest.FullName;
                    monitorLogOffset = latest.Length;
                }
            }
        }
        catch { }

        if (monitorCleanupDone && monitorNextPatch is null) return;

        var timer = new System.Windows.Forms.Timer { Interval = 3000 };
        timer.Tick += (_, _) => CheckMonitor();
        monitorTimer = timer;
        timer.Start();
    }

    private void StopMonitor()
    {
        if (monitorTimer is not null)
        {
            monitorTimer.Stop();
            monitorTimer.Dispose();
            monitorTimer = null;
        }
        monitorCleanupFile = null;
        monitorActiveUrlPath = null;
        monitorActiveGame = null;
        monitorActiveFromTo = null;
        monitorNextPatch = null;
        monitorNextNotified = false;
        monitorCleanupDone = false;
        monitorCleanupPending = false;
    }

    private bool monitorBusy;

    private void CheckMonitor()
    {
        if (monitorBusy) return;
        monitorBusy = true;
        try
        {
            if (DateTime.UtcNow > monitorDeadline) { StopMonitor(); return; }
            if (!monitorCleanupDone && (string.IsNullOrEmpty(monitorCleanupFile) || !File.Exists(monitorCleanupFile)))
            {
                monitorCleanupDone = true;
                monitorCleanupPending = false;
            }

            var appended = ReadNewLogText();
            var next = monitorNextPatch;

            var nextStartedInLog = next is not null && IsPatchDownloadStarted(appended, next.UrlPath);
            // 仅把「本轮挂载之后」新写入或修改的下一段 .mcd 当作触发信号，避免陈旧缓存误报。
            var nextCacheInTemp = false;
            if (next is not null && !string.IsNullOrWhiteSpace(launcherTempFolder))
            {
                var foundNextMcd = CacheWriter.FindCacheFile(launcherTempFolder, next.UrlPath);
                if (foundNextMcd is not null)
                {
                    var armedAt = monitorDeadline.AddHours(-2);
                    nextCacheInTemp = File.GetLastWriteTimeUtc(foundNextMcd) >= armedAt;
                }
            }

            // 1) 清理本段暂存（绝不碰下一段文件）。若之前已触发清理但文件被占用，monitorCleanupPending 会持续重试。
            if (!monitorCleanupDone && !string.IsNullOrEmpty(monitorCleanupFile))
            {
                if (!monitorCleanupPending)
                {
                    var finished = IsInstallFinishedForPatch(appended, monitorActiveGame, monitorActiveFromTo, allowReadyToGame: next is null)
                        || nextStartedInLog;
                    if (finished) monitorCleanupPending = true;
                }
                if (monitorCleanupPending)
                {
                    try
                    {
                        File.Delete(monitorCleanupFile);
                        var partial = monitorCleanupFile + ".partial";
                        if (File.Exists(partial)) File.Delete(partial);
                        DownloadState.Delete(partial);
                        StagedPatchMetaStore.Delete(monitorCleanupFile);
                        monitorCleanupDone = true;
                        monitorCleanupPending = false;
                        if (next is null) status.Text = "检测到安装完成，已自动清理暂存 .update";
                    }
                    catch (IOException) { /* 被占用：保持 monitorCleanupPending，下一 tick 重试 */ }
                    catch (UnauthorizedAccessException) { /* 被占用：保持 monitorCleanupPending，下一 tick 重试 */ }
                }
            }

            // 2) 后续补丁出现时仅提醒一次并切换 UI 到下一段（保留节点勾选与测速结果）。
            if (next is not null && !monitorNextNotified && (nextStartedInLog || nextCacheInTemp))
            {
                monitorNextNotified = true;
                if (activePatchIndex + 1 < patchQueue.Count &&
                    string.Equals(patchQueue[activePatchIndex + 1].UrlPath, next.UrlPath, StringComparison.OrdinalIgnoreCase))
                {
                    activePatchIndex++;
                }
                ApplyActivePatchUi();
                UpdateDownloadButton();

                var stagedDir = outputBox.Text.Trim();
                var nextStagedPath = stagedDir.Length > 0 ? Path.Combine(stagedDir, next.FileName) : "";
                var hasNextStaged = nextStagedPath.Length > 0 && File.Exists(nextStagedPath);
                status.Text = hasNextStaged
                    ? $"检测到第 {activePatchIndex + 1}/{patchQueue.Count} 段，请暂停启动器后写入缓存"
                    : $"检测到第 {activePatchIndex + 1}/{patchQueue.Count} 段，请暂停启动器后下载/继续";

                var timer = monitorTimer;
                timer?.Stop();
                try
                {
                    var tip = hasNextStaged
                        ? $"启动器已进入下一段串联补丁：\n{next.FromVersion} → {next.ToVersion}\n\n已为你切换到该段（保留节点勾选与测速结果），且暂存目录已有对应文件：\n{nextStagedPath}\n\n请先在 BSG 启动器里点「暂停」，等 2 秒后再点击「写入启动器缓存」。"
                        : $"启动器已进入下一段串联补丁：\n{next.FromVersion} → {next.ToVersion}\n\n已为你切换到该段（保留节点勾选与测速结果）。暂存目录尚未发现该段文件，可先在启动器点「暂停」后由本工具下载，或直接让启动器自己下完。";
                    MessageBox.Show(this, tip, "检测到后续补丁，请交接", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                finally
                {
                    if (timer is not null && monitorTimer == timer) timer.Start();
                }
            }

            if (monitorCleanupDone && (next is null || monitorNextNotified))
                StopMonitor();
        }
        catch { }
        finally { monitorBusy = false; }
    }

    private string ReadNewLogText()
    {
        var folder = logsBox.Text.Trim();
        if (!Directory.Exists(folder)) return string.Empty;
        var latest = new DirectoryInfo(folder).GetFiles("BSG_Launcher_*.log")
            .OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
        if (latest is null) return string.Empty;
        if (monitorLogPath is null)
        {
            monitorLogPath = latest.FullName;
            monitorLogOffset = latest.Length;
            return string.Empty;
        }
        if (!string.Equals(monitorLogPath, latest.FullName, StringComparison.OrdinalIgnoreCase))
        {
            // 跨天切换日志文件：新文件从头读
            monitorLogPath = latest.FullName;
            monitorLogOffset = 0;
        }
        if (latest.Length <= monitorLogOffset) return string.Empty;
        using var fs = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        fs.Seek(monitorLogOffset, SeekOrigin.Begin);
        var text = sr.ReadToEnd();
        monitorLogOffset = fs.Length;
        return text;
    }

    internal static bool IsPatchDownloadStarted(string text, string urlPath)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(urlPath)) return false;
        // 仅匹配“已开始 / 已恢复”下载行，不误匹配 "is canceled" 等结束行。
        var escaped = Regex.Escape(urlPath);
        return Regex.IsMatch(
            text,
            $@"Multichannel download of\s+{escaped}\s+has been\s+(?:Started|Resumed)",
            RegexOptions.IgnoreCase);
    }

    internal static bool IsInstallFinishedForPatch(string text, string? game, string? fromTo, bool allowReadyToGame = true)
    {
        if (string.IsNullOrEmpty(text)) return false;
        var toVer = !string.IsNullOrEmpty(fromTo) ? fromTo.Split('-').LastOrDefault() : null;
        var otherGame = string.IsNullOrEmpty(game)
            ? null
            : (string.Equals(game, "arena", StringComparison.OrdinalIgnoreCase) ? "eft" : "arena");

        // 逐行判断，避免同批次混入其他游戏或补丁日志时产生跨行误判。
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0) continue;

            if (line.Contains("successfully installed", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(toVer))
                {
                    if (line.Contains(toVer, StringComparison.OrdinalIgnoreCase)
                        && (otherGame is null || !Regex.IsMatch(line, $@"\b{otherGame}\.live\b", RegexOptions.IgnoreCase)))
                        return true;
                }
                else if (otherGame is null || !Regex.IsMatch(line, $@"\b{otherGame}\.live\b", RegexOptions.IgnoreCase))
                {
                    return true;
                }
                continue;
            }

            if (line.Contains("does not need update", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(toVer))
                {
                    if (line.Contains(toVer, StringComparison.OrdinalIgnoreCase)
                        && (otherGame is null || !Regex.IsMatch(line, $@"\b{otherGame}\.live\b", RegexOptions.IgnoreCase)))
                        return true;
                }
                else if (otherGame is null || !Regex.IsMatch(line, $@"\b{otherGame}\.live\b", RegexOptions.IgnoreCase))
                {
                    return true;
                }
                continue;
            }

            if (allowReadyToGame && line.Contains("-> ReadyToGame", StringComparison.Ordinal))
            {
                if (!string.IsNullOrEmpty(game))
                {
                    if (Regex.IsMatch(line, $@"\b{Regex.Escape(game)}\.live\b.*-> ReadyToGame", RegexOptions.IgnoreCase))
                        return true;
                }
                else
                {
                    return true;
                }
            }
        }
        return false;
    }

    internal static bool IsInstallFinished(string text, bool allowReadyToGame = true) =>
        IsInstallFinishedForPatch(text, null, null, allowReadyToGame);
}
