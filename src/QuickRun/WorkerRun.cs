using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Microsoft.Data.Sqlite;

namespace QuickRun;

internal sealed class WorkerRun : ITaskRun
{
    private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action notify;
    private readonly HistoryStore history;
    private volatile RunInfo info;
    public TaskDefinition Definition { get; }
    public RunInfo Info => info;
    public Task Completion => finished.Task;
    public Task Ready => ready.Task;
    // The visible log viewer checks for appended bytes on its existing timer.
    public long Revision => Environment.TickCount64;

    private WorkerRun(TaskDefinition definition, RunInfo initial, HistoryStore history, Action notify)
    {
        Definition = definition;
        info = initial;
        this.history = history;
        this.notify = notify;
    }

    public static WorkerRun Start(TaskDefinition task, string folder, HistoryStore history, Action notify)
    {
        var run = new WorkerRun(task, TaskRun.NewInfo(task, folder), history, notify);
        _ = Task.Factory.StartNew(() => run.Launch(folder), TaskCreationOptions.LongRunning);
        return run;
    }

    private void Launch(string folder)
    {
        try
        {
            using var stop = new EventWaitHandle(false, EventResetMode.AutoReset, WorkerRequest.Stop(info.RunId));
            using var changed = new EventWaitHandle(false, EventResetMode.AutoReset, WorkerRequest.Changed(info.RunId));
            using var process = Process.Start(new WorkerImage(folder).Prepare())!;
            using (var input = process.StandardInput)
                JsonSerializer.Serialize(input.BaseStream, new WorkerRequest(folder, Definition, info));
            Watch(process, changed);
        }
        catch (Exception ex)
        {
            Fail(ex.Message);
        }
    }

    public static IEnumerable<WorkerRun> Reconnect(HistoryStore history, Action notify, WorkerImage image)
    {
        foreach (var (id, pid, started) in history.ActiveOwners())
        {
            if (!EventWaitHandle.TryOpenExisting(WorkerRequest.Changed(id), out var changed)) continue;
            Process? process = null;
            WorkerRun? run = null;
            try
            {
                process = Process.GetProcessById(pid);
                if (process.StartTime.ToUniversalTime().Ticks != started || process.HasExited) continue;
                var info = history.FindRun(id);
                if (info is not { Active: true }) continue;
                var definition = new TaskDefinition(info.TaskId, info.Name, info.Cwd, "", "service", KeepAliveOnExit: true);
                run = new WorkerRun(definition, info, history, notify);
                run.ready.TrySetResult();
                _ = Task.Factory.StartNew(() =>
                {
                    using (process)
                    using (changed)
                        run.Watch(process, changed);
                    image.RecycleUnused();
                }, TaskCreationOptions.LongRunning);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
            finally
            {
                if (run == null) { process?.Dispose(); changed.Dispose(); }
            }
            if (run != null) yield return run;
        }
    }

    private sealed class ExitSignal : WaitHandle
    {
        public ExitSignal(Process process) => SafeWaitHandle = new SafeWaitHandle(process.Handle, false);
    }

    private void Watch(Process process, EventWaitHandle changed)
    {
        using var exited = new ExitSignal(process);
        WaitHandle[] signals = [exited, changed];
        while (WaitHandle.WaitAny(signals) == 1)
        {
            try
            {
                if (history.FindRun(info.RunId) is not { } current) continue;
                info = current;
                ready.TrySetResult();
                notify();
            }
            catch (SqliteException) { changed.Set(); Thread.Sleep(250); }
        }
        try
        {
            if (history.FindRun(info.RunId, recover: true) is { } final)
            {
                info = final;
                Finish();
            }
            else Fail(process.ExitCode == 2 ? "同一服务已由其他 Worker 管理。" : $"Worker 启动失败，退出码 {process.ExitCode}。");
        }
        catch (Exception ex) { Fail(ex.Message); }
    }

    private void Fail(string message)
    {
        info = info with { State = RunState.StartFailed, Ended = DateTimeOffset.Now, Note = message };
        try { history.Save(info); }
        catch (SqliteException) { }
        Finish();
    }

    private void Finish()
    {
        ready.TrySetResult();
        finished.TrySetResult();
        notify();
    }

    public async Task<bool> StopAsync()
    {
        if (Completion.IsCompleted) return true;
        if (EventWaitHandle.TryOpenExisting(WorkerRequest.Stop(info.RunId), out var stop))
        {
            using (stop) stop.Set();
        }
        else if (!Ready.IsCompleted)
        {
            if (await Task.WhenAny(Ready, Task.Delay(10000)) != Ready) return false;
            return await StopAsync();
        }
        if (await Task.WhenAny(Completion, Task.Delay(12000)) == Completion) return true;
        info = info with { State = RunState.StopFailed, Note = "Worker 停止超时，请重试。" };
        notify();
        return false;
    }
}
