using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QuickRun.Tests;

internal static partial class Program
{
    private static async Task CheckHistory()
    {
        var db = new HistoryStore(Root);
        var manager = new TaskManager(Root, db.Save);
        var tasks = Enumerable.Range(0, 10).Select(i =>
            manager.Start(Once($"db{i}", $"echo id{i}&exit /b {i}"))).ToArray();
        var all = Task.WhenAll(tasks.Select(r => r.Completion));
        while (!all.IsCompleted)
        {
            _ = db.Query("db", DateTime.Now);
            await Task.Delay(30);
        }
        await all;
        Require(tasks.All(r => r.Info.Note == null) && db.Query().Count == 10, "并发历史写入不完整");
        Require(db.Query(state: RunState.Failed).Count == 9 && db.Query("DB0").Single().ExitCode == 0,
            "任务或状态筛选错误");
        Require(db.Query("db", tasks[0].Info.Started.Date.AddDays(-5)).Count == 0, "日期筛选错误");
        var original = db.Query("db5").Single();
        var again = manager.Start(Once("DB5", "echo rerun&exit /b 0") with { Name = "新名称" });
        await again.Completion;
        var reopened = new HistoryStore(Root);
        Require(reopened.Query("db5").Count == 2 && reopened.Query("db5", offset: 1).Single() == original
            && File.ReadAllText(original.LogPath).Contains("id5"), "重跑更改了原记录");
        Require(reopened.Query("DB5", latestPerTask: true).Single().Name == "新名称", "恢复最新记录错误");
        var active = manager.Start(Once("active", "ping -n 90 127.0.0.1 >nul"));
        try
        {
            await WaitUntil(() => active.Info.State == RunState.Running);
            Require(new HistoryStore(Root).Query("active").Count == 0, "活跃所有者被误标为中断");
        }
        finally { await active.StopAsync(); }
        Require(db.Query("active").Single().State == RunState.Stopped, "手动停止未持久化");

        var tied = original with { Started = DateTimeOffset.Now.AddDays(-2), TaskId = "tie", RunId = "abc" };
        db.Save(tied);
        db.Save(tied with { RunId = "xyz" });
        Require(db.Query("tie", tied.Started.Date, limit: 1).Single().RunId == "xyz", "同一时间排序错误");
        Console.WriteLine("SQLite: 10 writers + reads, filters, rerun, paging, reload and live owner OK");
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(nint process, uint kind);

    private static async Task CheckStability(int count)
    {
        var history = new HistoryStore(Root);
        var manager = new TaskManager(Root, history.Save);
        var service = Once("soak", "ping -n 60 127.0.0.1 >nul") with { Mode = "service" };
        using var process = Process.GetCurrentProcess();
        int firstHandles = 0;
        for (int i = -4; i <= count; i++)
        {
            var run = manager.Start(service);
            await WaitUntil(() => run.Info.State == RunState.Running);
            Require(await run.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)), "停止失败");
            Require(run.Info.State == RunState.Stopped && run.Info.Note == null, "停止状态或日志不符");
            if (i == 0 || i == count || i > 0 && i % 25 == 0)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                process.Refresh();
                int handles = process.HandleCount;
                if (i == 0) firstHandles = handles;
                Console.WriteLine($"Round {i}: WS={process.WorkingSet64 / 1048576.0:F2} MiB " +
                    $"Private={process.PrivateMemorySize64 / 1048576.0:F2} MiB " +
                    $"handles={handles} GDI={GetGuiResources(process.Handle, 0)} threads={process.Threads.Count}");
                if (i == count) Require(handles - firstHandles < 25, "句柄数持续增长");
            }
        }
        Require(history.Query("soak", limit: count + 10).Count == count + 5, "长稳历史缺记录");
    }
}
