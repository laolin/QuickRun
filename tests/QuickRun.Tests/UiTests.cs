using System.Diagnostics;
using System.Reflection;
using QuickRun.UI;

namespace QuickRun.Tests;

internal static partial class Program
{
    private static int RunGuiChild()
    {
        using var window = new Form { Text = "GUI fixture", Opacity = 0, ShowInTaskbar = false };
        using var timeout = new System.Windows.Forms.Timer { Interval = 45000 };
        timeout.Tick += (_, _) => window.Close();
        window.Shown += (_, _) =>
        {
            if (window.Visible) File.WriteAllText("gui.ready", Environment.ProcessId.ToString());
            timeout.Start();
        };
        Application.Run(window);
        return 0;
    }

    private static async Task CheckGuiService()
    {
        var manager = new TaskManager(Root);
        string exe = Environment.ProcessPath!.Replace("'", "''");
        string assembly = typeof(Program).Assembly.Location.Replace("'", "''");
        string child = Path.GetFileNameWithoutExtension(exe) == "dotnet" ? $"'{exe}' '{assembly}'" : $"'{exe}'";
        var task = new TaskDefinition("gui", "GUI 测试", Root, $"& {child} --gui-child", "service");
        var run = manager.Start(task);
        try
        {
            string ready = Path.Combine(Root, "gui.ready");
            await WaitUntil(() => File.Exists(ready) && new FileInfo(ready).Length > 0);
            using var childProcess = Process.GetProcessById(int.Parse(File.ReadAllText(ready)));
            Require(!childProcess.HasExited && manager.Start(task) == run, "GUI 子窗口未常驻或重复启动");
            Require(await run.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)), "GUI 服务停止失败");
            await childProcess.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Require(run.Info.State == RunState.Stopped, "GUI 状态错误");
            Console.WriteLine("GUI fixture: child window shown, duplicate blocked, job stopped");
        }
        finally { await run.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
    }

    private static void SmokeUi(string screenshots, SystemColorMode mode)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetColorMode(mode);
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Directory.CreateDirectory(screenshots);
        var port = FreePort();
        var server = Server(port) with
        {
            Group = "前端开发", Name = "预览服务", Id = "preview"
        };
        var high = new TaskDefinition("output", "实时输出测试", Root,
            """
            node -e "let n=0;let begin=Date.now();let t=setInterval(()=>{let s='';let goal=Math.min(10000,Date.now()-begin);while(n<goal)s+='\x1b[32m中文\x1b[0m  '+(++n)+'\n';process.stdout.write(s);if(n===10000){clearInterval(t);console.log('output-complete')}},40)"
            """, "once", "前端开发", "cmd", "utf-8");
        string config = Path.Combine(Root, "config.json");
        SaveConfig(config, server, high, Once("web", "echo release-ok"), Once("api", "exit /b 2"));
        using var form = new MainForm(Root) { ShowInTaskbar = false, Opacity = 0 };
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset);
        Exception? error = null;
        form.Shown += async (_, _) =>
        {
            try
            {
                form.Listen(signal);
                var search = All(form).OfType<TextBox>().Single(x => x.PlaceholderText.Contains("搜索名称"));
                var list = All(form).OfType<ListView>().Single(x => x.Columns[0].Text == "任务名称");
                var log = All(form).OfType<TextBox>().Single(x => x.Multiline);
                Button Button(string label) => All(form).OfType<Button>().Single(x => x.Text == label);
                await Task.Delay(400);
                Console.WriteLine($"DPI={form.DeviceDpi}, area={Screen.FromControl(form).WorkingArea.Size}, window={form.Size}, column={list.Columns[0].Width}");
                Require(list.Items.Count == 4 && list.SelectedItems.Count == 1, "未默认选中任务");
                bool dark = mode == SystemColorMode.System ? Application.IsDarkModeEnabled : mode == SystemColorMode.Dark;
                foreach (var control in new Control[] { form, list, log, search })
                    Require((control.BackColor.GetBrightness() < control.ForeColor.GetBrightness()) == dark,
                        $"主题错误 {control.GetType().Name} {control.BackColor} {control.ForeColor}");
                CaptureWindow(form, screenshots, "tasks");
                form.Close();
                var menu = (ContextMenuStrip)typeof(MainForm).GetField("menu",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
                IEnumerable<ToolStripMenuItem> OpenTray()
                {
                    var opening = new System.ComponentModel.CancelEventArgs(menu.Items.Count == 0);
                    typeof(ContextMenuStrip).GetMethod("OnOpening", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(menu, [opening]);
                    Require(!opening.Cancel, "托盘菜单未打开");
                    return menu.Items.OfType<ToolStripMenuItem>();
                }
                ToolStripMenuItem TrayItem(string name) => OpenTray().Single(item => item.Text == name);
                var initial = TrayItem("[未运行] 预览服务");
                Require(initial.Font.SizeInPoints >= 11 && initial.DropDownItems[0].Font.Equals(initial.Font),
                    "托盘菜单或子菜单字号错误");
                var web = TrayItem("发布 web");
                Require(!web.HasDropDownItems && menu.Items.OfType<ToolStripLabel>()
                    .Select(x => x.Text).SequenceEqual(["前端开发", "示例项目"]), "托盘分组或一次性菜单错误");
                var history = new HistoryStore(Root);
                web.PerformClick();
                await WaitUntil(() => history.Query("web").Any(r => r.ExitCode == 0));
                Require(!form.Visible, "托盘运行时弹出主窗口");
                using (var idle = Process.GetCurrentProcess())
                {
                    await Task.Delay(1000);
                    idle.Refresh();
                    var baseline = idle.TotalProcessorTime;
                    await Task.Delay(5000);
                    idle.Refresh();
                    Console.WriteLine($"Idle UI 5s: CPU {(idle.TotalProcessorTime - baseline).TotalMilliseconds:F0} ms, " +
                        $"WS {idle.WorkingSet64 / 1048576.0:F2} MiB, Private {idle.PrivateMemorySize64 / 1048576.0:F2} MiB, " +
                        $"GDI {GetGuiResources(idle.Handle, 0)}, handles {idle.HandleCount}");
                }
                var tray = (NotifyIcon)typeof(MainForm).GetField("tray",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(form)!;
                void ClickTray(MouseButtons button) => typeof(NotifyIcon)
                    .GetMethod("OnMouseClick", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(tray, [new MouseEventArgs(button, 1, 0, 0, 0)]);
                ClickTray(MouseButtons.Right);
                Require(!form.Visible, "托盘右键意外打开窗口");
                ClickTray(MouseButtons.Left);
                Require(form.Visible, "单击托盘未恢复窗口");
                form.WindowState = FormWindowState.Minimized;
                ClickTray(MouseButtons.Left);
                Require(form.WindowState == FormWindowState.Normal, "单击托盘未还原最小化窗口");
                await WaitUntil(() => form.Visible);
                search.Text = "preview";
                Button("运行").PerformClick();
                await IsReady(() => false, port, "control-ok", Task.FromResult(""));
                await WaitUntil(() => Button("重启服务").Enabled);
                bool asked = false;
                await form.ExitAsync(runs => { asked = runs.Single().Definition.Id == "preview"; return false; });
                Require(asked && form.Visible && Button("停止").Enabled, "取消退出后任务未保留");
                Button("重启服务").PerformClick();
                await WaitUntil(() => history.Query("preview").Count == 1 && Button("重启服务").Enabled);
                await IsReady(() => false, port, "control-ok", Task.FromResult(""));
                search.Text = "输出测试";
                var service = TrayItem("[运行中] 预览服务");
                Require(service.DropDownItems.Cast<ToolStripItem>().Select(x => x.Text)
                    .SequenceEqual(["停止", "重启"]), "常驻任务菜单错误");
                service.DropDownItems[0].PerformClick();
                await WaitUntil(() => OpenTray().Any(item => item.Text == "[已停止] 预览服务"
                    && item.DropDownItems[0].Text == "启动"));
                CheckPort(port);
                TrayItem("[已停止] 预览服务").DropDownItems[0].PerformClick();
                await IsReady(() => false, port, "control-ok", Task.FromResult(""));
                int completed = history.Query("preview").Count;
                TrayItem("[运行中] 预览服务").DropDownItems[1].PerformClick();
                await WaitUntil(() => history.Query("preview").Count == completed + 1);
                await IsReady(() => false, port, "control-ok", Task.FromResult(""));
                Button("运行").PerformClick();
                await WaitUntil(() => log.Text.Contains("中文"));
                var follow = All(form).OfType<CheckBox>().Single(x => x.Text == "跟随输出");
                follow.Checked = false;
                log.Select(0, 2);
                var selected = log.SelectedText;
                await Task.Delay(500);
                Require(selected == "中文" && log.SelectedText == selected, "暂停跟随后选区变化");
                follow.Checked = true;
                var proc = Process.GetCurrentProcess();
                proc.Refresh();
                var cpu = proc.TotalProcessorTime;
                var watch = Stopwatch.StartNew();
                form.Close();
                Require(!form.Visible && !form.IsDisposed, "关闭窗口未隐藏");
                await Task.Delay(1300);
                signal.Set();
                await WaitUntil(() => form.Visible);
                await WaitUntil(() => log.Text.Contains("output-complete") && Button("运行").Enabled, 35);
                proc.Refresh();
                Console.WriteLine($"UI output: {watch.ElapsedMilliseconds} ms, CPU {(proc.TotalProcessorTime - cpu).TotalMilliseconds:F0} ms, " +
                    $"WS {proc.WorkingSet64 / 1048576.0:F2} MiB, Private {proc.PrivateMemorySize64 / 1048576.0:F2} MiB");
                proc.Dispose();
                Require(!log.Text.Contains('\x1b') && log.Lines.Length is >= 2000 and <= 2001, $"界面保留 ANSI 字符或行数不符 {log.Lines.Length}");
                string path = Directory.GetFiles(Path.Combine(Root, "logs"), "*-output.log", SearchOption.AllDirectories).Single();
                Require(File.ReadLines(path).Count() == 10001, "完整日志行数错误");
                search.Clear();
                CaptureWindow(form, screenshots, "output");
                Button("运行历史").PerformClick();
                var entries = All(form).OfType<ListView>().Single(x => x.Columns[0].Text == "任务");
                await WaitUntil(() => entries.Items.Count >= 2);
                var historySearch = All(form).OfType<TextBox>().Single(x => x.PlaceholderText == "任务名称或短名");
                historySearch.Text = "output";
                Button("查询").PerformClick();
                await WaitUntil(() => entries.Items.Count == 1 && entries.Items[0].SubItems[1].Text == "output");
                Require(log.Text.Contains("output-complete"), "历史末尾未恢复");
                SaveConfig(config, server, high with { Command = "echo updated", Name = "新版任务" });
                Button("重新加载").PerformClick();
                Require(!TrayItem("新版任务").HasDropDownItems && menu.Items.OfType<ToolStripLabel>().Count() == 1,
                    "托盘菜单未跟随配置重载");
                CaptureWindow(form, screenshots, "history");
                Button("重新运行").PerformClick();
                await WaitUntil(() => log.Text.Contains("updated") && Button("运行").Enabled);
                var records = new HistoryStore(Root).Query("output");
                Require(records.Count == 2 && records[0].Name == "新版任务" && records[1].Name == "实时输出测试",
                    "历史重跑未使用当前配置或覆盖旧记录");
                SaveConfig(config, server, high, Once("web", "echo release-ok"), Once("api", "exit /b 2"));
                Button("重新加载").PerformClick();
                File.WriteAllText(config, "{");
                Button("重新加载").PerformClick();
                Require(list.Items.Count == 4, "配置出错后任务列表被覆盖");
                SaveConfig(config);
                Button("重新加载").PerformClick();
                await WaitUntil(() => list.Items.Count == 1);
                Require(Button("停止").Enabled, "删除配置后无法停止运行中服务");
                Button("停止").PerformClick();
                await WaitUntil(() => list.Items.Count == 0);
                CheckPort(port);
                CaptureWindow(form, screenshots, "empty");
                SaveConfig(config, server);
                Button("重新加载").PerformClick();
                Button("运行").PerformClick();
                await IsReady(() => false, port, "control-ok", Task.FromResult(""));
                await CheckGuiService();
                await IsReady(() => false, port, "control-ok", Task.FromResult(""));
                Console.WriteLine("UI: search, service restart, tray hide/show, high output, history, reload and stop OK");
            }
            catch (Exception ex) { error = ex; }
            finally
            {
                try
                {
                    var args = new FormClosingEventArgs(CloseReason.WindowsShutDown, false);
                    typeof(MainForm).GetMethod("OnFormClosing", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(form, [args]);
                    Require(!args.Cancel, "系统关机被阻止");
                    CheckPort(port);
                }
                catch (Exception ex) { error ??= ex; }
                form.Dispose();
                Application.ExitThread();
            }
        };
        Application.Run(form);
        if (error != null) throw new InvalidOperationException("UI 验收失败", error);
        Console.WriteLine("Simulated shutdown: port released");
    }

    private static IEnumerable<Control> All(Control root)
    {
        foreach (Control control in root.Controls)
        {
            yield return control;
            foreach (Control child in All(control)) yield return child;
        }
    }

    private static void CaptureWindow(Control form, string folder, string name)
    {
        using var screen = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(screen, new Rectangle(Point.Empty, form.Size));
        screen.Save(Path.Combine(folder, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
    }
}
