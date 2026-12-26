using System.Diagnostics;
using QuickRun.UI;

namespace QuickRun.Tests;

internal static partial class Program
{
    private static TaskDefinition KeptService(string folder, int port) => Server(port) with
    {
        Id = "worker-test-" + port, Cwd = folder, KeepAliveOnExit = true,
        Command = "node -e \"require('http').createServer((req,res)=>{console.log('request-ok');res.end('control-ok')}).listen("
            + port + ",'127.0.0.1')\""
    };

    private static int StartAndExit(string folder, int port)
    {
        Application.EnableVisualStyles();
        // The local host normally starts without a global .NET 10 installation.
        Environment.SetEnvironmentVariable("DOTNET_ROOT_X64", null);
        Environment.SetEnvironmentVariable("DOTNET_ROOT", null);
        var service = KeptService(folder, port);
        SaveConfig(Path.Combine(folder, "config.json"), service);
        using var form = new MainForm(folder) { Opacity = 0, ShowInTaskbar = false };
        int result = 1;
        form.Shown += async (_, _) =>
        {
            All(form).OfType<Button>().Single(x => x.Text == "运行").PerformClick();
            await form.ExitAsync(_ => throw new InvalidOperationException("保留任务不应触发停止确认"));
            result = 0;
        };
        Application.Run(form);
        return result;
    }

    private static async Task CheckWorker(string? previous)
    {
        int port = FreePort();
        var task = KeptService(Root, port);
        var start = new ProcessStartInfo(previous ?? Path.Combine(AppContext.BaseDirectory, "QuickRun.Tests.exe"))
        {
            UseShellExecute = false, ArgumentList = { "--worker-ui", Root, port.ToString() }
        };
        using var ui = Process.Start(start)!;
        await ui.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Require(ui.ExitCode == 0, "主程序未正常退出");
        var history = new HistoryStore(Root);
        string oldImage = Directory.GetFiles(Path.Combine(Root, "workers"), WorkerImage.FileName,
            SearchOption.AllDirectories).Single();
        var manager = new TaskManager(Root, history.Save);
        manager.Reconnect(history);
        try
        {
            var run = manager.Active().SingleOrDefault();
            Require(run != null, "未接管 Worker：" + string.Join(",", history.Query().Select(x => x.Note)));
            var original = run!.Info;
            Require(manager.Start(task) == run, "重连接管后重复启动");
            await IsReady(() => run.Completion.IsCompleted, port, "control-ok", Task.FromResult(""));
            var tail = new LogTail();
            await WaitUntil(() =>
            {
                tail.Read([run.Info.LogPath]);
                return tail.LiveText().Contains("request-ok");
            });
            Require(run.Info.State == RunState.Running, "重连状态错误");
            int other = FreePort();
            var control = manager.Start(KeptService(Root, other));
            await IsReady(() => control.Completion.IsCompleted, other, "control-ok", Task.FromResult(""));
            string currentImage = new WorkerImage(Root).Prepare().FileName;
            Require(File.Exists(oldImage), "运行中的 Worker 被回收");
            if (previous != null) Require(oldImage != currentImage, "测试需要不同版本的 Worker");
            Require(await run.StopAsync(), "旧 Worker 停止失败");
            if (previous != null) await WaitUntil(() => !File.Exists(oldImage));
            Require(File.Exists(currentImage), "当前 Worker 被回收");
            CheckPort(port);
            var saved = history.Query(task.Id).Single();
            Require(saved.RunId == original.RunId && saved.Started == original.Started
                && saved.State == RunState.Stopped && !saved.Incomplete, "历史记录错误");
            var next = manager.Start(task);
            await IsReady(() => next.Completion.IsCompleted, port, "control-ok", Task.FromResult(""));
            Require(next.Info.RunId != original.RunId, "重启没有生成新运行");
            Require(await next.StopAsync(), "新 Worker 停止失败");
            CheckPort(port);
            await IsReady(() => control.Completion.IsCompleted, other, "control-ok", Task.FromResult(""));
            Require(await control.StopAsync(), "对照任务停止失败");
            CheckPort(other);
            Require(history.ActiveOwners().Count == 0, "Worker 退出后仍有未完成的记录");
            var crash = manager.Start(task);
            await IsReady(() => crash.Completion.IsCompleted, port, "control-ok", Task.FromResult(""));
            var owner = history.ActiveOwners().Single();
            using var child = Process.GetProcessById(owner.Pid);
            Require(child.StartTime.ToUniversalTime().Ticks == owner.Started
                && child.MainModule?.FileName == currentImage, "测试 Worker 身份校验失败");
            child.Kill();
            await crash.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Require(crash.Info.State == RunState.Interrupted, "Worker 异常结束未标记中断");
            CheckPort(port);
        }
        finally
        {
            foreach (var run in manager.Active()) await run.StopAsync();
        }
        Console.WriteLine("Worker: UI exit, reattach, live log, isolation, history, restart, port release OK");
    }
}
