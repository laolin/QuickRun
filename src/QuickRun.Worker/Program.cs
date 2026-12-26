using System.Text.Json;
using QuickRun;

if (!Console.IsInputRedirected) return 1;
try
{
    var request = JsonSerializer.Deserialize<WorkerRequest>(Console.OpenStandardInput());
    if (request is not { Definition: { IsService: true, KeepAliveOnExit: true, Interactive: false } }) return 1;
    var task = request.Definition;
    string id = request.Initial.RunId;
    using var stop = EventWaitHandle.OpenExisting(WorkerRequest.Stop(id));
    using var changed = EventWaitHandle.OpenExisting(WorkerRequest.Changed(id));
    using var image = File.Open(Environment.ProcessPath!, FileMode.Open, FileAccess.Read, FileShare.Read);
    var history = new HistoryStore(request.Folder);
    using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
    string name = $@"Local\QuickRun.Service.{identity.User}.{task.Id.ToUpperInvariant()}";
    using var owner = new Mutex(false, name, out bool unique);
    if (!unique) return 2;

    TaskRun run = null!;
    void Notify()
    {
        if (run.Info.Active)
        {
            try { history.Save(run.Info); }
            catch (Microsoft.Data.Sqlite.SqliteException) { /* Retry on the next transition or final save. */ }
        }
        changed.Set();
    }

    run = new TaskRun(task, request.Folder, history.Save, Notify, new(), request.Initial);
    var registration = ThreadPool.RegisterWaitForSingleObject(stop, (_, _) => _ = run.StopAsync(),
        null, Timeout.Infinite, false);
    try { await run.ExecuteAsync(); }
    finally { registration.Unregister(null); }
    return 0;
}
catch (Exception)
{
    // The owner observes the process exit and recovers any unfinished history row.
    return 1;
}
