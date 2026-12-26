using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static QuickRun.Native.Kernel;
using static QuickRun.Native.JobProcess;

namespace QuickRun.Native;

// A separate QuickRun process owns the visible console. The shell inherits its job,
// but sees a real terminal on all three handles, even when running SSH.
internal static class Terminal
{
    public static ShellCommand Wrap(ShellCommand shell)
    {
        string arguments = Convert.ToBase64String(Encoding.UTF8.GetBytes(shell.Arguments));
        return new(Path.Combine(AppContext.BaseDirectory, "QuickRun.exe"),
            $"--terminal \"{shell.Executable}\" {arguments}", Encoding.UTF8);
    }

    public static int Run(string executable, string arguments)
    {
        if (!Console.IsOutputRedirected || !Console.IsErrorRedirected) return 1;
        using var log = Console.OpenStandardOutput();
        using var error = Console.OpenStandardError();
        try
        {
            string command = Encoding.UTF8.GetString(Convert.FromBase64String(arguments));
            Check(AllocConsole(), "打开交互窗口");
            SecurityAttributes security = new() { Size = Marshal.SizeOf<SecurityAttributes>() };
            using var keyboard = CreateFileW("CONIN$", 0xc0000000, 3, ref security, 3, 0, 0);
            using var screen = CreateFileW("CONOUT$", 0xc0000000, 3, ref security, 3, 0, 0);
            Check(SetStdHandle(-10, keyboard) && SetStdHandle(-11, screen) && SetStdHandle(-12, screen),
                "绑定终端句柄");
            // Raw VT input: only the inner terminal decides whether to echo a key.
            Check(SetConsoleMode(keyboard, 0x0200 | 0x0080), "设置终端输入");
            Check(SetConsoleMode(screen, 1 | 2 | 4), "设置终端输出");
            using var input = new AnonymousPipeServerStream(PipeDirection.Out);
            using var output = new AnonymousPipeServerStream(PipeDirection.In);
            Check(GetConsoleScreenBufferInfo(screen, out var window), "获取窗口大小");
            int size = (window.Right - window.Left + 1) | ((window.Bottom - window.Top + 1) << 16);
            Marshal.ThrowExceptionForHR(CreatePseudoConsole(size, input.ClientSafePipeHandle,
                output.ClientSafePipeHandle, 0, out var terminal));
            input.DisposeLocalCopyOfClientHandle();
            output.DisposeLocalCopyOfClientHandle();
            var drain = Task.Factory.StartNew(() => CopyOutput(output, screen, log), TaskCreationOptions.LongRunning);
            try
            {
                var child = Create(executable, command, Environment.CurrentDirectory, terminal: terminal);
                using var thread = new SafeWaitHandle(child.Thread, true);
                using var process = new SafeWaitHandle(child.Process, true);
                new Thread(() => CopyInput(keyboard, input)) { IsBackground = true }.Start();
                Check(WaitForSingleObject(process, uint.MaxValue) == 0, "等待终端进程");
                Check(GetExitCodeProcess(process, out uint code), "读取终端退出码");
                return unchecked((int)code);
            }
            finally
            {
                // Closing ConPTY can block until its final screen updates have been consumed.
                ClosePseudoConsole(terminal);
                drain.GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            error.Write(Encoding.UTF8.GetBytes($"交互终端失败，{ex.Message}\r\n"));
            return 1;
        }
    }

    private static void CopyInput(SafeFileHandle keyboard, Stream input)
    {
        try
        {
            using var writer = new StreamWriter(input, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
            var chars = new char[1024];
            while (ReadConsoleW(keyboard, chars, chars.Length, out int n, 0) && n > 0)
                writer.Write(chars, 0, n);
        }
        catch (IOException) { } // Terminal closed.
        catch (ObjectDisposedException) { }
    }

    private static void CopyOutput(Stream output, SafeFileHandle screen, Stream log)
    {
        using var reader = new StreamReader(output, Encoding.UTF8);
        using var writer = new StreamWriter(log, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        var chars = new char[4096];
        var text = new TerminalText();
        int count;
        while ((count = reader.Read(chars)) > 0)
        {
            WriteConsoleW(screen, chars, count, out _, 0);
            writer.Write(chars, 0, text.Filter(chars.AsSpan(0, count)));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenInfo
    {
        public short Width, Height, X, Y, Attributes, Left, Top, Right, Bottom, MaxWidth, MaxHeight;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetConsoleScreenBufferInfo(SafeFileHandle screen, out ScreenInfo info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetStdHandle(int id, SafeFileHandle handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleMode(SafeFileHandle handle, uint mode);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ReadConsoleW(SafeFileHandle handle, [Out] char[] buffer, int length, out int read, nint control);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool WriteConsoleW(SafeFileHandle handle, char[] buffer, int length, out int written, nint reserved);
    [DllImport("kernel32.dll")]
    private static extern int CreatePseudoConsole(int size, SafePipeHandle input, SafePipeHandle output, uint flags, out nint terminal);
    [DllImport("kernel32.dll")]
    private static extern void ClosePseudoConsole(nint terminal);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint timeout);
}
