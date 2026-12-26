namespace QuickRun.UI;

internal sealed partial class MainForm
{
    private readonly Font trayFont = new("Microsoft YaHei UI", 11f);

    private void RebuildTrayMenu()
    {
        int spacing = menu.LogicalToDeviceUnits(4);
        ToolStripMenuItem Add(ToolStripItemCollection items, string text, EventHandler? click = null)
        {
            var item = new ToolStripMenuItem(text, null, click)
            {
                Font = trayFont, Padding = new Padding(0, spacing, 0, spacing)
            };
            items.Add(item);
            return item;
        }

        while (menu.Items.Count > 0) menu.Items[0].Dispose();
        Add(menu.Items, "显示 Quick Run", (_, _) => Reveal());
        foreach (var group in configuration.Tasks.GroupBy(GroupName))
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripLabel(group.Key.Replace("&", "&&")) { ForeColor = Ui.Muted, Font = trayFont });
            foreach (var task in group)
            {
                string name = task.Name.Replace("&", "&&");
                var run = manager.Latest(task.Id);
                bool idle = run == null || run.Completion.IsCompleted;
                if (!task.IsService)
                {
                    Add(menu.Items, name, (_, _) => Launch(task)).Enabled = idle;
                    continue;
                }

                string state = run == null ? "未运行" : RunInfo.Label(run.Info.State);
                var item = Add(menu.Items, $"[{state}] {name}");
                if (idle)
                    Add(item.DropDownItems, "启动", (_, _) => Launch(task));
                else
                {
                    item.Enabled = run!.Definition.IsService && CanStop(run);
                    Add(item.DropDownItems, "停止", async (_, _) => await StopTask(run, false));
                    Add(item.DropDownItems, "重启", async (_, _) => await StopTask(run, true));
                }
            }
        }
        menu.Items.Add(new ToolStripSeparator());
        Add(menu.Items, "重新加载配置", (_, _) => Reload());
        Add(menu.Items, "退出", async (_, _) => await ExitAsync(ConfirmExit));
    }
}
