namespace QuickRun.Native;

// Strip terminal formatting and window titles, including sequences split across reads.
internal sealed class TerminalText
{
    private enum Mode { Text, Escape, Csi, String, EndString }
    private Mode mode;

    public int Filter(Span<char> buffer)
    {
        int length = 0;
        foreach (char c in buffer)
        {
            switch (mode)
            {
                case Mode.Text:
                    if (c == '\x1b') mode = Mode.Escape;
                    else if (!char.IsControl(c) || c is '\r' or '\n' or '\t') buffer[length++] = c;
                    break;
                case Mode.Escape:
                    mode = c switch
                    {
                        '[' => Mode.Csi,
                        ']' or 'P' or '_' or '^' => Mode.String,
                        _ => Mode.Text
                    };
                    break;
                case Mode.Csi:
                    if (c is >= '@' and <= '~') mode = Mode.Text;
                    break;
                case Mode.String:
                    if (c == '\a') mode = Mode.Text;
                    if (c == '\x1b') mode = Mode.EndString;
                    break;
                case Mode.EndString:
                    mode = c == '\\' ? Mode.Text : Mode.String;
                    break;
            }
        }
        return length;
    }
}
