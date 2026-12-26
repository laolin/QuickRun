using System.ComponentModel;
using System.Diagnostics;
using QuickRun.Native;

namespace QuickRun;

internal sealed class TaskManager(string folder, Action<RunInfo>? save = null, LogLimits? limits = null)
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, TaskRun> latest = new(StringComparer.OrdinalIgnoreCase);
    public event Action? Changed;

    public TaskRun? Latest(string id)
    {
        lock (gate) return latest.GetValueOrDefault(id);
    }

    public TaskRun[] Active()
    {
        lock (gate) return latest.Values.Where(r => !r.Completion.IsCompleted).ToArray();
    }

    public TaskRun Start(TaskDefinition task)
    {
        lock (gate)
        {
            if (latest.TryGetValue(task.Id, out var run) && !run.Completion.IsCompleted) return run;
            run = new(task, folder, save, () => Changed?.Invoke(), limits ?? new());
            latest[task.Id] = run;
            _ = Task.Run(run.ExecuteAsync);
            return run;
        }
    }
}

internal sealed class TaskRun
{
    private readonly Lock gate = new();
    private readonly Action<RunInfo>? save;
    private readonly Action notify;
    private readonly LogLimits limits;
    private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource signal = NewSignal();
    private TaskCompletionSource<bool>? stopResult;
    private volatile RunInfo info;
    private volatile RunLog? log;
    public TaskDefinition Definition { get; }
    public RunInfo Info
    {
        get
        {
            var current = info;
            var output = log;
            if (!current.Active || output == null || (!output.Truncated && output.Error == null)) return current;
            return current with
            {
                Truncated = output.Truncated, Incomplete = output.Error != null, Note = current.Note ?? output.Error
            };
        }
    }
    public Task Completion => finished.Task;
    public long Revision => log?.Revision ?? 0;

    internal TaskRun(TaskDefinition task, string folder, Action<RunInfo>? save, Action notify, LogLimits limits)
    {
        Definition = task;
        this.save = save;
        this.notify = notify;
        this.limits = limits;
        var started = DateTimeOffset.Now;
        var runId = Guid.NewGuid().ToString("N");
        string path = task.Interactive ? "" : Path.Combine(folder, "logs", started.ToString("yyyy-MM-dd"), $"{runId}-{task.Id}.log");
        info = new(runId, task.Id, task.Name, task.Cwd, path, started);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<bool> StopAsync()
    {
        Task<bool> result;
        lock (gate)
        {
            if (!info.Active) return WaitForCompletion();
            if (stopResult != null) return stopResult.Task;
            stopResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
            result = stopResult.Task;
            info = info with { State = RunState.Stopping, Note = null };
            signal.TrySetResult();
        }
        notify();
        return result;
    }

    private async Task<bool> WaitForCompletion()
    {
        await Completion;
        return true;
    }

    internal async Task ExecuteAsync()
    {
        var elapsed = Stopwatch.StartNew();
        RunState state = RunState.StartFailed;
        string? note = null;
        int? code = null;
        bool recorded = false;
        try
        {
            save?.Invoke(info);
            recorded = true;
            var shell = ShellCommand.Prepare(Definition);
            if (!Definition.Interactive) log = new(info.LogPath, Definition.IsService ? limits : null);
            if (!signal.Task.IsCompleted)
            {
                using var job = JobProcess.Start(shell.Executable, shell.Arguments, Definition.Cwd, Definition.Interactive);
                state = RunState.Failed;
                var pipes = log == null ? Task.CompletedTask :
                    Task.WhenAll(log.Drain(job.Output!, shell.Encoding), log.Drain(job.Error!, shell.Encoding));
                lock (gate)
                {
                    if (stopResult == null) info = info with { State = RunState.Running };
                }
                notify();
                await WatchAsync(job);
                code = job.ExitCode;
                try { await pipes.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { log?.MarkIncomplete("等待输出超时，日志末尾可能缺失。"); }
                state = Definition.IsService ? RunState.Exited : code == 0 ? RunState.Succeeded : RunState.Failed;
            }
            else state = RunState.Stopped;
        }
        catch (Exception ex)
        {
            note = ex.Message;
        }
        finally
        {
            log?.Dispose();
            lock (gate)
            {
                if (stopResult != null && note == null) state = RunState.Stopped;
                info = info with
                {
                    State = state, ExitCode = code, Ended = DateTimeOffset.Now, DurationMs = elapsed.ElapsedMilliseconds,
                    Note = note ?? log?.Error, Incomplete = log?.Error != null, Truncated = log?.Truncated ?? false
                };
            }
            try { if (recorded) save?.Invoke(info); }
            catch (Exception ex) { info = info with { Note = $"历史保存失败，{ex.Message}" }; }
            finished.TrySetResult();
            stopResult?.TrySetResult(true);
            notify();
        }
    }

    // No polling while the shell is running normally. Its exit alone says
    // nothing about grandchildren that still own ports or output handles.
    private async Task WatchAsync(JobProcess job)
    {
        while (true)
        {
            await Task.WhenAny(job.RootExited, signal.Task);
            if (signal.Task.IsCompleted)
            {
                try
                {
                    if (job.ActiveProcesses > 0) job.Terminate();
                    var timeout = Stopwatch.StartNew();
                    while (job.ActiveProcesses > 0 && timeout.Elapsed < TimeSpan.FromSeconds(5))
                        await Task.Delay(40);
                    if (job.ActiveProcesses > 0) throw new TimeoutException("停止超时，仍有进程在运行。");
                    await job.RootExited;
                    return;
                }
                catch (Exception ex) when (ex is Win32Exception or TimeoutException)
                {
                    lock (gate)
                    {
                        info = info with { State = RunState.StopFailed, Note = ex.Message };
                        stopResult!.TrySetResult(false);
                        stopResult = null;
                        signal = NewSignal();
                    }
                    notify();
                }
            }
            if (job.RootExited.IsCompleted)
            {
                if (job.ActiveProcesses == 0) return;
                await Task.Delay(100);
            }
        }
    }
}
