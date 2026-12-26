using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.VisualBasic.FileIO;

namespace QuickRun;

internal sealed class WorkerImage(string folder)
{
    internal const string FileName = "QuickRun.Worker.exe";
    private readonly string root = Path.Combine(folder, "workers");
    private static Stream OpenImage() => typeof(WorkerImage).Assembly.GetManifestResourceStream(FileName)!;
    private static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream));
    private static readonly Lazy<string> version = new(() =>
    {
        using var image = OpenImage();
        return Hash(image);
    });

    public ProcessStartInfo Prepare()
    {
        string directory = Path.Combine(root, version.Value);
        Directory.CreateDirectory(directory);
        if (IsLink(root) || IsLink(directory)) throw new IOException("Worker 目录不能是链接。");
        string path = Path.Combine(directory, FileName);
        if (!File.Exists(path))
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var source = OpenImage())
                using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                    source.CopyTo(target);
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(temporary); }
        }
        using var existing = File.OpenRead(path);
        if (IsLink(path) || Hash(existing) != version.Value) throw new IOException("Worker 文件校验失败。");
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory,
            RedirectStandardInput = true
        };
        // Our apphost may use a repository-local runtime outside the system search path.
        var runtime = new DirectoryInfo(RuntimeEnvironment.GetRuntimeDirectory());
        if (runtime.Parent?.Parent?.Name == "shared")
            start.Environment["DOTNET_ROOT_X64"] = runtime.Parent.Parent.Parent!.FullName;
        return start;
    }

    private static bool IsLink(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    public void RecycleUnused()
    {
        try
        {
            if (!Directory.Exists(root) || IsLink(root)) return;
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                string name = Path.GetFileName(directory);
                if (name.Length != 64 || name == version.Value || !name.All(Uri.IsHexDigit)) continue;
                try
                {
                    string path = Path.Combine(directory, FileName);
                    if (IsLink(directory) || !File.Exists(path) || IsLink(path)) continue;
                    // Every active Worker holds its own image open for the entire run.
                    using (var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                        if (Hash(file) != name) continue;
                    FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                    Directory.Delete(directory, false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
