namespace QuickRun;

// Only the private startup pipe carries a command. Reattachment uses the run ID.
internal sealed record WorkerRequest(string Folder, TaskDefinition Definition, RunInfo Initial)
{
    public static string Stop(string id) => $@"Local\QuickRun.Worker.v1.{id}.Stop";
    public static string Changed(string id) => $@"Local\QuickRun.Worker.v1.{id}.Changed";
}
