using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using QuickRun.Native;

namespace QuickRun.Tests;

internal static partial class Program
{
    private static readonly HttpClient Client = new(new HttpClientHandler { UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(2) };

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static void CheckPort(int port)
    {
        using var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
    }

    private static async Task IsReady(Func<bool> exited, int port, string marker, Task<string> error)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (exited()) throw new InvalidOperationException("服务提前退出：" +
                (error.IsCompletedSuccessfully ? error.Result : "请检查执行器"));
            try
            {
                string text = await Client.GetStringAsync($"http://127.0.0.1:{port}/");
                if (text.Contains(marker)) return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
            await Task.Delay(80);
        }
        throw new TimeoutException("本地测试服务未就绪");
    }

    private static TaskDefinition Server(int port) => new("control", "对照服务", Root,
        $"node -e \"require('http').createServer((req,res)=>res.end('control-ok')).listen({port},'127.0.0.1')\"",
        "service", Shell: "cmd", Encoding: "utf-8");

    private static async Task StopAndDrain(JobProcess job, params Task[] pipes)
    {
        job.Terminate();
        await job.RootExited.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitForEmpty(job);
        await Task.WhenAll(pipes).WaitAsync(TimeSpan.FromSeconds(3));
    }

    private static async Task CheckVite(string folder, int cycles)
    {
        Require(File.Exists(Path.Combine(folder, "node_modules/vite/package.json")), "请先在测试目录安装 Vite");
        int controlPort = FreePort();
        using var control = Start(Server(controlPort));
        var controlOut = Read(control.Output, Encoding.UTF8);
        var controlErr = Read(control.Error, Encoding.UTF8);
        Task CheckControl() => IsReady(() => control.RootExited.IsCompleted, controlPort, "control-ok", controlErr);
        await CheckControl();

        int port = FreePort();
        var definition = new TaskDefinition("vite", "Vite", folder,
            $"npm.cmd run dev -- --host 127.0.0.1 --port {port} --strictPort", "service");
        for (int i = 1; i <= cycles; i++)
        {
            using var vite = Start(definition);
            var stdout = Read(vite.Output, Encoding.UTF8);
            var stderr = Read(vite.Error, Encoding.UTF8);
            await IsReady(() => vite.RootExited.IsCompleted, port, "Quick Run smoke", stderr);
            Require(vite.ActiveProcesses >= 2, "未捕获 Vite 子进程");
            if (i == 1)
            {
                var shortRun = await Capture(new TaskDefinition("short", "短任务", Root,
                    "start \"\" /b node -e \"setTimeout(()=>console.log(456),500)\"",
                    "once", Shell: "cmd", Encoding: "utf-8"));
                Require(shortRun.Code == 0 && shortRun.Out.Contains("456"), $"孙进程输出丢失 {shortRun}");
            }
            await StopAndDrain(vite, stdout, stderr);
            CheckPort(port);
            await CheckControl();
            Console.WriteLine($"Vite {i}/{cycles}: job empty, port reusable, control reachable");
        }
        await StopAndDrain(control, controlOut, controlErr);
        CheckPort(controlPort);
    }
}
