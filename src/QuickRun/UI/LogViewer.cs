namespace QuickRun.UI;

internal sealed class LogViewer : UserControl
{
    private readonly Label title = new()
    {
        Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Ui.Ink, Padding = new(4, 0, 0, 0)
    };
    private readonly CheckBox follow = new() { Text = "跟随输出", Checked = true, AutoSize = true, Margin = new(6, 9, 6, 0) };
    private readonly Button open = Ui.Button("打开日志");
    private readonly Button folder = Ui.Button("所在目录");
    private readonly OutputBox text = new()
    {
        ReadOnly = true, WordWrap = false, Multiline = true, MaxLength = 0, Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(21, 31, 46),
        ForeColor = Color.FromArgb(225, 235, 248), Font = new Font("Consolas", 10.5f),
        HideSelection = false, ScrollBars = ScrollBars.Both
    };
    private readonly Label note = new()
    {
        AutoEllipsis = true, ForeColor = Ui.Red, TextAlign = ContentAlignment.MiddleLeft,
        Height = 26, Dock = DockStyle.Top, Visible = false
    };
    private readonly LogTail tail = new();
    private sealed class OutputBox : TextBox
    {
        public event Action? Reading;
        protected override void WndProc(ref Message m)
        {
            // Preserve selection and scroll position until the reader resumes following.
            if (m.Msg is 0x115 or 0x20A or 0x201 || (m.Msg == 0x100 && (Keys)m.WParam is Keys.PageUp or Keys.Up or Keys.Home))
                Reading?.Invoke();
            base.WndProc(ref m);
        }
    }
    private RunInfo? displayed;
    private long lastRevision = -1;
    private string? lastPath;
    private const int MaxAppend = 65536;
    private string rendered = "";

    public LogViewer()
    {
        SuspendLayout();
        Dock = DockStyle.Fill;
        BackColor = Color.White;
        var buttons = Ui.Row(follow, open, folder);
        buttons.Dock = DockStyle.Right;
        var header = new Panel { Height = 44, Dock = DockStyle.Top, Padding = new(0, 3, 0, 4) };
        header.Controls.Add(title);
        header.Controls.Add(buttons);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new(12, 9, 12, 9), BackColor = text.BackColor };
        body.Controls.Add(text);
        Controls.Add(body);
        Controls.Add(note);
        Controls.Add(header);
        ResumeLayout(true);

        text.Reading += () => { if (follow.Enabled) follow.Checked = false; };
        follow.CheckedChanged += (_, _) =>
        {
            if (displayed == null) return;
            lastRevision = -1;
            if (follow.Checked) Display(displayed);
            else SetOutput(tail.ToString());
        };
        open.Click += (_, _) => { if (lastPath != null) Ui.Open(this, lastPath); };
        folder.Click += (_, _) => { if (lastPath != null) Ui.Open(this, Path.GetDirectoryName(lastPath)!); };
    }

    public void Display(RunInfo? run, long revision = 0)
    {
        var previous = displayed;
        bool changed = run?.RunId != previous?.RunId;
        if (changed)
        {
            displayed = null;
            tail.Clear();
            follow.Checked = true;
            lastRevision = -1;
            SetOutput("");
        }
        displayed = run;
        follow.Enabled = run is { LogPath.Length: > 0 } && (run.Active || !follow.Checked);
        if (run == null)
        {
            title.Text = "运行输出";
            open.Enabled = folder.Enabled = note.Visible = false;
            lastPath = null;
            return;
        }
        title.Text = $"{run.Name}    ·    {RunInfo.Label(run.State)}    ·    {run.Started:MM-dd HH:mm:ss}    ·    {run.Duration}"
            + (run.ExitCode is int code ? $"    ·    退出码 {code}" : "");
        if (run.LogPath.Length == 0)
        {
            open.Enabled = folder.Enabled = false;
            note.Text = run.Note ?? "";
            note.Visible = note.Text.Length > 0;
            lastPath = null;
            if (changed || previous?.Active != run.Active)
                SetOutput(run.Active ? "请在独立控制台中操作。Quick Run 不读取输入，也不记录终端输出。"
                    : "交互任务已结束。此记录仅包含运行信息，未保存终端内容。");
            return;
        }
        if (!follow.Checked || (!changed && previous == run && lastRevision == revision)) return;
        try
        {
            string[] parts = RunLog.Parts(run.LogPath);
            lastPath = parts.LastOrDefault();
            open.Enabled = folder.Enabled = lastPath != null;
            tail.Read(parts);
            SetOutput(run.Active ? tail.LiveText() : tail.ToString());
            note.Text = string.Join("  ", new[]
            {
                run.Note, run.Incomplete ? "日志不完整" : null, run.Truncated ? "前段已清理" : null,
                parts.Length > 1 ? $"保留 {parts.Length} 个分卷，打开日志将显示最新一卷。" : null,
                lastPath == null && !run.Active && run.State != RunState.StartFailed ? "日志文件已不可用" : null
            }.Where(s => !string.IsNullOrEmpty(s)));
            note.Visible = note.Text.Length != 0;
            lastRevision = revision;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            note.Text = "暂时无法读取日志，" + ex.Message;
            note.Visible = true;
            lastRevision = -1;
        }
    }

    private void SetOutput(string value)
    {
        if (value.Length < MaxAppend && rendered.Length != 0 && value.StartsWith(rendered, StringComparison.Ordinal))
            text.AppendText(value[rendered.Length..].ReplaceLineEndings("\r\n"));
        else text.Text = value.ReplaceLineEndings("\r\n");
        rendered = value;
        text.Select(text.TextLength, 0);
        text.ScrollToCaret();
        text.ClearUndo();
    }
}
