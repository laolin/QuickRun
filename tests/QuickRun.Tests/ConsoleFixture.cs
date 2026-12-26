using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using QuickRun.Native;
using QuickRun.UI;

namespace QuickRun.Tests;

internal static partial class Program
{
    private static async Task CheckConsole()
    {
        var filter = new TerminalText();
        string Filter(string part)
        {
            char[] chars = part.ToCharArray();
            return new string(chars, 0, filter.Filter(chars));
        }
        Require(Filter("A\u001b]0;title") + Filter("\a\u001b[3") + Filter("2mB\r\n") == "AB\r\n",
            "跨缓冲区终端控制序列未清理");
        string folder = Path.Combine(Root, "交互脚本");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "test.ps1"), """
            if ([Console]::IsInputRedirected -or [Console]::IsOutputRedirected -or [Console]::IsErrorRedirected) { exit 41 }
            [Console]::WriteLine("input-ready")
            Set-Content -Path parent.txt -Value (Get-Process -Id $PID).Parent.Id
            $hidden = -join (1..8 | ForEach-Object { [Console]::ReadKey($true).KeyChar })
            if ($hidden -cne "hidden42") { exit 43 }
            if ([Console]::ReadLine() -cne "visible7") { exit 44 }
            [Console]::Error.WriteLine("错误输出测试")
            node -e "console.log('Local terminal test'); process.exit(process.stdin.isTTY && process.stdout.isTTY && process.stderr.isTTY ? 23 : 42)"
            exit $LASTEXITCODE
            """);
        var definition = new TaskDefinition("interactive", "交互测试", folder, @".\test.ps1", "once", Interactive: true);
        var config = new Configuration(Root);
        SaveConfig(config.FilePath, definition with { Mode = "service" });
        Reject<InvalidDataException>(config.Reload);
        SaveConfig(config.FilePath, definition);
        config.Reload();
        var db = new HistoryStore(Root);
        var manager = new TaskManager(Root, db.Save);
        var run = manager.Start(config.Tasks.Single());
        try
        {
            string parent = Path.Combine(folder, "parent.txt");
            var tail = new LogTail();
            await WaitUntil(() =>
            {
                if (run.Completion.IsCompleted) return true;
                if (!File.Exists(parent) || new FileInfo(parent).Length == 0) return false;
                tail.Read([run.Info.LogPath]);
                return tail.LiveText().Contains("input-ready");
            });
            Require(!run.Completion.IsCompleted, "交互终端提前退出");
            using var keys = JobProcess.Start(Path.Combine(AppContext.BaseDirectory, "QuickRun.Tests.exe"),
                "--type-fixture " + uint.Parse(File.ReadAllText(parent)), folder);
            await keys.RootExited.WaitAsync(TimeSpan.FromSeconds(10));
            Require(keys.ExitCode == 0, "模拟输入失败");
            await run.Completion.WaitAsync(TimeSpan.FromSeconds(25));
        }
        finally { await run.StopAsync(); }
        string text = File.ReadAllText(run.Info.LogPath);
        Require(!text.Contains("hidden42") && text.Contains("visible7"), "未回显输入被保存或缺少普通回显");
        Require(run.Info.ExitCode == 23, $"独立终端检查失败，退出码 {run.Info.ExitCode}，{run.Info.Note}");
        var saved = db.Query().Single();
        Require(saved.ExitCode == 23 && saved.LogPath == run.Info.LogPath && !saved.Incomplete
            && text.Contains("错误输出测试") && text.Contains("Local terminal test"),
            "交互任务日志缺少输出");
        await CheckTerminalStop(manager);
        Console.WriteLine("Console: live log, hidden input, echo, stderr, TTY, exit code and cleanup OK");
    }

    private static async Task CheckTerminalStop(TaskManager manager)
    {
        int port = FreePort();
        var control = manager.Start(Server(port));
        try
        {
            await IsReady(() => control.Completion.IsCompleted, port, "control-ok", Task.FromResult(""));
            int childPort = FreePort();
            var interactive = manager.Start(Server(childPort) with
            {
                Id = "terminal", Mode = "once", Interactive = true
            });
            try
            {
                await IsReady(() => interactive.Completion.IsCompleted, childPort, "control-ok", Task.FromResult(""));
            }
            finally { await interactive.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
            CheckPort(childPort);
            Require(interactive.Info.State == RunState.Stopped, "交互进程树未停止");
            await IsReady(() => control.Completion.IsCompleted, port, "control-ok", Task.FromResult(""));
        }
        finally { await control.StopAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
        CheckPort(port);
    }

    // Run in a disposable test process, attached only to the test terminal.
    private static int TypeFixture(uint terminal)
    {
        FreeConsole();
        if (!AttachConsole(terminal)) return 1;
        var security = new Kernel.SecurityAttributes { Size = Marshal.SizeOf<Kernel.SecurityAttributes>() };
        using var input = Kernel.CreateFileW("CONIN$", 0xc0000000, 3, ref security, 3, 0, 0);
        var keys = "hidden42visible7\r".SelectMany(c => new[] { 1, 0 }.Select(down => new Key
        {
            Type = 1, Down = down, Repeat = 1, Character = c, VirtualKey = (ushort)char.ToUpperInvariant(c)
        })).ToArray();
        return WriteConsoleInputW(input, keys, keys.Length, out int count) && count == keys.Length ? 0 : 2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Key
    {
        public int Type, Down;
        public ushort Repeat, VirtualKey, Scan, Character;
        public uint State;
    }

    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint id);
    [DllImport("kernel32.dll")]
    private static extern bool WriteConsoleInputW(SafeFileHandle input, Key[] keys, int length, out int count);
}
