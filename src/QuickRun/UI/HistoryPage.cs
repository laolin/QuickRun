namespace QuickRun.UI;

internal sealed partial class MainForm
{
    private const int PageSize = 100;
    private readonly Button switchPage = Ui.Button("运行历史");
    private readonly TextBox filter = new()
    {
        PlaceholderText = "任务名称或短名", Width = 155, Margin = new(2, 6, 6, 0)
    };
    private readonly ComboBox state = new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList, Width = 102, Margin = new(0, 5, 6, 0)
    };
    private readonly DateTimePicker date = new()
    {
        Format = DateTimePickerFormat.Custom, CustomFormat = "yyyy-MM-dd", ShowCheckBox = true,
        Checked = false, Width = 149, Margin = new(0, 5, 4, 0)
    };
    private readonly ListView records = Ui.List(("任务", 155), ("短名", 93), ("开始时间", 164),
        ("状态", 92), ("耗时", 91), ("退出码", 78), ("工作目录", 230));
    private readonly Button rerun = Ui.Button("重新运行", true);
    private readonly Button previous = Ui.Button("上页");
    private readonly Button next = Ui.Button("下页");
    private readonly Label pageNumber = new() { AutoSize = true, Margin = new(6, 9, 2, 0) };
    private readonly RunState[] filters = [RunState.Succeeded, RunState.Failed, RunState.StartFailed,
        RunState.Stopped, RunState.Exited, RunState.Interrupted];
    private readonly Control taskPage;
    private readonly Control historyPage;
    private bool showingHistory;
    private int page;
    private int request;
    private RunInfo? SelectedHistory => records.SelectedItems.Count > 0
        ? records.SelectedItems[0].Tag as RunInfo : null;

    private Control BuildHistory()
    {
        var panel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Visible = false };
        state.Items.Add("全部状态");
        foreach (var item in filters) state.Items.Add(RunInfo.Label(item));
        state.SelectedIndex = 0;
        var query = Ui.Button("查询");
        var bar = Ui.Row(filter, state, date, query, previous, pageNumber, next, rerun);
        bar.Padding = new(0, 3, 0, 8);
        panel.Controls.Add(records);
        panel.Controls.Add(bar);
        switchPage.Click += (_, _) => ShowHistory(!showingHistory);
        query.Click += async (_, _) => await LoadHistory(0);
        previous.Click += async (_, _) => await LoadHistory(page - 1);
        next.Click += async (_, _) => await LoadHistory(page + 1);
        filter.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            await LoadHistory(0);
        };
        records.SelectedIndexChanged += (_, _) =>
        {
            if (showingHistory) UpdateOutput();
        };
        rerun.Click += (_, _) =>
        {
            if (SelectedHistory is not { } item || configuration.Find(item.TaskId) is not { } task) return;
            search.Clear();
            ShowHistory(false);
            RebuildTasks(task.Id);
            Launch(task);
        };
        return panel;
    }

    private void ShowHistory(bool show)
    {
        showingHistory = show;
        taskPage.Visible = !show;
        historyPage.Visible = show;
        switchPage.Text = show ? "任务列表" : "运行历史";
        if (show)
        {
            refresh.Stop();
            filter.Focus();
            _ = LoadHistory(0);
        }
        else
        {
            request++;
            search.Focus();
            RefreshRows();
        }
    }

    private async Task LoadHistory(int index)
    {
        int version = ++request;
        string name = filter.Text;
        DateTime? day = date.Checked ? date.Value.Date : null;
        RunState? chosen = state.SelectedIndex > 0 ? filters[state.SelectedIndex - 1] : null;
        previous.Enabled = next.Enabled = rerun.Enabled = false;
        try
        {
            var rows = await Task.Run(() => history.Query(name, day, chosen, index * PageSize, PageSize + 1));
            if (closing || version != request) return;
            page = index;
            records.BeginUpdate();
            records.Items.Clear();
            foreach (var run in rows.Take(PageSize))
            {
                var item = new ListViewItem([run.Name, run.TaskId, run.Started.ToString("yyyy-MM-dd HH:mm:ss"),
                    RunInfo.Label(run.State), run.Duration, run.ExitCode?.ToString() ?? "—", run.Cwd])
                {
                    Tag = run, UseItemStyleForSubItems = false, ToolTipText = run.Cwd
                };
                item.SubItems[3].ForeColor = Ui.StateColor(run.State);
                records.Items.Add(item);
            }
            records.EndUpdate();
            if (records.Items.Count > 0) records.Items[0].Selected = true;
            pageNumber.Text = rows.Count == 0 ? "无记录" : $"{page + 1}";
            previous.Enabled = page > 0;
            next.Enabled = rows.Count > PageSize;
            UpdateOutput();
        }
        catch (Exception ex)
        {
            if (!closing && version == request)
                MessageBox.Show(this, ex.Message, "读取历史失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ShowRecord()
    {
        var run = SelectedHistory;
        rerun.Enabled = run != null && configuration.Find(run.TaskId) != null &&
            manager.Latest(run.TaskId)?.Completion.IsCompleted != false;
        viewer.Display(run);
    }
}
