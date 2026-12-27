namespace TarkovUpdateHelper;

/// <summary>使用教程小窗：首次打开主程序时自动弹出，之后可从「使用教程」按钮打开。</summary>
internal sealed class TutorialForm : Form
{
    private static readonly Color C_Bg = Color.FromArgb(13, 15, 16);
    private static readonly Color C_Input = Color.FromArgb(12, 14, 15);
    private static readonly Color C_Gold = Color.FromArgb(222, 196, 128);
    private static readonly Color C_Text = Color.FromArgb(240, 237, 222);
    private static readonly Color C_Muted = Color.FromArgb(167, 155, 123);

    private const string BodyText =
        "1. 启动器点「更新」，开始下载后点「暂停」（别关启动器）\r\n" +
        "2. 本工具点「测速所选节点」→「加速下载到暂存区」，等下完\r\n" +
        "3. 点「写入启动器缓存」，回启动器点「继续」，等它校验并安装\r\n" +
        "\r\n" +
        "启动器关过 / 重开过：\r\n" +
        "重开启动器 → 工具点「写入启动器缓存」→ 启动器点「更新」\r\n" +
        "\r\n" +
        "提示：节点默认全选；「并发数」「留块数」保持默认即可；下载中可暂停 / 继续，断线会自动重试。\r\n";

    public TutorialForm()
    {
        Text = "使用教程";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(560, 380);
        BackColor = C_Bg;
        ForeColor = C_Text;
        Font = new Font(Form1.UiFamily, 9F);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(18, 8, 18, 12),
            BackColor = C_Bg
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

        var title = new Label
        {
            Text = "使用教程",
            Font = new Font(Form1.UiFamily, 15F, FontStyle.Bold),
            ForeColor = C_Gold,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        root.Controls.Add(title, 0, 0);

        var body = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = C_Input,
            ForeColor = C_Text,
            Font = new Font(Form1.UiFamily, 10.5F),
            Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.None,
            TabStop = false,
            Text = BodyText
        };
        root.Controls.Add(body, 0, 1);

        var okButton = new Button
        {
            Text = "知道了",
            Width = 110,
            Height = 32,
            Margin = new Padding(0, 6, 0, 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(206, 180, 110),
            ForeColor = Color.FromArgb(16, 18, 18),
            Cursor = Cursors.Hand
        };
        okButton.FlatAppearance.BorderSize = 1;
        okButton.FlatAppearance.BorderColor = Color.FromArgb(206, 180, 110);
        okButton.Click += (_, _) => Close();

        var bottom = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            BackColor = C_Bg
        };
        bottom.Controls.Add(okButton);
        root.Controls.Add(bottom, 0, 2);

        Controls.Add(root);
        AcceptButton = okButton;
        CancelButton = okButton;
        Shown += (_, _) => okButton.Focus();
    }
}
