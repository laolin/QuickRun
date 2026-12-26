namespace QuickRun;

internal enum RunState
{
    Starting, Running, Stopping, StopFailed, Succeeded, Failed, Exited, Stopped, Interrupted, StartFailed
}

internal sealed record RunInfo(string RunId, string TaskId, string Name, string Cwd, string LogPath,
    DateTimeOffset Started, RunState State = RunState.Starting, DateTimeOffset? Ended = null,
    long? DurationMs = null, int? ExitCode = null, string? Note = null, bool Truncated = false, bool Incomplete = false)
{
    public bool Active => Ended == null && State != RunState.Interrupted;

    public static string Label(RunState state) => state switch
    {
        RunState.Starting => "启动中",
        RunState.Running => "运行中",
        RunState.Stopping => "停止中",
        RunState.StopFailed => "停止失败",
        RunState.Succeeded => "成功",
        RunState.Failed => "失败",
        RunState.Exited => "自行退出",
        RunState.Stopped => "已停止",
        RunState.Interrupted => "已中断",
        RunState.StartFailed => "启动失败",
        _ => state.ToString()
    };

    public string Duration
    {
        get
        {
            if (!Active && DurationMs == null) return "—";
            var time = DurationMs.HasValue ? TimeSpan.FromMilliseconds(DurationMs.Value) : DateTimeOffset.Now - Started;
            return time.TotalSeconds < 1 ? $"{Math.Max(0, time.TotalMilliseconds):0} ms"
                : time.TotalMinutes < 1 ? $"{time.TotalSeconds:F1} 秒" : $"{(int)time.TotalHours:00}:{time:mm\\:ss}";
        }
    }
}
