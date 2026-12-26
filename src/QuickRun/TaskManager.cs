namespace QuickRun;

internal sealed class TaskManager(string folder, Action<RunInfo>? save = null, LogLimits? limits = null)
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, ITaskRun> latest = new(StringComparer.OrdinalIgnoreCase);
    public event Action? Changed;

    private HistoryStore? history;

    public void Reconnect(HistoryStore store)
    {
        history = store;
        var image = new WorkerImage(folder);
        foreach (var run in WorkerRun.Reconnect(store, () => Changed?.Invoke(), image))
            latest[run.Definition.Id] = run;
        _ = Task.Run(image.RecycleUnused);
    }

    public ITaskRun? Latest(string id)
    {
        lock (gate) return latest.GetValueOrDefault(id);
    }

    public ITaskRun[] Active()
    {
        lock (gate) return latest.Values.Where(r => !r.Completion.IsCompleted).ToArray();
    }

    public ITaskRun Start(TaskDefinition task)
    {
        lock (gate)
        {
            if (latest.TryGetValue(task.Id, out var run) && !run.Completion.IsCompleted) return run;
            if (task.KeepAliveOnExit && task.IsService)
                run = WorkerRun.Start(task, folder, history ??= new HistoryStore(folder), () => Changed?.Invoke());
            else
            {
                var local = new TaskRun(task, folder, save, () => Changed?.Invoke(), limits ?? new());
                _ = Task.Run(local.ExecuteAsync);
                run = local;
            }
            latest[task.Id] = run;
            return run;
        }
    }
}
