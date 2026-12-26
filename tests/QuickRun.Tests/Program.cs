using System.Diagnostics;
using System.Text;
using QuickRun.Native;

namespace QuickRun.Tests;

internal static partial class Program
{
    internal static readonly string Root = Path.Combine(Path.GetTempPath(), $"Quick Run 测试 {Guid.NewGuid():N}");

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--type-fixture", var terminal]) return TypeFixture(uint.Parse(terminal));
        if (args is ["--worker-ui", var home, var port]) return StartAndExit(home, int.Parse(port));
        if (args is ["--owner"]) return RunOwner();
        if (args is ["--gui-child"]) return RunGuiChild();
        Directory.CreateDirectory(Root);
        try
        {
            if (args is ["--ui", var folder]) SmokeUi(Path.GetFullPath(folder), SystemColorMode.System);
            else if (args is ["--ui", var output, var mode]) SmokeUi(Path.GetFullPath(output), Enum.Parse<SystemColorMode>(mode, true));
            else if (args is ["--worker", ..]) CheckWorker(args.ElementAtOrDefault(1)).GetAwaiter().GetResult();
            else if (args is ["--console"]) CheckConsole().GetAwaiter().GetResult();
            else TestAsync(args).GetAwaiter().GetResult();
            Console.WriteLine("PASS");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
        finally
        {
            for (int retry = 0; retry < 40; retry++)
            {
                try { Directory.Delete(Root, true); break; }
                catch (IOException) { Thread.Sleep(100); }
            }
            if (Directory.Exists(Root)) Console.Error.WriteLine("临时目录仍在使用：" + Root);
        }
    }

    private static async Task TestAsync(string[] args)
    {
        CheckConfiguration();
        CheckLog();
        await CheckManager();
        await CheckShells();
        await CheckHistory();
        await CheckOwnerCrash();
        if (args is ["--soak", var count]) await CheckStability(int.Parse(count));
        if (args is ["--vite", var folder, var cycles])
            await CheckVite(Path.GetFullPath(folder), int.Parse(cycles));
    }

    internal static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static JobProcess Start(TaskDefinition definition)
    {
        var shell = ShellCommand.Prepare(definition);
        return JobProcess.Start(shell.Executable, shell.Arguments, definition.Cwd);
    }

    private static Task<string> Read(Stream? source, Encoding encoding) =>
        Task.Factory.StartNew(() =>
        {
            using var reader = new StreamReader(source!, encoding, false, 4096, true);
            return reader.ReadToEnd();
        }, TaskCreationOptions.LongRunning);

    private static async Task<(int Code, string Out, string Err)> Capture(TaskDefinition task)
    {
        var shell = ShellCommand.Prepare(task);
        using var job = JobProcess.Start(shell.Executable, shell.Arguments, task.Cwd);
        var stdout = Read(job.Output, shell.Encoding);
        var stderr = Read(job.Error, shell.Encoding);
        await job.RootExited.WaitAsync(TimeSpan.FromSeconds(20));
        await WaitForEmpty(job);
        await Task.WhenAll(stdout, stderr).WaitAsync(TimeSpan.FromSeconds(3));
        return (job.ExitCode, stdout.Result, stderr.Result);
    }

    private static async Task WaitForEmpty(JobProcess job)
    {
        var timer = Stopwatch.StartNew();
        while (job.ActiveProcesses != 0)
        {
            Require(timer.Elapsed < TimeSpan.FromSeconds(8), "作业未清空");
            await Task.Delay(25);
        }
    }

    private static async Task CheckShells()
    {
        var cmd = new TaskDefinition("cmd", "cmd", Root, "echo \"中文 参数\"&cd&exit /b 2", "once", Shell: "cmd");
        var ps = new TaskDefinition("ps", "ps", Root,
            """
            Write-Output "含空格 参数"
            for ($i = 0; $i -lt 8192; $i++) { [Console]::Error.WriteLine('012345678901234567890123456789') }
            Write-Error '错误末尾'
            cmd /d /c exit 2
            exit $LASTEXITCODE
            """, "once");
        var results = await Task.WhenAll(Capture(cmd), Capture(ps));
        Require(results[0].Code == 2 && results[0].Out.Contains("\"中文 参数\"") &&
            results[0].Out.Contains(Root, StringComparison.OrdinalIgnoreCase), "cmd 参数、编码、目录或退出码不符");
        Require(results[1].Code == 2 && results[1].Out.Contains("含空格 参数") &&
            results[1].Err.Length > 250000 && results[1].Err.EndsWith("错误末尾\r\n"),
            "pwsh 参数、输出或退出码不符：" + results[1].Err[^Math.Min(100, results[1].Err.Length)..]);
        var failed = await Capture(ps with { Command = "Get-Item -LiteralPath '.\\missing-item' -ErrorAction Stop" });
        Require(failed.Code != 0 && failed.Err.Contains("missing-item"), "cmdlet 错误未传到执行器");
        Console.WriteLine("Shells: cmd + pwsh, concurrent output, 256 KB stderr, paths and exit codes OK");
    }

    private static int RunOwner()
    {
        var task = new TaskDefinition("crash", "测试", Environment.CurrentDirectory,
            "ping -n 90 127.0.0.1 >nul", "once", Shell: "cmd");
        var store = new HistoryStore(Environment.CurrentDirectory);
        store.Save(new("owner-marker", "crash", "模拟中断", Environment.CurrentDirectory,
            Path.Combine(Environment.CurrentDirectory, "owner.log"), DateTimeOffset.Now));
        using var first = Start(task);
        using var second = Start(task with { Id = "service", Mode = "service" });
        Console.WriteLine($"{first.Id} {second.Id}");
        Thread.Sleep(TimeSpan.FromSeconds(60));
        return 1;
    }

    private static async Task CheckOwnerCrash()
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true, WorkingDirectory = Root
        };
        if (Path.GetFileNameWithoutExtension(info.FileName) == "dotnet")
            info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--owner");
        using var owner = Process.Start(info)!;
        try
        {
            string? children = await owner.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
            var ids = children!.Split(' ');
            using var first = Process.GetProcessById(int.Parse(ids[0]));
            using var second = Process.GetProcessById(int.Parse(ids[1]));
            Require(!first.HasExited && !second.HasExited, "管理程序测试任务提前退出");
            owner.Kill();
            await Task.WhenAll(owner.WaitForExitAsync(), first.WaitForExitAsync(), second.WaitForExitAsync())
                .WaitAsync(TimeSpan.FromSeconds(8));
            var reopened = new HistoryStore(Root);
            Require(reopened.Query("crash").Single().State == RunState.Interrupted, "崩溃恢复未标记中断");
            Console.WriteLine("Owner crash: both job roots exited, stale record marked Interrupted");
        }
        finally
        {
            if (!owner.HasExited) owner.Kill();
        }
    }
}
