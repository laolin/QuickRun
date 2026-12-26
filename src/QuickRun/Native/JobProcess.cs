using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static QuickRun.Native.Kernel;

namespace QuickRun.Native;

// One job owns the shell and all its descendants. Only the shell's three standard
// handles may cross CreateProcessW, even when multiple tasks start concurrently.
internal sealed class JobProcess : IDisposable
{
    private sealed class ProcessSignal : WaitHandle
    {
        internal ProcessSignal(nint handle) => SafeWaitHandle = new SafeWaitHandle(handle, true);
    }

    private readonly SafeFileHandle job;
    private readonly ProcessSignal process;
    private readonly RegisteredWaitHandle registration;
    private readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task RootExited => exited.Task;
    public AnonymousPipeServerStream? Output { get; }
    public AnonymousPipeServerStream? Error { get; }
    public uint Id { get; }

    private JobProcess(SafeFileHandle job, ProcessInfo info,
        AnonymousPipeServerStream? output, AnonymousPipeServerStream? error)
    {
        this.job = job;
        process = new ProcessSignal(info.Process);
        Id = info.ProcessId;
        Output = output;
        Error = error;
        registration = ThreadPool.RegisterWaitForSingleObject(process,
            (_, _) => exited.TrySetResult(), null, Timeout.Infinite, true);
    }

    public static JobProcess Start(string executable, string arguments, string cwd, bool interactive = false)
    {
        var job = CreateJobObjectW(0, 0);
        AnonymousPipeServerStream? output = null, error = null;
        try
        {
            Check(!job.IsInvalid, "创建作业");
            ExtendedLimits limits = new() { Basic = new BasicLimits { Flags = KillOnJobClose } };
            Check(SetInformationJobObject(job, ExtendedLimitInfo, ref limits, Marshal.SizeOf<ExtendedLimits>()),
                "设置异常回收");
            if (interactive)
            {
                var console = Create(executable, arguments, cwd, job.DangerousGetHandle(), 0, 0, 0);
                using var initialThread = new SafeWaitHandle(console.Thread, true);
                return new(job, console, null, null);
            }
            output = new(PipeDirection.In, HandleInheritability.Inheritable);
            error = new(PipeDirection.In, HandleInheritability.Inheritable);
            SecurityAttributes security = new() { Size = Marshal.SizeOf<SecurityAttributes>(), Inherit = 1 };
            using var input = CreateFileW("NUL", 0x80000000, 3, ref security, 3, 0, 0);
            Check(!input.IsInvalid, "打开空输入");
            var info = Create(executable, arguments, cwd, job.DangerousGetHandle(), input.DangerousGetHandle(),
                output.ClientSafePipeHandle.DangerousGetHandle(), error.ClientSafePipeHandle.DangerousGetHandle());
            using var thread = new SafeWaitHandle(info.Thread, true);
            output.DisposeLocalCopyOfClientHandle();
            error.DisposeLocalCopyOfClientHandle();
            return new(job, info, output, error);
        }
        catch
        {
            job.Dispose();
            output?.Dispose();
            error?.Dispose();
            throw;
        }
    }

    private static unsafe ProcessInfo Create(string executable, string arguments, string cwd,
        nint job, nint input, nint output, nint error)
    {
        bool redirect = input != 0;
        int attributeCount = redirect ? 2 : 1;
        nuint size = 0;
        InitializeProcThreadAttributeList(0, attributeCount, 0, ref size);
        Check(size > 0, "获取进程属性大小");
        var list = Marshal.AllocHGlobal(checked((nint)size));
        bool initialized = false;
        try
        {
            initialized = InitializeProcThreadAttributeList(list, attributeCount, 0, ref size);
            Check(initialized, "初始化进程属性");
            // Both arrays must stay valid until DeleteProcThreadAttributeList.
            nint* handles = stackalloc nint[] { input, output, error };
            if (redirect)
                Check(UpdateProcThreadAttribute(list, 0, HandleList, (nint)handles, (nuint)(3 * sizeof(nint)), 0, 0),
                    "限制句柄继承");
            Check(UpdateProcThreadAttribute(list, 0, JobList, (nint)(&job), (nuint)sizeof(nint), 0, 0),
                "设置进程作业");
            StartupInfoEx startup = new()
            {
                Size = sizeof(StartupInfoEx), Flags = redirect ? UseStdHandles : 0, Attributes = list,
                Stdin = input, Stdout = output, Stderr = error
            };
            var commandLine = new StringBuilder($"\"{executable}\" {arguments}");
            uint flags = (redirect ? NoWindow : NewConsole) | ExtendedStartup;
            Check(CreateProcessW(executable, commandLine, 0, 0, redirect, flags, 0, cwd,
                ref startup, out var info), "启动执行器");
            return info;
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(list);
        }
    }

    public uint ActiveProcesses
    {
        get
        {
            Check(QueryInformationJobObject(job, BasicAccountingInfo, out var data,
                Marshal.SizeOf<Accounting>(), 0), "查询作业");
            return data.ActiveProcesses;
        }
    }

    public int ExitCode
    {
        get
        {
            Check(GetExitCodeProcess(process.SafeWaitHandle, out var code), "读取退出码");
            return unchecked((int)code);
        }
    }

    public void Terminate() => Check(TerminateJobObject(job, 1), "停止作业");

    private static void Check(bool success, string action)
    {
        if (success) return;
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        throw new Win32Exception(error.NativeErrorCode, $"{action}失败，{error.Message}");
    }

    public void Dispose()
    {
        registration.Unregister(null);
        job.Dispose();
        process.Dispose();
        Output?.Dispose();
        Error?.Dispose();
    }
}
