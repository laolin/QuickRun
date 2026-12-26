using System.Text;

namespace QuickRun.UI;

// Only the selected log needs a display buffer. Read a bounded tail on selection
// and after rotation, then consume only the bytes appended since the last tick.
internal sealed class LogTail
{
    internal const int MaxChars = 524288;
    internal const int MaxLines = 2000;
    private const int MaxBytes = MaxChars * 4;
    private readonly StringBuilder buffer = new();
    private readonly Queue<long> newlines = new();
    private long removed;
    private long offset;
    private string? lastFile;
    private bool pendingCr;
    private int escape;
    private int lineStart;
    public override string ToString() => buffer.ToString();

    // Keep all 2,000 lines available for scrolling, but only lay out the recent
    // screenfuls while following a busy service. Long lines also get a byte-independent cap.
    public string LiveText()
    {
        int start = Math.Max(0, buffer.Length - 32768);
        if (newlines.Count > 120)
            start = Math.Max(start, (int)(newlines.ElementAt(newlines.Count - 121) - removed));
        if (start < buffer.Length && char.IsLowSurrogate(buffer[start])) start++;
        return buffer.ToString(start, buffer.Length - start);
    }

    public void Clear()
    {
        lastFile = null;
        offset = 0;
        ResetText();
    }

    private void ResetText()
    {
        buffer.Clear();
        newlines.Clear();
        pendingCr = false;
        escape = lineStart = 0;
        removed = 0;
    }

    public void Read(string[] parts)
    {
        if (parts.Length == 0) { Clear(); return; }
        string path = parts[^1];
        using var latest = Open(path);
        long end = latest.Length;
        if (path != lastFile || end < offset || end - offset > MaxBytes)
        {
            ResetText();
            long remaining = MaxBytes - end;
            int first = parts.Length - 1;
            while (first > 0 && remaining > 0)
                remaining -= new FileInfo(parts[--first]).Length;
            for (int i = first; i < parts.Length - 1; i++)
            {
                using var previous = Open(parts[i]);
                ReadRange(previous, i == first ? Math.Max(0, -remaining) : 0, previous.Length);
            }
            lastFile = path;
            offset = Math.Max(0, end - MaxBytes);
        }
        ReadRange(latest, offset, end);
        offset = end;
    }

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read,
        FileShare.ReadWrite | FileShare.Delete);

    private void ReadRange(FileStream stream, long start, long end)
    {
        if (end <= start) return;
        stream.Position = start;
        byte[] bytes = new byte[checked((int)(end - start))];
        stream.ReadExactly(bytes);
        int skip = 0;
        while (skip < bytes.Length && (bytes[skip] & 0xc0) == 0x80) skip++;
        Append(Encoding.UTF8.GetString(bytes, skip, bytes.Length - skip));
    }

    internal void Append(string text)
    {
        foreach (var c in text)
        {
            if (escape != 0)
            {
                if (escape == 1) escape = c == '[' ? 2 : 0;
                else if (c is >= '@' and <= '~') escape = 0;
                continue;
            }
            if (c == '\x1b') { escape = 1; continue; }
            if (pendingCr && c != '\n') buffer.Length = lineStart;
            pendingCr = c == '\r';
            if (pendingCr || (char.IsControl(c) && c is not ('\n' or '\t'))) continue;
            buffer.Append(c);
            if (c != '\n') continue;
            lineStart = buffer.Length;
            newlines.Enqueue(removed + lineStart);
        }
        int trim = Math.Max(0, buffer.Length - MaxChars);
        int allowed = buffer.Length > lineStart ? MaxLines - 1 : MaxLines;
        while (newlines.Count > allowed) trim = Math.Max(trim, (int)(newlines.Dequeue() - removed));
        if (trim == 0) return;
        if (trim < buffer.Length && char.IsLowSurrogate(buffer[trim])) trim++;
        buffer.Remove(0, trim);
        removed += trim;
        lineStart = Math.Max(0, lineStart - trim);
        while (newlines.TryPeek(out long pos) && pos <= removed) newlines.Dequeue();
    }
}
