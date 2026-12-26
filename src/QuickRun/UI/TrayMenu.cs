namespace QuickRun.UI;

internal sealed partial class MainForm
{
    private void RebuildTrayMenu()
    {
        while (menu.Items.Count > 0) menu.Items[0].Dispose();
        menu.Items.Add("显示 Quick Run", null, (_, _) => Reveal());
        foreach (var group in configuration.Tasks.GroupBy(GroupName))
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripLabel(group.Key.Replace("&", "&&")) { ForeColor = Ui.Muted });
            foreach (var task in group)
            {
                var item = new ToolStripMenuItem(task.Name.Replace("&", "&&"));
                menu.Items.Add(item);
                var run = manager.Latest(task.Id);
                bool idle = run == null || run.Completion.IsCompleted;
                if (!task.IsService)
                {
                    item.Enabled = idle;
                    item.Click += (_, _) => Launch(task);
                }
                else if (idle)
                    item.DropDownItems.Add("启动", null, (_, _) => Launch(task));
                else
                {
                    item.Enabled = run!.Definition.IsService && CanStop(run);
                    item.DropDownItems.Add("停止", null, async (_, _) => await StopTask(run, false));
                    item.DropDownItems.Add("重启", null, async (_, _) => await StopTask(run, true));
                }
            }
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("重新加载配置", null, (_, _) => Reload());
        menu.Items.Add("退出", null, async (_, _) => await ExitAsync(ConfirmExit));
    }
}
