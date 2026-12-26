using System.Text;

namespace QuickRun;

internal sealed record LogLimits(long PartBytes = 20 * 1024 * 1024, long TotalBytes = 200 * 1024 * 1024);

internal sealed class RunLog : IDisposable
{
    private readonly string path;
    private readonly LogLimits? limits;
    private readonly Queue<(string Path, long Size)> closed = new();
    private readonly Lock gate = new();
    private FileStream? file;
    private int part;
    private long stored;
    private bool disposed;
    private long revision;

    public long Revision => Interlocked.Read(ref revision);
    public bool Truncated { get; private set; }
    public string? Error { get; private set; }

    public RunLog(string path, LogLimits? limits)
    {
        this.path = path;
        this.limits = limits;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        file = OpenPart();
    }

    private FileStream OpenPart()
    {
        string name = part == 0 ? path : Path.ChangeExtension(path, $"{part:D3}.log");
        return new FileStream(name, FileMode.CreateNew, FileAccess.Write, FileShare.Read | FileShare.Delete, 1);
    }

    // The Win32 anonymous pipes are synchronous. Each pipe has its own blocking
    // reader so a full stderr pipe cannot stall stdout, even on a busy thread pool.
    public Task Drain(Stream pipe, Encoding encoding) => Task.Factory.StartNew(() =>
    {
        try
        {
            using var reader = new StreamReader(pipe, encoding, false, 8192, true);
            var chars = new char[8193];
            var bytes = new byte[Encoding.UTF8.GetMaxByteCount(chars.Length)];
            int extra = 0;
            while (true)
            {
                int read = reader.Read(chars, extra, chars.Length - extra);
                int count = read + extra;
                extra = read > 0 && char.IsHighSurrogate(chars[count - 1]) ? 1 : 0;
                int length = Encoding.UTF8.GetBytes(chars, 0, count - extra, bytes, 0);
                if (length > 0) Append(bytes.AsSpan(0, length));
                if (read == 0) break;
                if (extra != 0) chars[0] = chars[count - 1];
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            MarkIncomplete($"输出读取中断，{ex.Message}");
        }
    }, TaskCreationOptions.LongRunning);

    internal void Append(ReadOnlySpan<byte> data)
    {
        lock (gate)
        {
            if (disposed || file == null) return;
            try
            {
                if (limits != null && file.Position > 0 && file.Position + data.Length > limits.PartBytes)
                {
                    closed.Enqueue((file.Name, file.Position));
                    file.Dispose();
                    part++;
                    file = OpenPart();
                }
                file.Write(data);
                stored += data.Length;
                while (limits != null && stored > limits.TotalBytes && closed.TryPeek(out var oldest))
                {
                    File.Delete(oldest.Path);
                    closed.Dequeue();
                    stored -= oldest.Size;
                    Truncated = true;
                }
                Interlocked.Increment(ref revision);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Error ??= $"写入或轮转日志失败，{ex.Message}";
                CloseFile();
            }
        }
    }

    public void MarkIncomplete(string message)
    {
        lock (gate) Error ??= message;
    }

    private void CloseFile()
    {
        try { file?.Dispose(); }
        catch (IOException ex) { Error ??= $"日志刷盘失败，{ex.Message}"; }
        file = null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            CloseFile();
        }
    }

    public static string[] Parts(string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(folder)) return [];
        string prefix = Path.GetFileNameWithoutExtension(path);
        // A run has one stable GUID even if the task name contains multiple dots.
        return Directory.EnumerateFiles(folder, prefix + "*.log")
            .Select(p => (Path: p, Stem: Path.GetFileNameWithoutExtension(p)))
            .Where(p => p.Stem == prefix || (p.Stem.StartsWith(prefix + ".", StringComparison.Ordinal) &&
                int.TryParse(p.Stem.AsSpan(prefix.Length + 1), out _)))
            .OrderBy(p => p.Stem == prefix ? 0 : int.Parse(p.Stem.AsSpan(prefix.Length + 1)))
            .Select(p => p.Path).ToArray();
    }
}
