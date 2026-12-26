namespace QuickRun.UI;

internal sealed partial class MainForm
{
    private readonly TextBox search = new()
    {
        PlaceholderText = "搜索名称或短名，按回车运行", Width = 302, Margin = new(2, 6, 12, 2)
    };
    private readonly Button start = Ui.Button("运行", true);
    private readonly Button stop = Ui.Button("停止");
    private readonly Button restart = Ui.Button("重启服务");
    private readonly ListView tasks = Ui.List(("任务名称", 192), ("短名", 105), ("类型", 88),
        ("状态", 100), ("最近运行", 165), ("耗时", 100), ("退出码", 82));
    private readonly Label empty = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ui.Muted
    };
    private bool rebuilding;
    private TaskDefinition? Selected => tasks.SelectedItems.Count == 0 ? null : tasks.SelectedItems[0].Tag as TaskDefinition;
    private ITaskRun? Current => Selected == null ? null : manager.Latest(Selected.Id);

    private Control BuildTasks()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        var bar = Ui.Row(search, start, stop, restart);
        bar.Padding = new(0, 3, 0, 8);
        panel.Controls.Add(empty);
        panel.Controls.Add(tasks);
        panel.Controls.Add(bar);
        search.TextChanged += (_, _) => RebuildTasks();
        search.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Launch(Selected); }
            if (e.KeyCode == Keys.Down) { e.SuppressKeyPress = true; tasks.Focus(); }
            if (e.KeyCode == Keys.Escape) search.Clear();
        };
        tasks.SelectedIndexChanged += (_, _) =>
        {
            if (rebuilding) return;
            UpdateActions();
            UpdateOutput();
        };
        tasks.ItemActivate += (_, _) => Launch(Selected);
        start.Click += (_, _) => Launch(Selected);
        stop.Click += async (_, _) => await StopTask(Current, false);
        restart.Click += async (_, _) => await StopTask(Current, true);
        return panel;
    }

    private void RebuildTasks(string? focus = null)
    {
        string? id = focus ?? Selected?.Id;
        var query = search.Text.Trim();
        var active = manager.Active();
        var definitions = configuration.Tasks.Concat(active.Select(r => r.Definition)
            .Where(t => configuration.Find(t.Id) == null));
        rebuilding = true;
        tasks.BeginUpdate();
        tasks.Items.Clear();
        tasks.Groups.Clear();
        ListViewItem? preferred = null;
        foreach (var group in definitions.Where(t => t.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || t.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                     .GroupBy(GroupName))
        {
            var section = new ListViewGroup(group.Key);
            tasks.Groups.Add(section);
            foreach (var t in group)
            {
                string kind = t.Interactive ? "交互" : t.IsService ? "常驻" : "一次性";
                var item = new ListViewItem([t.Name, t.Id, kind, "", "", "", ""], section)
                    { Tag = t, ToolTipText = t.Cwd, UseItemStyleForSubItems = false };
                tasks.Items.Add(item);
                UpdateItem(item);
                if (t.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) preferred = item;
            }
        }
        tasks.EndUpdate();
        empty.Text = query.Length > 0 ? "没有匹配的任务" :
            "还没有任务。请打开配置，在 tasks 数组中添加任务，保存后点击“重新加载”。";
        empty.Visible = tasks.Items.Count == 0;
        tasks.Visible = tasks.Items.Count > 0;
        if (tasks.Items.Count > 0)
        {
            if (query.Length > 0)
                preferred = tasks.Items.Cast<ListViewItem>().FirstOrDefault(item =>
                    ((TaskDefinition)item.Tag!).Id.Equals(query, StringComparison.OrdinalIgnoreCase)) ?? preferred;
            preferred ??= tasks.Items[0];
            preferred.Selected = preferred.Focused = true;
            preferred.EnsureVisible();
        }
        rebuilding = false;
        RefreshRows();
    }

    private void UpdateItem(ListViewItem item)
    {
        var task = (TaskDefinition)item.Tag!;
        var run = manager.Latest(task.Id)?.Info ?? previousRuns.GetValueOrDefault(task.Id);
        item.SubItems[3].Text = run == null ? "未运行" : RunInfo.Label(run.State);
        item.SubItems[3].ForeColor = Ui.StateColor(run?.State);
        item.SubItems[4].Text = run?.Started.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss") ?? "—";
        item.SubItems[5].Text = run?.Duration ?? "—";
        item.SubItems[6].Text = run?.ExitCode?.ToString() ?? "—";
    }

    private void UpdateActions()
    {
        var selected = Selected;
        bool configured = selected != null && configuration.Find(selected.Id) != null;
        var run = Current;
        start.Enabled = configured && (run == null || run.Completion.IsCompleted);
        stop.Enabled = CanStop(run);
        restart.Enabled = configured && stop.Enabled && run!.Definition.IsService && selected!.IsService;
    }

    private void Launch(TaskDefinition? task)
    {
        if (task == null || exiting || closing) return;
        var definition = configuration.Find(task.Id);
        if (definition == null) return;
        manager.Start(definition);
        RefreshRows();
    }

    private static string GroupName(TaskDefinition task) =>
        string.IsNullOrWhiteSpace(task.Group) ? "未分组" : task.Group;

    private static bool CanStop(ITaskRun? run) => run?.Info is { Active: true, State: not RunState.Stopping };

    private async Task StopTask(ITaskRun? run, bool startAgain)
    {
        if (run == null || !CanStop(run) || exiting || closing) return;
        if (!run.Definition.IsService && MessageBox.Show(this, $"强制停止“{run.Definition.Name}”可能中断发布，确定继续？",
            Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK)
            return;
        if (!await run.StopAsync() || !startAgain || exiting || closing) return;
        if (configuration.Find(run.Definition.Id) is { IsService: true } task) Launch(task);
    }

    private void UpdateOutput()
    {
        if (!Visible || closing) return;
        if (showingHistory) { ShowRecord(); return; }
        var current = Current;
        var last = Selected == null ? null : previousRuns.GetValueOrDefault(Selected.Id);
        viewer.Display(current?.Info ?? last, current?.Revision ?? 0);
        refresh.Enabled = current?.Info.Active == true;
        if (current != null && tasks.SelectedItems.Count != 0)
            tasks.SelectedItems[0].SubItems[5].Text = current.Info.Duration;
    }
}
