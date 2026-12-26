using System.Diagnostics;
using System.Reflection;
using QuickRun.UI;

namespace QuickRun.Tests;

internal static partial class Program
{
    private static void SmokeUi(string screenshots)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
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
                CaptureWindow(form, screenshots, "tasks");
                search.Text = "preview";
                Button("运行").PerformClick();
                await IsReady(() => false, port, "control-ok", Task.FromResult(""));
                await WaitUntil(() => Button("重启服务").Enabled);
                Button("重启服务").PerformClick();
                await WaitUntil(() => Button("重启服务").Enabled);
                await IsReady(() => false, port, "control-ok", Task.FromResult(""));
                search.Text = "输出测试";
                Button("运行").PerformClick();
                await WaitUntil(() => log.Text.Contains("中文"));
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
                Console.WriteLine("UI: search, service restart, tray hide/show, high output, reload and stop OK");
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
