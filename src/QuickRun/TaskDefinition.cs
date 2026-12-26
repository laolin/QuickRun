using System.Text;
using QuickRun.Native;

namespace QuickRun;

internal sealed record TaskDefinition(string Id, string Name, string Cwd, string Command, string Mode,
    string Group = "", string Shell = "pwsh", string? Encoding = null, bool Interactive = false,
    bool KeepAliveOnExit = false)
{
    public bool IsService => Mode == "service";
}

internal sealed record ShellCommand(string Executable, string Arguments, Encoding Encoding)
{
    public static ShellCommand Prepare(TaskDefinition task)
    {
        if (!Directory.Exists(task.Cwd))
            throw new DirectoryNotFoundException($"工作目录不存在或无法访问：{task.Cwd}");

        if (task.Shell == "cmd")
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var encoding = task.Encoding == "utf-8" ? Encoding.UTF8 : Encoding.GetEncoding((int)Kernel.GetOEMCP());
            return new(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /s /c \"{task.Command}\"", encoding);
        }

        if (task.Shell != "pwsh") throw new ArgumentException("仅支持 pwsh 和 cmd。");
        var executable = FindPowerShell(Environment.GetEnvironmentVariable("PATH"));
        // A script invoked as command text can have its explicit nonzero exit code
        // collapsed to 1 by pwsh. In a console, pass a standalone script to -File.
        if (task.Interactive && task.Command.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
            && (task.Command.StartsWith(@".\") || task.Command.StartsWith("./") || Path.IsPathFullyQualified(task.Command))
            && File.Exists(Path.Combine(task.Cwd, task.Command)))
            return new(executable, $"-NoLogo -NoProfile -File \"{task.Command}\"", Encoding.UTF8);
        const string prefix = "[Console]::OutputEncoding = $OutputEncoding = [Text.UTF8Encoding]::new($false)\n";
        var command = task.Interactive ? task.Command : prefix + task.Command;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        string mode = task.Interactive ? "" : "-NonInteractive ";
        return new(executable, $"-NoLogo -NoProfile {mode}-OutputFormat Text -EncodedCommand {encoded}", Encoding.UTF8);
    }

    internal static string FindPowerShell(string? path)
    {
        foreach (var entry in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var folder = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            var file = Path.Combine(folder, "pwsh.exe");
            if (File.Exists(file)) return file;
        }
        throw new FileNotFoundException("未在 PATH 找到 pwsh.exe，请安装 PowerShell 7 或将任务改用 cmd。");
    }
}
