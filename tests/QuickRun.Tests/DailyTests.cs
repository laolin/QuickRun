using System.Diagnostics;
using System.Text;
using System.Text.Json;
using QuickRun.UI;

namespace QuickRun.Tests;

internal static partial class Program
{
    private static TaskDefinition Once(string id, string command) =>
        new(id, "发布 " + id, Root, command, "once", "示例项目", "cmd");

    private static void SaveConfig(string path, params TaskDefinition[] tasks) =>
        File.WriteAllText(path, JsonSerializer.Serialize(new { tasks }, JsonSerializerOptions.Web));

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("未触发预期错误：" + typeof(T).Name);
    }

    private static void CheckConfiguration()
    {
        var config = new Configuration(Root);
        config.Reload();
        Require(config.Tasks.Count == 0, "首次加载应为空");
        var original = Once("web", "echo example");
        SaveConfig(config.FilePath, original);
        config.Reload();
        foreach (var invalid in new[] { "Web", "", "x/y", @"..\bad", "bad:name", new string('a', 65), "x\n" })
        {
            SaveConfig(config.FilePath, original, original with { Id = invalid });
            Reject<InvalidDataException>(config.Reload);
        }
        foreach (var invalid in new[] { original with { Mode = "bad" }, original with { Shell = "other" },
                     original with { Cwd = "." }, original with { Command = "" } })
        {
            SaveConfig(config.FilePath, invalid);
            Reject<InvalidDataException>(config.Reload);
        }
        File.WriteAllText(config.FilePath, "{");
        Reject<InvalidDataException>(config.Reload);
        Require(config.Tasks.Count == 1 && config.Find("WEB") == original, "重载失败覆盖了有效配置");
        Reject<FileNotFoundException>(() => ShellCommand.FindPowerShell(Root));
        Console.WriteLine("Configuration: invalid JSON/fields, duplicate ids and missing pwsh OK");
    }

    private static void CheckLog()
    {
        var tail = new LogTail();
        tail.Append("\x1b[3");
        tail.Append("2m中文\x1b[0m\r\n10%\r30%\r");
        tail.Append("100%\r\n");
        Require(tail.ToString() == "中文\n100%\n", "ANSI 或进度覆盖失败");
        tail.Append(new string('x', LogTail.MaxChars + 40));
        Require(tail.ToString().Length == LogTail.MaxChars, "超长行未裁剪");
        tail.Append(string.Concat(Enumerable.Repeat("a\n", 5000)));
        Require(tail.ToString() == string.Concat(Enumerable.Repeat("a\n", LogTail.MaxLines)), "行上限无效");

        string path = Path.Combine(Root, "logs", "2024-12-31", "run-task.test.log");
        using (var log = new RunLog(path, new LogLimits(6, 12)))
        {
            for (int i = 0; i < 5; i++) log.Append(Encoding.UTF8.GetBytes($"abc{i}\n"));
            Require(log.Truncated && log.Error == null, "未标记截断");
        }
        var parts = RunLog.Parts(path);
        Require(parts.Length == 2 && parts[0].EndsWith(".003.log") && parts[1].EndsWith(".004.log"),
            "基准文件被裁剪后分卷顺序不符");
        tail.Clear();
        tail.Read(parts);
        Require(tail.ToString() == "abc3\nabc4\n", "缺少跨卷输出");
        string full = Path.Combine(Root, "full.log");
        using (var log = new RunLog(full, null)) log.Append(new byte[1024 * 1024]);
        Require(new FileInfo(full).Length == 1024 * 1024, "一次性任务输出不完整");
        Console.WriteLine("Logs: ANSI, CR, size limits, old date folder, rotation, tail and full output OK");
    }

    private static async Task CheckConsole()
    {
        string folder = Path.Combine(Root, "交互脚本");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "test.ps1"), """
            if ([Console]::IsInputRedirected -or [Console]::IsOutputRedirected -or [Console]::IsErrorRedirected) { exit 41 }
            $null = [Console]::KeyAvailable
            node -e "console.log('Local terminal test'); process.exit(process.stdin.isTTY && process.stdout.isTTY && process.stderr.isTTY ? 23 : 42)"
            exit $LASTEXITCODE
            """);
        var definition = new TaskDefinition("interactive", "交互测试", folder, @".\test.ps1", "once", Interactive: true);
        var config = new Configuration(Root);
        SaveConfig(config.FilePath, definition with { Mode = "service" });
        Reject<InvalidDataException>(config.Reload);
        SaveConfig(config.FilePath, definition);
        config.Reload();
        var db = new HistoryStore(Root);
        var manager = new TaskManager(Root, db.Save);
        var run = manager.Start(config.Tasks.Single());
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(25));
        Require(run.Info.ExitCode == 23, $"独立终端检查失败，退出码 {run.Info.ExitCode}，{run.Info.Note}");
        var saved = db.Query().Single();
        Require(saved.ExitCode == 23 && saved.LogPath.Length == 0 && !Directory.Exists(Path.Combine(Root, "logs")),
            "交互任务意外产生终端日志");
        Console.WriteLine("Console: pwsh input/output/error and native child TTY available; no log captured");
    }

    private static async Task CheckManager()
    {
        var manager = new TaskManager(Root);
        var invalid = manager.Start(Once("missing", "exit /b 0") with { Cwd = Path.Combine(Root, "missing") });
        await invalid.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        Require(invalid.Info.State == RunState.StartFailed && invalid.Info.Note != null, "无效目录结果错误");
        var output = manager.Start(Once("once", "echo once-marker&exit /b 5"));
        await output.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Require(output.Info.State == RunState.Failed && output.Info.ExitCode == 5
            && File.ReadAllText(output.Info.LogPath).Contains("once-marker"), "非零退出或日志错误");
        var next = manager.Start(Once("once", "exit /b 0"));
        await next.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Require(next.Info.State == RunState.Succeeded && next.Info.RunId != output.Info.RunId, "重跑编号或状态错误");

        var hanging = Once("wait", "ping -n 90 127.0.0.1 >nul");
        var runs = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => Task.Run(() => manager.Start(hanging))));
        var first = runs[0];
        Require(runs.All(r => r == first), "并发启动了多个相同任务");
        await WaitUntil(() => first.Info.State == RunState.Running);
        var stopped = first.StopAsync();
        if (!stopped.IsCompleted && !first.Completion.IsCompleted)
        {
            var duplicate = manager.Start(hanging with { Id = "WAIT" });
            Require(duplicate == first || first.Completion.IsCompleted, "停止中提前启动");
            if (duplicate != first) await duplicate.StopAsync();
        }
        Require(await stopped.WaitAsync(TimeSpan.FromSeconds(8)) && first.Info.State == RunState.Stopped,
            "卡死任务未停止");

        var service = Server(FreePort());
        var config = new Configuration(Root);
        SaveConfig(config.FilePath, service);
        config.Reload();
        var run = manager.Start(config.Tasks.Single());
        try
        {
            await WaitUntil(() => run.Info.State == RunState.Running);
            Require(manager.Start(service) == run, "重复服务未拦截");
            SaveConfig(config.FilePath, service with { Command = "echo new" });
            config.Reload();
            Require(run.Definition.Command == service.Command, "配置快照失效");
            SaveConfig(config.FilePath);
            config.Reload();
            Require(manager.Active().Single() == run, "删除配置后任务失去管理");
        }
        finally { await run.StopAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
        var early = manager.Start(Once("early", "exit /b 0") with { Mode = "service" });
        await early.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        Require(early.Info.State == RunState.Exited && early.Info.ExitCode == 0, "服务自行退出状态不符");
        Require(manager.Active().Length == 0, "仍有任务未完成");
        Console.WriteLine("Manager: startup failure, snapshot, concurrency, stop, service exit and rerun OK");
    }

    private static async Task WaitUntil(Func<bool> condition, int seconds = 15)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(seconds)) await Task.Delay(40);
        Require(condition(), "等待状态变化超时");
    }
}
