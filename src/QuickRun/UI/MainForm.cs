namespace QuickRun.UI;

internal sealed partial class MainForm : Form
{
    private readonly Configuration configuration;
    private readonly HistoryStore history;
    private readonly Dictionary<string, RunInfo> previousRuns;
    private readonly TaskManager manager;
    private readonly LogViewer viewer = new();
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new();
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 180 };
    private readonly Label status = new()
    {
        Dock = DockStyle.Bottom, Height = 29, ForeColor = Ui.Muted, TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true, Padding = new(3, 0, 0, 0)
    };
    private readonly SplitContainer split = new()
    {
        Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new(940, 640),
        SplitterDistance = 310, Panel1MinSize = 150, Panel2MinSize = 120, SplitterWidth = 6,
        BackColor = Ui.Divider
    };
    private RegisteredWaitHandle? activation;
    private bool exiting;
    private bool closing;
    private bool configInvalid;

    public MainForm(string folder)
    {
        SuspendLayout();
        configuration = new Configuration(folder);
        history = new HistoryStore(folder);
        previousRuns = history.Query(latestPerTask: true).ToDictionary(r => r.TaskId, StringComparer.OrdinalIgnoreCase);
        manager = new TaskManager(folder, history.Save);
        manager.Reconnect(history);
        Text = "Quick Run";
        using var stream = typeof(MainForm).Assembly.GetManifestResourceStream("QuickRun.QuickRun.ico")!;
        Icon = new Icon(stream, 32, 32);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new(1020, 720);
        MinimumSize = new(820, 560);
        BackColor = Ui.Surface;
        ForeColor = Ui.Ink;
        Padding = new(16, 10, 16, 0);
        Font = new Font("Microsoft YaHei UI", 9.5f);

        taskPage = BuildTasks();
        historyPage = BuildHistory();
        split.Panel1.Controls.Add(taskPage);
        split.Panel1.Controls.Add(historyPage);
        split.Panel2.Controls.Add(viewer);
        Controls.Add(split);
        Controls.Add(status);
        Controls.Add(BuildHeader());
        menu.Opening += (_, e) =>
        {
            e.Cancel = exiting || closing;
            if (!e.Cancel) RebuildTrayMenu();
        };
        tray = new NotifyIcon { Icon = Icon, Text = Text, ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) Reveal();
        };
        manager.Changed += Changed;
        refresh.Tick += (_, _) => UpdateOutput();
        VisibleChanged += (_, _) =>
        {
            if (Visible) RefreshRows();
            else refresh.Stop();
        };
        Shown += (_, _) => search.Focus();
        ResumeLayout(true);
        Reload();
    }

    private Panel BuildHeader()
    {
        var header = new Panel { Height = 50, Dock = DockStyle.Top };
        var title = new Label
        {
            Text = "Quick Run", Font = new Font("Segoe UI", 16f, FontStyle.Bold), AutoSize = true,
            Location = new(0, 1), ForeColor = Ui.Blue
        };
        var edit = Ui.Button("打开配置");
        var reload = Ui.Button("重新加载");
        edit.Click += (_, _) => Ui.Open(this, configuration.FilePath);
        reload.Click += (_, _) => Reload();
        var buttons = Ui.Row(switchPage, edit, reload);
        buttons.Dock = DockStyle.Right;
        header.Controls.Add(title);
        header.Controls.Add(buttons);
        return header;
    }

    private void Reload()
    {
        try
        {
            configuration.Reload();
            configInvalid = false;
            status.ForeColor = Ui.Muted;
        }
        catch (Exception ex)
        {
            configInvalid = true;
            status.ForeColor = Ui.Red;
            status.Text = $"{ex.Message}  仍使用上次有效配置。";
        }
        RebuildTasks();
    }

    public void Listen(EventWaitHandle signal) =>
        activation = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => Dispatch(Reveal), null, Timeout.Infinite, false);

    private void Reveal()
    {
        if (closing) return;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        if (showingHistory) filter.Focus();
        else search.Focus();
    }

    private void Dispatch(Action action)
    {
        if (!IsHandleCreated || IsDisposed) return;
        try { BeginInvoke(action); }
        catch (InvalidOperationException) when (!IsHandleCreated || IsDisposed) { }
    }

    private void Changed() => Dispatch(() =>
    {
        if (closing) return;
        if (tasks.Items.Cast<ListViewItem>().Any(item => item.Tag is TaskDefinition t &&
            configuration.Find(t.Id) == null && manager.Latest(t.Id)?.Completion.IsCompleted == true))
            RebuildTasks();
        else RefreshRows();
    });

    private void RefreshRows()
    {
        if (closing) return;
        var active = manager.Active();
        tray.Text = $"Quick Run · {active.Length} 项运行中";
        if (!configInvalid)
            status.Text = $"共 {configuration.Tasks.Count} 项任务    ·    {active.Length} 项运行中    ·    关闭窗口后驻留托盘";
        if (!Visible) return;
        foreach (ListViewItem item in tasks.Items) UpdateItem(item);
        UpdateActions();
        UpdateOutput();
    }

    private bool ConfirmExit(ITaskRun[] active)
    {
        Reveal();
        var names = string.Join(Environment.NewLine, active.Select(r => "• " + r.Definition.Name));
        return MessageBox.Show(this, $"退出会强制停止以下任务（配置为保留的服务继续运行），发布可能只完成一部分。\n\n{names}\n\n确认停止并退出？",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;
    }

    internal async Task ExitAsync(Func<ITaskRun[], bool> confirm)
    {
        if (exiting || closing) return;
        var active = manager.Active().Where(r => !r.Definition.KeepAliveOnExit).ToArray();
        if (active.Length > 0 && !confirm(active)) return;
        exiting = true;
        Enabled = false;
        try
        {
            await Task.WhenAll(manager.Active().OfType<WorkerRun>().Select(r => r.Ready))
                .WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (TimeoutException)
        {
            exiting = false;
            Enabled = true;
            MessageBox.Show(this, "后台服务仍在启动，请稍后重试。", Text);
            return;
        }
        if ((await Task.WhenAll(active.Select(r => r.StopAsync()))).Any(done => !done))
        {
            exiting = false;
            Enabled = true;
            MessageBox.Show(this, "部分任务停止失败，请查看状态并重试。", Text);
            return;
        }
        closing = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!closing && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        closing = true;
        refresh.Stop();
        if (e.CloseReason == CloseReason.WindowsShutDown)
            Task.WhenAll(manager.Active().Select(r => r.StopAsync())).Wait(TimeSpan.FromMilliseconds(1500));
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            manager.Changed -= Changed;
            activation?.Unregister(null);
            refresh.Dispose();
            tray?.Dispose();
            menu.Dispose();
            trayFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
